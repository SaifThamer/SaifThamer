"""صفحة الأقسام والموظفين."""
from __future__ import annotations

from PySide6.QtCore import Qt
from PySide6.QtWidgets import (QCheckBox, QDialog, QFileDialog, QInputDialog,
                               QLineEdit, QPlainTextEdit, QSplitter, QTreeWidget, QTreeWidgetItem,
                               QVBoxLayout, QWidget)

from .. import export
from . import icons
from .widgets import (FormDialog, Page, Table, button, combo, confirm, date_edit, hbox, info, label, line,
                      to_date, warn)

PRIVILEGES = [("مستخدم عادي", 0), ("مسجِّل", 2), ("مدير الجهاز", 14)]


def dept_items(db, with_none: bool = True, none_text: str = "— بدون قسم —"):
    rows = db.departments()
    by_parent: dict = {}
    for r in rows:
        by_parent.setdefault(r["parent_id"], []).append(r)
    out = [(none_text, None)] if with_none else []

    def walk(pid, depth):
        for r in by_parent.get(pid, []):
            out.append(("    " * depth + ("└ " if depth else "") + r["name"], r["id"]))
            walk(r["id"], depth + 1)
    walk(None, 0)
    return out


class DeptTree(QTreeWidget):
    def __init__(self, db, parent=None):
        super().__init__(parent)
        self.db = db
        self.setHeaderHidden(True)
        self.setIndentation(18)
        self.setMinimumWidth(220)

    def reload(self, keep: int | None = None):
        cur = keep if keep is not None else self.current_id()
        self.clear()
        root = QTreeWidgetItem(["كل الأقسام"])
        root.setData(0, Qt.UserRole, None)
        root.setIcon(0, icons.icon("dept", "#0d9488"))
        self.addTopLevelItem(root)
        items = {}
        rows = self.db.departments()
        pending = list(rows)
        for _ in range(len(rows) + 1):
            rest = []
            for r in pending:
                parent = root if r["parent_id"] is None else items.get(r["parent_id"])
                if parent is None:
                    rest.append(r)
                    continue
                it = QTreeWidgetItem([r["name"]])
                it.setData(0, Qt.UserRole, r["id"])
                it.setIcon(0, icons.icon("dept", "#64748b"))
                parent.addChild(it)
                items[r["id"]] = it
            pending = rest
            if not pending:
                break
        self.expandAll()
        self.setCurrentItem(items.get(cur, root))

    def current_id(self):
        it = self.currentItem()
        return it.data(0, Qt.UserRole) if it else None


class EmployeeDialog(FormDialog):
    def __init__(self, parent, db, row=None, dept_id=None):
        super().__init__("تعديل بيانات موظف" if row else "إضافة موظف", parent, 520)
        self.db, self.row_data = db, row
        g = (lambda k, d="": row[k] if row and row[k] is not None else d)
        self.emp_no = self.row("رقم الموظف (في الجهاز):", line(g("emp_no"), "رقم فريد مثل 101"))
        self.name = self.row("الاسم الكامل:", line(g("name")))
        self.dept = self.row("القسم:", combo(dept_items(db), g("department_id", dept_id)))
        self.gender = self.row("الجنس:", combo([("ذكر", "ذكر"), ("أنثى", "أنثى")], g("gender", "ذكر")))
        self.title_ = self.row("العنوان الوظيفي:", line(g("title")))
        self.phone = self.row("الهاتف:", line(g("phone")))
        self.card = self.row("رقم البطاقة:", line(g("card_no"), "اختياري"))
        self.hire = self.row("تاريخ المباشرة:", date_edit(g("hire_date") or None))
        shifts = [("— بدون وردية —", None)] + [(s["name"], s["id"]) for s in db.shifts()]
        default_shift = g("shift_id", shifts[1][1] if len(shifts) > 1 and not row else None)
        self.shift = self.row("الوردية الافتراضية:", combo(shifts, default_shift))
        self.priv = self.row("الصلاحية في الجهاز:", combo(PRIVILEGES, g("privilege", 0)))
        self.pwd = self.row("رمز الجهاز:", line(g("password"), "اختياري"))
        self.active = self.row("", QCheckBox("الموظف على رأس العمل"))
        self.active.setChecked(bool(g("active", 1)))
        self.notes = self.row("ملاحظات:", QPlainTextEdit(g("notes")))
        self.notes.setMaximumHeight(60)
        self.validator = self._validate

    def _validate(self):
        no = self.emp_no.text().strip()
        if not no:
            return "يرجى إدخال رقم الموظف"
        if not self.name.text().strip():
            return "يرجى إدخال اسم الموظف"
        other = self.db.employee_by_no(no)
        if other and (not self.row_data or other["id"] != self.row_data["id"]):
            return f"الرقم {no} مستخدم للموظف «{other['name']}»"
        return None

    def values(self):
        return {"emp_no": self.emp_no.text().strip(), "name": self.name.text().strip(),
                "department_id": self.dept.currentData(), "gender": self.gender.currentData(),
                "title": self.title_.text().strip(), "phone": self.phone.text().strip(),
                "card_no": self.card.text().strip(), "hire_date": to_date(self.hire).isoformat(),
                "privilege": self.priv.currentData(), "password": self.pwd.text().strip(),
                "shift_id": self.shift.currentData(), "active": int(self.active.isChecked()),
                "notes": self.notes.toPlainText().strip()}


class EmployeePicker(QDialog):
    """نافذة اختيار عدة موظفين (مع تصفية حسب القسم والبحث)."""

    def __init__(self, parent, db, title="اختيار الموظفين"):
        super().__init__(parent)
        self.db = db
        self.setWindowTitle(title)
        self.resize(760, 560)
        lay = QVBoxLayout(self)
        lay.addWidget(label(title, "PageTitle"))
        self.dept = combo(dept_items(db, none_text="كل الأقسام"))
        self.search = line(placeholder="بحث بالاسم أو الرقم ...")
        lay.addLayout(hbox(label("القسم:"), self.dept, self.search))
        self.table = Table(["رقم الموظف", "الاسم", "القسم", "الوردية"])
        lay.addWidget(self.table, 1)
        self.count = label("", "Muted")
        ok = button("موافق", "check", "Primary", self.accept)
        lay.addLayout(hbox(button("تحديد الكل", slot=self.table.selectAll),
                           button("إلغاء التحديد", slot=self.table.clearSelection), self.count, None,
                           ok, button("إلغاء", slot=self.reject)))
        self.dept.currentIndexChanged.connect(self.reload)
        self.search.textChanged.connect(self.reload)
        self.table.itemSelectionChanged.connect(
            lambda: self.count.setText(f"المحدد: {len(self.table.selected_keys())}"))
        self.reload()

    def reload(self):
        rows = self.db.employees(self.dept.currentData(), self.search.text().strip(), active_only=True)
        self.table.fill([[r["emp_no"], r["name"], r["dept_name"] or "", r["shift_name"] or ""] for r in rows],
                        keys=[r["id"] for r in rows])

    def selected(self):
        ids = self.table.selected_keys()
        if not ids:
            return []
        return self.db.q(f"SELECT e.*, d.name AS dept_name FROM employees e LEFT JOIN departments d "
                         f"ON d.id = e.department_id WHERE e.id IN ({','.join('?' * len(ids))})", ids)


class EmployeesPage(Page):
    title = "الموظفون والأقسام"
    subtitle = "الهيكل التنظيمي وبيانات الموظفين وورديّاتهم الافتراضية"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        split = QSplitter(Qt.Horizontal)
        left = QWidget()
        ll = QVBoxLayout(left)
        ll.setContentsMargins(0, 0, 0, 0)
        ll.addWidget(label("الأقسام", "SideTitle"))
        self.tree = DeptTree(self.db)
        ll.addWidget(self.tree, 1)
        ll.addLayout(hbox(button("قسم جديد", "add", slot=self.add_dept),
                          button("إعادة تسمية", "edit", slot=self.rename_dept)))
        ll.addLayout(hbox(button("حذف القسم", "delete", "Danger", self.delete_dept)))

        right = QWidget()
        rl = QVBoxLayout(right)
        rl.setContentsMargins(0, 0, 0, 0)
        self.search = line(placeholder="بحث بالاسم أو الرقم أو البطاقة ...")
        self.search.setClearButtonEnabled(True)
        self.show_inactive = QCheckBox("إظهار المنتهية خدمتهم")
        self.show_inactive.setChecked(True)
        rl.addLayout(hbox(button("إضافة موظف", "add", "Primary", self.add),
                          button("تعديل", "edit", slot=self.edit),
                          button("حذف", "delete", "Danger", self.delete),
                          button("نقل إلى قسم", "dept", slot=self.move),
                          button("تعيين وردية", "shift", slot=self.set_shift),
                          None, self.show_inactive, self.search))
        self.table = Table(["رقم الموظف", "الاسم", "القسم", "العنوان الوظيفي", "الجنس", "البطاقة",
                            "الوردية", "تاريخ المباشرة", "الهاتف", "الحالة"])
        self.table.doubleClicked.connect(self.edit)
        rl.addWidget(self.table, 1)
        self.count = label("", "Muted")
        rl.addLayout(hbox(self.count, None,
                          button("استيراد من Excel", "excel", slot=self.import_excel),
                          button("تصدير إلى Excel", "excel", slot=self.export_excel)))
        split.addWidget(left)
        split.addWidget(right)
        split.setStretchFactor(1, 1)
        split.setSizes([240, 900])
        self.root.addWidget(split, 1)

        self.tree.currentItemChanged.connect(lambda *_: self.reload())
        self.search.textChanged.connect(lambda *_: self.reload())
        self.show_inactive.toggled.connect(lambda *_: self.reload())

    def refresh(self):
        self.tree.blockSignals(True)
        self.tree.reload()
        self.tree.blockSignals(False)
        self.reload()

    def reload(self):
        rows = self.db.employees(self.tree.current_id(), self.search.text().strip(),
                                 active_only=not self.show_inactive.isChecked())
        colors = [{9: "#059669" if r["active"] else "#dc2626"} for r in rows]
        self.table.fill([[r["emp_no"], r["name"], r["dept_name"] or "", r["title"], r["gender"], r["card_no"],
                          r["shift_name"] or "—", r["hire_date"], r["phone"],
                          "على رأس العمل" if r["active"] else "منتهية خدمته"] for r in rows],
                        keys=[r["id"] for r in rows], colors=colors)
        self.count.setText(f"عدد الموظفين: {len(rows)}")

    # -------------------------------------------------- departments
    def add_dept(self):
        name, ok = QInputDialog.getText(self, "قسم جديد", "اسم القسم (سيُضاف تحت القسم المحدد):")
        if ok and name.strip():
            new = self.db.x("INSERT INTO departments(name, parent_id) VALUES (?, ?)",
                            (name.strip(), self.tree.current_id()))
            self.tree.reload(new)

    def rename_dept(self):
        did = self.tree.current_id()
        if not did:
            return warn(self, "اختر قسماً أولاً")
        old = self.db.one("SELECT name FROM departments WHERE id = ?", (did,))["name"]
        name, ok = QInputDialog.getText(self, "إعادة تسمية", "الاسم الجديد:", QLineEdit.Normal, old)
        if ok and name.strip():
            self.db.x("UPDATE departments SET name = ? WHERE id = ?", (name.strip(), did))
            self.tree.reload(did)

    def delete_dept(self):
        did = self.tree.current_id()
        if not did:
            return warn(self, "اختر قسماً أولاً")
        n = self.db.one("SELECT COUNT(*) c FROM employees WHERE department_id = ?", (did,))["c"]
        if confirm(self, f"حذف القسم؟ سيبقى موظفوه ({n}) بدون قسم، وتنتقل أقسامه الفرعية إلى المستوى الأعلى."):
            parent = self.db.one("SELECT parent_id FROM departments WHERE id = ?", (did,))["parent_id"]
            self.db.x("UPDATE departments SET parent_id = ? WHERE parent_id = ?", (parent, did))
            self.db.x("DELETE FROM departments WHERE id = ?", (did,))
            self.refresh()

    # ---------------------------------------------------- employees
    def add(self):
        dlg = EmployeeDialog(self, self.db, dept_id=self.tree.current_id())
        if dlg.exec():
            self.db.save_employee(dlg.values())
            self.reload()

    def edit(self, *_):
        eid = self.table.current_key()
        if not eid:
            return warn(self, "اختر موظفاً أولاً")
        row = self.db.one("SELECT * FROM employees WHERE id = ?", (eid,))
        dlg = EmployeeDialog(self, self.db, row)
        if dlg.exec():
            new = dlg.values()
            if new["emp_no"] != row["emp_no"]:
                self.db.x("UPDATE punches SET emp_no = ? WHERE emp_no = ?", (new["emp_no"], row["emp_no"]))
            self.db.save_employee(new, eid)
            self.reload()

    def delete(self):
        ids = self.table.selected_keys()
        if not ids:
            return warn(self, "اختر موظفاً أو أكثر")
        if confirm(self, f"حذف {len(ids)} موظف من البرنامج؟\n(تبقى سجلات بصماتهم محفوظة)"):
            for i in ids:
                self.db.x("DELETE FROM employees WHERE id = ?", (i,))
            self.db.log(f"حذف {len(ids)} موظف")
            self.reload()

    def move(self):
        ids = self.table.selected_keys()
        if not ids:
            return warn(self, "اختر موظفاً أو أكثر")
        dlg = FormDialog("نقل الموظفين إلى قسم", self)
        cb = dlg.row("القسم الجديد:", combo(dept_items(self.db)))
        if dlg.exec():
            for i in ids:
                self.db.x("UPDATE employees SET department_id = ? WHERE id = ?", (cb.currentData(), i))
            self.reload()

    def set_shift(self):
        ids = self.table.selected_keys()
        if not ids:
            return warn(self, "اختر موظفاً أو أكثر")
        dlg = FormDialog("تعيين الوردية الافتراضية", self)
        cb = dlg.row("الوردية:", combo([("— بدون وردية —", None)] + [(s["name"], s["id"]) for s in self.db.shifts()]))
        if dlg.exec():
            for i in ids:
                self.db.x("UPDATE employees SET shift_id = ? WHERE id = ?", (cb.currentData(), i))
            self.reload()

    # ------------------------------------------------- import/export
    def export_excel(self):
        path, _ = QFileDialog.getSaveFileName(self, "حفظ", "الموظفون.xlsx", "Excel (*.xlsx)")
        if path:
            cols, rows = self.table.data_matrix()
            export.to_excel(path, "قائمة الموظفين", cols, rows, self.db.get("company_name"),
                            self.ctx.accent)
            self.ctx.notify(f"تم التصدير إلى {path}")

    def import_excel(self):
        path, _ = QFileDialog.getOpenFileName(self, "استيراد الموظفين", "", "Excel (*.xlsx)")
        if not path:
            return
        from openpyxl import load_workbook
        ws = load_workbook(path, read_only=True, data_only=True).active
        rows = [[("" if c is None else str(c).strip()) for c in r] for r in ws.iter_rows(values_only=True)]
        header_idx = next((i for i, r in enumerate(rows[:10]) if any("رقم" in c for c in r)), None)
        if header_idx is None:
            return warn(self, "لم يُعثر على صف العناوين. يجب أن يحتوي الملف على عمودي «رقم الموظف» و«الاسم».")
        head = rows[header_idx]
        col = lambda *names: next((i for i, h in enumerate(head) if any(n in h for n in names)), None)  # noqa: E731
        c_no, c_name, c_dept, c_title, c_card = (col("رقم الموظف", "الرقم"), col("الاسم"), col("القسم"),
                                                 col("العنوان", "الوظيف"), col("البطاقة"))
        if c_no is None or c_name is None:
            return warn(self, "يجب أن يحتوي الملف على عمودي «رقم الموظف» و«الاسم».")
        depts = {r["name"]: r["id"] for r in self.db.departments()}
        shift = self.db.one("SELECT id FROM shifts ORDER BY id LIMIT 1")
        added = updated = 0
        for r in rows[header_idx + 1:]:
            if c_no >= len(r) or not r[c_no] or not r[c_name]:
                continue
            no = r[c_no].removesuffix(".0")
            dept_name = r[c_dept] if c_dept is not None and c_dept < len(r) else ""
            if dept_name and dept_name not in depts:
                depts[dept_name] = self.db.x("INSERT INTO departments(name) VALUES (?)", (dept_name,))
            existing = self.db.employee_by_no(no)
            data = dict(existing) if existing else {
                "gender": "ذكر", "phone": "", "hire_date": "", "privilege": 0, "password": "",
                "shift_id": shift["id"] if shift else None, "active": 1, "notes": "", "title": "", "card_no": ""}
            data.update({"emp_no": no, "name": r[c_name], "department_id": depts.get(dept_name, data.get("department_id"))})
            if c_title is not None and c_title < len(r):
                data["title"] = r[c_title]
            if c_card is not None and c_card < len(r):
                data["card_no"] = r[c_card].removesuffix(".0")
            self.db.save_employee(data, existing["id"] if existing else None)
            updated += bool(existing)
            added += not existing
        self.refresh()
        info(self, f"تم الاستيراد: {added} موظف جديد، {updated} تحديث")

