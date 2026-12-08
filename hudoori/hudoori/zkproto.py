"""عميل بروتوكول أجهزة البصمة المتوافقة مع ZK (المنفذ 4370 عبر TCP).

تنفيذ مستقل وخفيف بلغة بايثون فقط، يكفي لما يحتاجه برنامج الحضور:
الاتصال والمصادقة بمفتاح الاتصال، قراءة معلومات الجهاز، تنزيل المستخدمين
وسجلات الحضور، رفع/حذف المستخدمين، ضبط الوقت، ومسح السجلات.
"""
from __future__ import annotations

import socket
import struct
from dataclasses import dataclass
from datetime import datetime

USHRT_MAX = 65535
MAGIC1, MAGIC2 = 0x5050, 0x7D82

CMD_CONNECT = 1000
CMD_EXIT = 1001
CMD_ENABLEDEVICE = 1002
CMD_DISABLEDEVICE = 1003
CMD_RESTART = 1004
CMD_AUTH = 1102
CMD_GET_VERSION = 1100
CMD_OPTIONS_RRQ = 11
CMD_USER_WRQ = 8
CMD_USERTEMP_RRQ = 9
CMD_ATTLOG_RRQ = 13
CMD_CLEAR_ATTLOG = 15
CMD_DELETE_USER = 18
CMD_GET_FREE_SIZES = 50
CMD_GET_TIME = 201
CMD_SET_TIME = 202
CMD_REFRESHDATA = 1013
CMD_PREPARE_BUFFER = 1503
CMD_READ_BUFFER = 1504
CMD_FREE_DATA = 1502

CMD_PREPARE_DATA = 1500
CMD_DATA = 1501
CMD_ACK_OK = 2000
CMD_ACK_ERROR = 2001
CMD_ACK_DATA = 2002
CMD_ACK_UNAUTH = 2005

FCT_USER = 5
MAX_CHUNK = 0xFFC0


class ZKError(Exception):
    """خطأ في الاتصال أو في رد الجهاز."""


@dataclass
class DeviceUser:
    uid: int            # الرقم الداخلي في الجهاز
    user_id: str        # رقم الموظف (رقم التسجيل)
    name: str
    privilege: int = 0  # 0 مستخدم عادي، 14 مدير
    password: str = ""
    card: int = 0
    group_id: str = ""


@dataclass
class DevicePunch:
    user_id: str
    timestamp: datetime
    status: int = 0     # طريقة التحقق (بصمة/بطاقة/رمز...)
    punch: int = 0      # 0 دخول، 1 خروج، 4/5 إضافي...


# ------------------------------------------------------------------ helpers
def checksum(buf: bytes) -> int:
    total = 0
    n = len(buf)
    i = 0
    while n > 1:
        total += buf[i] | (buf[i + 1] << 8)
        if total > USHRT_MAX:
            total -= USHRT_MAX
        i += 2
        n -= 2
    if n:
        total += buf[-1]
    while total > USHRT_MAX:
        total -= USHRT_MAX
    total = ~total
    while total < 0:
        total += USHRT_MAX
    return total


def make_commkey(key: int, session_id: int, ticks: int = 50) -> bytes:
    key = int(key)
    k = 0
    for i in range(32):
        k = (k << 1 | 1) if key & (1 << i) else (k << 1)
    k = (k + int(session_id)) & 0xFFFFFFFF
    b = struct.pack("<I", k)
    b = bytes([b[0] ^ ord("Z"), b[1] ^ ord("K"), b[2] ^ ord("S"), b[3] ^ ord("O")])
    h0, h1 = struct.unpack("<HH", b)
    b = struct.pack("<HH", h1, h0)
    t = 0xFF & ticks
    return bytes([b[0] ^ t, b[1] ^ t, t, b[3] ^ t])


def decode_time(raw: bytes) -> datetime:
    t = struct.unpack("<I", raw)[0]
    second = t % 60; t //= 60
    minute = t % 60; t //= 60
    hour = t % 24; t //= 24
    day = t % 31 + 1; t //= 31
    month = t % 12 + 1; t //= 12
    year = t + 2000
    return datetime(year, month, day, hour, minute, second)


def encode_time(dt: datetime) -> int:
    return (((dt.year % 100) * 12 * 31 + (dt.month - 1) * 31 + dt.day - 1)
            * (24 * 60 * 60) + (dt.hour * 60 + dt.minute) * 60 + dt.second)


def fit(text: str, size: int, encoding: str = "utf-8") -> bytes:
    """ترميز نص وقصه ليتسع في حقل بحجم ثابت دون كسر حرف عربي."""
    raw = text.encode(encoding, errors="replace")
    while len(raw) > size:
        text = text[:-1]
        raw = text.encode(encoding, errors="replace")
    return raw


def _cstr(raw: bytes) -> str:
    raw = raw.split(b"\x00", 1)[0]
    for enc in ("utf-8", "cp1256", "latin-1"):
        try:
            return raw.decode(enc).strip()
        except UnicodeDecodeError:
            continue
    return ""


def build_packet(command: int, session_id: int, reply_id: int, data: bytes = b"") -> bytes:
    raw = struct.pack("<4H", command, 0, session_id, reply_id) + data
    chk = checksum(raw)
    body = struct.pack("<4H", command, chk, session_id, reply_id) + data
    return struct.pack("<HHI", MAGIC1, MAGIC2, len(body)) + body


# ------------------------------------------------------------------ client
class ZKClient:
    def __init__(self, ip: str, port: int = 4370, password: int = 0, timeout: float = 10.0,
                 encoding: str = "utf-8"):
        self.ip = ip
        self.encoding = encoding
        self.port = int(port)
        self.password = int(password or 0)
        self.timeout = timeout
        self.sock: socket.socket | None = None
        self.session_id = 0
        self.reply_id = USHRT_MAX - 1
        self.user_packet_size = 28
        self.users_count = 0
        self.records_count = 0

    # -- low level
    def _recv_exact(self, n: int) -> bytes:
        buf = bytearray()
        while len(buf) < n:
            chunk = self.sock.recv(n - len(buf))
            if not chunk:
                raise ZKError("انقطع الاتصال بالجهاز")
            buf.extend(chunk)
        return bytes(buf)

    def _recv_packet(self) -> tuple[int, int, int, bytes]:
        top = self._recv_exact(8)
        m1, m2, length = struct.unpack("<HHI", top)
        if m1 != MAGIC1 or m2 != MAGIC2:
            raise ZKError("رد غير صالح من الجهاز")
        body = self._recv_exact(length)
        code, _chk, session, reply = struct.unpack("<4H", body[:8])
        return code, session, reply, body[8:]

    def _send(self, command: int, data: bytes = b"") -> tuple[int, bytes]:
        if self.sock is None:
            raise ZKError("الجهاز غير متصل")
        self.reply_id = (self.reply_id + 1) % USHRT_MAX
        self.sock.sendall(build_packet(command, self.session_id, self.reply_id, data))
        code, session, reply, payload = self._recv_packet()
        if command == CMD_CONNECT:
            self.session_id = session
        return code, payload

    def _ok(self, command: int, data: bytes = b"") -> bytes:
        code, payload = self._send(command, data)
        if code not in (CMD_ACK_OK, CMD_ACK_DATA, CMD_DATA, CMD_PREPARE_DATA):
            raise ZKError(f"رفض الجهاز الأمر {command} (رمز {code})")
        return payload

    # -- session
    def connect(self) -> "ZKClient":
        try:
            self.sock = socket.create_connection((self.ip, self.port), timeout=self.timeout)
            self.sock.settimeout(self.timeout)
        except OSError as exc:
            self.sock = None
            raise ZKError(f"تعذر الاتصال بالجهاز {self.ip}:{self.port} — {exc}") from exc
        self.session_id = 0
        self.reply_id = USHRT_MAX - 1
        code, _ = self._send(CMD_CONNECT)
        if code == CMD_ACK_UNAUTH:
            code, _ = self._send(CMD_AUTH, make_commkey(self.password, self.session_id))
        if code != CMD_ACK_OK:
            self.close()
            raise ZKError("فشلت المصادقة — تحقق من مفتاح الاتصال (Comm Key)")
        return self

    def close(self) -> None:
        if self.sock is not None:
            try:
                self._send(CMD_EXIT)
            except Exception:
                pass
            try:
                self.sock.close()
            finally:
                self.sock = None

    def __enter__(self):
        return self.connect()

    def __exit__(self, *exc):
        self.close()

    # -- info
    def get_option(self, name: str) -> str:
        payload = self._ok(CMD_OPTIONS_RRQ, name.encode() + b"\x00")
        text = _cstr(payload)
        return text.split("=", 1)[-1] if "=" in text else text

    def get_firmware(self) -> str:
        return _cstr(self._ok(CMD_GET_VERSION))

    def read_sizes(self) -> None:
        payload = self._ok(CMD_GET_FREE_SIZES)
        if len(payload) >= 80:
            fields = struct.unpack("<20i", payload[:80])
            self.users_count = fields[4]
            self.records_count = fields[8]

    def get_info(self) -> dict:
        self.read_sizes()
        info = {"users": self.users_count, "records": self.records_count}
        for key, opt in (("serial", "~SerialNumber"), ("name", "~DeviceName"),
                         ("platform", "~Platform")):
            try:
                info[key] = self.get_option(opt)
            except ZKError:
                info[key] = ""
        try:
            info["firmware"] = self.get_firmware()
        except ZKError:
            info["firmware"] = ""
        try:
            info["time"] = self.get_time()
        except ZKError:
            info["time"] = None
        return info

    def get_time(self) -> datetime:
        return decode_time(self._ok(CMD_GET_TIME)[:4])

    def set_time(self, dt: datetime) -> None:
        self._ok(CMD_SET_TIME, struct.pack("<I", encode_time(dt)))

    def disable(self) -> None:
        self._ok(CMD_DISABLEDEVICE)

    def enable(self) -> None:
        self._ok(CMD_ENABLEDEVICE)

    def restart(self) -> None:
        self._ok(CMD_RESTART)
        self.sock.close()
        self.sock = None

    # -- buffered reading
    def _read_chunk(self, start: int, size: int) -> bytes:
        code, payload = self._send(CMD_READ_BUFFER, struct.pack("<ii", start, size))
        if code == CMD_DATA:
            return payload
        if code != CMD_PREPARE_DATA:
            raise ZKError("فشل قراءة البيانات من الجهاز")
        total = struct.unpack("<I", payload[:4])[0]
        data = bytearray()
        while len(data) < total:
            c, _s, _r, p = self._recv_packet()
            if c == CMD_DATA:
                data.extend(p)
            elif c == CMD_ACK_OK:
                break
            else:
                raise ZKError("رد غير متوقع أثناء نقل البيانات")
        else:
            try:
                self._recv_packet()  # ACK_OK الختامي
            except (socket.timeout, ZKError):
                pass
        return bytes(data)

    def _read_with_buffer(self, command: int, fct: int = 0, ext: int = 0) -> bytes:
        code, payload = self._send(CMD_PREPARE_BUFFER, struct.pack("<bhii", 1, command, fct, ext))
        if code == CMD_DATA:
            return payload
        if code not in (CMD_ACK_OK, CMD_PREPARE_DATA) or len(payload) < 5:
            raise ZKError("الجهاز لم يجهز البيانات")
        size = struct.unpack("<I", payload[1:5])[0]
        parts = []
        start = 0
        while start < size:
            n = min(MAX_CHUNK, size - start)
            parts.append(self._read_chunk(start, n))
            start += n
        try:
            self._send(CMD_FREE_DATA)
        except ZKError:
            pass
        return b"".join(parts)

    # -- users
    def get_users(self) -> list[DeviceUser]:
        self.read_sizes()
        data = self._read_with_buffer(CMD_USERTEMP_RRQ, FCT_USER)
        if len(data) <= 4:
            return []
        total = struct.unpack("<I", data[:4])[0]
        body = data[4:4 + total]
        if self.users_count:
            self.user_packet_size = total // self.users_count
        elif total % 72 == 0:
            self.user_packet_size = 72
        users: list[DeviceUser] = []
        size = self.user_packet_size
        if size not in (28, 72):
            size = 72 if total % 72 == 0 else 28
            self.user_packet_size = size
        for off in range(0, len(body) - size + 1, size):
            rec = body[off:off + size]
            if size == 28:
                uid, priv, pwd, name, card, group, _tz, user_id = struct.unpack("<HB5s8sIxBhI", rec)
                users.append(DeviceUser(uid, str(user_id), _cstr(name) or f"NN-{user_id}",
                                        priv, _cstr(pwd), card, str(group)))
            else:
                uid, priv, pwd, name, card, group, user_id = struct.unpack("<HB8s24sIx7sx24s", rec)
                uid_s = _cstr(user_id)
                users.append(DeviceUser(uid, uid_s, _cstr(name) or f"NN-{uid_s}",
                                        priv, _cstr(pwd), card, _cstr(group)))
        return users

    def set_user(self, user: DeviceUser) -> None:
        if self.user_packet_size == 28:
            data = struct.pack("<HB5s8sIxBHI", user.uid, user.privilege,
                               user.password.encode()[:5], fit(user.name, 8, self.encoding), user.card,
                               int(user.group_id or 0), 0, int(user.user_id))
        else:
            data = struct.pack("<HB8s24sIx7sx24s", user.uid, user.privilege,
                               user.password.encode()[:8], fit(user.name, 24, self.encoding), user.card,
                               (user.group_id or "1").encode()[:7], user.user_id.encode()[:24])
        self._ok(CMD_USER_WRQ, data)
        self.refresh()

    def delete_user(self, uid: int) -> None:
        self._ok(CMD_DELETE_USER, struct.pack("<h", uid))
        self.refresh()

    def refresh(self) -> None:
        self._ok(CMD_REFRESHDATA)

    # -- attendance
    def get_attendance(self) -> list[DevicePunch]:
        self.read_sizes()
        users = {}
        data = self._read_with_buffer(CMD_ATTLOG_RRQ)
        if len(data) <= 4:
            return []
        total = struct.unpack("<I", data[:4])[0]
        body = data[4:4 + total]
        rec_size = total // self.records_count if self.records_count else 40
        if rec_size not in (8, 16, 40):
            rec_size = 40 if total % 40 == 0 else (16 if total % 16 == 0 else 8)
        if rec_size == 8:
            users = {u.uid: u.user_id for u in self.get_users()}
        out: list[DevicePunch] = []
        for off in range(0, len(body) - rec_size + 1, rec_size):
            rec = body[off:off + rec_size]
            try:
                if rec_size == 8:
                    uid, status, ts, punch = struct.unpack("<HB4sB", rec)
                    uid_s = users.get(uid, str(uid))
                elif rec_size == 16:
                    uid_i, ts, status, punch, _r, _w = struct.unpack("<I4sBB2sI", rec)
                    uid_s = str(uid_i)
                else:
                    _uid, uid_b, status, ts, punch, _sp = struct.unpack("<H24sB4sB8s", rec)
                    uid_s = _cstr(uid_b)
                out.append(DevicePunch(uid_s, decode_time(ts), status, punch))
            except (ValueError, struct.error):
                continue
        return out

    def clear_attendance(self) -> None:
        self._ok(CMD_CLEAR_ATTLOG)
