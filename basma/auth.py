"""Accounts, passwords and sessions for Basma Pro.

Passwords are stored only as salted PBKDF2-SHA256 hashes. Sessions live in
memory (closing the program signs everyone out) and travel in an HttpOnly,
SameSite=Strict cookie, so page scripts and other websites cannot read them.
"""
from __future__ import annotations

import hashlib
import hmac
import json
import os
import secrets
import threading
import time
from pathlib import Path

ROLES = {"admin": 3, "supervisor": 2, "viewer": 1}
ROLE_NAMES = {"admin": "مدير النظام", "supervisor": "مشرف", "viewer": "مشاهد"}
ITERATIONS = 200_000
SESSION_HOURS = 12
MAX_FAILS, LOCK_SECONDS = 5, 60


class AuthFailed(Exception):
    """A user-facing reason the request was refused."""


def _hash(password: str, salt: bytes, iterations: int = ITERATIONS) -> str:
    return hashlib.pbkdf2_hmac("sha256", password.encode("utf-8"), salt, iterations).hex()


def _make_secret(password: str) -> dict:
    salt = os.urandom(16)
    return {"salt": salt.hex(), "hash": _hash(password, salt), "iter": ITERATIONS}


def _check(secret: dict, password: str) -> bool:
    calc = _hash(password, bytes.fromhex(secret["salt"]), int(secret.get("iter", ITERATIONS)))
    return hmac.compare_digest(calc, secret["hash"])


def _valid_password(pw: str) -> None:
    if len(pw) < 6:
        raise AuthFailed("كلمة السر يجب أن تكون 6 أحرف على الأقل")


class Auth:
    def __init__(self, path: Path):
        self.path = path
        self.lock = threading.Lock()
        self.sessions: dict[str, dict] = {}
        self.fails: dict[str, tuple[int, float]] = {}
        self.db = json.loads(path.read_text("utf-8")) if path.exists() else {"users": [], "recovery": None}

    # ------------------------------------------------------------ storage
    def _save(self) -> None:
        tmp = self.path.with_suffix(".tmp")
        tmp.write_text(json.dumps(self.db, ensure_ascii=False, indent=1), "utf-8")
        os.replace(tmp, self.path)

    def _find(self, username: str) -> dict | None:
        u = username.strip().lower()
        return next((x for x in self.db["users"] if x["username"] == u), None)

    @staticmethod
    def public(u: dict) -> dict:
        return {"username": u["username"], "name": u.get("name", ""), "role": u["role"],
                "role_name": ROLE_NAMES[u["role"]]}

    def _new_recovery(self) -> str:
        code = "-".join(secrets.token_hex(2).upper() for _ in range(4))
        self.db["recovery"] = _make_secret(code)
        return code

    # ------------------------------------------------------------ flows
    @property
    def setup_needed(self) -> bool:
        return not self.db["users"]

    def setup(self, username: str, name: str, password: str) -> tuple[str, str]:
        """Create the first administrator. Returns (session token, recovery code)."""
        with self.lock:
            if not self.setup_needed:
                raise AuthFailed("تم إعداد الحسابات مسبقاً")
            self._upsert(username, name, "admin", password)
            code = self._new_recovery()
            self._save()
        return self._start(self._find(username)), code

    def login(self, username: str, password: str) -> str:
        key = username.strip().lower()
        n, until = self.fails.get(key, (0, 0.0))
        if until > time.time():
            raise AuthFailed(f"محاولات كثيرة خاطئة. حاول بعد {int(until - time.time()) + 1} ثانية")
        u = self._find(key)
        if not u:
            _hash(password, b"\0" * 16)  # same cost either way, so timing does not reveal usernames
        if not u or not _check(u, password):
            n += 1
            self.fails[key] = (0, time.time() + LOCK_SECONDS) if n >= MAX_FAILS else (n, 0.0)
            raise AuthFailed("اسم المستخدم أو كلمة السر غير صحيحة")
        self.fails.pop(key, None)
        return self._start(u)

    def recover(self, code: str, username: str, new_password: str) -> tuple[str, str]:
        """Reset an administrator's password with the recovery code; issues a new code."""
        _valid_password(new_password)
        with self.lock:
            rec = self.db.get("recovery")
            u = self._find(username)
            if not rec or not _check(rec, code.strip().upper()) or not u or u["role"] != "admin":
                raise AuthFailed("رمز الاسترداد أو اسم المستخدم غير صحيح")
            u.update(_make_secret(new_password))
            self._drop_sessions(u["username"])
            new_code = self._new_recovery()
            self._save()
        return self._start(u), new_code

    def _start(self, u: dict) -> str:
        token = secrets.token_urlsafe(32)
        self.sessions[token] = {"username": u["username"], "exp": time.time() + SESSION_HOURS * 3600}
        return token

    def _drop_sessions(self, username: str) -> None:
        for t in [t for t, s in self.sessions.items() if s["username"] == username]:
            self.sessions.pop(t, None)

    def logout(self, token: str | None) -> None:
        if token:
            self.sessions.pop(token, None)

    def user_for(self, token: str | None) -> dict | None:
        s = self.sessions.get(token or "")
        if not s or s["exp"] < time.time():
            self.sessions.pop(token or "", None)
            return None
        return self._find(s["username"])

    # ------------------------------------------------------------ admin
    def list_users(self) -> list[dict]:
        return [self.public(u) for u in self.db["users"]]

    def _upsert(self, username: str, name: str, role: str, password: str | None) -> dict:
        username = username.strip().lower()
        if not username or not username.replace("_", "").replace(".", "").isalnum() or len(username) > 32:
            raise AuthFailed("اسم المستخدم: أحرف إنجليزية وأرقام فقط، بدون مسافات")
        if role not in ROLES:
            raise AuthFailed("صلاحية غير معروفة")
        u = self._find(username)
        if not u and not password:
            raise AuthFailed("كلمة السر مطلوبة للمستخدم الجديد")
        if password:
            _valid_password(password)  # validate before touching the user list
        if not u:
            u = {"username": username}
            self.db["users"].append(u)
        if password:
            u.update(_make_secret(password))
        u["name"], u["role"] = name.strip()[:60], role
        return u

    def save_user(self, actor: dict, username: str, name: str, role: str, password: str | None) -> dict:
        with self.lock:
            existing = self._find(username)
            if existing and existing["username"] == actor["username"] and role != "admin":
                raise AuthFailed("لا يمكنك إزالة صلاحية المدير عن حسابك")
            u = self._upsert(username, name, role, password)
            if password and existing:
                self._drop_sessions(u["username"])
            self._save()
        return self.public(u)

    def delete_user(self, actor: dict, username: str) -> None:
        with self.lock:
            u = self._find(username)
            if not u:
                raise AuthFailed("المستخدم غير موجود")
            if u["username"] == actor["username"]:
                raise AuthFailed("لا يمكنك حذف حسابك")
            self.db["users"].remove(u)
            self._drop_sessions(u["username"])
            self._save()

    def change_password(self, user: dict, old: str, new: str) -> None:
        with self.lock:
            if not _check(user, old):
                raise AuthFailed("كلمة السر الحالية غير صحيحة")
            _valid_password(new)
            user.update(_make_secret(new))
            self._save()


def allowed(user: dict | None, need: str) -> bool:
    return bool(user) and ROLES[user["role"]] >= ROLES[need]
