from datetime import date, datetime

import pytest

from hudoori import services, zkproto
from hudoori.db import Database
from hudoori.engine import Engine, summarize
from hudoori.simulator import Simulator


@pytest.fixture
def db(tmp_path):
    return Database(tmp_path / "t.db")


def test_time_codec_roundtrip():
    dt = datetime(2026, 12, 8, 7, 59, 31)
    raw = zkproto.struct.pack("<I", zkproto.encode_time(dt))
    assert zkproto.decode_time(raw) == dt


def test_simulator_full_cycle(db):
    sim = Simulator(comm_key=1234).start()
    try:
        dev_id = db.x("INSERT INTO devices(name, ip, port, comm_key) VALUES ('t', '127.0.0.1', ?, 1234)",
                      (sim.port,))
        dev = db.one("SELECT * FROM devices WHERE id = ?", (dev_id,))
        info = services.device_info(dev)
        assert info["serial"].startswith("SIM") and info["users"] == 10
        total, new = services.download_users(db, dev)
        assert total == new == 10
        assert db.employee_by_no("101")["name"] == "أحمد علي"
        n, added = services.download_attendance(db, dev)
        assert n == len(sim.device.logs) and added > 100
        # إعادة التنزيل لا تكرر السجلات
        assert services.download_attendance(db, dev)[1] == 0
        # رفع موظف جديد
        db.save_employee({"emp_no": "500", "name": "موظف جديد بالعربي", "department_id": None,
                          "gender": "ذكر", "title": "", "phone": "", "card_no": "123",
                          "hire_date": "", "privilege": 0, "password": "", "shift_id": None,
                          "active": 1, "notes": ""})
        assert services.upload_users(db, dev, [db.employee_by_no("500")]) == 1
        names = {u.user_id: u.name for u in sim.device.users.values()}
        # حقل الاسم في الجهاز 24 بايت: يُقص الاسم عند حرف كامل
        assert "موظف جديد بالعربي".startswith(names["500"]) and len(names["500"]) >= 12
        services.sync_time(db, dev)
        services.clear_device_logs(db, dev)
        assert sim.device.logs == []
    finally:
        sim.stop()


def test_wrong_comm_key(db):
    sim = Simulator(comm_key=99).start()
    try:
        with pytest.raises(zkproto.ZKError):
            zkproto.ZKClient("127.0.0.1", sim.port, 1, timeout=3).connect()
    finally:
        sim.stop()


def _emp(db, no="1"):
    shift = db.one("SELECT id FROM shifts")["id"]
    db.save_employee({"emp_no": no, "name": "س", "department_id": None, "gender": "ذكر", "title": "",
                      "phone": "", "card_no": "", "hire_date": "", "privilege": 0, "password": "",
                      "shift_id": shift, "active": 1, "notes": ""})
    return db.employees()


def test_engine_statuses(db):
    emps = _emp(db)
    # 2026-12-06 الأحد (دوام 08:00-16:00، سماح 10 دقائق)
    sun, mon, tue, wed, fri = (date(2026, 12, 6), date(2026, 12, 7), date(2026, 12, 8),
                               date(2026, 12, 9), date(2026, 12, 11))
    db.add_punches([
        ("1", datetime(2026, 12, 6, 8, 5), 1, 0), ("1", datetime(2026, 12, 6, 17, 0), 1, 1),   # حاضر + إضافي 60
        ("1", datetime(2026, 12, 7, 8, 40), 1, 0), ("1", datetime(2026, 12, 7, 15, 30), 1, 1),  # متأخر + مبكر
        ("1", datetime(2026, 12, 8, 7, 50), 1, 0),                                              # بصمة ناقصة
        ("1", datetime(2026, 12, 11, 9, 0), 1, 0), ("1", datetime(2026, 12, 11, 12, 0), 1, 1),  # جمعة
    ])
    res = {r.day: r for r in Engine(db).compute(emps, sun, fri, today=date(2026, 12, 31))}
    assert res[sun].status == "present" and res[sun].overtime == 60 and res[sun].work == 535
    assert res[mon].status == "late_early" and res[mon].late == 40 and res[mon].early == 30
    assert res[tue].status == "missing"
    # في يوم البصمة نفسه وقبل انتهاء نافذة الخروج يظهر «داخل الدوام»
    live = Engine(db).compute(emps, tue, tue, now=datetime(2026, 12, 8, 13, 0))[0]
    assert live.status == "inwork"
    assert res[wed].status == "absent"
    assert res[fri].status == "offwork" and res[fri].overtime == 180
    s = summarize(list(res.values()))[0]
    assert (s.required_days, s.present, s.absent, s.late_count, s.missing) == (5, 3, 2, 1, 1)


def test_engine_holiday_leave_night_shift(db):
    emps = _emp(db)
    emp_id = emps[0]["id"]
    db.x("INSERT INTO holidays(name, start_date, end_date) VALUES ('عيد', '2026-12-06', '2026-12-06')")
    lt = db.one("SELECT id FROM leave_types")["id"]
    db.x("INSERT INTO leaves(employee_id, leave_type_id, start_date, end_date) VALUES (?, ?, '2026-12-07', '2026-12-07')",
         (emp_id, lt))
    tt = db.x("INSERT INTO timetables(name, start_time, end_time, late_grace, early_grace) "
              "VALUES ('ليلي', '22:00', '06:00', 5, 5)")
    sh = db.x("INSERT INTO shifts(name) VALUES ('ليلي')")
    db.set_shift_days(sh, {i: tt for i in range(7)})
    db.x("INSERT INTO employee_shifts(employee_id, shift_id, start_date, end_date) VALUES (?, ?, '2026-12-08', '2026-12-08')",
         (emp_id, sh))
    db.add_punches([("1", datetime(2026, 12, 8, 21, 55), 1, 0), ("1", datetime(2026, 12, 9, 6, 3), 1, 1)])
    res = {r.day: r for r in Engine(db).compute(db.employees(), date(2026, 12, 6), date(2026, 12, 8),
                                                 today=date(2026, 12, 31))}
    assert res[date(2026, 12, 6)].status == "holiday"
    assert res[date(2026, 12, 7)].status == "leave"
    night = res[date(2026, 12, 8)]
    assert night.status == "present" and night.work == 488


def test_import_file(db, tmp_path):
    f = tmp_path / "1_attlog.dat"
    f.write_text("  101\t2026-12-01 07:58:12\t1\t0\t1\t0\n  101\t2026-12-01 16:02:00\t1\t1\t1\t0\nbad line\n")
    assert services.import_file(db, f) == (2, 2)


def test_fit_cp1256_keeps_arabic():
    raw = zkproto.fit("موظف جديد بالعربي", 24, "cp1256")
    assert raw.decode("cp1256") == "موظف جديد بالعربي"
    assert zkproto.fit("أحمد", 3).decode() == "أ"
