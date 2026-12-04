"""Tests for the headless daemon and live config reload."""

from __future__ import annotations

import socket

from dnslib import DNSRecord, RCODE

from netguard.app import AppState
from netguard.daemon import Daemon
from netguard.storage import Config, save_config


def _free_port() -> int:
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def _query(port: int, name: str) -> DNSRecord:
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.settimeout(3)
    s.sendto(DNSRecord.question(name).pack(), ("127.0.0.1", port))
    data, _ = s.recvfrom(4096)
    s.close()
    return DNSRecord.parse(data)


def test_daemon_runs_once_and_serves(tmp_path, monkeypatch):
    cfg_file = tmp_path / "config.json"
    monkeypatch.setattr("netguard.storage.config_path", lambda: cfg_file)
    monkeypatch.setattr("netguard.daemon.config_path", lambda: cfg_file)

    port = _free_port()
    cfg = Config(listen_host="127.0.0.1", listen_port=port,
                 enabled_categories={"social": True})
    save_config(cfg, cfg_file)

    state = AppState(cfg)
    daemon = Daemon(state)
    daemon.run(once=True)  # starts server, one iteration, stops server

    # Server is stopped after a once-run; restart to probe the blocking path.
    state.start_server()
    try:
        r = _query(port, "tiktok.com")
        assert RCODE[r.header.rcode] == "NXDOMAIN"
    finally:
        state.stop_server()


def test_reload_config_updates_engine(tmp_path, monkeypatch):
    cfg_file = tmp_path / "config.json"
    monkeypatch.setattr("netguard.storage.config_path", lambda: cfg_file)

    save_config(Config(enabled_categories={"social": False}), cfg_file)
    state = AppState()  # loads from patched path
    assert state.engine.decide("10.0.0.1", "tiktok.com")[0] == "allow"

    # External edit (as the GUI would write) then reload.
    save_config(Config(enabled_categories={"social": True}), cfg_file)
    restart = state.reload_config()
    assert restart is False  # host/port unchanged
    assert state.engine.decide("10.0.0.1", "tiktok.com")[0] == "block"


def test_reload_flags_port_change(tmp_path, monkeypatch):
    cfg_file = tmp_path / "config.json"
    monkeypatch.setattr("netguard.storage.config_path", lambda: cfg_file)
    save_config(Config(listen_port=5353), cfg_file)
    state = AppState()
    save_config(Config(listen_port=53), cfg_file)
    assert state.reload_config() is True
