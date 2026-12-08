"""عناصر واجهة مشتركة بين الصفحات."""
from __future__ import annotations

import traceback
from datetime import date

from PySide6.QtCore import QDate, QObject, QRunnable, Qt, QThreadPool, QTime, Signal
from PySide6.QtGui import QColor, QFont
from PySide6.QtWidgets import (QAbstractItemView, QApplication, QComboBox, QDateEdit, QDialog,
                               QDialogButtonBox, QFormLayout, QFrame, QHBoxLayout, QHeaderView,
                               QLabel, QLineEdit, QMessageBox, QProgressDialog, QPushButton,
                               QTableWidget, QTableWidgetItem, QTimeEdit, QVBoxLayout, QWidget)

from . import icons

ICON_COLOR = "#334155"


# ------------------------------------------------------------ buttons
def button(text: str, icon_name: str | None = None, kind: str = "", slot=None, tip: str = "") -> QPushButton:
    b = QPushButton(text)
    if kind:
        b.setObjectName(kind)
    if icon_name:
        color = "white" if kind == "Primary" else "#b91c1c" if kind == "Danger" else ICON_COLOR
        b.setIcon(icons.icon(icon_name, color, size=18))
    if slot:
        b.clicked.connect(slot)
    if tip:
        b.setToolTip(tip)
    b.setCursor(Qt.PointingHandCursor)
    return b


def hbox(*items, stretch_at: int | None = None, margins=(0, 0, 0, 0), spacing: int = 8) -> QHBoxLayout:
    lay = QHBoxLayout()
    lay.setContentsMargins(*margins)
    lay.setSpacing(spacing)
    for i, it in enumerate(items):
        if stretch_at == i:
            lay.addStretch(1)
        if it is None:
            lay.addStretch(1)
        elif isinstance(it, QWidget):
            lay.addWidget(it)
        else:
            lay.addLayout(it)
    if stretch_at is not None and stretch_at >= len(items):
        lay.addStretch(1)
    return lay


def card(layout=None) -> QFrame:
    f = QFrame()
    f.setObjectName("Card")
    if layout is not None:
        f.setLayout(layout)
    return f


def label(text: str, name: str = "") -> QLabel:
    lb = QLabel(text)
    if name:
        lb.setObjectName(name)
    return lb


class Page(QWidget):
    """صفحة قياسية: عنوان + وصف + محتوى."""
    title = ""
    subtitle = ""

    def __init__(self, ctx, parent=None):
        super().__init__(parent)
        self.ctx = ctx
        self.db = ctx.db
        self.setObjectName("Page")
        self.root = QVBoxLayout(self)
        self.root.setContentsMargins(18, 14, 18, 14)
        self.root.setSpacing(12)
        head = QVBoxLayout()
        head.setSpacing(2)
        head.addWidget(label(self.title, "PageTitle"))
        if self.subtitle:
            head.addWidget(label(self.subtitle, "PageSub"))
        self.root.addLayout(head)

    def refresh(self) -> None:  # تُستدعى عند فتح الصفحة
        pass


# ------------------------------------------------------------- table
class Table(QTableWidget):
    def __init__(self, columns: list[str], parent=None, multi: bool = True):
        super().__init__(0, len(columns), parent)
        self.columns = columns
        self.setHorizontalHeaderLabels(columns)
        self.setAlternatingRowColors(True)
        self.setEditTriggers(QAbstractItemView.NoEditTriggers)
        self.setSelectionBehavior(QAbstractItemView.SelectRows)
        self.setSelectionMode(QAbstractItemView.ExtendedSelection if multi else QAbstractItemView.SingleSelection)
        self.verticalHeader().setVisible(False)
        self.verticalHeader().setDefaultSectionSize(32)
        self.horizontalHeader().setStretchLastSection(True)
        self.horizontalHeader().setSectionResizeMode(QHeaderView.Interactive)
        self.setShowGrid(False)
        self.setSortingEnabled(True)
        self.setWordWrap(False)

    def fill(self, rows: list[list], keys: list | None = None, colors: list | None = None) -> None:
        """rows: قيم الأعمدة. keys: معرف لكل صف يُحفظ في العمود الأول. colors: {عمود: لون} لكل صف."""
        self.setSortingEnabled(False)
        self.setRowCount(len(rows))
        for r, row in enumerate(rows):
            for c, val in enumerate(row):
                item = QTableWidgetItem()
                if isinstance(val, (int, float)) and not isinstance(val, bool):
                    item.setData(Qt.DisplayRole, val)
                else:
                    item.setText("" if val is None else str(val))
                if c == 0 and keys is not None:
                    item.setData(Qt.UserRole, keys[r])
                if colors and colors[r] and c in colors[r]:
                    col = QColor(colors[r][c])
                    item.setForeground(col)
                    f = item.font()
                    f.setBold(True)
                    item.setFont(f)
                self.setItem(r, c, item)
        self.setSortingEnabled(True)
        self.resizeColumnsToContents()
        for c in range(self.columnCount()):
            self.setColumnWidth(c, min(max(self.columnWidth(c) + 18, 70), 320))

    def selected_keys(self) -> list:
        rows = sorted({i.row() for i in self.selectedIndexes()})
        return [self.item(r, 0).data(Qt.UserRole) for r in rows if self.item(r, 0)]

    def current_key(self):
        keys = self.selected_keys()
        return keys[0] if keys else None

    def data_matrix(self) -> tuple[list[str], list[list[str]]]:
        rows = []
        for r in range(self.rowCount()):
            if self.isRowHidden(r):
                continue
            rows.append([self.item(r, c).text() if self.item(r, c) else "" for c in range(self.columnCount())])
        return self.columns, rows

    def color_matrix(self) -> list[dict]:
        """ألوان الخلايا المميزة بالترتيب المعروض حالياً (للطباعة)."""
        out = []
        for r in range(self.rowCount()):
            if self.isRowHidden(r):
                continue
            out.append({c: self.item(r, c).foreground().color().name() for c in range(self.columnCount())
                        if self.item(r, c) and self.item(r, c).font().bold()})
        return out

    def filter_text(self, text: str) -> None:
        text = text.strip()
        for r in range(self.rowCount()):
            show = not text or any(text in (self.item(r, c).text() if self.item(r, c) else "")
                                   for c in range(self.columnCount()))
            self.setRowHidden(r, not show)


# ------------------------------------------------------------- forms
class FormDialog(QDialog):
    def __init__(self, title: str, parent=None, width: int = 460):
        super().__init__(parent)
        self.setWindowTitle(title)
        self.setMinimumWidth(width)
        lay = QVBoxLayout(self)
        lay.setContentsMargins(18, 16, 18, 14)
        head = label(title, "PageTitle")
        head.setStyleSheet("font-size: 13pt;")
        lay.addWidget(head)
        self.form = QFormLayout()
        self.form.setLabelAlignment(Qt.AlignRight | Qt.AlignVCenter)
        self.form.setHorizontalSpacing(14)
        self.form.setVerticalSpacing(10)
        lay.addLayout(self.form)
        self.extra = QVBoxLayout()
        lay.addLayout(self.extra)
        bb = QDialogButtonBox(QDialogButtonBox.Ok | QDialogButtonBox.Cancel)
        bb.button(QDialogButtonBox.Ok).setText("حفظ")
        bb.button(QDialogButtonBox.Ok).setObjectName("Primary")
        bb.button(QDialogButtonBox.Cancel).setText("إلغاء")
        bb.accepted.connect(self._accept)
        bb.rejected.connect(self.reject)
        lay.addSpacing(6)
        lay.addWidget(bb)
        self.validator = None

    def row(self, text: str, widget):
        self.form.addRow(text, widget)
        return widget

    def _accept(self):
        if self.validator:
            err = self.validator()
            if err:
                warn(self, err)
                return
        self.accept()


def combo(items: list[tuple], current=None) -> QComboBox:
    cb = QComboBox()
    for text, data in items:
        cb.addItem(text, data)
    if current is not None:
        idx = cb.findData(current)
        if idx >= 0:
            cb.setCurrentIndex(idx)
    return cb


def date_edit(d: date | str | None = None) -> QDateEdit:
    w = QDateEdit()
    w.setCalendarPopup(True)
    w.setDisplayFormat("yyyy-MM-dd")
    if isinstance(d, str) and d:
        d = date.fromisoformat(d)
    d = d or date.today()
    w.setDate(QDate(d.year, d.month, d.day))
    return w


def to_date(w: QDateEdit) -> date:
    q = w.date()
    return date(q.year(), q.month(), q.day())


def time_edit(text: str | None = None) -> QTimeEdit:
    w = QTimeEdit()
    w.setDisplayFormat("HH:mm")
    if text:
        h, m = text.split(":")[:2]
        w.setTime(QTime(int(h), int(m)))
    return w


def line(text: str = "", placeholder: str = "") -> QLineEdit:
    w = QLineEdit(text or "")
    if placeholder:
        w.setPlaceholderText(placeholder)
    return w


# ---------------------------------------------------------- messages
def info(parent, text: str, title: str = "معلومة") -> None:
    QMessageBox.information(parent, title, text)


def warn(parent, text: str, title: str = "تنبيه") -> None:
    QMessageBox.warning(parent, title, text)


def error(parent, text: str, title: str = "خطأ") -> None:
    QMessageBox.critical(parent, title, text)


def confirm(parent, text: str, title: str = "تأكيد") -> bool:
    box = QMessageBox(QMessageBox.Question, title, text, QMessageBox.Yes | QMessageBox.No, parent)
    box.button(QMessageBox.Yes).setText("نعم")
    box.button(QMessageBox.No).setText("لا")
    box.setDefaultButton(QMessageBox.No)
    return box.exec() == QMessageBox.Yes


# ------------------------------------------------------ background jobs
class _Signals(QObject):
    done = Signal(object)
    failed = Signal(str)


class _Job(QRunnable):
    def __init__(self, fn, args, kwargs):
        super().__init__()
        self.fn, self.args, self.kwargs = fn, args, kwargs
        self.signals = _Signals()

    def run(self):
        try:
            res = self.fn(*self.args, **self.kwargs)
        except Exception as exc:  # noqa: BLE001
            traceback.print_exc()
            self.signals.failed.emit(str(exc) or exc.__class__.__name__)
        else:
            self.signals.done.emit(res)


_JOBS: set = set()


def run_job(parent, text: str, fn, *args, on_done=None, on_error=None, **kwargs) -> None:
    """تشغيل عملية طويلة (مثل الاتصال بالجهاز) دون تجميد الواجهة."""
    dlg = QProgressDialog(text, None, 0, 0, parent)
    dlg.setWindowTitle("يرجى الانتظار")
    dlg.setWindowModality(Qt.WindowModal)
    dlg.setMinimumDuration(200)
    dlg.setCancelButton(None)
    dlg.setMinimumWidth(360)
    job = _Job(fn, args, kwargs)
    _JOBS.add(job)

    def finish(res):
        dlg.close()
        _JOBS.discard(job)
        if on_done:
            on_done(res)

    def fail(msg):
        dlg.close()
        _JOBS.discard(job)
        if on_error:
            on_error(msg)
        else:
            error(parent, msg)

    job.signals.done.connect(finish)
    job.signals.failed.connect(fail)
    job.setAutoDelete(False)
    QThreadPool.globalInstance().start(job)


def bold_font(size: float | None = None) -> QFont:
    f = QApplication.font()
    f.setBold(True)
    if size:
        f.setPointSizeF(size)
    return f
