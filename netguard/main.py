#!/usr/bin/env python3
"""NetGuard entry point."""

from __future__ import annotations

import sys


def main() -> int:
    from PySide6.QtWidgets import QApplication, QSystemTrayIcon

    from netguard.ui.main_window import MainWindow
    from netguard.ui.tray import NetGuardTray, app_icon

    app = QApplication(sys.argv)
    app.setApplicationName("NetGuard")
    icon = app_icon()
    app.setWindowIcon(icon)
    win = MainWindow()
    win.setWindowIcon(icon)

    if QSystemTrayIcon.isSystemTrayAvailable():
        tray = NetGuardTray(win, app)
        win.set_tray(tray)
        tray.show()
        # Keep the app alive when the window is closed to the tray.
        app.setQuitOnLastWindowClosed(False)

    # Automatic startup actions, per saved settings.
    if win.state.cfg.auto_protect:
        ok, msg = win.state.protect_computer()
        win.port_spin.setValue(win.state.cfg.listen_port)
        if hasattr(win, "protect_status"):
            win.protect_status.setText(("✅ " if ok else "⚠️ ") + msg)
        win._refresh_tray()
    elif win.state.cfg.autostart_server:
        try:
            win.state.start_server()
            win._refresh_tray()
        except OSError:
            pass

    win.show()
    return app.exec()


if __name__ == "__main__":
    raise SystemExit(main())
