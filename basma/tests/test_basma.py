"""Tests for the Basma Pro server and device bridge, using a fake ZKTeco terminal."""
import json
import os
import sys
import tempfile
import types
import unittest
import urllib.error
import urllib.request
from datetime import datetime
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
os.environ["HOME"] = tempfile.mkdtemp()  # keep test data out of the real profile


class FakeUser:
    def __init__(self, uid, name, user_id, privilege=0, password="", group_id="", card=0):
        self.uid, self.name, self.user_id = uid, name, user_id
        self.privilege, self.password, self.group_id, self.card = privilege, password, group_id, card


class FakeAtt:
    def __init__(self, user_id, ts, punch=0):
        self.user_id, self.timestamp, self.punch = user_id, ts, punch


class FakeConn:
    log: list = []

    def __init__(self, dev):
        self.dev = dev

    def disable_device(self): FakeConn.log.append("disable")
    def enable_device(self): FakeConn.log.append("enable")
    def disconnect(self): FakeConn.log.append("disconnect")
    def get_users(self): return list(self.dev["users"].values())
    def get_attendance(self): return self.dev["att"]
    def set_time(self, t): self.dev["time"] = t

    def set_user(self, uid, name, privilege=0, password="", group_id="", user_id="", card=0):
        self.dev["users"][user_id] = FakeUser(uid, name, user_id, privilege, password, group_id, card)


DEVICE = {
    "users": {"1001": FakeUser(1, "Ahmed", "1001"), "1002": FakeUser(2, "", "1002")},
    "att": [FakeAtt("1001", datetime(2026, 12, 7, 7, 55, 3)), FakeAtt("1001", datetime(2026, 12, 7, 16, 4, 0), 1),
            FakeAtt("1002", datetime(2026, 12, 7, 8, 21, 40))],
}


class FakeZK:
    reachable = True

    def __init__(self, ip, port=4370, timeout=60, password=0, force_udp=False, ommit_ping=False):
        self.password = password

    def connect(self):
        if not FakeZK.reachable or self.password != 0:
            raise OSError("timed out")
        return FakeConn(DEVICE)


sys.modules["zk"] = types.SimpleNamespace(ZK=FakeZK)

import app  # noqa: E402
import zk_bridge  # noqa: E402


class BridgeTests(unittest.TestCase):
    def setUp(self):
        FakeZK.reachable = True
        FakeConn.log.clear()

    def test_pull_returns_users_and_records(self):
        out = zk_bridge.pull("192.168.1.201")
        self.assertEqual([u["code"] for u in out["users"]], ["1001", "1002"])
        self.assertEqual(out["records"][0], {"code": "1001", "ts": "2026-12-07 07:55:03", "punch": 0})
        self.assertEqual(len(out["records"]), 3)
        self.assertEqual(FakeConn.log, ["disable", "enable", "disconnect"])  # device always re-enabled

    def test_device_reenabled_after_error(self):
        orig = FakeConn.get_attendance
        FakeConn.get_attendance = lambda self: (_ for _ in ()).throw(RuntimeError("broken read"))
        try:
            with self.assertRaises(RuntimeError):
                zk_bridge.pull("192.168.1.201")
        finally:
            FakeConn.get_attendance = orig
        self.assertEqual(FakeConn.log[-2:], ["enable", "disconnect"])

    def test_unreachable_and_wrong_password(self):
        FakeZK.reachable = False
        with self.assertRaises(zk_bridge.DeviceError):
            zk_bridge.pull("10.0.0.9")
        FakeZK.reachable = True
        with self.assertRaises(zk_bridge.DeviceError):
            zk_bridge.pull("192.168.1.201", password=1234)

    def test_fit_name_never_splits_arabic_letters(self):
        name = zk_bridge.fit_name("عبد الرحمن محمد جاسم الربيعي")
        self.assertLessEqual(len(name.encode("utf-8")), 24)
        self.assertTrue("عبد الرحمن محمد جاسم الربيعي".startswith(name))
        self.assertEqual(zk_bridge.fit_name("Ali"), "Ali")

    def test_push_users_updates_and_adds(self):
        n = zk_bridge.push_users("192.168.1.201", 4370, 0, [{"code": "1001", "name": "أحمد كاظم"},
                                                          {"code": "1003", "name": "زينب"}, {"code": ""}])
        self.assertEqual(n, 2)
        self.assertEqual(DEVICE["users"]["1001"].uid, 1)  # existing user keeps its slot
        self.assertEqual(DEVICE["users"]["1001"].name, "أحمد كاظم")
        self.assertEqual(DEVICE["users"]["1003"].uid, 3)


class ServerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.srv, cls.url = app.start_server()

    @classmethod
    def tearDownClass(cls):
        cls.srv.shutdown()

    def req(self, path, body=None, method="POST", headers=None):
        h = {"Content-Type": "application/json"}
        h.update(headers or {})
        data = body if isinstance(body, bytes) else json.dumps(body).encode() if body is not None else None
        r = urllib.request.Request(self.url + path, data=data, method=method, headers=h)
        try:
            with urllib.request.urlopen(r, timeout=5) as resp:
                return resp.status, json.loads(resp.read() or b"null")
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read() or b"null")

    def test_state_roundtrip_and_backup_dir(self):
        st = {"emps": [{"id": 1, "name": "اختبار"}], "punches": []}
        self.assertEqual(self.req("api/state", st, "PUT")[0], 200)
        self.assertEqual(self.req("api/state", None, "GET")[1], st)
        self.assertTrue((app.DATA / "backups").is_dir())

    def test_invalid_json_does_not_overwrite_data(self):
        self.req("api/state", {"emps": [], "punches": [], "keep": 1}, "PUT")
        self.assertEqual(self.req("api/state", b"{broken", "PUT")[0], 400)
        self.assertEqual(self.req("api/state", None, "GET")[1]["keep"], 1)

    def test_sync_endpoint(self):
        code, out = self.req("api/device/sync", {"ip": "192.168.1.201", "port": 4370})
        self.assertEqual(code, 200)
        self.assertEqual(len(out["records"]), 3)
        FakeZK.reachable = False
        code, out = self.req("api/device/sync", {"ip": "192.168.1.201"})
        FakeZK.reachable = True
        self.assertEqual(code, 502)
        self.assertIn("تعذّر الاتصال", out["error"])

    def test_other_websites_are_refused(self):
        evil = {"Origin": "https://evil.example"}
        self.assertEqual(self.req("api/device/users", {"ip": "1.2.3.4", "users": []}, headers=evil)[0], 403)
        self.assertEqual(self.req("api/state", {"emps": []}, "PUT", headers=evil)[0], 403)
        plain = {"Content-Type": "text/plain"}  # a "simple" cross-site request needs no preflight
        self.assertEqual(self.req("api/device/sync", {"ip": "1.2.3.4"}, headers=plain)[0], 403)
        self.assertEqual(self.req("api/state", None, "OPTIONS")[0], 403)
        own = {"Origin": self.url.rstrip("/")}
        self.assertEqual(self.req("api/device/sync", {"ip": "192.168.1.201"}, headers=own)[0], 200)

    def test_wrong_host_header_refused(self):
        self.assertEqual(self.req("api/state", None, "GET", headers={"Host": "attacker.example"})[0], 403)

    def test_static_files_cannot_escape_web_folder(self):
        r = urllib.request.Request(self.url + "../app.py")
        with self.assertRaises(urllib.error.HTTPError) as cm:
            urllib.request.urlopen(r, timeout=5)
        self.assertEqual(cm.exception.code, 404)


if __name__ == "__main__":
    unittest.main(verbosity=2)
