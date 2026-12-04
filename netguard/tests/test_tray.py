"""Tests for pause behaviour and tray state (headless)."""

from __future__ import annotations

import os

import pytest

from netguard.dns_filter import FilterEngine
from netguard.storage import Config

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")


def test_paused_allows_everything():
    cfg = Config(paused=True, enabled_categories={"social": True})
    eng = FilterEngine(cfg, lambda ip: None)
    action, reason = eng.decide("10.0.0.1", "instagram.com")
    assert action == "allow" and reason == "paused"


def test_unpaused_still_blocks():
    cfg = Config(paused=False, enabled_categories={"social": True})
    eng = FilterEngine(cfg, lambda ip: None)
    assert eng.decide("10.0.0.1", "instagram.com")[0] == "block"


def test_paused_roundtrip():
    from netguard.storage import Config as C
    d = C(paused=True).to_dict()
    assert C.from_dict(d).paused is True


# --- GUI-dependent (skip if Qt platform plugin unavailable) ----------
qt = pytest.importorskip("PySide6.QtWidgets")


@pytest.fixture(scope="module")
def qapp():
    app = qt.QApplication.instance() or qt.QApplication([])
    yield app


def test_shield_icon_renders(qapp):
    from netguard.ui.tray import shield_icon
    assert not shield_icon(True).isNull()
    assert not shield_icon(False).isNull()


def test_tray_state_labels(qapp):
    from netguard.app import AppState
    from netguard.ui.main_window import MainWindow
    from netguard.ui.tray import NetGuardTray

    win = MainWindow(AppState(Config(paused=False)))
    tray = NetGuardTray(win, qapp)
    win.set_tray(tray)

    assert tray.refresh() == "stopped"       # server not started
    win.state.set_paused(True)
    assert tray.refresh() == "stopped"       # still stopped overrides
    win.close()
