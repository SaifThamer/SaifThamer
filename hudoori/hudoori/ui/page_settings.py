"""صفحة الإعدادات: بيانات الشركة، كلمة المرور، قواعد الاحتساب، المظهر، النسخ الاحتياطي."""
from __future__ import annotations

from datetime import datetime

from PySide6.QtWidgets import QCheckBox, QFileDialog, QFormLayout, QGridLayout, QLineEdit, QSpinBox

from ..db import hash_password
from .theme import THEMES
from .widgets import Page, Table, button, card, combo, confirm, hbox, info, label, line, warn


class SettingsPage(Page):
    title = "الإعدادات"
    subtitle = "إعدادات عامة للبرنامج وقواعد احتساب الحضور"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        grid = QGridLayout()
        grid.setSpacing(14)

        f1 = QFormLayout()
        f1.setContentsMargins(16, 14, 16, 14)
        f1.addRow(label("بيانات الشركة والمظهر", "SideTitle"))
        self.company = line()
        f1.addRow("اسم الشركة / المؤسسة:", self.company)
        self.theme = combo([(t["name"], k) for k, t in THEMES.items()])
        f1.addRow("لون البرنامج:", self.theme)
        self.encoding = combo([("UTF-8 (الأجهزة الحديثة)", "utf-8"), ("Windows-1256 (أجهزة عربية قديمة)", "cp1256")])
        f1.addRow("ترميز الأسماء في الجهاز:", self.encoding)
        self.digits = combo([("أرقام عربية 123", "latin"), ("أرقام هندية ١٢٣", "arabic")])
        f1.addRow("شكل الأرقام (بعد إعادة التشغيل):", self.digits)
        f1.addRow(button("حفظ", "check", "Primary", self.save))
        grid.addWidget(card(f1), 0, 0)

        f2 = QFormLayout()
        f2.setContentsMargins(16, 14, 16, 14)
        f2.addRow(label("قواعد الاحتساب", "SideTitle"))
        self.ot_min = QSpinBox()
        self.ot_min.setRange(0, 600)
        self.ot_min.setSuffix(" دقيقة")
        f2.addRow("أقل مدة تُحسب عملاً إضافياً:", self.ot_min)
        self.dup = QSpinBox()
        self.dup.setRange(0, 60)
        self.dup.setSuffix(" دقيقة")
        f2.addRow("تجاهل البصمات المكررة خلال:", self.dup)
        self.weekend_ot = QCheckBox("احتساب العمل في أيام الراحة والعطل إضافياً")
        f2.addRow(self.weekend_ot)
        self.clear_after = QCheckBox("مسح السجلات من الجهاز بعد تنزيلها بنجاح")
        f2.addRow(self.clear_after)
        self.auto_download = QSpinBox()
        self.auto_download.setRange(0, 1440)
        self.auto_download.setSuffix(" دقيقة")
        self.auto_download.setSpecialValueText("معطّل")
        f2.addRow("تنزيل تلقائي من كل الأجهزة كل:", self.auto_download)
        f2.addRow(button("حفظ", "check", "Primary", self.save))
        grid.addWidget(card(f2), 0, 1)

        f3 = QFormLayout()
        f3.setContentsMargins(16, 14, 16, 14)
        f3.addRow(label("كلمة مرور الدخول للبرنامج", "SideTitle"))
        self.old_pw = line()
        self.old_pw.setEchoMode(QLineEdit.Password)
        self.new_pw = line(placeholder="اتركها فارغة لإلغاء كلمة المرور")
        self.new_pw.setEchoMode(QLineEdit.Password)
        self.new_pw2 = line()
        self.new_pw2.setEchoMode(QLineEdit.Password)
        f3.addRow("كلمة المرور الحالية:", self.old_pw)
        f3.addRow("كلمة المرور الجديدة:", self.new_pw)
        f3.addRow("تأكيد كلمة المرور:", self.new_pw2)
        f3.addRow(button("تغيير كلمة المرور", "lock", slot=self.change_pw))
        grid.addWidget(card(f3), 1, 0)

        f4 = QFormLayout()
        f4.setContentsMargins(16, 14, 16, 14)
        f4.addRow(label("قاعدة البيانات", "SideTitle"))
        f4.addRow(label(f"المسار: {self.db.path}", "Muted"))
        f4.addRow(hbox(button("نسخة احتياطية", "backup", slot=self.backup),
                       button("استعادة نسخة", "refresh", "Danger", self.restore), None))
        grid.addWidget(card(f4), 1, 1)
        self.root.addLayout(grid)

        self.root.addWidget(label("سجل العمليات", "SideTitle"))
        self.oplog = Table(["الوقت", "العملية"])
        self.root.addWidget(self.oplog, 1)

    def refresh(self):
        self.company.setText(self.db.get("company_name"))
        self.theme.setCurrentIndex(max(0, self.theme.findData(self.db.get("theme", "teal"))))
        self.encoding.setCurrentIndex(max(0, self.encoding.findData(self.db.get("device_encoding", "utf-8"))))
        self.digits.setCurrentIndex(max(0, self.digits.findData(self.db.get("digits", "latin"))))
        self.ot_min.setValue(int(self.db.get("overtime_min", "30") or 0))
        self.dup.setValue(int(self.db.get("duplicate_window", "1") or 0))
        self.weekend_ot.setChecked(self.db.get("weekend_overtime", "1") == "1")
        self.clear_after.setChecked(self.db.get("clear_after_download", "0") == "1")
        self.auto_download.setValue(int(self.db.get("auto_download", "0") or 0))
        rows = self.db.q("SELECT * FROM oplog ORDER BY id DESC LIMIT 500")
        self.oplog.fill([[r["ts"], r["action"]] for r in rows])

    def save(self):
        self.db.set("company_name", self.company.text().strip() or "الشركة")
        self.db.set("theme", self.theme.currentData())
        self.db.set("device_encoding", self.encoding.currentData())
        self.db.set("digits", self.digits.currentData())
        self.db.set("overtime_min", self.ot_min.value())
        self.db.set("duplicate_window", self.dup.value())
        self.db.set("weekend_overtime", int(self.weekend_ot.isChecked()))
        self.db.set("clear_after_download", int(self.clear_after.isChecked()))
        self.db.set("auto_download", self.auto_download.value())
        self.ctx.apply_settings()
        self.ctx.notify("تم حفظ الإعدادات")

    def change_pw(self):
        if not self.db.check_password(self.old_pw.text()):
            return warn(self, "كلمة المرور الحالية غير صحيحة")
        if self.new_pw.text() != self.new_pw2.text():
            return warn(self, "كلمتا المرور غير متطابقتين")
        self.db.set("admin_password", hash_password(self.new_pw.text()))
        for w in (self.old_pw, self.new_pw, self.new_pw2):
            w.clear()
        info(self, "تم تغيير كلمة المرور" if self.db.get("admin_password") else "تم إلغاء كلمة المرور")

    def backup(self):
        name = f"Hudoori-backup-{datetime.now():%Y%m%d-%H%M}.db"
        path, _ = QFileDialog.getSaveFileName(self, "حفظ نسخة احتياطية", name, "قاعدة بيانات (*.db)")
        if path:
            self.db.backup(path)
            self.db.log(f"نسخة احتياطية: {path}")
            info(self, "تم حفظ النسخة الاحتياطية بنجاح")

    def restore(self):
        path, _ = QFileDialog.getOpenFileName(self, "استعادة نسخة احتياطية", "", "قاعدة بيانات (*.db)")
        if path and confirm(self, "ستُستبدل كل البيانات الحالية بمحتوى النسخة. هل أنت متأكد؟"):
            try:
                self.db.restore(path)
            except Exception as exc:  # noqa: BLE001
                return warn(self, f"الملف ليس نسخة صالحة: {exc}")
            self.ctx.apply_settings()
            info(self, "تمت الاستعادة بنجاح")
