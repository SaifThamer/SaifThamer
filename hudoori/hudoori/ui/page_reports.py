"""صفحة التقارير: احتساب الحضور وعرضه وتصديره وطباعته."""
from __future__ import annotations

from datetime import timedelta

from PySide6.QtWidgets import QFileDialog

from .. import export
from ..engine import STATUS, Engine, fmt_minutes, fmt_time, summarize
from .page_attendance import FilterBar
from .widgets import Page, Table, button, combo, hbox, label, warn

REPORTS = [
    ("daily", "التقرير اليومي التفصيلي"),
    ("summary", "ملخص الحضور لكل موظف"),
    ("sheet", "كشف الحضور الشهري (جدول الأيام)"),
    ("absent", "تقرير الغياب"),
    ("late", "تقرير التأخير والخروج المبكر"),
    ("overtime", "تقرير العمل الإضافي"),
    ("missing", "تقرير البصمات الناقصة"),
    ("leave", "تقرير الإجازات والعطل"),
]

SHEET_CODES = {"present": "ح", "late": "ت", "early": "م", "late_early": "ت", "missing": "ن", "inwork": "ح", "absent": "غ",
               "leave": "إ", "holiday": "ع", "off": "-", "offwork": "+", "future": ""}


class ReportsPage(Page):
    title = "التقارير"
    subtitle = "احتساب الحضور والانصراف وفق الورديات والعطل والإجازات، مع التصدير والطباعة"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        self.kind = combo([(t, k) for k, t in REPORTS])
        self.kind.setMinimumWidth(260)
        self.filters = FilterBar(self, self.refresh)
        self.filters.start.setDate(self.filters.start.date().addDays(1 - self.filters.start.date().day()))
        self.root.addLayout(hbox(label("نوع التقرير:"), self.kind, None,
                                 button("تصدير Excel", "excel", slot=self.to_excel),
                                 button("تصدير PDF", "pdf", slot=self.to_pdf),
                                 button("طباعة", "print", slot=self.print_)))
        self.root.addLayout(self.filters.layout)
        self.table = Table([""])
        self.root.addWidget(self.table, 1)
        self.footer = label("", "Muted")
        self.root.addWidget(self.footer)
        self.kind.currentIndexChanged.connect(self.refresh)

    def refresh(self):
        s, e = self.filters.range()
        if e < s:
            return warn(self, "تاريخ النهاية قبل البداية")
        if (e - s).days > 370:
            return warn(self, "الفترة طويلة جداً، اختر سنة واحدة كحد أقصى")
        emps = [x for x in self.filters.employees(self.db) if x["active"]]
        res = Engine(self.db).compute(emps, s, e)
        kind = self.kind.currentData()
        getattr(self, f"_r_{kind}")(res, s, e)
        self.footer.setText(f"{self.filters.describe()} — عدد الموظفين: {len(emps)} — عدد الصفوف: {self.table.rowCount()}")

    def _set(self, cols, rows, colors=None):
        self.table.clear()
        self.table.columns = cols
        self.table.setColumnCount(len(cols))
        self.table.setHorizontalHeaderLabels(cols)
        self.table.fill(rows, colors=colors)

    DAILY_COLS = ["رقم الموظف", "الاسم", "القسم", "التاريخ", "اليوم", "الدوام", "الدخول المطلوب",
                  "الخروج المطلوب", "الدخول", "الخروج", "التأخير", "الخروج المبكر", "ساعات العمل",
                  "الإضافي", "الحالة"]

    def _daily_rows(self, res):
        rows = [[r.emp_no, r.name, r.dept, r.day.isoformat(), r.weekday, r.timetable, r.sched_in, r.sched_out,
                 fmt_time(r.check_in), fmt_time(r.check_out), fmt_minutes(r.late), fmt_minutes(r.early),
                 fmt_minutes(r.work), fmt_minutes(r.overtime), r.status_text] for r in res]
        colors = [{14: r.color, 10: "#d97706", 11: "#ea580c", 13: "#0d9488"} for r in res]
        return rows, colors

    def _r_daily(self, res, s, e):
        res = [r for r in res if r.status != "future"]
        self._set(self.DAILY_COLS, *self._daily_rows(res))

    def _r_absent(self, res, s, e):
        res = [r for r in res if r.status == "absent"]
        self._set(self.DAILY_COLS[:8] + ["الحالة"],
                  [[r.emp_no, r.name, r.dept, r.day.isoformat(), r.weekday, r.timetable, r.sched_in, r.sched_out,
                    r.status_text] for r in res], [{8: r.color} for r in res])

    def _r_late(self, res, s, e):
        self._r_daily([r for r in res if r.late or r.early], s, e)

    def _r_overtime(self, res, s, e):
        self._r_daily([r for r in res if r.overtime], s, e)

    def _r_missing(self, res, s, e):
        self._r_daily([r for r in res if r.status == "missing"], s, e)

    def _r_leave(self, res, s, e):
        res = [r for r in res if r.status in ("leave", "holiday")]
        self._set(["رقم الموظف", "الاسم", "القسم", "التاريخ", "اليوم", "النوع", "التفاصيل"],
                  [[r.emp_no, r.name, r.dept, r.day.isoformat(), r.weekday, STATUS[r.status][0], r.note] for r in res],
                  [{5: r.color} for r in res])

    def _r_summary(self, res, s, e):
        sums = summarize(res)
        cols = ["رقم الموظف", "الاسم", "القسم", "أيام الدوام", "الحضور", "الغياب", "الإجازات", "العطل",
                "مرات التأخير", "مجموع التأخير", "مرات المبكر", "مجموع المبكر", "بصمة ناقصة", "ساعات العمل",
                "الساعات المطلوبة", "الإضافي", "نسبة الحضور"]
        rows = [[x.emp_no, x.name, x.dept, x.required_days, x.present, x.absent, x.leave_days, x.holidays,
                 x.late_count, fmt_minutes(x.late_min), x.early_count, fmt_minutes(x.early_min), x.missing,
                 fmt_minutes(x.work), fmt_minutes(x.required_min), fmt_minutes(x.overtime),
                 f"{x.attendance_rate:.0f}%"] for x in sums]
        colors = [{5: STATUS["absent"][1] if x.absent else "#64748b", 4: STATUS["present"][1],
                   16: "#059669" if x.attendance_rate >= 90 else "#d97706" if x.attendance_rate >= 75 else "#dc2626"}
                  for x in sums]
        self._set(cols, rows, colors)

    def _r_sheet(self, res, s, e):
        days = []
        d = s
        while d <= e:
            days.append(d)
            d += timedelta(days=1)
        by_emp: dict = {}
        for r in res:
            by_emp.setdefault(r.emp_no, []).append(r)
        cols = ["رقم الموظف", "الاسم"] + [f"{d.day}" for d in days] + ["ح", "غ", "ت", "إ"]
        rows, colors = [], []
        for no, items in by_emp.items():
            m = {r.day: r for r in items}
            codes = [SHEET_CODES.get(m[d].status, "") if d in m else "" for d in days]
            col = {i + 2: m[d].color for i, d in enumerate(days) if d in m}
            present = sum(1 for r in items if r.status in ("present", "late", "early", "late_early", "missing", "inwork"))
            rows.append([no, items[0].name] + codes + [
                present, sum(1 for r in items if r.status == "absent"), sum(1 for r in items if r.late),
                sum(1 for r in items if r.status == "leave")])
            colors.append(col)
        self._set(cols, rows, colors)
        for i in range(2, 2 + len(days)):
            self.table.setColumnWidth(i, 34)
        self.footer.setText("ح حاضر · ت متأخر · م خروج مبكر · ن بصمة ناقصة · غ غائب · إ إجازة · ع عطلة · - راحة · + عمل في يوم راحة")

    # ---------------------------------------------------------- export
    def _title(self):
        return self.kind.currentText()

    def _check(self):
        if not self.table.rowCount() or not self.table.columns or self.table.columns == [""]:
            warn(self, "اضغط «عرض» أولاً لاحتساب التقرير")
            return False
        return True

    def to_excel(self):
        if not self._check():
            return
        path, _ = QFileDialog.getSaveFileName(self, "حفظ", f"{self._title()}.xlsx", "Excel (*.xlsx)")
        if path:
            cols, rows = self.table.data_matrix()
            export.to_excel(path, self._title(), cols, rows,
                            f"{self.db.get('company_name')} — {self.filters.describe()}", self.ctx.accent)
            self.ctx.notify(f"تم حفظ التقرير: {path}")

    def _html(self):
        cols, rows = self.table.data_matrix()
        return export.to_html(self._title(), cols, rows, self.filters.describe(), self.db.get("company_name"),
                              self.ctx.accent, self.table.color_matrix())

    def to_pdf(self):
        if not self._check():
            return
        path, _ = QFileDialog.getSaveFileName(self, "حفظ", f"{self._title()}.pdf", "PDF (*.pdf)")
        if path:
            export.to_pdf(path, self._html(), landscape=True)
            self.ctx.notify(f"تم حفظ التقرير: {path}")

    def print_(self):
        if self._check():
            export.print_html(self, self._html())
