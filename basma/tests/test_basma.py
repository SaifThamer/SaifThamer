"""Tests for the Basma Pro server and device bridge, using a fake ZKTeco terminal."""
import json
import os
import sys
import tempfile
import time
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
    def get_serialnumber(self): return "BOCK201460123"
    def get_device_name(self): return "MB360"
    def get_platform(self): return "ZMM220_TFT"
    def get_firmware_version(self): return "Ver 6.60 Apr 28 2020"
    def get_mac(self): return "00:17:61:12:34:56"
    def get_time(self): return datetime.now()
    def get_network_params(self): return {"ip": "192.168.1.201", "mask": "255.255.255.0", "gateway": "192.168.1.1"}

    def read_sizes(self):
        self.users, self.fingers, self.records = len(self.dev["users"]), 4, len(self.dev["att"])

    def set_user(self, uid, name, privilege=0, password="", group_id="", user_id="", card=0):
        self.dev["users"][user_id] = FakeUser(uid, name, user_id, privilege, password, group_id, card)


DEVICE = {
    "users": {"1001": FakeUser(1, "Ahmed", "1001"), "1002": FakeUser(2, "", "1002")},
    "att": [FakeAtt("1001", datetime(2026, 12, 7, 7, 55, 3)), FakeAtt("1001", datetime(2026, 12, 7, 16, 4, 0), 1),
            FakeAtt("1002", datetime(2026, 12, 7, 8, 21, 40))],
}


class FakeZK:
    reachable = True
    comm_key = 0

    def __init__(self, ip, port=4370, timeout=60, password=0, force_udp=False, ommit_ping=False):
        self.password = password

    def connect(self):
        if not FakeZK.reachable:
            raise OSError("timed out")
        if self.password != FakeZK.comm_key:
            raise Exception("Unauthenticated")  # what pyzk raises for a wrong Comm Key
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
        with self.assertRaises(zk_bridge.AuthError):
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


class FakeTerminal:
    """A listener that answers CMD_CONNECT the way a ZKTeco terminal does, over TCP or UDP."""

    def __init__(self, udp=False, code=zk_bridge.ACK_OK):
        import socket
        import threading
        self.udp, self.code, self.seen = udp, code, []
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM if udp else socket.SOCK_STREAM)
        self.sock.bind(("127.0.0.1", 0))
        self.port = self.sock.getsockname()[1]
        if not udp:
            self.sock.listen(5)
        threading.Thread(target=self.serve, daemon=True).start()

    def reply(self, req: bytes) -> bytes:
        import struct
        cmd, chk, _session, _reply = struct.unpack("<4H", req[:8])
        self.seen.append((cmd, chk == zk_bridge._checksum(struct.pack("<4H", cmd, 0, _session, 65534) + req[8:])))
        return zk_bridge._packet(self.code, 4242)

    def serve(self):
        while True:
            try:
                if self.udp:
                    data, addr = self.sock.recvfrom(1024)
                    if struct_cmd(data) == zk_bridge.CMD_CONNECT:
                        self.sock.sendto(self.reply(data), addr)
                    else:
                        self.reply(data)
                else:
                    c, _ = self.sock.accept()
                    with c:
                        while True:
                            data = c.recv(1024)
                            if not data:
                                break
                            if data[:4] != b"\x50\x50\x82\x7d":  # real terminals drop anything else
                                continue
                            out = self.reply(data[8:])
                            if struct_cmd(data[8:]) == zk_bridge.CMD_CONNECT:
                                c.sendall(zk_bridge._tcp_wrap(out))
            except OSError:
                return

    def close(self):
        self.sock.close()


def struct_cmd(pkt: bytes) -> int:
    import struct
    return struct.unpack("<H", pkt[:2])[0]


class DiscoveryTests(unittest.TestCase):
    def setUp(self):
        FakeZK.reachable, FakeZK.comm_key = True, 0

    def test_tcp_probe_finds_terminal_and_closes_session(self):
        t = FakeTerminal()
        try:
            r = zk_bridge._probe_tcp("127.0.0.1", t.port, 1.0)
            self.assertEqual(r, {"ip": "127.0.0.1", "port": t.port, "protocol": "TCP", "needs_password": False})
            time.sleep(0.2)
            self.assertEqual([c for c, _ in t.seen], [zk_bridge.CMD_CONNECT, zk_bridge.CMD_EXIT])
            self.assertTrue(all(ok for _, ok in t.seen))  # the terminal accepts our checksums
        finally:
            t.close()

    def test_udp_probe_and_password_flag(self):
        t = FakeTerminal(udp=True, code=zk_bridge.ACK_UNAUTH)
        try:
            found = zk_bridge._probe_udp(["127.0.0.1"], t.port, wait=0.8)
            self.assertTrue(found["127.0.0.1"]["needs_password"])
            self.assertEqual(found["127.0.0.1"]["protocol"], "UDP")
        finally:
            t.close()

    def test_packets_match_pyzk_sdk_bytes(self):
        # Reference bytes produced by pyzk 0.9 for CMD_CONNECT (session 0) and its TCP top header.
        self.assertEqual(zk_bridge._packet(zk_bridge.CMD_CONNECT).hex(), "e80317fc00000000")
        self.assertEqual(zk_bridge._tcp_wrap(b"12345678")[:8].hex(), "5050827d08000000")

    def test_closed_port_and_other_services_are_ignored(self):
        import socket
        srv = socket.socket()
        srv.bind(("127.0.0.1", 0))
        srv.listen(1)
        port = srv.getsockname()[1]
        srv.close()
        self.assertIsNone(zk_bridge._probe_tcp("127.0.0.1", port, 0.5))
        self.assertIsNone(zk_bridge.parse_reply(b"HTTP/1.1 400 Bad Request\r\n\r\n", tcp=True))

    def test_scan_end_to_end_reads_details(self):
        t = FakeTerminal()
        try:
            out = zk_bridge.scan(["127.0.0.1/32"], port=t.port, timeout=0.5)
        finally:
            t.close()
        self.assertEqual(out["networks"], ["127.0.0.1/32"])
        d = out["devices"][0]
        self.assertEqual((d["ip"], d["port"], d["serial"], d["model"]), ("127.0.0.1", t.port, "BOCK201460123", "ZMM220_TFT"))
        self.assertEqual((d["users"], d["records"]), (len(DEVICE["users"]), len(DEVICE["att"])))
        self.assertLess(abs(d["clock_drift_sec"]), 5)

    def test_device_info_needs_comm_key(self):
        FakeZK.comm_key = 1234
        with self.assertRaises(zk_bridge.AuthError):
            zk_bridge.device_info("192.168.1.201")
        self.assertEqual(zk_bridge.device_info("192.168.1.201", password=1234)["serial"], "BOCK201460123")

    def test_local_networks_are_private_24s(self):
        for n in zk_bridge.local_networks():
            self.assertTrue(n.is_private)
            self.assertEqual(n.prefixlen, 24)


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

    def test_scan_and_info_endpoints(self):
        FakeZK.comm_key = 99
        code, out = self.req("api/device/info", {"ip": "192.168.1.201"})
        self.assertEqual((code, out.get("auth")), (401, True))
        code, out = self.req("api/device/info", {"ip": "192.168.1.201", "password": 99})
        FakeZK.comm_key = 0
        self.assertEqual((code, out["mac"]), (200, "00:17:61:12:34:56"))
        code, out = self.req("api/device/scan", {"networks": ["not-a-network"]})
        self.assertEqual(code, 400)

    def test_wrong_host_header_refused(self):
        self.assertEqual(self.req("api/state", None, "GET", headers={"Host": "attacker.example"})[0], 403)

    def test_static_files_cannot_escape_web_folder(self):
        r = urllib.request.Request(self.url + "../app.py")
        with self.assertRaises(urllib.error.HTTPError) as cm:
            urllib.request.urlopen(r, timeout=5)
        self.assertEqual(cm.exception.code, 404)


if __name__ == "__main__":
    unittest.main(verbosity=2)
