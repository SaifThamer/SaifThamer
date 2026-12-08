"""بصمة برو — Basma Pro desktop launcher.

Serves the web UI from a local HTTP server bound to 127.0.0.1, stores data in
%APPDATA%\\BasmaPro (or ~/.basmapro), talks to ZKTeco terminals with pyzk, and
shows everything in a native window (pywebview / Edge WebView2). If pywebview
is missing it falls back to an Edge/Chrome "app" window or the default browser.
"""
from __future__ import annotations

import base64
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import threading
import webbrowser
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import auth
import secure_store
import zk_bridge

APP_NAME = "BasmaPro"
TITLE = "بصمة برو — إدارة الحضور والانصراف"
KEEP_BACKUPS = 30


def resource_dir() -> Path:
    base = getattr(sys, "_MEIPASS", None)
    return Path(base) if base else Path(__file__).resolve().parent


def data_dir() -> Path:
    if os.name == "nt":
        root = Path(os.environ.get("APPDATA", Path.home() / "AppData" / "Roaming"))
        d = root / APP_NAME
    else:
        d = Path.home() / ".basmapro"
    (d / "backups").mkdir(parents=True, exist_ok=True)
    return d


def export_dir() -> Path:
    d = Path.home() / "Documents" / "BasmaPro"
    d.mkdir(parents=True, exist_ok=True)
    return d


WEB = resource_dir() / "web"
DATA = data_dir()
STATE = DATA / "data.json"
_lock = threading.Lock()


def read_state() -> bytes:
    with _lock:
        return STATE.read_bytes() if STATE.exists() else b"null"


def write_state(raw: bytes) -> None:
    json.loads(raw)  # validate before touching the file
    with _lock:
        stamp = datetime.now().strftime("%Y-%m-%d")
        daily = DATA / "backups" / f"data-{stamp}.json"
        if STATE.exists() and not daily.exists():
            shutil.copy2(STATE, daily)
            old = sorted((DATA / "backups").glob("data-*.json"))
            for f in old[:-KEEP_BACKUPS]:
                f.unlink(missing_ok=True)
        tmp = STATE.with_suffix(".tmp")
        tmp.write_bytes(raw)
        os.replace(tmp, STATE)


def open_folder(path: Path) -> None:
    try:
        if os.name == "nt":
            os.startfile(path)  # type: ignore[attr-defined]
        elif sys.platform == "darwin":
            subprocess.Popen(["open", str(path)])
        else:
            subprocess.Popen(["xdg-open", str(path)])
    except OSError:
        pass


SAFE_NAME = re.compile(r"[^\w.\-؀-ۿ ]+")
SAFE_CODE = re.compile(r"^[A-Za-z0-9_\-]{1,24}$")
PHOTOS = DATA / "photos"
PHOTOS.mkdir(exist_ok=True)
TEMPLATES = DATA / "fingerprints.bin"
AUTH = auth.Auth(DATA / "auth.json")
COOKIE = "basma_sid"
MAX_BODY = 25 * 1024 * 1024


def load_templates() -> dict:
    if not TEMPLATES.exists():
        return {"algorithm": "", "templates": {}}
    return json.loads(secure_store.unseal(TEMPLATES.read_bytes()))


def save_templates(store: dict) -> None:
    tmp = TEMPLATES.with_suffix(".tmp")
    tmp.write_bytes(secure_store.seal(json.dumps(store).encode("utf-8")))
    os.replace(tmp, TEMPLATES)


def template_counts(store: dict) -> dict:
    return {code: len(fs) for code, fs in store.get("templates", {}).items()}


def find_browser() -> str | None:
    """A Chromium-based browser that can print HTML to PDF (Edge ships with Windows 10/11)."""
    cands = [os.environ.get("BASMA_BROWSER", "")]
    if os.name == "nt":
        for base in (os.environ.get("ProgramFiles(x86)", ""), os.environ.get("ProgramFiles", ""),
                     os.environ.get("LOCALAPPDATA", "")):
            cands += [os.path.join(base, "Microsoft", "Edge", "Application", "msedge.exe"),
                      os.path.join(base, "Google", "Chrome", "Application", "chrome.exe")]
    cands += [shutil.which(n) or "" for n in ("msedge", "google-chrome", "chromium", "chromium-browser")]
    return next((c for c in cands if c and Path(c).is_file()), None)


def html_to_pdf(html: str, name: str) -> dict:
    out_dir = export_dir() / "التقارير"
    out_dir.mkdir(exist_ok=True)
    stem = SAFE_NAME.sub("_", name)[:100] or "report"
    src, pdf = out_dir / f"{stem}.html", out_dir / f"{stem}.pdf"
    src.write_text(html, encoding="utf-8")
    exe = find_browser()
    if exe:
        import tempfile
        with tempfile.TemporaryDirectory() as prof:
            pdf.unlink(missing_ok=True)
            extra = ["--no-sandbox"] if os.name != "nt" and os.geteuid() == 0 else []  # root on Linux (dev/CI)
            subprocess.run([exe, *extra, "--headless", "--disable-gpu", "--no-first-run", "--no-default-browser-check",
                            f"--user-data-dir={prof}", "--no-pdf-header-footer", "--print-to-pdf-no-header",
                            f"--print-to-pdf={pdf}", src.as_uri()],
                           timeout=90, capture_output=True,
                           creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        if pdf.exists() and pdf.stat().st_size > 0:
            src.unlink(missing_ok=True)
            open_folder(pdf)
            return {"path": str(pdf), "pdf": True}
    open_folder(src)  # no PDF printer available: open the printable page instead
    return {"path": str(src), "pdf": False}


class Handler(BaseHTTPRequestHandler):
    server_version = "BasmaPro/1.0"

    def log_message(self, *_):  # quiet
        pass

    def _send(self, code: int, body: bytes, ctype: str = "application/json; charset=utf-8", headers=None):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("X-Frame-Options", "DENY")
        for k, v in (headers or {}).items():
            self.send_header(k, v)
        self.end_headers()
        self.wfile.write(body)

    def _json(self, obj, code: int = 200, headers=None):
        self._send(code, json.dumps(obj, ensure_ascii=False).encode("utf-8"), headers=headers)

    def _body(self) -> bytes:
        n = int(self.headers.get("Content-Length") or 0)
        if n > MAX_BODY:
            raise ValueError("الطلب كبير جداً")
        return self.rfile.read(n) if n else b""

    def _token(self) -> str | None:
        for part in (self.headers.get("Cookie") or "").split(";"):
            k, _, v = part.strip().partition("=")
            if k == COOKIE:
                return v
        return None

    def _cookie(self, token: str | None) -> dict:
        if token:
            return {"Set-Cookie": f"{COOKIE}={token}; HttpOnly; SameSite=Strict; Path=/"}
        return {"Set-Cookie": f"{COOKIE}=; HttpOnly; SameSite=Strict; Path=/; Max-Age=0"}

    def _local_only(self) -> bool:
        """Only this machine's own window may talk to the server.

        Host check: blocks DNS-rebinding. For writes, the Origin must be our own
        page and the body must be JSON: a JSON request from another site needs a
        CORS preflight, which this server never grants, so other web pages open
        in the user's browser cannot drive the devices or change data.
        """
        host = (self.headers.get("Host") or "").rsplit(":", 1)[0]
        if host not in ("127.0.0.1", "localhost"):
            self._json({"error": "forbidden"}, 403)
            return False
        if self.command in ("POST", "PUT"):
            port = self.server.server_address[1]
            origin = self.headers.get("Origin")
            allowed = {f"http://127.0.0.1:{port}", f"http://localhost:{port}"}
            ctype = (self.headers.get("Content-Type") or "").split(";")[0].strip().lower()
            if (origin is not None and origin not in allowed) or ctype != "application/json":
                self._json({"error": "forbidden"}, 403)
                return False
        return True

    def _need(self, role: str) -> dict | None:
        """The signed-in user if they hold at least `role`; otherwise answers 401/403 and returns None."""
        u = AUTH.user_for(self._token())
        if not u:
            self._json({"error": "يجب تسجيل الدخول", "login": True}, 401)
            return None
        if not auth.allowed(u, role):
            self._json({"error": "ليست لديك صلاحية لهذا الإجراء"}, 403)
            return None
        return u

    def do_OPTIONS(self):  # never grant cross-origin preflights
        self._json({"error": "forbidden"}, 403)

    def do_GET(self):
        if not self._local_only():
            return
        path = self.path.split("?")[0]
        if path == "/api/auth/status":
            u = AUTH.user_for(self._token())
            return self._json({"setup_needed": AUTH.setup_needed, "user": AUTH.public(u) if u else None})
        if path == "/api/state":
            return self._need("viewer") and self._send(200, read_state())
        if path == "/api/users":
            return self._need("admin") and self._json({"users": AUTH.list_users()})
        if path == "/api/fingerprints":
            return self._need("viewer") and self._json({"counts": template_counts(load_templates())})
        if path.startswith("/photos/"):
            if not self._need("viewer"):
                return
            code = path[len("/photos/"):].removesuffix(".jpg")
            f = PHOTOS / f"{code}.jpg"
            if not SAFE_CODE.match(code) or not f.is_file():
                return self._send(404, b"not found", "text/plain")
            return self._send(200, f.read_bytes(), "image/jpeg")
        if path in ("/", ""):
            path = "/index.html"
        f = (WEB / path.lstrip("/")).resolve()
        if WEB.resolve() not in f.parents or not f.is_file():
            return self._send(404, b"not found", "text/plain")
        ctype = {".html": "text/html; charset=utf-8", ".js": "text/javascript",
                 ".css": "text/css", ".png": "image/png", ".ico": "image/x-icon",
                 ".svg": "image/svg+xml"}.get(f.suffix, "application/octet-stream")
        self._send(200, f.read_bytes(), ctype)

    def do_PUT(self):
        if not self._local_only():
            return
        if self.path == "/api/state":
            if not self._need("supervisor"):
                return
            try:
                write_state(self._body())
                return self._json({"ok": True})
            except Exception as e:  # noqa: BLE001
                return self._json({"error": str(e)}, 400)
        self._json({"error": "not found"}, 404)

    def _auth_routes(self, path: str, body: dict) -> bool:
        if path == "/api/auth/setup":
            token, code = AUTH.setup(body.get("username", ""), body.get("name", ""), body.get("password", ""))
            self._json({"user": AUTH.public(AUTH.user_for(token)), "recovery_code": code}, headers=self._cookie(token))
        elif path == "/api/auth/login":
            token = AUTH.login(str(body.get("username", "")), str(body.get("password", "")))
            self._json({"user": AUTH.public(AUTH.user_for(token))}, headers=self._cookie(token))
        elif path == "/api/auth/recover":
            token, code = AUTH.recover(str(body.get("code", "")), str(body.get("username", "")),
                                       str(body.get("password", "")))
            self._json({"user": AUTH.public(AUTH.user_for(token)), "recovery_code": code}, headers=self._cookie(token))
        elif path == "/api/auth/logout":
            AUTH.logout(self._token())
            self._json({"ok": True}, headers=self._cookie(None))
        else:
            return False
        return True

    def do_POST(self):
        if not self._local_only():
            return
        path = self.path.split("?")[0]
        try:
            body = json.loads(self._body() or b"{}")
            if not isinstance(body, dict):
                raise ValueError
        except ValueError:
            return self._json({"error": "طلب غير صالح"}, 400)
        try:
            if self._auth_routes(path, body):
                return
            dev = lambda: (body["ip"], int(body.get("port") or 4370), int(body.get("password") or 0))  # noqa: E731
            # --- anyone signed in
            if path == "/api/auth/password":
                if (u := self._need("viewer")):
                    AUTH.change_password(u, str(body.get("old", "")), str(body.get("new", "")))
                    self._json({"ok": True})
                return
            if path == "/api/pdf":
                if self._need("viewer"):
                    self._json(html_to_pdf(str(body.get("html") or ""), str(body.get("name") or "report")))
                return
            if path == "/api/export":
                if self._need("viewer"):
                    name = SAFE_NAME.sub("_", str(body.get("name") or "export.txt"))[:120]
                    out = export_dir() / name
                    out.write_text(str(body.get("content") or ""), encoding="utf-8")
                    open_folder(out.parent)
                    self._json({"path": str(out)})
                return
            # --- supervisors and admins
            sup = {"/api/device/sync", "/api/device/scan", "/api/device/info", "/api/device/time",
                   "/api/device/users", "/api/photo", "/api/photo/delete"}
            if path in sup:
                if not self._need("supervisor"):
                    return
                if path == "/api/device/sync":
                    return self._json(zk_bridge.pull(*dev()))
                if path == "/api/device/scan":
                    nets = [str(n).strip() for n in body.get("networks") or [] if str(n).strip()]
                    return self._json(zk_bridge.scan(nets or None, int(body.get("port") or 4370)))
                if path == "/api/device/info":
                    return self._json(zk_bridge.device_info(*dev()))
                if path == "/api/device/time":
                    zk_bridge.set_time(*dev())
                    return self._json({"ok": True})
                if path == "/api/device/users":
                    return self._json({"count": zk_bridge.push_users(*dev(), body.get("users") or [])})
                code = str(body.get("code") or "")
                if not SAFE_CODE.match(code):
                    return self._json({"error": "رقم بصمة غير صالح"}, 400)
                if path == "/api/photo/delete":
                    (PHOTOS / f"{code}.jpg").unlink(missing_ok=True)
                    return self._json({"ok": True})
                data = str(body.get("data") or "")
                head, _, b64 = data.partition(",")
                raw = base64.b64decode(b64, validate=True)
                if head != "data:image/jpeg;base64" or not raw.startswith(b"\xff\xd8") or len(raw) > 2_000_000:
                    return self._json({"error": "يجب أن تكون الصورة JPEG بحجم أقل من 2 ميغابايت"}, 400)
                (PHOTOS / f"{code}.jpg").write_bytes(raw)
                return self._json({"ok": True})
            # --- admins only
            if path in ("/api/device/fingerprints/pull", "/api/device/fingerprints/push", "/api/users/save",
                        "/api/users/delete", "/api/open-data"):
                if not (u := self._need("admin")):
                    return
                if path == "/api/device/fingerprints/pull":
                    got = zk_bridge.pull_templates(*dev())
                    store = load_templates()
                    if store.get("algorithm") and got["algorithm"] and store["algorithm"] != got["algorithm"]:
                        return self._json({"error": "خوارزمية البصمة في هذا الجهاز تختلف عن البصمات المحفوظة"}, 409)
                    store["algorithm"] = got["algorithm"] or store.get("algorithm", "")
                    store.setdefault("templates", {}).update(got["templates"])
                    save_templates(store)
                    return self._json({"pulled": sum(len(v) for v in got["templates"].values()),
                                       "people": len(got["templates"]), "counts": template_counts(store)})
                if path == "/api/device/fingerprints/push":
                    return self._json(zk_bridge.push_templates(*dev(), body.get("people") or [], load_templates()))
                if path == "/api/users/save":
                    return self._json(AUTH.save_user(u, str(body.get("username", "")), str(body.get("name", "")),
                                                     str(body.get("role", "")), body.get("password") or None))
                if path == "/api/users/delete":
                    AUTH.delete_user(u, str(body.get("username", "")))
                    return self._json({"ok": True})
                open_folder(DATA)
                return self._json({"ok": True})
        except auth.AuthFailed as e:
            return self._json({"error": str(e)}, 400)
        except zk_bridge.AuthError as e:
            return self._json({"error": str(e), "auth": True}, 401)
        except zk_bridge.DeviceError as e:
            return self._json({"error": str(e)}, 502)
        except (ValueError, KeyError) as e:  # bad IP / network / missing field
            return self._json({"error": f"قيمة غير صالحة: {e}"}, 400)
        except Exception as e:  # noqa: BLE001
            return self._json({"error": f"خطأ: {e}"}, 500)
        self._json({"error": "not found"}, 404)


def free_port(preferred: int = 47370) -> int:
    for p in (preferred, 0):
        with socket.socket() as s:
            try:
                s.bind(("127.0.0.1", p))
                return s.getsockname()[1]
            except OSError:
                continue
    raise RuntimeError("no free port")


def running_instance(port: int = 47370) -> str | None:
    """Return the URL of an already running Basma Pro, so a second launch reuses its data."""
    import urllib.request
    url = f"http://127.0.0.1:{port}/"
    try:
        with urllib.request.urlopen(url + "api/auth/status", timeout=1) as r:
            return url if r.status == 200 and r.headers.get("Server", "").startswith("BasmaPro") else None
    except Exception:  # noqa: BLE001
        return None


def start_server() -> tuple[ThreadingHTTPServer, str]:
    port = free_port()
    srv = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    threading.Thread(target=srv.serve_forever, daemon=True).start()
    return srv, f"http://127.0.0.1:{port}/"


def fallback_window(url: str) -> None:
    if os.name == "nt":
        for exe in (r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe"):
            if Path(exe).exists():
                subprocess.Popen([exe, f"--app={url}", "--window-size=1360,860"]).wait()
                return
    webbrowser.open(url)
    threading.Event().wait()  # keep serving until the process is killed


def main() -> None:
    existing = running_instance()
    srv, url = (None, existing) if existing else start_server()
    if "--serve" in sys.argv:  # headless: serve only
        print(url, flush=True)
        threading.Event().wait()
    try:
        import webview  # type: ignore

        webview.create_window(TITLE, url, width=1360, height=860, min_size=(980, 640))
        webview.start(gui="edgechromium" if os.name == "nt" else None)
    except Exception:  # noqa: BLE001  (no pywebview or no WebView2 runtime)
        fallback_window(url)
    if srv:
        srv.shutdown()


if __name__ == "__main__":
    main()
