"""نقطة تشغيل البرنامج: الخط العربي، الاتجاه من اليمين لليسار، وتسجيل الدخول."""
from __future__ import annotations

import sys

from PySide6.QtCore import QLocale, Qt, QTranslator, QLibraryInfo
from PySide6.QtGui import QFont
from PySide6.QtWidgets import QApplication, QLineEdit

from .db import Database
from .ui import icons
from .ui.main_window import MainWindow
from .ui.theme import FONT_FAMILIES, palette, stylesheet
from .ui.widgets import FormDialog, label


class LoginDialog(FormDialog):
    def __init__(self, db):
        super().__init__("تسجيل الدخول", None, 380)
        self.db = db
        self.form.insertRow(0, label(db.get("company_name"), "PageSub"))
        self.pw = self.row("كلمة المرور:", QLineEdit())
        self.pw.setEchoMode(QLineEdit.Password)
        self.validator = lambda: None if db.check_password(self.pw.text()) else "كلمة المرور غير صحيحة"


def set_digits(kind: str) -> None:
    """latin: أرقام 1 2 3 مع أسماء أشهر عربية قياسية. arabic: أرقام ١ ٢ ٣ وأسماء الأشهر العراقية."""
    loc = QLocale(QLocale.Arabic, QLocale.Iraq) if kind == "arabic" else QLocale(QLocale.Arabic, QLocale.Libya)
    loc.setNumberOptions(QLocale.OmitGroupSeparator)
    QLocale.setDefault(loc)


def make_app(argv=None) -> QApplication:
    QApplication.setHighDpiScaleFactorRoundingPolicy(Qt.HighDpiScaleFactorRoundingPolicy.PassThrough)
    app = QApplication.instance() or QApplication(argv or sys.argv)
    app.setApplicationName("Hudoori")
    app.setOrganizationName("Hudoori")
    app.setLayoutDirection(Qt.RightToLeft)
    set_digits("latin")
    # ترجمة أزرار Qt القياسية (نعم/لا، القوائم...) إلى العربية إن توفرت
    tr = QTranslator(app)
    if tr.load(QLocale(QLocale.Arabic), "qtbase", "_", QLibraryInfo.path(QLibraryInfo.TranslationsPath)):
        app.installTranslator(tr)
    font = QFont()
    font.setFamilies(FONT_FAMILIES)
    font.setPointSize(10)
    app.setFont(font)
    return app


def main() -> int:
    app = make_app()
    db = Database()
    set_digits(db.get("digits", "latin"))
    app.setStyleSheet(stylesheet(db.get("theme", "teal")))
    app.setWindowIcon(icons.app_icon(palette(db.get("theme", "teal"))["accent"]))
    if db.get("admin_password"):
        dlg = LoginDialog(db)
        if not dlg.exec():
            return 0
    win = MainWindow(db)
    win.showMaximized()
    return app.exec()


if __name__ == "__main__":
    sys.exit(main())

