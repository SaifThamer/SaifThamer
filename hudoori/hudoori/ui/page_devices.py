"""صفحة إدارة أجهزة البصمة."""
from __future__ import annotations

from PySide6.QtWidgets import QCheckBox, QFileDialog, QGridLayout, QSpinBox, QVBoxLayout

from .. import services
from ..simulator import Simulator
from .widgets import (FormDialog, Page, Table, button, card, confirm, error, hbox, info, line,
                      run_job, warn)


class DeviceDialog(FormDialog):
    def __init__(self, parent, row=None):
        super().__init__("تعديل جهاز" if row else "إضافة جهاز بصمة", parent)
        r = row or {}
        self.name = self.row("اسم الجهاز:", line(r["name"] if row else "", "مثال: جهاز المدخل الرئيسي"))
        self.ip = self.row("عنوان IP:", line(r["ip"] if row else "192.168.1.201", "192.168.1.201"))
        self.port = self.row("المنفذ:", QSpinBox())
        self.port.setRange(1, 65535)
        self.port.setValue(r["port"] if row else 4370)
        self.key = self.row("مفتاح الاتصال (Comm Key):", QSpinBox())
        self.key.setRange(0, 999999)
        self.key.setValue(r["comm_key"] if row else 0)
        self.location = self.row("الموقع:", line(r["location"] if row else "", "اختياري"))
        self.enabled = self.row("", QCheckBox("الجهاز مفعّل (يُشمل في «تنزيل من كل الأجهزة»)"))
        self.enabled.setChecked(bool(r["enabled"]) if row else True)
        self.validator = lambda: ("يرجى إدخال اسم الجهاز" if not self.name.text().strip() else
                                  "يرجى إدخال عنوان IP" if not self.ip.text().strip() else None)

    def values(self):
        return (self.name.text().strip(), self.ip.text().strip(), self.port.value(), self.key.value(),
                self.location.text().strip(), int(self.enabled.isChecked()))


class DevicesPage(Page):
    title = "أجهزة البصمة"
    subtitle = "إضافة الأجهزة والاتصال بها وتنزيل السجلات والمستخدمين ومزامنة الوقت"

    def __init__(self, ctx, parent=None):
        super().__init__(ctx, parent)
        self.sim: Simulator | None = None
        self.table = Table(["#", "اسم الجهاز", "عنوان IP", "المنفذ", "مفتاح الاتصال", "الرقم التسلسلي",
                            "الموقع", "مفعّل", "آخر مزامنة"])
        self.table.doubleClicked.connect(self.edit)

        tools = hbox(button("إضافة جهاز", "add", "Primary", self.add),
                     button("تعديل", "edit", slot=self.edit),
                     button("حذف", "delete", "Danger", self.delete),
                     None,
                     button("جهاز تجريبي", "plug", slot=self.start_demo,
                            tip="تشغيل جهاز بصمة وهمي على هذا الحاسوب لتجربة البرنامج دون جهاز حقيقي"))
        self.root.addLayout(tools)
        self.root.addWidget(self.table, 1)

        ops = QGridLayout()
        ops.setSpacing(8)
        actions = [
            ("اختبار الاتصال", "plug", self.test),
            ("معلومات الجهاز", "info", self.show_info),
            ("تنزيل سجلات الحضور", "download", self.download_logs),
            ("تنزيل من كل الأجهزة", "download", self.download_all),
            ("تنزيل المستخدمين", "users", self.download_users),
            ("رفع الموظفين للجهاز", "upload", self.upload_users),
            ("حذف مستخدمين من الجهاز", "delete", self.delete_users),
            ("مزامنة الوقت", "sync", self.sync_time),
            ("مسح سجلات الجهاز", "delete", self.clear_logs),
            ("استيراد من فلاش USB", "usb", self.import_usb),
        ]
        for i, (text, ic, slot) in enumerate(actions):
            b = button(text, ic, "Danger" if "مسح" in text or "حذف" in text else "", slot)
            ops.addWidget(b, i // 5, i % 5)
        box = QVBoxLayout()
        box.setContentsMargins(12, 12, 12, 12)
        box.addLayout(ops)
        self.root.addWidget(card(box))

    def refresh(self):
        rows = self.db.q("SELECT * FROM devices ORDER BY id")
        self.table.fill([[r["id"], r["name"], r["ip"], r["port"], r["comm_key"], r["serial"], r["location"],
                          "نعم" if r["enabled"] else "لا", r["last_sync"]] for r in rows],
                        keys=[r["id"] for r in rows])
        self.ctx.devices_changed()

    # ---------------------------------------------------------- CRUD
    def _selected(self, quiet=False):
        key = self.table.current_key() or self.ctx.side_device()
        if not key:
            if not quiet:
                warn(self, "يرجى تحديد جهاز من القائمة أولاً")
            return None
        return self.db.one("SELECT * FROM devices WHERE id = ?", (key,))

    def add(self):
        dlg = DeviceDialog(self)
        if dlg.exec():
            self.db.x("INSERT INTO devices(name, ip, port, comm_key, location, enabled) VALUES (?, ?, ?, ?, ?, ?)",
                      dlg.values())
            self.refresh()

    def edit(self, *_):
        dev = self._selected()
        if dev:
            dlg = DeviceDialog(self, dev)
            if dlg.exec():
                self.db.x("UPDATE devices SET name=?, ip=?, port=?, comm_key=?, location=?, enabled=? WHERE id=?",
                          dlg.values() + (dev["id"],))
                self.refresh()

    def delete(self):
        dev = self._selected()
        if dev and confirm(self, f"حذف الجهاز «{dev['name']}»؟\nلن تُحذف السجلات التي نُزّلت منه."):
            self.db.x("DELETE FROM devices WHERE id = ?", (dev["id"],))
            self.refresh()

    # ----------------------------------------------------- operations
    def _done(self, msg):
        self.ctx.notify(msg)
        self.refresh()
        info(self, msg)

    def test(self):
        dev = self._selected()
        if dev:
            run_job(self, f"جارٍ الاتصال بـ {dev['ip']} ...", services.device_info, dev,
                    on_done=lambda i: self._save_serial(dev, i, show=False))

    def _save_serial(self, dev, i, show=True):
        if i.get("serial"):
            self.db.x("UPDATE devices SET serial = ? WHERE id = ?", (i["serial"], dev["id"]))
        self.ctx.set_device_state(dev["id"], True)
        if show:
            t = i.get("time")
            msg = (f"الجهاز: {i.get('name') or '-'}\nالرقم التسلسلي: {i.get('serial') or '-'}\n"
                   f"المنصة: {i.get('platform') or '-'}\nالإصدار: {i.get('firmware') or '-'}\n"
                   f"عدد المستخدمين: {i.get('users')}\nعدد السجلات: {i.get('records')}\n"
                   f"وقت الجهاز: {t.strftime('%Y-%m-%d %H:%M:%S') if t else '-'}")
            self.refresh()
            info(self, msg, "معلومات الجهاز")
        else:
            self._done(f"تم الاتصال بالجهاز «{dev['name']}» بنجاح ✔")

    def show_info(self):
        dev = self._selected()
        if dev:
            run_job(self, "جارٍ قراءة معلومات الجهاز ...", services.device_info, dev,
                    on_done=lambda i: self._save_serial(dev, i))

    def download_logs(self, dev=None):
        dev = dev if isinstance(dev, dict) or hasattr(dev, "keys") else self._selected()
        if not dev:
            return
        clear = self.db.get("clear_after_download", "0") == "1"
        run_job(self, f"جارٍ تنزيل سجلات الحضور من «{dev['name']}» ...", services.download_attendance, self.db,
                dev, clear, on_done=lambda r: self._done(
                    f"تم تنزيل سجلات «{dev['name']}»\nالسجلات في الجهاز: {r[0]}\nالسجلات الجديدة: {r[1]}"),
                on_error=lambda m: self._fail(dev, m))

    def _fail(self, dev, msg):
        self.ctx.set_device_state(dev["id"], False)
        error(self, msg)

    def download_all(self):
        devs = self.db.q("SELECT * FROM devices WHERE enabled = 1")
        if not devs:
            warn(self, "لا توجد أجهزة مفعّلة")
            return

        def work():
            out = []
            for d in devs:
                try:
                    n, a = services.download_attendance(self.db_thread(), d)
                    out.append(f"✔ {d['name']}: {a} جديد من {n}")
                except Exception as exc:  # noqa: BLE001
                    out.append(f"✘ {d['name']}: {exc}")
            return "\n".join(out)

        run_job(self, "جارٍ التنزيل من كل الأجهزة ...", work, on_done=self._done)

    def db_thread(self):
        return self.db

    def download_users(self):
        dev = self._selected()
        if dev:
            run_job(self, "جارٍ تنزيل المستخدمين ...", lambda: services.download_users(self.db_thread(), dev),
                    on_done=lambda r: self._done(f"تم تنزيل {r[0]} مستخدم، منهم {r[1]} موظف جديد أضيف للنظام"))

    def upload_users(self):
        dev = self._selected()
        if not dev:
            return
        emps = self.ctx.pick_employees("اختر الموظفين لرفعهم إلى الجهاز")
        if emps:
            run_job(self, "جارٍ رفع الموظفين ...", lambda: services.upload_users(self.db_thread(), dev, emps),
                    on_done=lambda n: self._done(f"تم رفع {n} موظف إلى الجهاز «{dev['name']}»"))

    def delete_users(self):
        dev = self._selected()
        if not dev:
            return
        emps = self.ctx.pick_employees("اختر الموظفين لحذفهم من الجهاز (لن يُحذفوا من البرنامج)")
        if emps and confirm(self, f"حذف {len(emps)} مستخدم من الجهاز مع بصماتهم؟"):
            nos = [e["emp_no"] for e in emps]
            run_job(self, "جارٍ الحذف ...", lambda: services.delete_users(self.db_thread(), dev, nos),
                    on_done=lambda n: self._done(f"تم حذف {n} مستخدم من الجهاز"))

    def sync_time(self):
        dev = self._selected()
        if dev:
            run_job(self, "جارٍ ضبط وقت الجهاز ...", lambda: services.sync_time(self.db_thread(), dev),
                    on_done=lambda t: self._done(f"تم ضبط وقت الجهاز على {t:%Y-%m-%d %H:%M:%S}"))

    def clear_logs(self):
        dev = self._selected()
        if dev and confirm(self, "سيتم حذف جميع سجلات الحضور من ذاكرة الجهاز نهائياً.\n"
                                 "تأكد من تنزيلها أولاً. هل تريد المتابعة؟"):
            run_job(self, "جارٍ مسح السجلات ...", lambda: services.clear_device_logs(self.db_thread(), dev),
                    on_done=lambda _: self._done("تم مسح سجلات الحضور من الجهاز"))

    def import_usb(self):
        path, _ = QFileDialog.getOpenFileName(self, "اختر ملف السجلات من الفلاش",
                                              "", "ملفات السجلات (*.dat *.txt *.csv);;كل الملفات (*)")
        if path:
            n, a = services.import_file(self.db, path)
            self._done(f"تمت قراءة {n} سجل من الملف، أضيف منها {a} سجل جديد")

    def start_demo(self):
        if self.sim is None:
            self.sim = Simulator().start()
            self.ctx.on_quit(self.sim.stop)
        row = self.db.one("SELECT id FROM devices WHERE ip = '127.0.0.1'")
        if row:
            self.db.x("UPDATE devices SET port = ?, name = 'جهاز تجريبي' WHERE id = ?", (self.sim.port, row["id"]))
        else:
            self.db.x("INSERT INTO devices(name, ip, port, comm_key, location) VALUES "
                      "('جهاز تجريبي', '127.0.0.1', ?, 0, 'محاكاة على هذا الحاسوب')", (self.sim.port,))
        self.refresh()
        info(self, "تم تشغيل جهاز تجريبي فيه 10 موظفين وسجلات حضور لآخر شهر.\n"
                   "جرّب الآن: «تنزيل المستخدمين» ثم «تنزيل سجلات الحضور» ثم افتح التقارير.\n"
                   "(يعمل الجهاز التجريبي ما دام البرنامج مفتوحاً)")

