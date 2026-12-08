"""Talk to ZKTeco terminals (MB360, K40, F18, iClock, …) over TCP/UDP 4370 via pyzk."""
from __future__ import annotations

import ipaddress
import socket
import struct
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
from datetime import datetime

DEFAULT_PORT = 4370
CMD_CONNECT, CMD_EXIT, ACK_OK, ACK_UNAUTH = 1000, 1001, 2000, 2005
USHRT_MAX = 65535


class DeviceError(Exception):
    pass


class AuthError(DeviceError):
    pass


def _is_auth_error(e: Exception) -> bool:
    return "unauth" in str(e).lower()


def _open(ip: str, port: int, password: int, timeout: int = 10):
    """Connect over TCP, then UDP for older firmware. Raises AuthError for a wrong Comm Key.

    Text is carried as latin-1 so every byte of a name survives the trip: terminals
    store names as UTF-8 or as Windows Arabic (cp1256) depending on firmware and on
    the software that enrolled them, and pyzk's own UTF-8 decoding silently drops
    the second kind. decode_name / encode_name pick the right one.
    """
    try:
        from zk import ZK  # type: ignore
    except ImportError as e:
        raise DeviceError("مكتبة pyzk غير مثبتة") from e
    first: Exception | None = None
    for udp in (False, True):
        try:
            return ZK(ip, port=port, timeout=timeout, password=password, force_udp=udp, ommit_ping=True,
                      encoding="latin-1").connect()
        except Exception as e:  # noqa: BLE001
            if _is_auth_error(e):
                raise AuthError(f"الجهاز {ip} يطلب كلمة سر اتصال (Comm Key) صحيحة") from e
            first = first or e
    raise DeviceError(f"تعذّر الاتصال بالجهاز {ip}:{port} — تأكد أنه يعمل وعلى نفس الشبكة ({first})")


@contextmanager
def _conn(ip: str, port: int, password: int):
    conn = _open(ip, port, password)
    try:
        conn.disable_device()
        yield conn
    finally:
        try:
            conn.enable_device()
        finally:
            conn.disconnect()


NAME_ENCODINGS = ("utf-8", "cp1256")


def _utf8(raw: bytes) -> str | None:
    """Strict UTF-8, tolerating only a letter the terminal cut in half at the end of the field."""
    try:
        return raw.decode("utf-8")
    except UnicodeDecodeError as e:
        if e.reason == "unexpected end of data" or e.start >= len(raw) - 3:
            try:
                return raw[:e.start].decode("utf-8")
            except UnicodeDecodeError:
                return None
        return None


def decode_name(wire: str, code: str = "") -> tuple[str, str | None]:
    """Turn a name read over the wire (latin-1) into text. Returns (name, encoding or None for plain ASCII)."""
    raw = (wire or "").encode("latin-1", errors="ignore").split(b"\x00")[0].strip()
    if not raw or raw.decode("latin-1") in (f"NN-{code}", "NN-"):  # pyzk's placeholder for "no name"
        return "", None
    if raw.isascii():
        return raw.decode("ascii").strip(), None
    text = _utf8(raw)
    if text is not None:
        return text.strip(), "utf-8"
    return raw.decode("cp1256", errors="ignore").strip(), "cp1256"


def name_encoding(found: list[str | None]) -> str:
    """The device's encoding for names: cp1256 if any stored name uses it, else UTF-8."""
    return "cp1256" if "cp1256" in found else "utf-8"


def fit_name(name: str, limit: int = 24, encoding: str = "utf-8") -> str:
    """Trim a name to the terminal's name field without cutting a letter in half."""
    return name.strip().encode(encoding, errors="ignore")[:limit].decode(encoding, errors="ignore").strip()


def encode_name(name: str, encoding: str, limit: int = 24) -> str:
    """A name ready for the wire: encoded for the device, then carried as latin-1."""
    return fit_name(name, limit, encoding).encode(encoding, errors="ignore").decode("latin-1")


def _name_limit(c) -> int:
    return 8 if getattr(c, "user_packet_size", 72) == 28 else 24  # old ZK6 firmware keeps 8 bytes


def _read_users(c) -> tuple[list[dict], str]:
    users, found = [], []
    for u in c.get_users():
        code = str(u.user_id).strip()
        name, enc = decode_name(u.name, code)
        found.append(enc)
        users.append({"code": code, "name": name, "uid": u.uid, "obj": u})
    return users, name_encoding(found)


def pull(ip: str, port: int = 4370, password: int = 0) -> dict:
    with _conn(ip, port, password) as c:
        users, enc = _read_users(c)
        recs = [{"code": str(a.user_id).strip(), "ts": a.timestamp.strftime("%Y-%m-%d %H:%M:%S"), "punch": a.punch}
                for a in c.get_attendance()]
    return {"users": [{"code": u["code"], "name": u["name"]} for u in users], "records": recs,
            "name_encoding": enc, "unnamed": sum(1 for u in users if not u["name"])}


def set_time(ip: str, port: int = 4370, password: int = 0) -> None:
    with _conn(ip, port, password) as c:
        c.set_time(datetime.now())


def push_users(ip: str, port: int, password: int, users: list[dict]) -> int:
    """Create or rename users on the terminal. Fingerprints are left untouched."""
    with _conn(ip, port, password) as c:
        found, enc = _read_users(c)
        existing = {u["code"]: u["obj"] for u in found}
        limit = _name_limit(c)
        next_uid = max([u.uid for u in existing.values()] or [0]) + 1
        n = 0
        for u in users:
            code = str(u.get("code") or "").strip()
            if not code:
                continue
            name = encode_name(str(u.get("name") or ""), enc, limit)
            if code in existing:
                old = existing[code]
                c.set_user(uid=old.uid, name=name, privilege=old.privilege, password=old.password,
                           group_id=old.group_id, user_id=code, card=old.card)
            else:
                c.set_user(uid=next_uid, name=name, privilege=0, password="", group_id="", user_id=code)
                next_uid += 1
            n += 1
    return n


# ---------------------------------------------------------------- discovery

def _checksum(buf: bytes) -> int:
    """ZKTeco packet checksum (16-bit one's-complement style, as in the vendor SDK)."""
    total, n = 0, len(buf)
    for i in range(0, n - 1, 2):
        total += buf[i] | (buf[i + 1] << 8)
        if total > USHRT_MAX:
            total -= USHRT_MAX
    if n % 2:
        total += buf[-1]
    while total > USHRT_MAX:
        total -= USHRT_MAX
    total = ~total
    while total < 0:
        total += USHRT_MAX
    return total & 0xFFFF


def _packet(command: int, session: int = 0, data: bytes = b"") -> bytes:
    reply = USHRT_MAX - 1  # the SDK checksums the pre-increment id, then sends it wrapped to 0
    chk = _checksum(struct.pack("<4H", command, 0, session, reply) + data)
    return struct.pack("<4H", command, chk, session, 0) + data


def _tcp_wrap(pkt: bytes) -> bytes:
    return struct.pack("<HHI", 0x5050, 0x7D82, len(pkt)) + pkt  # bytes 50 50 82 7D, as the SDK sends


def parse_reply(raw: bytes, tcp: bool) -> tuple[int, int] | None:
    """Return (reply code, session id) if raw looks like a ZK reply."""
    if tcp:
        if len(raw) < 16 or raw[:4] != b"\x50\x50\x82\x7d":
            return None
        raw = raw[8:]
    if len(raw) < 8:
        return None
    code, _chk, session, _rep = struct.unpack("<4H", raw[:8])
    return (code, session) if code in (ACK_OK, ACK_UNAUTH) else None


def local_networks() -> list[ipaddress.IPv4Network]:
    """The /24 networks of this computer's private IPv4 addresses."""
    ips: set[str] = set()
    try:
        for info in socket.getaddrinfo(socket.gethostname(), None, socket.AF_INET):
            ips.add(info[4][0])
    except OSError:
        pass
    for probe in ("10.255.255.255", "192.168.255.255", "172.31.255.255"):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
            try:  # no packet is sent: this only asks the OS which interface would be used
                s.connect((probe, 1))
                ips.add(s.getsockname()[0])
            except OSError:
                pass
    nets = []
    for ip in sorted(ips):
        addr = ipaddress.IPv4Address(ip)
        if addr.is_private and not addr.is_loopback and not addr.is_link_local:
            net = ipaddress.IPv4Network(f"{ip}/24", strict=False)
            if net not in nets:
                nets.append(net)
    return nets


def _probe_tcp(ip: str, port: int, timeout: float) -> dict | None:
    try:
        with socket.create_connection((ip, port), timeout=timeout) as s:
            s.settimeout(timeout * 3)
            s.sendall(_tcp_wrap(_packet(CMD_CONNECT)))
            got = parse_reply(s.recv(1024), tcp=True)
            if not got:
                return None
            if got[0] == ACK_OK:
                s.sendall(_tcp_wrap(_packet(CMD_EXIT, got[1])))
            return {"ip": ip, "port": port, "protocol": "TCP", "needs_password": got[0] == ACK_UNAUTH}
    except OSError:
        return None


def _probe_udp(hosts: list[str], port: int, wait: float) -> dict[str, dict]:
    found: dict[str, dict] = {}
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        pkt = _packet(CMD_CONNECT)
        for h in hosts:
            try:
                s.sendto(pkt, (h, port))
            except OSError:
                pass
        s.settimeout(0.2)
        end = datetime.now().timestamp() + wait
        while datetime.now().timestamp() < end:
            try:
                raw, (ip, _p) = s.recvfrom(1024)
            except OSError:
                continue
            got = parse_reply(raw, tcp=False)
            if got and ip not in found:
                if got[0] == ACK_OK:
                    try:
                        s.sendto(_packet(CMD_EXIT, got[1]), (ip, port))
                    except OSError:
                        pass
                found[ip] = {"ip": ip, "port": port, "protocol": "UDP", "needs_password": got[0] == ACK_UNAUTH}
    return found


def device_info(ip: str, port: int = DEFAULT_PORT, password: int = 0) -> dict:
    """Everything needed to connect, read from the terminal itself."""
    conn = _open(ip, port, password, timeout=6)
    info: dict = {"ip": ip, "port": port, "password": password, "needs_password": False}
    try:
        for key, fn in (("serial", "get_serialnumber"), ("name", "get_device_name"), ("model", "get_platform"),
                        ("firmware", "get_firmware_version"), ("mac", "get_mac")):
            try:
                info[key] = str(getattr(conn, fn)() or "").strip()
            except Exception:  # noqa: BLE001  (not every firmware answers every query)
                info[key] = ""
        try:
            conn.read_sizes()
            info.update(users=conn.users, fingers=conn.fingers, records=conn.records,
                        users_cap=getattr(conn, "users_cap", 0), records_cap=getattr(conn, "rec_cap", 0))
        except Exception:  # noqa: BLE001
            pass
        try:
            t = conn.get_time()
            info["device_time"] = t.strftime("%Y-%m-%d %H:%M:%S")
            info["clock_drift_sec"] = int((t - datetime.now()).total_seconds())
        except Exception:  # noqa: BLE001
            pass
        try:
            net = conn.get_network_params()
            info.update(mask=net.get("mask", ""), gateway=net.get("gateway", ""))
        except Exception:  # noqa: BLE001
            pass
    finally:
        try:
            conn.disconnect()
        except Exception:  # noqa: BLE001
            pass
    return info


def scan(networks: list[str] | None = None, port: int = DEFAULT_PORT, timeout: float = 0.6) -> dict:
    """Find ZKTeco terminals on the local /24 networks (or the ones given) and read their details."""
    nets = [ipaddress.IPv4Network(n, strict=False) for n in networks] if networks else local_networks()
    if not nets:
        raise DeviceError("لم يُعثر على شبكة محلية. تأكد أن الكمبيوتر متصل بالشبكة")
    hosts = [str(h) for n in nets for h in n.hosts()][:4096]
    found = _probe_udp(hosts + [str(n.broadcast_address) for n in nets], port, wait=1.5)
    with ThreadPoolExecutor(max_workers=128) as pool:
        for r in pool.map(lambda h: _probe_tcp(h, port, timeout), hosts):
            if r:
                found[r["ip"]] = r  # prefer TCP when a device answers both
    devices = []

    def detail(d: dict) -> dict:
        if d["needs_password"]:
            return d
        try:
            return {**d, **device_info(d["ip"], port)}
        except AuthError:
            return {**d, "needs_password": True}
        except DeviceError as e:
            return {**d, "error": str(e)}

    with ThreadPoolExecutor(max_workers=8) as pool:
        devices = list(pool.map(detail, found.values()))
    devices.sort(key=lambda d: ipaddress.IPv4Address(d["ip"]))
    return {"networks": [str(n) for n in nets], "devices": devices}


# ---------------------------------------------------------------- fingerprint templates

def pull_templates(ip: str, port: int = DEFAULT_PORT, password: int = 0) -> dict:
    """Read every enrolled fingerprint template, keyed by the employee's user ID (badge number).

    Templates are the terminal's encoded minutiae, not images: they can be backed
    up and enrolled on another terminal that uses the same fingerprint algorithm.
    """
    with _conn(ip, port, password) as c:
        by_uid = {u.uid: str(u.user_id).strip() for u in c.get_users()}
        try:
            algo = str(c.get_fp_version() or "")
        except Exception:  # noqa: BLE001
            algo = ""
        out: dict[str, list[dict]] = {}
        for f in c.get_templates():
            code = by_uid.get(f.uid)
            if code is None:
                continue
            out.setdefault(code, []).append({"fid": int(f.fid), "valid": int(f.valid), "template": f.template.hex()})
    for fs in out.values():
        fs.sort(key=lambda f: f["fid"])
    return {"algorithm": algo, "templates": out}


def push_templates(ip: str, port: int, password: int, people: list[dict], store: dict) -> dict:
    """Enrol stored templates on a terminal. people: [{code, name}]. Creates missing users."""
    from zk.finger import Finger  # type: ignore

    done, skipped = 0, 0
    with _conn(ip, port, password) as c:
        try:
            algo = str(c.get_fp_version() or "")
        except Exception:  # noqa: BLE001
            algo = ""
        if store.get("algorithm") and algo and store["algorithm"] != algo:
            raise DeviceError(f"خوارزمية البصمة في هذا الجهاز ({algo}) تختلف عن الجهاز الذي سُحبت منه البصمات "
                              f"({store['algorithm']})، لذا لا يمكن نقلها إليه")
        found, enc = _read_users(c)
        users = {u["code"]: u["obj"] for u in found}
        next_uid = max([u.uid for u in users.values()] or [0]) + 1
        for p in people:
            code = str(p.get("code") or "")
            fingers = store.get("templates", {}).get(code)
            if not fingers:
                skipped += 1
                continue
            if code not in users:
                c.set_user(uid=next_uid, name=encode_name(str(p.get("name") or ""), enc, _name_limit(c)), privilege=0, password="",
                           group_id="", user_id=code)
                next_uid += 1
                users = {str(u.user_id).strip(): u for u in c.get_users()}
            u = users[code]
            c.save_user_template(u, [Finger(u.uid, f["fid"], f["valid"], bytes.fromhex(f["template"])) for f in fingers])
            done += 1
    return {"enrolled": done, "skipped": skipped}
