"""محرك احتساب الحضور: يحول البصمات الخام إلى نتائج يومية وملخصات.

لكل موظف ولكل يوم يحدد الدوام المطلوب (من الوردية المسندة)، ثم يبحث عن
بصمة الدخول ضمن نافذة الدخول وبصمة الخروج ضمن نافذة الخروج، ويحسب
التأخير والخروج المبكر وساعات العمل والعمل الإضافي، مع مراعاة العطل
الرسمية والإجازات وأيام الراحة.
"""
from __future__ import annotations

from bisect import bisect_left
from collections import defaultdict
from dataclasses import dataclass, field
from datetime import date, datetime, time, timedelta

WEEKDAYS_AR = ["الاثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت", "الأحد"]
MONTHS_AR = ["كانون الثاني", "شباط", "آذار", "نيسان", "أيار", "حزيران", "تموز",
             "آب", "أيلول", "تشرين الأول", "تشرين الثاني", "كانون الأول"]

# رموز الحالات ونصوصها وألوانها
STATUS = {
    "present": ("حاضر", "#059669"),
    "late": ("متأخر", "#d97706"),
    "early": ("خروج مبكر", "#ea580c"),
    "late_early": ("متأخر + خروج مبكر", "#c2410c"),
    "missing": ("بصمة ناقصة", "#7c3aed"),
    "inwork": ("داخل الدوام", "#16a34a"),
    "absent": ("غائب", "#dc2626"),
    "leave": ("إجازة", "#4f46e5"),
    "holiday": ("عطلة رسمية", "#0284c7"),
    "off": ("راحة", "#64748b"),
    "offwork": ("عمل في يوم راحة", "#0d9488"),
    "future": ("", "#94a3b8"),
}


def parse_hm(text: str | None) -> time | None:
    if not text:
        return None
    h, m = text.strip().split(":")[:2]
    return time(int(h) % 24, int(m))


def fmt_minutes(m: int | float | None) -> str:
    if not m:
        return ""
    m = int(round(m))
    return f"{m // 60}:{m % 60:02d}"


def fmt_time(dt: datetime | None) -> str:
    return dt.strftime("%H:%M") if dt else ""


@dataclass
class Timetable:
    id: int
    name: str
    start: time
    end: time
    late_grace: int = 0
    early_grace: int = 0
    checkin_start: time | None = None
    checkin_end: time | None = None
    checkout_start: time | None = None
    checkout_end: time | None = None

    @classmethod
    def from_row(cls, r) -> "Timetable":
        return cls(r["id"], r["name"], parse_hm(r["start_time"]), parse_hm(r["end_time"]),
                   r["late_grace"] or 0, r["early_grace"] or 0,
                   parse_hm(r["checkin_start"]), parse_hm(r["checkin_end"]),
                   parse_hm(r["checkout_start"]), parse_hm(r["checkout_end"]))

    def windows(self, d: date):
        """يُعيد (بداية الدوام، نهايته، نافذة الدخول، نافذة الخروج) لليوم d."""
        start = datetime.combine(d, self.start)
        end = datetime.combine(d, self.end)
        if end <= start:                      # دوام ليلي يمتد لليوم التالي
            end += timedelta(days=1)
        mid = start + (end - start) / 2

        def at(t: time, not_before: datetime) -> datetime:
            v = datetime.combine(d, t)
            while v < not_before - timedelta(hours=12):
                v += timedelta(days=1)
            return v

        if self.checkin_start and self.checkin_end:
            cs = at(self.checkin_start, start)
            ce = datetime.combine(cs.date(), self.checkin_end)
            if ce < cs:
                ce += timedelta(days=1)
            ce += timedelta(seconds=59)          # الدقيقة الأخيرة شاملة
        else:
            cs, ce = start - timedelta(hours=3), mid
        if self.checkout_start and self.checkout_end:
            os_ = at(self.checkout_start, end)
            oe = datetime.combine(os_.date(), self.checkout_end)
            if oe < os_:
                oe += timedelta(days=1)
            oe += timedelta(seconds=59)
        else:
            os_, oe = mid + timedelta(minutes=1), end + timedelta(hours=6)
        return start, end, (cs, ce), (os_, oe)

    @property
    def minutes(self) -> int:
        s = self.start.hour * 60 + self.start.minute
        e = self.end.hour * 60 + self.end.minute
        return (e - s) % (24 * 60) or 24 * 60


@dataclass
class DayResult:
    emp_no: str
    name: str
    dept: str
    day: date
    status: str
    timetable: str = ""
    sched_in: str = ""
    sched_out: str = ""
    check_in: datetime | None = None
    check_out: datetime | None = None
    late: int = 0
    early: int = 0
    work: int = 0
    overtime: int = 0
    required: int = 0
    note: str = ""
    punches: list = field(default_factory=list)

    @property
    def weekday(self) -> str:
        return WEEKDAYS_AR[self.day.weekday()]

    @property
    def status_text(self) -> str:
        text = STATUS[self.status][0]
        return f"{text} ({self.note})" if self.note and self.status in ("leave", "holiday") else text

    @property
    def color(self) -> str:
        return STATUS[self.status][1]


@dataclass
class Summary:
    emp_no: str
    name: str
    dept: str
    required_days: int = 0
    present: int = 0
    absent: int = 0
    late_count: int = 0
    late_min: int = 0
    early_count: int = 0
    early_min: int = 0
    missing: int = 0
    overtime: int = 0
    work: int = 0
    required_min: int = 0
    leave_days: int = 0
    holidays: int = 0
    off_days: int = 0
    offday_work: int = 0
    leave_breakdown: dict = field(default_factory=dict)

    @property
    def attendance_rate(self) -> float:
        return 100.0 * self.present / self.required_days if self.required_days else 0.0


def _in_ranges(d: date, ranges) -> object | None:
    for s, e, payload in ranges:
        if s <= d <= e:
            return payload
    return None


class Engine:
    def __init__(self, db):
        self.db = db
        self.overtime_min = int(db.get("overtime_min", "30") or 30)
        self.weekend_ot = db.get("weekend_overtime", "1") == "1"
        self.timetables = {r["id"]: Timetable.from_row(r) for r in db.timetables()}
        self.shift_days = {s["id"]: db.shift_days(s["id"]) for s in db.shifts()}
        self.holidays = [(date.fromisoformat(r["start_date"]), date.fromisoformat(r["end_date"]), r["name"])
                         for r in db.q("SELECT * FROM holidays")]
        self.leave_types = {r["id"]: r["name"] for r in db.q("SELECT * FROM leave_types")}

    def compute(self, employees, start: date, end: date, today: date | None = None,
                now: datetime | None = None) -> list[DayResult]:
        if now is None:
            now = datetime.now() if today is None else datetime.combine(today, time(23, 59, 59))
        self.now = now
        today = today or now.date()
        emp_nos = [e["emp_no"] for e in employees]
        punches: dict[str, list[datetime]] = defaultdict(list)
        if emp_nos:
            q_start, q_end = start - timedelta(days=1), end + timedelta(days=1)
            for chunk in range(0, len(emp_nos), 500):
                for p in self.db.punches(q_start, q_end, emp_nos[chunk:chunk + 500]):
                    punches[p["emp_no"]].append(datetime.fromisoformat(p["ts"]))
        overrides = defaultdict(list)
        leaves = defaultdict(list)
        for r in self.db.q("SELECT * FROM employee_shifts"):
            overrides[r["employee_id"]].append(
                (date.fromisoformat(r["start_date"]), date.fromisoformat(r["end_date"]), r["shift_id"]))
        for r in self.db.q("SELECT * FROM leaves"):
            leaves[r["employee_id"]].append(
                (date.fromisoformat(r["start_date"]), date.fromisoformat(r["end_date"]),
                 self.leave_types.get(r["leave_type_id"], "إجازة")))

        results: list[DayResult] = []
        for e in employees:
            plist = sorted(punches.get(e["emp_no"], []))
            dept = e["dept_name"] if "dept_name" in e.keys() and e["dept_name"] else ""
            d = start
            while d <= end:
                results.append(self._day(e, dept, d, plist, overrides[e["id"]], leaves[e["id"]], today))
                d += timedelta(days=1)
        return results

    def _timetable_for(self, emp, d: date, overrides) -> Timetable | None:
        shift_id = _in_ranges(d, overrides) or emp["shift_id"]
        if not shift_id:
            return None
        tt_id = self.shift_days.get(shift_id, {}).get(d.weekday())
        return self.timetables.get(tt_id) if tt_id else None

    def _day(self, emp, dept, d: date, plist, overrides, leaves, today) -> DayResult:
        res = DayResult(emp["emp_no"], emp["name"], dept, d, "off")
        tt = self._timetable_for(emp, d, overrides)
        day_start = datetime.combine(d, time(0, 0))
        day_end = day_start + timedelta(days=1)
        lo = bisect_left(plist, day_start)
        res.punches = [p for p in plist[lo:] if p < day_end]

        if d > today:
            res.status = "future"
            if tt:
                res.timetable, res.sched_in, res.sched_out = tt.name, tt.start.strftime("%H:%M"), tt.end.strftime("%H:%M")
            return res

        leave = _in_ranges(d, leaves)
        holiday = _in_ranges(d, self.holidays)
        if tt is None or holiday or leave:
            if leave:
                res.status, res.note = "leave", str(leave)
            elif holiday:
                res.status, res.note = "holiday", str(holiday)
            else:
                res.status = "off"
            if res.punches and not leave:
                res.check_in = res.punches[0]
                res.check_out = res.punches[-1] if len(res.punches) > 1 else None
                if res.check_out:
                    res.work = int((res.check_out - res.check_in).total_seconds() // 60)
                    if self.weekend_ot:
                        res.overtime = res.work
                if res.status == "off":
                    res.status = "offwork"
            return res

        start, end, (cs, ce), (os_, oe) = tt.windows(d)
        res.timetable = tt.name
        res.sched_in, res.sched_out = start.strftime("%H:%M"), end.strftime("%H:%M")
        res.required = tt.minutes
        # البصمات ذات الصلة قد تمتد لليوم التالي في الدوام الليلي
        lo = bisect_left(plist, min(cs, os_))
        window = [p for p in plist[lo:] if p <= max(ce, oe)]
        res.punches = window or res.punches
        ins = [p for p in window if cs <= p <= ce]
        outs = [p for p in window if os_ <= p <= oe]
        res.check_in = ins[0] if ins else None
        outs = [p for p in outs if p != res.check_in]
        res.check_out = outs[-1] if outs else None

        if not res.check_in and not res.check_out:
            res.status = "absent"
            return res
        if res.check_in:
            late = int((res.check_in - start).total_seconds() // 60)
            if late > tt.late_grace:
                res.late = late
        if res.check_out:
            early = int((end - res.check_out).total_seconds() // 60)
            if early > tt.early_grace:
                res.early = early
            ot = int((res.check_out - end).total_seconds() // 60)
            if ot >= self.overtime_min:
                res.overtime = ot
        if res.check_in and res.check_out:
            res.work = int((res.check_out - res.check_in).total_seconds() // 60)
            res.status = ("late_early" if res.late and res.early else
                          "late" if res.late else "early" if res.early else "present")
        elif res.check_in and self.now <= oe:
            res.status = "inwork"          # بصم دخولاً ولم تنتهِ نافذة الخروج بعد
        else:
            res.status = "missing"
        return res


def summarize(results: list[DayResult]) -> list[Summary]:
    out: dict[str, Summary] = {}
    for r in results:
        s = out.get(r.emp_no)
        if s is None:
            s = out[r.emp_no] = Summary(r.emp_no, r.name, r.dept)
        if r.status == "future":
            continue
        if r.status in ("present", "late", "early", "late_early", "missing", "absent", "inwork"):
            s.required_days += 1
            s.required_min += r.required
        if r.status in ("present", "late", "early", "late_early", "missing", "inwork"):
            s.present += 1
        if r.status == "absent":
            s.absent += 1
        if r.status == "missing":
            s.missing += 1
        if r.late:
            s.late_count += 1
            s.late_min += r.late
        if r.early:
            s.early_count += 1
            s.early_min += r.early
        if r.status == "leave":
            s.leave_days += 1
            s.leave_breakdown[r.note] = s.leave_breakdown.get(r.note, 0) + 1
        if r.status == "holiday":
            s.holidays += 1
        if r.status in ("off", "offwork"):
            s.off_days += 1
        if r.status == "offwork":
            s.offday_work += 1
        s.overtime += r.overtime
        s.work += r.work
    return list(out.values())
