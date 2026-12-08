"""جهاز بصمة تجريبي (محاكاة) يتكلم بروتوكول ZK نفسه على TCP.

يُستخدم في الاختبارات وفي «وضع التجربة» داخل البرنامج لتجربة كل العمليات
دون جهاز حقيقي.
"""
from __future__ import annotations

import random
import socket
import socketserver
import struct
import threading
from datetime import datetime, timedelta

from . import zkproto as z


class SimDevice:
    def __init__(self, comm_key: int = 0, seed_demo: bool = True):
        self.comm_key = comm_key
        self.users: dict[int, z.DeviceUser] = {}
        self.logs: list[z.DevicePunch] = []
        self.offset = timedelta(0)
        self.serial = "SIM" + "".join(random.choice("0123456789") for _ in range(9))
        self.lock = threading.Lock()
        if seed_demo:
            self._seed()

    def _seed(self) -> None:
        names = ["أحمد علي", "سارة محمد", "حسين كاظم", "زينب عباس", "علي حسن", "مريم جاسم",
                 "محمد عبدالله", "نور الهدى", "يوسف إبراهيم", "فاطمة كريم"]
        for i, n in enumerate(names, start=1):
            self.users[i] = z.DeviceUser(i, str(100 + i), n, 0, "", 0, "1")
        rnd = random.Random(7)
        today = datetime.now().replace(hour=0, minute=0, second=0, microsecond=0)
        for back in range(30, -1, -1):
            day = today - timedelta(days=back)
            if day.weekday() in (4, 5):          # الجمعة والسبت
                continue
            for u in self.users.values():
                if rnd.random() < 0.08:          # غياب
                    continue
                cin = day + timedelta(hours=7, minutes=rnd.randint(35, 75), seconds=rnd.randint(0, 59))
                self.logs.append(z.DevicePunch(u.user_id, cin, 1, 0))
                if back == 0 or rnd.random() < 0.03:  # نسي بصمة الخروج
                    continue
                cout = day + timedelta(hours=15, minutes=rnd.randint(40, 110), seconds=rnd.randint(0, 59))
                self.logs.append(z.DevicePunch(u.user_id, cout, 1, 1))

    # -------------------------------------------------- data buffers
    def users_buffer(self) -> bytes:
        body = b"".join(
            struct.pack("<HB8s24sIx7sx24s", u.uid, u.privilege, u.password.encode()[:8],
                        u.name.encode("utf-8")[:24], u.card, u.group_id.encode()[:7],
                        u.user_id.encode()[:24])
            for u in sorted(self.users.values(), key=lambda u: u.uid))
        return struct.pack("<I", len(body)) + body

    def att_buffer(self) -> bytes:
        uid_of = {u.user_id: u.uid for u in self.users.values()}
        body = b"".join(
            struct.pack("<H24sB4sB8s", uid_of.get(p.user_id, 0), p.user_id.encode()[:24], p.status,
                        struct.pack("<I", z.encode_time(p.timestamp)), p.punch, b"")
            for p in self.logs)
        return struct.pack("<I", len(body)) + body


class _Handler(socketserver.BaseRequestHandler):
    def setup(self):
        self.dev: SimDevice = self.server.device
        self.session = random.randint(1, 60000)
        self.authed = self.dev.comm_key == 0
        self.buffer = b""

    def _reply(self, code: int, reply_id: int, payload: bytes = b"") -> None:
        self.request.sendall(z.build_packet(code, self.session, reply_id, payload))

    def _recv_exact(self, n: int) -> bytes | None:
        buf = b""
        while len(buf) < n:
            chunk = self.request.recv(n - len(buf))
            if not chunk:
                return None
            buf += chunk
        return buf

    def handle(self):
        dev = self.dev
        while True:
            top = self._recv_exact(8)
            if not top:
                return
            _m1, _m2, length = struct.unpack("<HHI", top)
            body = self._recv_exact(length)
            if body is None:
                return
            cmd, _chk, _sess, rid = struct.unpack("<4H", body[:8])
            data = body[8:]
            ok = lambda payload=b"": self._reply(z.CMD_ACK_OK, rid, payload)  # noqa: E731
            if cmd == z.CMD_CONNECT:
                self._reply(z.CMD_ACK_OK if self.authed else z.CMD_ACK_UNAUTH, rid)
                continue
            if cmd == z.CMD_AUTH:
                self.authed = data == z.make_commkey(dev.comm_key, self.session)
                self._reply(z.CMD_ACK_OK if self.authed else z.CMD_ACK_UNAUTH, rid)
                continue
            if not self.authed:
                self._reply(z.CMD_ACK_UNAUTH, rid)
                continue
            with dev.lock:
                if cmd == z.CMD_EXIT:
                    ok()
                    return
                if cmd in (z.CMD_ENABLEDEVICE, z.CMD_DISABLEDEVICE, z.CMD_REFRESHDATA, z.CMD_FREE_DATA):
                    ok()
                elif cmd == z.CMD_GET_VERSION:
                    ok(b"Ver 6.60 Sim 2026\x00")
                elif cmd == z.CMD_OPTIONS_RRQ:
                    key = data.split(b"\x00")[0].decode()
                    val = {"~SerialNumber": dev.serial, "~DeviceName": "Hudoori Simulator",
                           "~Platform": "SIM_TFT"}.get(key, "")
                    ok(f"{key}={val}\x00".encode())
                elif cmd == z.CMD_GET_FREE_SIZES:
                    fields = [0] * 20
                    fields[4], fields[8] = len(dev.users), len(dev.logs)
                    ok(struct.pack("<20i", *fields) + b"\x00" * 12)
                elif cmd == z.CMD_GET_TIME:
                    ok(struct.pack("<I", z.encode_time(datetime.now() + dev.offset)))
                elif cmd == z.CMD_SET_TIME:
                    dev.offset = z.decode_time(data[:4]) - datetime.now().replace(microsecond=0)
                    ok()
                elif cmd == z.CMD_CLEAR_ATTLOG:
                    dev.logs.clear()
                    ok()
                elif cmd == z.CMD_DELETE_USER:
                    dev.users.pop(struct.unpack("<h", data[:2])[0], None)
                    ok()
                elif cmd == z.CMD_USER_WRQ:
                    uid, priv, pwd, name, card, group, user_id = struct.unpack("<HB8s24sIx7sx24s", data[:72])
                    dev.users[uid] = z.DeviceUser(uid, z._cstr(user_id), z._cstr(name), priv,
                                                  z._cstr(pwd), card, z._cstr(group))
                    ok()
                elif cmd == z.CMD_PREPARE_BUFFER:
                    _one, command, _fct, _ext = struct.unpack("<bhii", data[:11])
                    self.buffer = dev.users_buffer() if command == z.CMD_USERTEMP_RRQ else dev.att_buffer()
                    ok(b"\x00" + struct.pack("<I", len(self.buffer)) + b"\x00" * 4)
                elif cmd == z.CMD_READ_BUFFER:
                    start, size = struct.unpack("<ii", data[:8])
                    chunk = self.buffer[start:start + size]
                    self._reply(z.CMD_PREPARE_DATA, rid, struct.pack("<I", len(chunk)))
                    for off in range(0, len(chunk), 1024):
                        self._reply(z.CMD_DATA, rid, chunk[off:off + 1024])
                    ok()
                else:
                    self._reply(z.CMD_ACK_ERROR, rid)


class _Server(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True


class Simulator:
    """تشغيل جهاز تجريبي على المضيف المحلي."""

    def __init__(self, port: int = 0, comm_key: int = 0, seed_demo: bool = True):
        self.device = SimDevice(comm_key, seed_demo)
        self.server = _Server(("127.0.0.1", port), _Handler)
        self.server.device = self.device
        self.port = self.server.server_address[1]
        self.thread = threading.Thread(target=self.server.serve_forever, daemon=True)

    def start(self) -> "Simulator":
        self.thread.start()
        return self

    def stop(self) -> None:
        self.server.shutdown()
        self.server.server_close()


def port_free(port: int) -> bool:
    with socket.socket() as s:
        return s.connect_ex(("127.0.0.1", port)) != 0
