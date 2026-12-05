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
from datetime import datetime
from typing import Callable, Deque, Optional

from . import blocklists, schedule
from .acl import ip_allowed
from .stats import StatsCollector
from .storage import Config
from .timeseries import TimeSeries


@dataclass
class QueryLog:
    ts: float
    client_ip: str
    qname: str
    action: str  # "allow" | "block"
    reason: str


class FilterEngine:
    """Pure decision logic — no sockets, easy to test."""

    def __init__(
        self,
        cfg: Config,
        resolve_mac: Callable[[str], Optional[str]],
        now_fn: Callable[[], datetime] = datetime.now,
    ):
        self.cfg = cfg
        self._resolve_mac = resolve_mac
        self._now_fn = now_fn

    def mac_for(self, client_ip: str):
        """Public MAC lookup for a client IP (or None)."""
        return self._resolve_mac(client_ip)

    def _active_schedules(self) -> list[schedule.Schedule]:
        return schedule.active_schedules(self.cfg.schedules, self._now_fn())

    def _scheduled_categories(self, active: list[schedule.Schedule]) -> set[str]:
        cats: set[str] = set()
        for s in active:
            if s.action == schedule.ACTION_BLOCK_CATEGORIES:
                cats.update(s.categories)
        return cats

    def _device_mode(self, client_ip: str, active: list[schedule.Schedule]) -> str:
        mac = self._resolve_mac(client_ip)
        mac = mac.lower() if mac else None
        # An active device schedule forces a hard block for its target.
        if mac is not None:
            for s in active:
                if (
                    s.action == schedule.ACTION_BLOCK_DEVICE
                    and s.target_mac.lower() == mac
                ):
                    return "block"
        if mac is None:
            return "filter"
        rule = self.cfg.device_rules.get(mac)
        return rule.mode if rule else "filter"

    def _matches_filters(
        self, qname: str, extra_categories: set[str]
    ) -> tuple[bool, str]:
        # Custom user blocklist first.
        if self.cfg.custom_blocklist and blocklists.is_blocked_by(
            qname, set(self.cfg.custom_blocklist)
        ):
            return True, "custom"
        enabled_keys = {
            k for k, on in self.cfg.enabled_categories.items() if on
        } | extra_categories
        for key in enabled_keys:
            entry = blocklists.CATEGORIES.get(key)
            if entry and blocklists.is_blocked_by(qname, entry[1]):
                scheduled = key in extra_categories and not (
                    self.cfg.enabled_categories.get(key)
                )
                return True, (f"{key}@schedule" if scheduled else key)
        return False, ""

    def decide(self, client_ip: str, qname: str) -> tuple[str, str]:
        """Return ("allow"|"block", reason)."""
        if self.cfg.paused:
            return "allow", "paused"
        active = self._active_schedules()
        # Per-device domain blocks apply whatever the mode (except full block,
        # handled below): block this one device from this one site.
        mac = self._resolve_mac(client_ip)
        if mac is not None:
            rule = self.cfg.device_rules.get(mac.lower())
            if rule and rule.blocked_domains and blocklists.is_blocked_by(
                qname, set(rule.blocked_domains)
            ):
                return "block", "device-site"
        mode = self._device_mode(client_ip, active)
        if mode == "block":
            reason = "device-blocked"
            # Mark schedule-driven blocks distinctly for the activity log.
            mac = self._resolve_mac(client_ip)
            if mac and any(
                s.action == schedule.ACTION_BLOCK_DEVICE
                and s.target_mac.lower() == mac.lower()
                for s in active
            ) and not (
                self.cfg.device_rules.get(mac.lower())
                and self.cfg.device_rules[mac.lower()].mode == "block"
            ):
                reason = "device-blocked@schedule"
            return "block", reason
        if mode == "allow":
            return "allow", "device-allowed"
        blocked, reason = self._matches_filters(
            qname, self._scheduled_categories(active)
        )
        return ("block", reason) if blocked else ("allow", "")


class DNSFilterServer:
    """UDP DNS server that forwards allowed queries to an upstream resolver."""

    def __init__(
        self,
        engine: FilterEngine,
        log_size: int = 500,
        stats: Optional[StatsCollector] = None,
        timeline: Optional[TimeSeries] = None,
    ):
        self.engine = engine
        self.log: Deque[QueryLog] = deque(maxlen=log_size)
        self.stats = stats or StatsCollector()
        self.timeline = timeline or TimeSeries()
        self._sock: Optional[socket.socket] = None
        self._thread: Optional[threading.Thread] = None
        self._running = threading.Event()
        self.blocked_count = 0
        self.allowed_count = 0
        self.denied_count = 0  # queries dropped by the client ACL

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
            # Drop queries from clients outside the allowed networks without
            # replying, so the resolver cannot be used as an open/amplifier.
            cidrs = self.cfg.allowed_client_cidrs
            if cidrs and not ip_allowed(client_ip, cidrs):
                self.denied_count += 1
                continue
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
            self.stats.record(
                client_ip, self.engine.mac_for(client_ip), qname, action, reason
            )
            self.timeline.record(action)

    def _forward(self, data: bytes, timeout: float = 3.0) -> bytes:
        """Forward a query to the upstream resolver, guarding against spoofed
        replies: connect() so the kernel only accepts datagrams from the
        upstream, and verify the DNS transaction ID (first two bytes) matches.
        """
        req_id = data[:2] if len(data) >= 2 else None
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as up:
            up.settimeout(timeout)
            up.connect((self.cfg.upstream, self.cfg.upstream_port))
            up.send(data)
            # Ignore any datagram whose transaction ID does not match; keep
            # reading until a valid one arrives or the socket times out.
            while True:
                answer = up.recv(4096)
                if req_id is None or answer[:2] == req_id:
                    return answer
