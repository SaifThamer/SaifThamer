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

    win.show()
    return app.exec()


if __name__ == "__main__":
    raise SystemExit(main())
