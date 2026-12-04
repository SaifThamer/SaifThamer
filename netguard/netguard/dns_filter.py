"""A small filtering DNS resolver.

The engine decides, per query, whether to block or forward. Devices are
identified by the MAC behind their IP (looked up from the neighbour table),
so per-device rules apply only to devices on the local network that actually
use this server as their resolver — i.e. a network the operator controls.
Nothing here touches other devices directly; it only answers (or declines to
answer) the DNS questions they send here.
"""

from __future__ import annotations

import socket
import threading
import time
from collections import deque
from dataclasses import dataclass
from typing import Callable, Deque, Optional

from . import blocklists
from .storage import Config


@dataclass
class QueryLog:
    ts: float
    client_ip: str
    qname: str
    action: str  # "allow" | "block"
    reason: str


class FilterEngine:
    """Pure decision logic — no sockets, easy to test."""

    def __init__(self, cfg: Config, resolve_mac: Callable[[str], Optional[str]]):
        self.cfg = cfg
        self._resolve_mac = resolve_mac

    def _device_mode(self, client_ip: str) -> str:
        mac = self._resolve_mac(client_ip)
        if mac is None:
            return "filter"
        rule = self.cfg.device_rules.get(mac.lower())
        return rule.mode if rule else "filter"

    def _matches_filters(self, qname: str) -> tuple[bool, str]:
        # Custom user blocklist first.
        if self.cfg.custom_blocklist and blocklists.is_blocked_by(
            qname, set(self.cfg.custom_blocklist)
        ):
            return True, "custom"
        for key, enabled in self.cfg.enabled_categories.items():
            if not enabled:
                continue
            entry = blocklists.CATEGORIES.get(key)
            if entry and blocklists.is_blocked_by(qname, entry[1]):
                return True, key
        return False, ""

    def decide(self, client_ip: str, qname: str) -> tuple[str, str]:
        """Return ("allow"|"block", reason)."""
        mode = self._device_mode(client_ip)
        if mode == "block":
            return "block", "device-blocked"
        if mode == "allow":
            return "allow", "device-allowed"
        blocked, reason = self._matches_filters(qname)
        return ("block", reason) if blocked else ("allow", "")


class DNSFilterServer:
    """UDP DNS server that forwards allowed queries to an upstream resolver."""

    def __init__(self, engine: FilterEngine, log_size: int = 500):
        self.engine = engine
        self.log: Deque[QueryLog] = deque(maxlen=log_size)
        self._sock: Optional[socket.socket] = None
        self._thread: Optional[threading.Thread] = None
        self._running = threading.Event()
        self.blocked_count = 0
        self.allowed_count = 0

    @property
    def cfg(self) -> Config:
        return self.engine.cfg

    def start(self) -> None:
        if self._running.is_set():
            return
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        sock.bind((self.cfg.listen_host, self.cfg.listen_port))
        sock.settimeout(0.5)
        self._sock = sock
        self._running.set()
        self._thread = threading.Thread(target=self._serve, daemon=True)
        self._thread.start()

    def stop(self) -> None:
        self._running.clear()
        if self._thread:
            self._thread.join(timeout=2)
        if self._sock:
            self._sock.close()
            self._sock = None

    @property
    def is_running(self) -> bool:
        return self._running.is_set()

    def _serve(self) -> None:
        from dnslib import DNSRecord, RCODE

        assert self._sock is not None
        while self._running.is_set():
            try:
                data, addr = self._sock.recvfrom(4096)
            except socket.timeout:
                continue
            except OSError:
                break
            client_ip = addr[0]
            try:
                request = DNSRecord.parse(data)
            except Exception:
                continue
            qname = str(request.q.qname).rstrip(".")
            action, reason = self.engine.decide(client_ip, qname)
            if action == "block":
                self.blocked_count += 1
                reply = request.reply()
                reply.header.rcode = RCODE.NXDOMAIN
                self._sock.sendto(reply.pack(), addr)
            else:
                self.allowed_count += 1
                try:
                    answer = self._forward(data)
                    self._sock.sendto(answer, addr)
                except OSError:
                    reply = request.reply()
                    reply.header.rcode = RCODE.SERVFAIL
                    self._sock.sendto(reply.pack(), addr)
            self.log.append(
                QueryLog(time.time(), client_ip, qname, action, reason)
            )

    def _forward(self, data: bytes, timeout: float = 3.0) -> bytes:
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as up:
            up.settimeout(timeout)
            up.sendto(data, (self.cfg.upstream, 53))
            answer, _ = up.recvfrom(4096)
            return answer
