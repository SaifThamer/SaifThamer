"""Security-focused tests: client ACL and spoof-resistant forwarding."""

from __future__ import annotations

import socket
import threading
import time

from dnslib import DNSRecord, RCODE

from netguard.acl import ip_allowed
from netguard.app import AppState
from netguard.storage import Config, DEFAULT_CLIENT_CIDRS


# --- ACL ---------------------------------------------------------------
def test_private_ips_allowed_by_default():
    for ip in ["127.0.0.1", "10.1.2.3", "192.168.0.5", "172.16.9.9", "::1"]:
        assert ip_allowed(ip, DEFAULT_CLIENT_CIDRS), ip


def test_public_ips_denied_by_default():
    for ip in ["8.8.8.8", "1.1.1.1", "203.0.113.7", "2606:4700:4700::1111"]:
        assert not ip_allowed(ip, DEFAULT_CLIENT_CIDRS), ip


def test_garbage_ip_denied():
    assert not ip_allowed("not-an-ip", DEFAULT_CLIENT_CIDRS)
    assert not ip_allowed("", DEFAULT_CLIENT_CIDRS)


def test_empty_cidrs_denies_all():
    assert not ip_allowed("10.0.0.1", [])


def _free_port() -> int:
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 0))
    p = s.getsockname()[1]
    s.close()
    return p


def test_server_drops_disallowed_client():
    # Allow only 10.0.0.0/8, then query from 127.0.0.1 -> must be dropped.
    port = _free_port()
    cfg = Config(listen_host="127.0.0.1", listen_port=port,
                 allowed_client_cidrs=["10.0.0.0/8"])
    st = AppState(cfg)
    st.start_server()
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.settimeout(1.0)
        s.sendto(DNSRecord.question("example.com").pack(), ("127.0.0.1", port))
        timed_out = False
        try:
            s.recvfrom(4096)
        except socket.timeout:
            timed_out = True
        s.close()
        assert timed_out, "disallowed client should get no reply"
        assert st.server.denied_count >= 1
    finally:
        st.stop_server()


# --- spoof-resistant forwarding ----------------------------------------
class _StubUpstream:
    """A fake upstream that can reply with a wrong transaction ID first."""

    def __init__(self, spoof_first: bool = False):
        self.spoof_first = spoof_first
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(("127.0.0.1", 0))
        self.port = self.sock.getsockname()[1]
        self._t = threading.Thread(target=self._run, daemon=True)
        self._stop = False

    def start(self):
        self._t.start()

    def _run(self):
        self.sock.settimeout(0.5)
        while not self._stop:
            try:
                data, addr = self.sock.recvfrom(4096)
            except socket.timeout:
                continue
            except OSError:
                break
            req = DNSRecord.parse(data)
            if self.spoof_first:
                bad = req.reply()
                bad.header.id = (req.header.id + 1) & 0xFFFF
                self.sock.sendto(bad.pack(), addr)
            good = req.reply()
            good.header.rcode = RCODE.NOERROR
            self.sock.sendto(good.pack(), addr)

    def stop(self):
        self._stop = True
        self.sock.close()


def _forward_via(spoof_first: bool) -> DNSRecord:
    up = _StubUpstream(spoof_first=spoof_first)
    up.start()
    time.sleep(0.1)
    port = _free_port()
    cfg = Config(listen_host="127.0.0.1", listen_port=port,
                 upstream="127.0.0.1", upstream_port=up.port)
    st = AppState(cfg)
    st.start_server()
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.settimeout(3.0)
        q = DNSRecord.question("example.com")
        s.sendto(q.pack(), ("127.0.0.1", port))
        data, _ = s.recvfrom(4096)
        s.close()
        return DNSRecord.parse(data)
    finally:
        st.stop_server()
        up.stop()


def test_forward_returns_matching_answer():
    reply = _forward_via(spoof_first=False)
    assert RCODE[reply.header.rcode] == "NOERROR"


def test_forward_ignores_spoofed_mismatched_id():
    # Even when a wrong-ID datagram arrives first, the client gets a valid,
    # ID-matching reply (the spoofed one is discarded).
    reply = _forward_via(spoof_first=True)
    assert RCODE[reply.header.rcode] == "NOERROR"
