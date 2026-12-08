"""النافذة الرئيسية: شريط علوي، شريط أدوات بأيقونات كبيرة، لوحة أجهزة جانبية، والصفحات."""
from __future__ import annotations

from datetime import datetime

from PySide6.QtCore import QSize, Qt, QTimer
from PySide6.QtWidgets import (QApplication, QButtonGroup, QFrame, QHBoxLayout, QLabel, QListWidget,
                               QListWidgetItem, QMainWindow, QSplitter, QStackedWidget, QToolButton,
                               QVBoxLayout, QWidget)

from .. import __version__, services
from ..engine import MONTHS_AR, WEEKDAYS_AR
from . import icons
from .page_attendance import DashboardPage, LogsPage, ManualPage
from .page_devices import DevicesPage
from .page_employees import EmployeePicker, EmployeesPage
from .page_reports import ReportsPage
from .page_schedule import HolidaysPage, LeavesPage, SchedulePage, ShiftsPage, TimetablesPage
from .page_settings import SettingsPage
from .theme import palette, stylesheet
from .widgets import button, confirm, label, run_job

PAGES = [
    # (المفتاح، النص، الأيقونة، الصنف) — None = فاصل
    ("home", "الرئيسية", "home", DashboardPage),
    None,
    ("devices", "الأجهزة", "device", DevicesPage),
    ("@download", "تنزيل السجلات", "download", None),
    ("@users", "تنزيل المستخدمين", "users", None),
    ("@upload", "رفع للجهاز", "upload", None),
    None,
    ("employees", "الموظفون", "dept", EmployeesPage),
    ("timetables", "أوقات الدوام", "clock", TimetablesPage),
    ("shifts", "الورديات", "shift", ShiftsPage),
    ("schedule", "الجدولة", "schedule", SchedulePage),
    None,
    ("holidays", "العطل", "holiday", HolidaysPage),
    ("leaves", "الإجازات", "leave", LeavesPage),
    ("manual", "بصمة يدوية", "punch", ManualPage),
    None,
    ("logs", "سجل البصمات", "log", LogsPage),
    ("reports", "التقارير", "report", ReportsPage),
    None,
    ("settings", "الإعدادات", "settings", SettingsPage),
    ("@exit", "خروج", "exit", None),
]


class MainWindow(QMainWindow):
    def __init__(self, db):
        super().__init__()
        self.db = db
        self._quit_hooks = []
        self.device_state: dict[int, bool] = {}
        self.setWindowTitle("حضوري — نظام إدارة الحضور والانصراف")
        self.resize(1360, 820)
        self.setMinimumSize(1100, 680)

        central = QWidget()
        root = QVBoxLayout(central)
        root.setContentsMargins(0, 0, 0, 0)
        root.setSpacing(0)
        root.addWidget(self._header())
        root.addWidget(self._ribbon())

        split = QSplitter(Qt.Horizontal)
        split.setHandleWidth(1)
        split.addWidget(self._side_panel())
        self.stack = QStackedWidget()
        split.addWidget(self.stack)
        split.setStretchFactor(1, 1)
        split.setSizes([250, 1100])
        root.addWidget(split, 1)
        self.setCentralWidget(central)

        self.pages = {}
        for spec in PAGES:
            if spec and spec[3]:
                page = spec[3](self)
                self.pages[spec[0]] = page
                self.stack.addWidget(page)

        self.status = self.statusBar()
        self.status_db = QLabel()
        self.status.addPermanentWidget(self.status_db)

        self.clock_timer = QTimer(self)
        self.clock_timer.timeout.connect(self._tick)
        self.clock_timer.start(1000)
        self._tick()
        self.auto_timer = QTimer(self)
        self.auto_timer.timeout.connect(self._auto_download)
        self.apply_settings()
        self.open_page("home")

    # ------------------------------------------------------------ build
    @property
    def accent(self) -> str:
        return palette(self.db.get("theme", "teal"))["accent"]

    def _header(self):
        f = QFrame()
        f.setObjectName("Header")
        f.setFixedHeight(64)
        lay = QHBoxLayout(f)
        lay.setContentsMargins(18, 6, 18, 6)
        self.logo = QLabel()
        lay.addWidget(self.logo)
        col = QVBoxLayout()
        col.setSpacing(0)
        col.addWidget(label("حضوري", "AppTitle"))
        self.sub = label("", "AppSub")
        col.addWidget(self.sub)
        lay.addLayout(col)
        lay.addStretch(1)
        self.clock = label("", "Clock")
        lay.addWidget(self.clock)
        return f

    def _ribbon(self):
        f = QFrame()
        f.setObjectName("Ribbon")
        lay = QHBoxLayout(f)
        lay.setContentsMargins(10, 6, 10, 6)
        lay.setSpacing(2)
        self.nav = QButtonGroup(self)
        self.nav.setExclusive(True)
        self.nav_buttons: dict[str, QToolButton] = {}
        for spec in PAGES:
            if spec is None:
                sep = QFrame()
                sep.setObjectName("RibbonSep")
                lay.addWidget(sep)
                continue
            key, text, ic, cls = spec
            b = QToolButton()
            b.setObjectName("RibbonBtn")
            b.setText(text)
            b.setIconSize(QSize(28, 28))
            b.setToolButtonStyle(Qt.ToolButtonTextUnderIcon)
            b.setCursor(Qt.PointingHandCursor)
            b.setProperty("icon_name", ic)
            if cls:
                b.setCheckable(True)
                self.nav.addButton(b)
                b.clicked.connect(lambda _=False, k=key: self.open_page(k))
            else:
                b.clicked.connect(lambda _=False, k=key: self._action(k))
            if len(text) > 12:
                b.setStyleSheet("min-width: 112px;")
            self.nav_buttons[key] = b
            lay.addWidget(b)
        lay.addStretch(1)
        return f

    def _side_panel(self):
        f = QFrame()
        f.setObjectName("SidePanel")
        f.setMinimumWidth(220)
        f.setMaximumWidth(340)
        lay = QVBoxLayout(f)
        lay.setContentsMargins(12, 12, 12, 12)
        lay.setSpacing(8)
        lay.addWidget(label("أجهزة البصمة", "SideTitle"))
        self.dev_list = QListWidget()
        self.dev_list.setIconSize(QSize(18, 18))
        self.dev_list.itemDoubleClicked.connect(lambda *_: self.pages["devices"].test())
        lay.addWidget(self.dev_list, 2)
        lay.addWidget(button("اتصال / اختبار", "plug", slot=lambda: self.pages["devices"].test()))
        lay.addWidget(button("تنزيل سجلات الجهاز", "download", "Primary",
                             slot=lambda: self.pages["devices"].download_logs()))
        lay.addWidget(button("تنزيل من كل الأجهزة", "download", slot=self.download_all))
        lay.addSpacing(6)
        lay.addWidget(label("آخر العمليات", "SideTitle"))
        self.events = QListWidget()
        self.events.setWordWrap(True)
        lay.addWidget(self.events, 1)
        return f

    # ------------------------------------------------------- context API
    def open_page(self, key: str):
        page = self.pages[key]
        self.stack.setCurrentWidget(page)
        self.nav_buttons[key].setChecked(True)
        page.refresh()

    def _action(self, key: str):
        dev_page = self.pages["devices"]
        if key == "@exit":
            self.close()
        elif key == "@download":
            dev_page.download_logs()
        elif key == "@users":
            dev_page.download_users()
        elif key == "@upload":
            dev_page.upload_users()

    def notify(self, msg: str):
        first = msg.splitlines()[0]
        self.status.showMessage(first, 8000)
        it = QListWidgetItem(f"{datetime.now():%H:%M}  {msg}")
        self.events.insertItem(0, it)
        while self.events.count() > 100:
            self.events.takeItem(self.events.count() - 1)

    def devices_changed(self):
        cur = self.side_device()
        self.dev_list.clear()
        for d in self.db.q("SELECT * FROM devices ORDER BY id"):
            state = self.device_state.get(d["id"])
            color = "#22c55e" if state else "#ef4444" if state is False else "#94a3b8"
            it = QListWidgetItem(icons.icon("device", color), f"{d['name']}\n{d['ip']}")
            it.setData(Qt.UserRole, d["id"])
            it.setToolTip(f"آخر مزامنة: {d['last_sync'] or '—'}")
            self.dev_list.addItem(it)
            if d["id"] == cur:
                self.dev_list.setCurrentItem(it)
        if self.dev_list.currentRow() < 0 and self.dev_list.count():
            self.dev_list.setCurrentRow(0)

    def side_device(self):
        it = self.dev_list.currentItem() if hasattr(self, "dev_list") else None
        return it.data(Qt.UserRole) if it else None

    def set_device_state(self, dev_id: int, ok: bool):
        self.device_state[dev_id] = ok
        self.devices_changed()

    def pick_employees(self, title: str):
        dlg = EmployeePicker(self, self.db, title)
        return dlg.selected() if dlg.exec() else []

    def download_all(self):
        self.pages["devices"].download_all()

    def on_quit(self, fn):
        self._quit_hooks.append(fn)

    def apply_settings(self):
        name = self.db.get("theme", "teal")
        app = QApplication.instance()
        app.setStyleSheet(stylesheet(name))
        pal = palette(name)
        app.setWindowIcon(icons.app_icon(pal["accent"]))
        self.logo.setPixmap(icons.app_icon(pal["accent"]).pixmap(40, 40))
        for b in self.nav_buttons.values():
            b.setIcon(icons.icon(b.property("icon_name"), "#334155", active="white", size=28))
        self.sub.setText(f"نظام إدارة الحضور والانصراف — {self.db.get('company_name')}")
        services.set_device_encoding(self.db.get("device_encoding", "utf-8"))
        self.status_db.setText(f"الإصدار {__version__}   ")
        minutes = int(self.db.get("auto_download", "0") or 0)
        if minutes:
            self.auto_timer.start(minutes * 60_000)
        else:
            self.auto_timer.stop()
        self.devices_changed()

    def _auto_download(self):
        devs = self.db.q("SELECT * FROM devices WHERE enabled = 1")

        def work():
            total = 0
            for d in devs:
                try:
                    total += services.download_attendance(self.db, d)[1]
                except Exception:  # noqa: BLE001
                    pass
            return total
        run_job(self, "تنزيل تلقائي من الأجهزة ...", work,
                on_done=lambda n: self.notify(f"تنزيل تلقائي: {n} سجل جديد"),
                on_error=lambda m: self.notify(f"فشل التنزيل التلقائي: {m}"))

    def _tick(self):
        n = datetime.now()
        self.clock.setText(f"{WEEKDAYS_AR[n.weekday()]} {n.day} {MONTHS_AR[n.month - 1]} {n.year}   {n:%H:%M:%S}")

    def closeEvent(self, event):
        if not confirm(self, "هل تريد إغلاق البرنامج؟"):
            event.ignore()
            return
        for fn in self._quit_hooks:
            try:
                fn()
            except Exception:  # noqa: BLE001
                pass
        event.accept()
