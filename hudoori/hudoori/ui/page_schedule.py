"""صفحات أوقات الدوام والورديات وجدولة الموظفين والعطل والإجازات."""
from __future__ import annotations

from datetime import timedelta

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (QGridLayout, QListWidget, QListWidgetItem, QSpinBox, QSplitter,
                               QVBoxLayout, QWidget)

from ..engine import WEEKDAYS_AR, Timetable, fmt_minutes
from .page_employees import EmployeePicker, dept_items
from .widgets import (FormDialog, Page, Table, button, card, combo, confirm, date_edit, hbox, label, line,
                      time_edit, to_date, warn)

# ترتيب أيام الأسبوع كما يُعرض: من السبت
WEEK_ORDER = [5, 6, 0, 1, 2, 3, 4]


# ================================================================ أوقات الدوام
class TimetableDialog(FormDialog):
    def __init__(self, parent, row=None):
        super().__init__("تعديل وقت دوام" if row else "وقت دوام جديد", parent, 480)
        g = (lambda k, d="": row[k] if row and row[k] is not None else d)
        self.name = self.row("الاسم:", line(g("name"), "مثال: دوام صباحي"))
        self.start = self.row("بداية الدوام:", time_edit(g("start_time", "08:00")))
        self.end = self.row("نهاية الدوام:", time_edit(g("end_time", "16:00")))
        self.late = self.row("سماح التأخير (دقيقة):", QSpinBox())
        self.late.setRange(0, 600)
        self.late.setValue(int(g("late_grace", 10)))
        self.early = self.row("سماح الخروج المبكر (دقيقة):", QSpinBox())
        self.early.setRange(0, 600)
        self.early.setValue(int(g("early_grace", 10)))
        self.form.addRow(label("نوافذ قبول البصمة (البصمة خارجها لا تُحتسب):", "Muted"))
        self.cs = self.row("الدخول من:", time_edit(g("checkin_start", "06:00")))
        self.ce = self.row("الدخول إلى:", time_edit(g("checkin_end", "12:00")))
        self.os = self.row("الخروج من:", time_edit(g("checkout_start", "12:01")))
        self.oe = self.row("الخروج إلى:", time_edit(g("checkout_end", "23:59")))
        self.validator = lambda: None if self.name.text().strip() else "يرجى إدخال اسم وقت الدوام"

    def values(self):
        t = lambda w: w.time().toString("HH:mm")  # noqa: E731
        return (self.name.text().strip(), t(self.start), t(self.end), self.late.value(), self.early.value(),
                t(self.cs), t(self.ce), t(self.os), t(self.oe))


class TimetablesPage(Page):
    title = "أوقات الدوام"
    subtitle = "تعريف أوقات الدخول والخروج وفترات السماح ونوافذ قبول البصمة (يدعم الدوام الليلي)"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        self.root.addLayout(hbox(button("إضافة", "add", "Primary", self.add), button("تعديل", "edit", slot=self.edit),
                                 button("حذف", "delete", "Danger", self.delete), None))
        self.table = Table(["الاسم", "البداية", "النهاية", "المدة", "سماح التأخير", "سماح المبكر",
                            "نافذة الدخول", "نافذة الخروج"])
        self.table.doubleClicked.connect(self.edit)
        self.root.addWidget(self.table, 1)

    def refresh(self):
        rows = self.db.timetables()
        self.table.fill([[r["name"], r["start_time"], r["end_time"], fmt_minutes(Timetable.from_row(r).minutes),
                          f"{r['late_grace']} د", f"{r['early_grace']} د",
                          f"{r['checkin_start'] or ''} - {r['checkin_end'] or ''}",
                          f"{r['checkout_start'] or ''} - {r['checkout_end'] or ''}"] for r in rows],
                        keys=[r["id"] for r in rows])

    _COLS = "name, start_time, end_time, late_grace, early_grace, checkin_start, checkin_end, checkout_start, checkout_end"

    def add(self):
        dlg = TimetableDialog(self)
        if dlg.exec():
            self.db.x(f"INSERT INTO timetables({self._COLS}) VALUES (?,?,?,?,?,?,?,?,?)", dlg.values())
            self.refresh()

    def edit(self, *_):
        tid = self.table.current_key()
        if not tid:
            return warn(self, "اختر وقت دوام")
        dlg = TimetableDialog(self, self.db.one("SELECT * FROM timetables WHERE id = ?", (tid,)))
        if dlg.exec():
            sets = ", ".join(c.strip() + " = ?" for c in self._COLS.split(","))
            self.db.x(f"UPDATE timetables SET {sets} WHERE id = ?", dlg.values() + (tid,))
            self.refresh()

    def delete(self):
        tid = self.table.current_key()
        if tid and confirm(self, "حذف وقت الدوام؟ ستصبح الأيام المرتبطة به في الورديات أيام راحة."):
            self.db.x("DELETE FROM timetables WHERE id = ?", (tid,))
            self.refresh()


# ================================================================ الورديات
class ShiftsPage(Page):
    title = "الورديات"
    subtitle = "الوردية = جدول أسبوعي يحدد وقت الدوام لكل يوم (اليوم بدون وقت دوام = راحة)"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        split = QSplitter(Qt.Horizontal)
        left = QWidget()
        ll = QVBoxLayout(left)
        ll.setContentsMargins(0, 0, 0, 0)
        ll.addWidget(label("قائمة الورديات", "SideTitle"))
        self.list = QListWidget()
        ll.addWidget(self.list, 1)
        ll.addLayout(hbox(button("جديدة", "add", "Primary", self.add), button("إعادة تسمية", "edit", slot=self.rename),
                          button("حذف", "delete", "Danger", self.delete)))
        right = QWidget()
        rl = QVBoxLayout(right)
        rl.setContentsMargins(0, 0, 0, 0)
        self.head = label("", "SideTitle")
        rl.addWidget(self.head)
        grid = QGridLayout()
        grid.setSpacing(10)
        self.day_combos = {}
        for i, wd in enumerate(WEEK_ORDER):
            grid.addWidget(label(WEEKDAYS_AR[wd]), i, 0)
            cb = combo([])
            self.day_combos[wd] = cb
            grid.addWidget(cb, i, 1)
        box = QVBoxLayout()
        box.setContentsMargins(16, 16, 16, 16)
        box.addLayout(grid)
        box.addLayout(hbox(button("الدوام الرسمي (الأحد-الخميس)", slot=lambda: self.preset([6, 0, 1, 2, 3])),
                           button("السبت-الخميس", slot=lambda: self.preset([5, 6, 0, 1, 2, 3])),
                           button("كل الأيام", slot=lambda: self.preset(range(7))), None))
        box.addLayout(hbox(None, button("حفظ الجدول", "check", "Primary", self.save)))
        rl.addWidget(card(box))
        rl.addStretch(1)
        split.addWidget(left)
        split.addWidget(right)
        split.setSizes([280, 700])
        self.root.addWidget(split, 1)
        self.list.currentItemChanged.connect(lambda *_: self.load_days())

    def refresh(self):
        cur = self.current()
        self.list.clear()
        for s in self.db.shifts():
            it = QListWidgetItem(s["name"])
            it.setData(Qt.UserRole, s["id"])
            self.list.addItem(it)
            if s["id"] == cur:
                self.list.setCurrentItem(it)
        if self.list.currentRow() < 0 and self.list.count():
            self.list.setCurrentRow(0)
        tts = [("— راحة —", None)] + [(f"{t['name']} ({t['start_time']}-{t['end_time']})", t["id"])
                                      for t in self.db.timetables()]
        for cb in self.day_combos.values():
            cb.clear()
            for text, data in tts:
                cb.addItem(text, data)
        self.load_days()

    def current(self):
        it = self.list.currentItem()
        return it.data(Qt.UserRole) if it else None

    def load_days(self):
        sid = self.current()
        self.head.setText(f"جدول الوردية: {self.list.currentItem().text()}" if sid else "لا توجد وردية محددة")
        days = self.db.shift_days(sid) if sid else {}
        for wd, cb in self.day_combos.items():
            cb.setCurrentIndex(max(0, cb.findData(days.get(wd))))
            cb.setEnabled(bool(sid))

    def preset(self, workdays):
        workdays = set(workdays)
        first = next((self.day_combos[wd].itemData(i) for wd in self.day_combos
                      for i in range(1, self.day_combos[wd].count())), None)
        tt = next((cb.currentData() for cb in self.day_combos.values() if cb.currentData()), first)
        for wd, cb in self.day_combos.items():
            cb.setCurrentIndex(max(0, cb.findData(tt if wd in workdays else None)))

    def save(self):
        sid = self.current()
        if sid:
            self.db.set_shift_days(sid, {wd: cb.currentData() for wd, cb in self.day_combos.items()})
            self.ctx.notify("تم حفظ جدول الوردية")

    def add(self):
        dlg = FormDialog("وردية جديدة", self)
        name = dlg.row("اسم الوردية:", line())
        if dlg.exec() and name.text().strip():
            new = self.db.x("INSERT INTO shifts(name) VALUES (?)", (name.text().strip(),))
            self.refresh()
            for i in range(self.list.count()):
                if self.list.item(i).data(Qt.UserRole) == new:
                    self.list.setCurrentRow(i)

    def rename(self):
        sid = self.current()
        if not sid:
            return
        dlg = FormDialog("إعادة تسمية الوردية", self)
        name = dlg.row("الاسم:", line(self.list.currentItem().text()))
        if dlg.exec() and name.text().strip():
            self.db.x("UPDATE shifts SET name = ? WHERE id = ?", (name.text().strip(), sid))
            self.refresh()

    def delete(self):
        sid = self.current()
        if sid and confirm(self, "حذف الوردية؟ الموظفون المرتبطون بها سيصبحون بدون وردية."):
            self.db.x("DELETE FROM shifts WHERE id = ?", (sid,))
            self.refresh()


# ================================================================ الجدولة
class SchedulePage(Page):
    title = "جدولة الموظفين"
    subtitle = "إسناد وردية مؤقتة لموظفين خلال فترة محددة (تتقدم على الوردية الافتراضية)"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        self.root.addLayout(hbox(button("جدولة جديدة", "add", "Primary", self.add),
                                 button("حذف المحدد", "delete", "Danger", self.delete), None))
        self.table = Table(["رقم الموظف", "الاسم", "القسم", "الوردية", "من", "إلى", "المدة (يوم)"])
        self.root.addWidget(self.table, 1)

    def refresh(self):
        rows = self.db.q("SELECT es.*, e.emp_no, e.name, d.name dept, s.name shift FROM employee_shifts es "
                         "JOIN employees e ON e.id = es.employee_id LEFT JOIN departments d ON d.id = e.department_id "
                         "LEFT JOIN shifts s ON s.id = es.shift_id ORDER BY es.start_date DESC")
        from datetime import date
        self.table.fill([[r["emp_no"], r["name"], r["dept"] or "", r["shift"], r["start_date"], r["end_date"],
                          (date.fromisoformat(r["end_date"]) - date.fromisoformat(r["start_date"])).days + 1]
                         for r in rows], keys=[r["id"] for r in rows])

    def add(self):
        picker = EmployeePicker(self, self.db, "اختر الموظفين للجدولة")
        if not picker.exec() or not picker.selected():
            return
        emps = picker.selected()
        dlg = FormDialog(f"جدولة {len(emps)} موظف", self)
        shift = dlg.row("الوردية:", combo([(s["name"], s["id"]) for s in self.db.shifts()]))
        start = dlg.row("من تاريخ:", date_edit())
        end = dlg.row("إلى تاريخ:", date_edit())
        dlg.validator = lambda: "تاريخ النهاية قبل البداية" if to_date(end) < to_date(start) else (
            None if shift.currentData() else "لا توجد ورديات معرفة")
        if dlg.exec():
            for e in emps:
                self.db.x("INSERT INTO employee_shifts(employee_id, shift_id, start_date, end_date) VALUES (?,?,?,?)",
                          (e["id"], shift.currentData(), to_date(start).isoformat(), to_date(end).isoformat()))
            self.refresh()

    def delete(self):
        ids = self.table.selected_keys()
        if ids and confirm(self, f"حذف {len(ids)} جدولة؟"):
            for i in ids:
                self.db.x("DELETE FROM employee_shifts WHERE id = ?", (i,))
            self.refresh()


# ================================================================ العطل
class HolidaysPage(Page):
    title = "العطل الرسمية"
    subtitle = "أيام العطل لا يُحتسب فيها غياب، والعمل فيها يُحتسب إضافياً"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        self.root.addLayout(hbox(button("إضافة عطلة", "add", "Primary", self.add), button("تعديل", "edit", slot=self.edit),
                                 button("حذف", "delete", "Danger", self.delete), None))
        self.table = Table(["اسم العطلة", "من", "إلى", "عدد الأيام", "اليوم"])
        self.table.doubleClicked.connect(self.edit)
        self.root.addWidget(self.table, 1)

    def refresh(self):
        from datetime import date
        rows = self.db.q("SELECT * FROM holidays ORDER BY start_date DESC")
        self.table.fill([[r["name"], r["start_date"], r["end_date"],
                          (date.fromisoformat(r["end_date"]) - date.fromisoformat(r["start_date"])).days + 1,
                          WEEKDAYS_AR[date.fromisoformat(r["start_date"]).weekday()]] for r in rows],
                        keys=[r["id"] for r in rows])

    def _dialog(self, row=None):
        dlg = FormDialog("تعديل عطلة" if row else "عطلة رسمية جديدة", self)
        name = dlg.row("الاسم:", line(row["name"] if row else "", "مثال: عيد الفطر"))
        start = dlg.row("من:", date_edit(row["start_date"] if row else None))
        days = dlg.row("عدد الأيام:", QSpinBox())
        days.setRange(1, 60)
        if row:
            from datetime import date
            days.setValue((date.fromisoformat(row["end_date"]) - date.fromisoformat(row["start_date"])).days + 1)
        dlg.validator = lambda: None if name.text().strip() else "يرجى إدخال اسم العطلة"
        if dlg.exec():
            s = to_date(start)
            return name.text().strip(), s.isoformat(), (s + timedelta(days=days.value() - 1)).isoformat()
        return None

    def add(self):
        v = self._dialog()
        if v:
            self.db.x("INSERT INTO holidays(name, start_date, end_date) VALUES (?,?,?)", v)
            self.refresh()

    def edit(self, *_):
        hid = self.table.current_key()
        if hid:
            v = self._dialog(self.db.one("SELECT * FROM holidays WHERE id = ?", (hid,)))
            if v:
                self.db.x("UPDATE holidays SET name=?, start_date=?, end_date=? WHERE id=?", v + (hid,))
                self.refresh()

    def delete(self):
        ids = self.table.selected_keys()
        if ids and confirm(self, f"حذف {len(ids)} عطلة؟"):
            for i in ids:
                self.db.x("DELETE FROM holidays WHERE id = ?", (i,))
            self.refresh()


# ================================================================ الإجازات
class LeavesPage(Page):
    title = "الإجازات والمأموريات"
    subtitle = "تسجيل إجازات الموظفين (اعتيادية، مرضية، مأمورية...) حتى لا تُحتسب غياباً"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        self.f_from = date_edit()
        self.f_to = date_edit()
        self.f_from.setDate(self.f_from.date().addMonths(-1))
        self.f_to.setDate(self.f_to.date().addMonths(2))
        self.f_dept = combo(dept_items(self.db, none_text="كل الأقسام"))
        self.root.addLayout(hbox(button("إضافة إجازة", "add", "Primary", self.add),
                                 button("حذف", "delete", "Danger", self.delete),
                                 button("أنواع الإجازات", "settings", slot=self.types), None,
                                 label("القسم:"), self.f_dept, label("من:"), self.f_from, label("إلى:"), self.f_to,
                                 button("عرض", "search", slot=self.refresh)))
        self.table = Table(["رقم الموظف", "الاسم", "القسم", "نوع الإجازة", "من", "إلى", "الأيام", "ملاحظات"])
        self.root.addWidget(self.table, 1)

    def refresh(self):
        from datetime import date
        sql = ("SELECT l.*, e.emp_no, e.name, e.department_id, d.name dept, t.name tname, t.color FROM leaves l "
               "JOIN employees e ON e.id = l.employee_id LEFT JOIN departments d ON d.id = e.department_id "
               "LEFT JOIN leave_types t ON t.id = l.leave_type_id WHERE l.end_date >= ? AND l.start_date <= ?")
        args = [to_date(self.f_from).isoformat(), to_date(self.f_to).isoformat()]
        dept = self.f_dept.currentData()
        if dept:
            ids = self.db.department_descendants(dept)
            sql += f" AND e.department_id IN ({','.join('?' * len(ids))})"
            args += ids
        rows = self.db.q(sql + " ORDER BY l.start_date DESC", args)
        self.table.fill([[r["emp_no"], r["name"], r["dept"] or "", r["tname"] or "", r["start_date"], r["end_date"],
                          (date.fromisoformat(r["end_date"]) - date.fromisoformat(r["start_date"])).days + 1,
                          r["note"]] for r in rows], keys=[r["id"] for r in rows],
                        colors=[{3: r["color"] or "#4f46e5"} for r in rows])

    def add(self):
        picker = EmployeePicker(self, self.db, "اختر الموظف/الموظفين")
        if not picker.exec() or not picker.selected():
            return
        emps = picker.selected()
        dlg = FormDialog(f"إجازة لـ {emps[0]['name']}" + (f" و{len(emps) - 1} آخرين" if len(emps) > 1 else ""), self)
        typ = dlg.row("نوع الإجازة:", combo([(t["name"], t["id"]) for t in self.db.q("SELECT * FROM leave_types")]))
        start = dlg.row("من:", date_edit())
        end = dlg.row("إلى:", date_edit())
        note = dlg.row("ملاحظات:", line())
        dlg.validator = lambda: "تاريخ النهاية قبل البداية" if to_date(end) < to_date(start) else None
        if dlg.exec():
            for e in emps:
                self.db.x("INSERT INTO leaves(employee_id, leave_type_id, start_date, end_date, note) VALUES (?,?,?,?,?)",
                          (e["id"], typ.currentData(), to_date(start).isoformat(), to_date(end).isoformat(),
                           note.text().strip()))
            self.refresh()

    def delete(self):
        ids = self.table.selected_keys()
        if ids and confirm(self, f"حذف {len(ids)} إجازة؟"):
            for i in ids:
                self.db.x("DELETE FROM leaves WHERE id = ?", (i,))
            self.refresh()

    def types(self):
        dlg = FormDialog("أنواع الإجازات", self, 420)
        lst = QListWidget()
        for t in self.db.q("SELECT * FROM leave_types"):
            it = QListWidgetItem(t["name"])
            it.setData(Qt.UserRole, t["id"])
            it.setFlags(it.flags() | Qt.ItemIsEditable)
            lst.addItem(it)
        dlg.extra.addWidget(lst)

        def add():
            it = QListWidgetItem("نوع جديد")
            it.setData(Qt.UserRole, None)
            it.setFlags(it.flags() | Qt.ItemIsEditable)
            lst.addItem(it)
            lst.editItem(it)

        def remove():
            it = lst.currentItem()
            if it:
                lst.takeItem(lst.row(it))
        dlg.extra.addLayout(hbox(button("إضافة نوع", "add", slot=add), button("حذف", "delete", "Danger", remove), None,
                                 label("انقر مرتين للتعديل", "Muted")))
        if dlg.exec():
            keep = []
            for i in range(lst.count()):
                it = lst.item(i)
                if it.data(Qt.UserRole):
                    self.db.x("UPDATE leave_types SET name = ? WHERE id = ?", (it.text(), it.data(Qt.UserRole)))
                    keep.append(it.data(Qt.UserRole))
                elif it.text().strip():
                    keep.append(self.db.x("INSERT INTO leave_types(name) VALUES (?)", (it.text().strip(),)))
            if keep:
                self.db.x(f"DELETE FROM leave_types WHERE id NOT IN ({','.join('?' * len(keep))})", keep)
            self.refresh()
