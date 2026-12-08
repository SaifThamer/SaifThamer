"""قاعدة البيانات (SQLite) وكل عمليات القراءة والكتابة."""
from __future__ import annotations

import hashlib
import os
import shutil
import sqlite3
from datetime import date, datetime
from pathlib import Path

SCHEMA = """
CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT);

CREATE TABLE IF NOT EXISTS departments (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    parent_id INTEGER REFERENCES departments(id) ON DELETE SET NULL
);

CREATE TABLE IF NOT EXISTS timetables (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    start_time TEXT NOT NULL,          -- HH:MM
    end_time TEXT NOT NULL,
    late_grace INTEGER DEFAULT 0,      -- دقائق السماح للتأخير
    early_grace INTEGER DEFAULT 0,     -- دقائق السماح للخروج المبكر
    checkin_start TEXT, checkin_end TEXT,
    checkout_start TEXT, checkout_end TEXT,
    color TEXT DEFAULT '#0d9488'
);

CREATE TABLE IF NOT EXISTS shifts (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL
);

-- weekday: 0 = الاثنين ... 6 = الأحد (مثل Python)
CREATE TABLE IF NOT EXISTS shift_days (
    shift_id INTEGER REFERENCES shifts(id) ON DELETE CASCADE,
    weekday INTEGER NOT NULL,
    timetable_id INTEGER REFERENCES timetables(id) ON DELETE CASCADE,
    PRIMARY KEY (shift_id, weekday)
);

CREATE TABLE IF NOT EXISTS employees (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    emp_no TEXT NOT NULL UNIQUE,
    name TEXT NOT NULL,
    department_id INTEGER REFERENCES departments(id) ON DELETE SET NULL,
    gender TEXT DEFAULT 'ذكر',
    title TEXT DEFAULT '',
    phone TEXT DEFAULT '',
    card_no TEXT DEFAULT '',
    hire_date TEXT DEFAULT '',
    privilege INTEGER DEFAULT 0,
    password TEXT DEFAULT '',
    shift_id INTEGER REFERENCES shifts(id) ON DELETE SET NULL,
    active INTEGER DEFAULT 1,
    notes TEXT DEFAULT ''
);

CREATE TABLE IF NOT EXISTS employee_shifts (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    employee_id INTEGER REFERENCES employees(id) ON DELETE CASCADE,
    shift_id INTEGER REFERENCES shifts(id) ON DELETE CASCADE,
    start_date TEXT NOT NULL,
    end_date TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS devices (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    ip TEXT NOT NULL,
    port INTEGER DEFAULT 4370,
    comm_key INTEGER DEFAULT 0,
    serial TEXT DEFAULT '',
    location TEXT DEFAULT '',
    enabled INTEGER DEFAULT 1,
    last_sync TEXT DEFAULT ''
);

CREATE TABLE IF NOT EXISTS punches (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    emp_no TEXT NOT NULL,
    ts TEXT NOT NULL,                  -- YYYY-MM-DD HH:MM:SS
    verify INTEGER DEFAULT 0,
    punch INTEGER DEFAULT 0,
    source TEXT DEFAULT 'device',      -- device | manual | file
    device_id INTEGER,
    note TEXT DEFAULT '',
    UNIQUE (emp_no, ts)
);
CREATE INDEX IF NOT EXISTS idx_punches_ts ON punches(ts);

CREATE TABLE IF NOT EXISTS holidays (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    start_date TEXT NOT NULL,
    end_date TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS leave_types (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    name TEXT NOT NULL,
    paid INTEGER DEFAULT 1,
    color TEXT DEFAULT '#6366f1'
);

CREATE TABLE IF NOT EXISTS leaves (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    employee_id INTEGER REFERENCES employees(id) ON DELETE CASCADE,
    leave_type_id INTEGER REFERENCES leave_types(id) ON DELETE SET NULL,
    start_date TEXT NOT NULL,
    end_date TEXT NOT NULL,
    note TEXT DEFAULT ''
);

CREATE TABLE IF NOT EXISTS oplog (
    id INTEGER PRIMARY KEY AUTOINCREMENT,
    ts TEXT NOT NULL,
    action TEXT NOT NULL
);
"""

DEFAULT_SETTINGS = {
    "company_name": "الشركة",
    "admin_password": "",          # فارغ = بدون تسجيل دخول
    "overtime_min": "30",          # أقل مدة تُحسب عملاً إضافياً (دقيقة)
    "duplicate_window": "1",       # تجاهل البصمات المكررة خلال (دقيقة)
    "weekend_overtime": "1",       # احتساب العمل في يوم الراحة إضافياً
    "theme": "teal",
    "device_encoding": "utf-8",
    "digits": "latin",             # latin = 123 ، arabic = ١٢٣    # ترميز الأسماء في الجهاز: utf-8 أو cp1256
}


def data_dir() -> Path:
    if os.name == "nt":
        base = Path(os.environ.get("APPDATA", Path.home()))
    else:
        base = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local" / "share"))
    path = base / "Hudoori"
    path.mkdir(parents=True, exist_ok=True)
    return path


def hash_password(pw: str) -> str:
    if not pw:
        return ""
    return hashlib.sha256(("hudoori:" + pw).encode()).hexdigest()


class Database:
    def __init__(self, path: str | Path | None = None):
        self.path = str(path or (data_dir() / "hudoori.db"))
        self.conn = sqlite3.connect(self.path, check_same_thread=False)
        self.conn.row_factory = sqlite3.Row
        self.conn.execute("PRAGMA foreign_keys = ON")
        self.conn.executescript(SCHEMA)
        self._seed()

    # ----------------------------------------------------------- basics
    def q(self, sql: str, args=()) -> list[sqlite3.Row]:
        return self.conn.execute(sql, args).fetchall()

    def one(self, sql: str, args=()):
        return self.conn.execute(sql, args).fetchone()

    def x(self, sql: str, args=()) -> int:
        cur = self.conn.execute(sql, args)
        self.conn.commit()
        return cur.lastrowid

    def log(self, action: str) -> None:
        self.x("INSERT INTO oplog(ts, action) VALUES (?, ?)",
               (datetime.now().strftime("%Y-%m-%d %H:%M:%S"), action))

    def _seed(self) -> None:
        for k, v in DEFAULT_SETTINGS.items():
            self.conn.execute("INSERT OR IGNORE INTO settings(key, value) VALUES (?, ?)", (k, v))
        if not self.one("SELECT 1 FROM leave_types"):
            for name, paid, color in (("إجازة اعتيادية", 1, "#6366f1"), ("إجازة مرضية", 1, "#ec4899"),
                                      ("إجازة بدون راتب", 0, "#64748b"), ("مأمورية / واجب رسمي", 1, "#0ea5e9"),
                                      ("إجازة زمنية", 1, "#f59e0b")):
                self.conn.execute("INSERT INTO leave_types(name, paid, color) VALUES (?, ?, ?)",
                                  (name, paid, color))
        if not self.one("SELECT 1 FROM departments"):
            self.conn.execute("INSERT INTO departments(name, parent_id) VALUES ('الإدارة العامة', NULL)")
        if not self.one("SELECT 1 FROM timetables"):
            tt = self.conn.execute(
                "INSERT INTO timetables(name, start_time, end_time, late_grace, early_grace,"
                " checkin_start, checkin_end, checkout_start, checkout_end)"
                " VALUES ('الدوام الصباحي', '08:00', '16:00', 10, 10, '06:00', '12:00', '12:01', '23:59')"
            ).lastrowid
            sh = self.conn.execute("INSERT INTO shifts(name) VALUES ('الدوام الرسمي (الأحد - الخميس)')").lastrowid
            for wd in (6, 0, 1, 2, 3):      # الأحد..الخميس
                self.conn.execute("INSERT INTO shift_days VALUES (?, ?, ?)", (sh, wd, tt))
        self.conn.commit()

    # --------------------------------------------------------- settings
    def get(self, key: str, default: str = "") -> str:
        row = self.one("SELECT value FROM settings WHERE key = ?", (key,))
        return row["value"] if row and row["value"] is not None else default

    def set(self, key: str, value) -> None:
        self.x("INSERT INTO settings(key, value) VALUES (?, ?) "
               "ON CONFLICT(key) DO UPDATE SET value = excluded.value", (key, str(value)))

    def check_password(self, pw: str) -> bool:
        stored = self.get("admin_password")
        return not stored or stored == hash_password(pw)

    # ------------------------------------------------------ departments
    def departments(self):
        return self.q("SELECT * FROM departments ORDER BY name")

    def department_descendants(self, dept_id: int) -> list[int]:
        ids, stack = [], [dept_id]
        while stack:
            cur = stack.pop()
            ids.append(cur)
            stack.extend(r["id"] for r in self.q("SELECT id FROM departments WHERE parent_id = ?", (cur,)))
        return ids

    # -------------------------------------------------------- employees
    def employees(self, dept_id: int | None = None, search: str = "", active_only: bool = False):
        sql = ("SELECT e.*, d.name AS dept_name, s.name AS shift_name FROM employees e "
               "LEFT JOIN departments d ON d.id = e.department_id "
               "LEFT JOIN shifts s ON s.id = e.shift_id WHERE 1=1")
        args: list = []
        if dept_id:
            ids = self.department_descendants(dept_id)
            sql += f" AND e.department_id IN ({','.join('?' * len(ids))})"
            args += ids
        if search:
            sql += " AND (e.name LIKE ? OR e.emp_no LIKE ? OR e.card_no LIKE ?)"
            args += [f"%{search}%"] * 3
        if active_only:
            sql += " AND e.active = 1"
        sql += " ORDER BY CAST(e.emp_no AS INTEGER), e.emp_no"
        return self.q(sql, args)

    def employee_by_no(self, emp_no: str):
        return self.one("SELECT * FROM employees WHERE emp_no = ?", (emp_no,))

    def save_employee(self, data: dict, emp_id: int | None = None) -> int:
        cols = ["emp_no", "name", "department_id", "gender", "title", "phone", "card_no",
                "hire_date", "privilege", "password", "shift_id", "active", "notes"]
        vals = [data.get(c) for c in cols]
        if emp_id:
            self.x(f"UPDATE employees SET {', '.join(c + ' = ?' for c in cols)} WHERE id = ?",
                   vals + [emp_id])
            return emp_id
        return self.x(f"INSERT INTO employees({', '.join(cols)}) VALUES ({', '.join('?' * len(cols))})", vals)

    # ---------------------------------------------------------- shifts
    def timetables(self):
        return self.q("SELECT * FROM timetables ORDER BY name")

    def shifts(self):
        return self.q("SELECT * FROM shifts ORDER BY name")

    def shift_days(self, shift_id: int) -> dict[int, int]:
        return {r["weekday"]: r["timetable_id"]
                for r in self.q("SELECT * FROM shift_days WHERE shift_id = ?", (shift_id,))}

    def set_shift_days(self, shift_id: int, days: dict[int, int | None]) -> None:
        self.conn.execute("DELETE FROM shift_days WHERE shift_id = ?", (shift_id,))
        for wd, tt in days.items():
            if tt:
                self.conn.execute("INSERT INTO shift_days VALUES (?, ?, ?)", (shift_id, wd, tt))
        self.conn.commit()

    # --------------------------------------------------------- punches
    def add_punches(self, rows: list[tuple], source: str = "device", device_id: int | None = None) -> int:
        """rows: (emp_no, datetime, verify, punch). يُعيد عدد السجلات الجديدة."""
        before = self.conn.total_changes
        self.conn.executemany(
            "INSERT OR IGNORE INTO punches(emp_no, ts, verify, punch, source, device_id) VALUES (?, ?, ?, ?, ?, ?)",
            [(str(e), ts.strftime("%Y-%m-%d %H:%M:%S") if isinstance(ts, datetime) else ts,
              v, p, source, device_id) for e, ts, v, p in rows])
        self.conn.commit()
        return self.conn.total_changes - before

    def punches(self, start: date, end: date, emp_nos: list[str] | None = None):
        sql = ("SELECT p.*, e.name AS emp_name, d.name AS dept_name, dv.name AS device_name "
               "FROM punches p LEFT JOIN employees e ON e.emp_no = p.emp_no "
               "LEFT JOIN departments d ON d.id = e.department_id "
               "LEFT JOIN devices dv ON dv.id = p.device_id "
               "WHERE p.ts >= ? AND p.ts <= ?")
        args: list = [start.isoformat() + " 00:00:00", end.isoformat() + " 23:59:59"]
        if emp_nos is not None:
            sql += f" AND p.emp_no IN ({','.join('?' * len(emp_nos))})"
            args += emp_nos
        sql += " ORDER BY p.ts"
        return self.q(sql, args)

    # ---------------------------------------------------------- backup
    def backup(self, target: str) -> None:
        dst = sqlite3.connect(target)
        with dst:
            self.conn.backup(dst)
        dst.close()

    def restore(self, source: str) -> None:
        test = sqlite3.connect(source)
        try:
            test.execute("SELECT 1 FROM employees LIMIT 1")
        finally:
            test.close()
        self.conn.close()
        shutil.copyfile(source, self.path)
        self.__init__(self.path)
