"""سجل البصمات الخام، البصمة اليدوية، واللوحة الرئيسية."""
from __future__ import annotations

from datetime import date, datetime, timedelta

from PySide6.QtCore import QDateTime, QTimer
from PySide6.QtWidgets import QDateTimeEdit, QFileDialog, QGridLayout, QVBoxLayout

from .. import export
from ..engine import STATUS, WEEKDAYS_AR, Engine, fmt_minutes, fmt_time
from .page_employees import EmployeePicker, dept_items
from .widgets import (FormDialog, Page, Table, button, card, combo, confirm, date_edit, hbox, label, line,
                      to_date)

VERIFY = {0: "رمز", 1: "بصمة", 2: "بطاقة", 3: "رمز", 4: "بطاقة", 15: "وجه", 25: "كف"}
PUNCH = {0: "دخول", 1: "خروج", 2: "خروج استراحة", 3: "عودة استراحة", 4: "دخول إضافي", 5: "خروج إضافي", 255: "—"}
SOURCE = {"device": "الجهاز", "manual": "يدوي", "file": "ملف USB"}


class FilterBar:
    """شريط تصفية مشترك: الفترة + القسم + البحث."""

    def __init__(self, page, on_apply, days_back: int = 0):
        self.start = date_edit(date.today() - timedelta(days=days_back))
        self.end = date_edit()
        self.dept = combo(dept_items(page.db, none_text="كل الأقسام"))
        self.search = line(placeholder="رقم أو اسم الموظف ...")
        self.search.setClearButtonEnabled(True)
        quick = combo([("فترة مخصصة", None), ("اليوم", "today"), ("أمس", "yesterday"), ("هذا الأسبوع", "week"),
                       ("هذا الشهر", "month"), ("الشهر الماضي", "last_month")])
        quick.currentIndexChanged.connect(lambda: self._quick(quick.currentData(), on_apply))
        self.layout = hbox(label("الفترة:"), quick, label("من:"), self.start, label("إلى:"), self.end,
                           label("القسم:"), self.dept, self.search, button("عرض", "search", "Primary", on_apply), None)
        self.search.returnPressed.connect(on_apply)

    def _quick(self, key, apply):
        t = date.today()
        if not key:
            return
        if key == "today":
            s = e = t
        elif key == "yesterday":
            s = e = t - timedelta(days=1)
        elif key == "week":
            s = t - timedelta(days=(t.weekday() + 2) % 7)    # من السبت
            e = s + timedelta(days=6)
        elif key == "month":
            s = t.replace(day=1)
            e = (s + timedelta(days=32)).replace(day=1) - timedelta(days=1)
        else:
            e = t.replace(day=1) - timedelta(days=1)
            s = e.replace(day=1)
        self.start.setDate(s)
        self.end.setDate(e)
        apply()

    def range(self) -> tuple[date, date]:
        return to_date(self.start), to_date(self.end)

    def employees(self, db):
        return db.employees(self.dept.currentData(), self.search.text().strip())

    def describe(self) -> str:
        s, e = self.range()
        return f"الفترة من {s} إلى {e} — {self.dept.currentText().strip()}"


# ================================================================ سجل البصمات
class LogsPage(Page):
    title = "سجل البصمات"
    subtitle = "كل الحركات الخام كما وردت من الأجهزة أو أُدخلت يدوياً"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        self.filters = FilterBar(self, self.refresh, days_back=7)
        self.root.addLayout(self.filters.layout)
        self.table = Table(["رقم الموظف", "الاسم", "القسم", "التاريخ", "اليوم", "الوقت", "النوع", "التحقق",
                            "المصدر", "الجهاز", "ملاحظة"])
        self.root.addWidget(self.table, 1)
        self.count = label("", "Muted")
        self.root.addLayout(hbox(self.count, None, button("حذف المحدد", "delete", "Danger", self.delete),
                                 button("تصدير Excel", "excel", slot=self.to_excel),
                                 button("طباعة", "print", slot=self.print_)))

    def refresh(self):
        s, e = self.filters.range()
        emps = self.filters.employees(self.db)
        filtered = bool(self.filters.dept.currentData() or self.filters.search.text().strip())
        rows = self.db.punches(s, e, [x["emp_no"] for x in emps] if filtered else None)
        data = []
        for r in rows:
            ts = datetime.fromisoformat(r["ts"])
            data.append([r["emp_no"], r["emp_name"] or "غير معرّف", r["dept_name"] or "", ts.date().isoformat(),
                         WEEKDAYS_AR[ts.weekday()], ts.strftime("%H:%M:%S"), PUNCH.get(r["punch"], str(r["punch"])),
                         VERIFY.get(r["verify"], str(r["verify"])), SOURCE.get(r["source"], r["source"]),
                         r["device_name"] or "", r["note"]])
        self.table.fill(data, keys=[r["id"] for r in rows],
                        colors=[{6: "#059669" if r["punch"] in (0, 3, 4) else "#dc2626"} for r in rows])
        self.count.setText(f"عدد الحركات: {len(rows)}")

    def delete(self):
        ids = self.table.selected_keys()
        if ids and confirm(self, f"حذف {len(ids)} حركة من السجل؟"):
            for i in ids:
                self.db.x("DELETE FROM punches WHERE id = ?", (i,))
            self.db.log(f"حذف {len(ids)} حركة من سجل البصمات")
            self.refresh()

    def to_excel(self):
        path, _ = QFileDialog.getSaveFileName(self, "حفظ", "سجل البصمات.xlsx", "Excel (*.xlsx)")
        if path:
            cols, rows = self.table.data_matrix()
            export.to_excel(path, "سجل البصمات", cols, rows, self.filters.describe(), self.ctx.accent)
            self.ctx.notify("تم التصدير")

    def print_(self):
        cols, rows = self.table.data_matrix()
        export.print_html(self, export.to_html("سجل البصمات", cols, rows, self.filters.describe(),
                                               self.db.get("company_name"), self.ctx.accent))


# ================================================================ البصمة اليدوية
class ManualPage(Page):
    title = "البصمة اليدوية"
    subtitle = "إضافة بصمة منسية أو تصحيح حركة (تُميَّز في السجل بأنها يدوية مع سبب الإضافة)"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        self.filters = FilterBar(self, self.refresh, days_back=30)
        self.root.addLayout(hbox(button("إضافة بصمة يدوية", "add", "Primary", self.add),
                                 button("حذف المحدد", "delete", "Danger", self.delete), None))
        self.root.addLayout(self.filters.layout)
        self.table = Table(["رقم الموظف", "الاسم", "القسم", "التاريخ والوقت", "النوع", "السبب"])
        self.root.addWidget(self.table, 1)

    def refresh(self):
        s, e = self.filters.range()
        nos = {x["emp_no"] for x in self.filters.employees(self.db)}
        rows = [r for r in self.db.punches(s, e) if r["source"] == "manual" and r["emp_no"] in nos]
        self.table.fill([[r["emp_no"], r["emp_name"], r["dept_name"] or "", r["ts"][:16],
                          PUNCH.get(r["punch"], ""), r["note"]] for r in rows], keys=[r["id"] for r in rows])

    def add(self):
        picker = EmployeePicker(self, self.db, "اختر الموظف/الموظفين")
        if not picker.exec() or not picker.selected():
            return
        emps = picker.selected()
        dlg = FormDialog("بصمة يدوية", self)
        when = dlg.row("التاريخ والوقت:", QDateTimeEdit(QDateTime.currentDateTime()))
        when.setCalendarPopup(True)
        when.setDisplayFormat("yyyy-MM-dd HH:mm")
        kind = dlg.row("النوع:", combo([(v, k) for k, v in PUNCH.items() if k != 255]))
        note = dlg.row("السبب:", line(placeholder="مثال: نسيان البصمة / عطل في الجهاز"))
        dlg.validator = lambda: None if note.text().strip() else "يرجى كتابة سبب الإضافة"
        if dlg.exec():
            ts = when.dateTime().toString("yyyy-MM-dd HH:mm:00")
            for e in emps:
                self.db.x("INSERT OR REPLACE INTO punches(emp_no, ts, verify, punch, source, note) "
                          "VALUES (?, ?, 0, ?, 'manual', ?)", (e["emp_no"], ts, kind.currentData(), note.text().strip()))
            self.db.log(f"إضافة بصمة يدوية لـ {len(emps)} موظف بتاريخ {ts}")
            self.refresh()

    def delete(self):
        ids = self.table.selected_keys()
        if ids and confirm(self, f"حذف {len(ids)} بصمة يدوية؟"):
            for i in ids:
                self.db.x("DELETE FROM punches WHERE id = ?", (i,))
            self.refresh()


# ================================================================ الرئيسية
class DashboardPage(Page):
    title = "لوحة المتابعة"
    subtitle = "نظرة سريعة على حضور اليوم"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        grid = QGridLayout()
        grid.setSpacing(12)
        self.stats = {}
        specs = [("emps", "إجمالي الموظفين", "#0f172a"), ("present", "الحاضرون اليوم", STATUS["present"][1]),
                 ("late", "المتأخرون", STATUS["late"][1]), ("absent", "الغائبون", STATUS["absent"][1]),
                 ("leave", "في إجازة", STATUS["leave"][1]), ("devices", "الأجهزة", self.ctx.accent)]
        for i, (key, text, color) in enumerate(specs):
            box = QVBoxLayout()
            box.setContentsMargins(16, 12, 16, 12)
            v = label("0", "StatValue")
            v.setStyleSheet(f"color: {color};")
            box.addWidget(v)
            box.addWidget(label(text, "StatLabel"))
            c = card(box)
            c.setStyleSheet(f"QFrame#Card {{ border-top: 4px solid {color}; }}")
            grid.addWidget(c, 0, i)
            self.stats[key] = v
        self.root.addLayout(grid)
        self.root.addLayout(hbox(label("حضور اليوم", "SideTitle"), None,
                                 button("تنزيل من كل الأجهزة", "download", "Primary", self.ctx.download_all),
                                 button("تحديث", "refresh", slot=self.refresh)))
        self.table = Table(["رقم الموظف", "الاسم", "القسم", "الدوام", "الدخول", "الخروج", "التأخير", "الحالة"])
        self.root.addWidget(self.table, 1)
        self.last = label("", "Muted")
        self.root.addWidget(self.last)
        self.timer = QTimer(self)
        self.timer.timeout.connect(self.refresh)
        self.timer.start(120_000)

    def refresh(self):
        if not self.isVisible() and self.table.rowCount():
            return
        emps = self.db.employees(active_only=True)
        today = date.today()
        res = Engine(self.db).compute(emps, today, today)
        count = lambda *st: sum(1 for r in res if r.status in st)  # noqa: E731
        self.stats["emps"].setText(str(len(emps)))
        self.stats["present"].setText(str(count("present", "late", "early", "late_early", "missing", "inwork")))
        self.stats["late"].setText(str(sum(1 for r in res if r.late)))
        self.stats["absent"].setText(str(count("absent")))
        self.stats["leave"].setText(str(count("leave")))
        self.stats["devices"].setText(str(self.db.one("SELECT COUNT(*) c FROM devices")["c"]))
        order = {"absent": 0, "late": 1, "late_early": 1, "missing": 2}
        res.sort(key=lambda r: (order.get(r.status, 5), r.emp_no))
        self.table.fill([[r.emp_no, r.name, r.dept, f"{r.sched_in}-{r.sched_out}" if r.sched_in else "—",
                          fmt_time(r.check_in), fmt_time(r.check_out), fmt_minutes(r.late), r.status_text]
                         for r in res], colors=[{7: r.color} for r in res])
        last = self.db.one("SELECT MAX(last_sync) m FROM devices")["m"]
        self.last.setText(f"آخر تنزيل من الأجهزة: {last or 'لم يتم بعد'} — {WEEKDAYS_AR[today.weekday()]} {today}")

