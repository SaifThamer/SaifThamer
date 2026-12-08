"""عمليات المزامنة بين الأجهزة وقاعدة البيانات."""
from __future__ import annotations

import csv
import re
from datetime import datetime
from pathlib import Path

from .zkproto import DeviceUser, ZKClient


_ENCODING = {"encoding": "utf-8"}


def set_device_encoding(enc: str) -> None:
    _ENCODING["encoding"] = enc or "utf-8"


def client_for(device) -> ZKClient:
    return ZKClient(device["ip"], device["port"] or 4370, device["comm_key"] or 0,
                    encoding=_ENCODING["encoding"])


def _dedupe(rows, window_min: int):
    """حذف البصمات المتكررة لنفس الموظف خلال نافذة قصيرة."""
    if window_min <= 0:
        return rows
    rows = sorted(rows, key=lambda r: (r[0], r[1]))
    out, last = [], {}
    for r in rows:
        prev = last.get(r[0])
        if prev is None or (r[1] - prev).total_seconds() >= window_min * 60:
            out.append(r)
            last[r[0]] = r[1]
    return out


def download_attendance(db, device, clear_after: bool = False) -> tuple[int, int]:
    """تنزيل سجلات الحضور. يُعيد (العدد في الجهاز، الجديد المضاف)."""
    with client_for(device) as c:
        c.disable()
        try:
            logs = c.get_attendance()
            rows = [(p.user_id, p.timestamp, p.status, p.punch) for p in logs]
            rows = _dedupe(rows, int(db.get("duplicate_window", "1") or 0))
            added = db.add_punches(rows, "device", device["id"])
            if clear_after and logs:
                c.clear_attendance()
        finally:
            c.enable()
    db.x("UPDATE devices SET last_sync = ? WHERE id = ?",
         (datetime.now().strftime("%Y-%m-%d %H:%M"), device["id"]))
    db.log(f"تنزيل {added} سجل جديد من الجهاز «{device['name']}»")
    return len(logs), added


def download_users(db, device, dept_id: int | None = None) -> tuple[int, int]:
    """تنزيل المستخدمين من الجهاز. يُعيد (الإجمالي، الجديد)."""
    with client_for(device) as c:
        users = c.get_users()
    default_shift = db.one("SELECT id FROM shifts ORDER BY id LIMIT 1")
    new = 0
    for u in users:
        if not u.user_id:
            continue
        existing = db.employee_by_no(u.user_id)
        if existing:
            if existing["name"].startswith("NN-") and not u.name.startswith("NN-"):
                db.x("UPDATE employees SET name = ? WHERE id = ?", (u.name, existing["id"]))
            db.x("UPDATE employees SET card_no = ?, privilege = ? WHERE id = ?",
                 (str(u.card or ""), u.privilege, existing["id"]))
            continue
        db.save_employee({
            "emp_no": u.user_id, "name": u.name, "department_id": dept_id, "gender": "ذكر",
            "title": "", "phone": "", "card_no": str(u.card or ""), "hire_date": "",
            "privilege": u.privilege, "password": u.password,
            "shift_id": default_shift["id"] if default_shift else None, "active": 1, "notes": ""})
        new += 1
    db.log(f"تنزيل {len(users)} مستخدم من «{device['name']}» ({new} جديد)")
    return len(users), new


def upload_users(db, device, employees) -> int:
    """رفع الموظفين المحددين إلى الجهاز (الاسم، الرقم، البطاقة، الصلاحية)."""
    with client_for(device) as c:
        c.disable()
        try:
            existing = {u.user_id: u for u in c.get_users()}
            next_uid = max([u.uid for u in existing.values()] + [0]) + 1
            count = 0
            for e in employees:
                cur = existing.get(e["emp_no"])
                uid = cur.uid if cur else next_uid
                if not cur:
                    next_uid += 1
                card = int(e["card_no"]) if str(e["card_no"] or "").isdigit() else 0
                c.set_user(DeviceUser(uid, e["emp_no"], e["name"], int(e["privilege"] or 0),
                                      e["password"] or "", card, "1"))
                count += 1
        finally:
            c.enable()
    db.log(f"رفع {count} موظف إلى «{device['name']}»")
    return count


def delete_users(db, device, emp_nos: list[str]) -> int:
    with client_for(device) as c:
        users = {u.user_id: u for u in c.get_users()}
        n = 0
        for no in emp_nos:
            if no in users:
                c.delete_user(users[no].uid)
                n += 1
    db.log(f"حذف {n} مستخدم من «{device['name']}»")
    return n


def sync_time(db, device) -> datetime:
    now = datetime.now().replace(microsecond=0)
    with client_for(device) as c:
        c.set_time(now)
    db.log(f"مزامنة وقت الجهاز «{device['name']}»")
    return now


def clear_device_logs(db, device) -> None:
    with client_for(device) as c:
        c.clear_attendance()
    db.log(f"مسح سجلات الحضور من الجهاز «{device['name']}»")


def device_info(device) -> dict:
    with client_for(device) as c:
        return c.get_info()


_LINE = re.compile(r"^\s*(\S+)[\t,; ]+(\d{4}-\d{2}-\d{2})[ T](\d{1,2}:\d{2}(?::\d{2})?)(.*)$")


def import_file(db, path: str | Path) -> tuple[int, int]:
    """استيراد سجلات من ملف (فلاش USB: attlog.dat / txt / csv).

    الصيغة المدعومة لكل سطر: رقم_الموظف  التاريخ الوقت  [الحالة  نوع_البصمة ...]
    """
    rows = []
    text = Path(path).read_bytes().decode("utf-8-sig", errors="ignore")
    if str(path).lower().endswith(".csv"):
        lines = ["\t".join(r) if len(r) > 2 else " ".join(r) for r in csv.reader(text.splitlines())]
    else:
        lines = text.splitlines()
    for line in lines:
        m = _LINE.match(line)
        if not m:
            continue
        emp, d, t, rest = m.groups()
        if len(t) <= 5:
            t += ":00"
        try:
            ts = datetime.fromisoformat(f"{d} {t.zfill(8)}")
        except ValueError:
            continue
        extra = [x for x in re.split(r"[\t,; ]+", rest.strip()) if x]
        verify = int(extra[0]) if extra and extra[0].isdigit() else 0
        punch = int(extra[1]) if len(extra) > 1 and extra[1].isdigit() else 0
        rows.append((emp, ts, verify, punch))
    added = db.add_punches(rows, "file")
    db.log(f"استيراد {added} سجل من الملف {Path(path).name}")
    return len(rows), added
