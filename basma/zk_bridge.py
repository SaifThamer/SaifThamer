"""Talk to ZKTeco terminals (MB360, K40, F18, iClock, …) over TCP/UDP 4370 via pyzk."""
from __future__ import annotations

from contextlib import contextmanager
from datetime import datetime


class DeviceError(Exception):
    pass


@contextmanager
def _conn(ip: str, port: int, password: int):
    try:
        from zk import ZK  # type: ignore
    except ImportError as e:
        raise DeviceError("مكتبة pyzk غير مثبتة") from e
    conn = None
    try:
        conn = ZK(ip, port=port, timeout=10, password=password, force_udp=False, ommit_ping=True).connect()
    except Exception as e:  # noqa: BLE001
        try:  # older firmware only answers on UDP
            conn = ZK(ip, port=port, timeout=10, password=password, force_udp=True, ommit_ping=True).connect()
        except Exception:  # noqa: BLE001
            raise DeviceError(f"تعذّر الاتصال بالجهاز {ip}:{port} — تأكد من الشبكة وكلمة سر الاتصال ({e})") from e
    try:
        conn.disable_device()
        yield conn
    finally:
        try:
            conn.enable_device()
        finally:
            conn.disconnect()


def fit_name(name: str, limit: int = 24) -> str:
    """Trim a name to the terminal's 24-byte UTF-8 field without cutting a letter in half."""
    return name.strip().encode("utf-8")[:limit].decode("utf-8", errors="ignore").strip()


def pull(ip: str, port: int = 4370, password: int = 0) -> dict:
    with _conn(ip, port, password) as c:
        users = [{"code": str(u.user_id), "name": (u.name or "").strip()} for u in c.get_users()]
        recs = [{"code": str(a.user_id), "ts": a.timestamp.strftime("%Y-%m-%d %H:%M:%S"), "punch": a.punch}
                for a in c.get_attendance()]
    return {"users": users, "records": recs}


def set_time(ip: str, port: int = 4370, password: int = 0) -> None:
    with _conn(ip, port, password) as c:
        c.set_time(datetime.now())


def push_users(ip: str, port: int, password: int, users: list[dict]) -> int:
    """Create or rename users on the terminal. Fingerprints are left untouched."""
    with _conn(ip, port, password) as c:
        existing = {str(u.user_id): u for u in c.get_users()}
        next_uid = max([u.uid for u in existing.values()] or [0]) + 1
        n = 0
        for u in users:
            code = str(u.get("code") or "").strip()
            if not code:
                continue
            name = fit_name(str(u.get("name") or ""))
            if code in existing:
                old = existing[code]
                c.set_user(uid=old.uid, name=name, privilege=old.privilege, password=old.password,
                           group_id=old.group_id, user_id=code, card=old.card)
            else:
                c.set_user(uid=next_uid, name=name, privilege=0, password="", group_id="", user_id=code)
                next_uid += 1
            n += 1
    return n
