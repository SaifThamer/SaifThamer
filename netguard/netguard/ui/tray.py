"""System tray icon with quick controls."""

from __future__ import annotations

import os
import sys

from PySide6.QtCore import QPointF, Qt
from PySide6.QtGui import (
    QAction, QBrush, QColor, QIcon, QPainter, QPen, QPixmap, QPolygonF,
)
from PySide6.QtWidgets import QMenu, QSystemTrayIcon


def shield_icon(active: bool) -> QIcon:
    """Draw a simple shield icon: green when protecting, grey when paused."""
    size = 64
    pix = QPixmap(size, size)
    pix.fill(Qt.transparent)
    p = QPainter(pix)
    p.setRenderHint(QPainter.Antialiasing)
    color = QColor("#2ecc71") if active else QColor("#95a5a6")
    p.setBrush(QBrush(color))
    p.setPen(Qt.NoPen)
    pts = [
        (32, 6), (56, 16), (56, 34),
        (32, 58), (8, 34), (8, 16),
    ]
    p.drawPolygon(QPolygonF([QPointF(x, y) for x, y in pts]))
    # Check mark when active, pause bars when paused.
    pen = QPen(QColor("white"))
    pen.setWidth(7)
    pen.setCapStyle(Qt.RoundCap)
    pen.setJoinStyle(Qt.RoundJoin)
    p.setPen(pen)
    p.setBrush(Qt.NoBrush)
    if active:
        p.drawPolyline(QPolygonF([QPointF(20, 33), QPointF(29, 42), QPointF(45, 23)]))
    else:
        p.drawLine(26, 23, 26, 43)
        p.drawLine(38, 23, 38, 43)
    p.end()
    return QIcon(pix)


def app_icon() -> QIcon:
    """The application icon: the bundled PNG if present, else a painted shield.

    Works both from source and from a PyInstaller bundle (sys._MEIPASS).
    """
    candidates = []
    base = getattr(sys, "_MEIPASS", None)
    if base:
        candidates.append(os.path.join(base, "assets", "icon.png"))
    root = os.path.dirname(os.path.dirname(os.path.dirname(__file__)))
    candidates.append(os.path.join(root, "assets", "icon.png"))
    for path in candidates:
        if os.path.exists(path):
            icon = QIcon(path)
            if not icon.isNull():
                return icon
    return shield_icon(True)


class NetGuardTray(QSystemTrayIcon):
    """Tray icon driving the main window and quick pause/resume."""

    def __init__(self, window, app):
        super().__init__(window)
        self.window = window
        self.app = app
        self.state = window.state

        self.menu = QMenu()
        self.open_action = QAction("Open NetGuard", self.menu)
        self.pause_action = QAction("Pause filtering", self.menu)
        self.pause_action.setCheckable(True)
        self.server_action = QAction("Stop DNS server", self.menu)
        self.quit_action = QAction("Quit", self.menu)

        self.open_action.triggered.connect(self._open)
        self.pause_action.toggled.connect(self._toggle_pause)
        self.server_action.triggered.connect(self._toggle_server)
        self.quit_action.triggered.connect(self._quit)

        self.menu.addAction(self.open_action)
        self.menu.addSeparator()
        self.menu.addAction(self.pause_action)
        self.menu.addAction(self.server_action)
        self.menu.addSeparator()
        self.menu.addAction(self.quit_action)
        self.setContextMenu(self.menu)
        self.activated.connect(self._on_activated)

        self.pause_action.setChecked(self.state.cfg.paused)
        self.refresh()

    # -- actions ------------------------------------------------------
    def _on_activated(self, reason) -> None:
        if reason == QSystemTrayIcon.Trigger:  # left click
            self._open()

    def _open(self) -> None:
        self.window.showNormal()
        self.window.raise_()
        self.window.activateWindow()

    def _toggle_pause(self, checked: bool) -> None:
        self.state.set_paused(checked)
        self.state.save()
        self.refresh()

    def _toggle_server(self) -> None:
        if self.state.server.is_running:
            self.state.stop_server()
        else:
            try:
                self.state.start_server()
            except OSError:
                pass
        self.refresh()

    def _quit(self) -> None:
        self.window.allow_quit()
        self.state.stop_server()
        self.hide()
        self.app.quit()

    # -- display ------------------------------------------------------
    def refresh(self) -> None:
        paused = self.state.cfg.paused
        running = self.state.server.is_running
        protecting = running and not paused
        self.setIcon(shield_icon(protecting))
        if not running:
            tip, state = "DNS server stopped", "stopped"
        elif paused:
            tip, state = "Filtering paused (all allowed)", "paused"
        else:
            tip, state = "Protecting your network", "active"
        self.setToolTip(f"NetGuard — {tip}")
        self.pause_action.setChecked(paused)
        self.server_action.setText(
            "Stop DNS server" if running else "Start DNS server"
        )
        return state
