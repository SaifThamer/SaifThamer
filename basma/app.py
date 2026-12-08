"""بصمة برو — Basma Pro desktop launcher.

Serves the web UI from a local HTTP server bound to 127.0.0.1, stores data in
%APPDATA%\\BasmaPro (or ~/.basmapro), talks to ZKTeco terminals with pyzk, and
shows everything in a native window (pywebview / Edge WebView2). If pywebview
is missing it falls back to an Edge/Chrome "app" window or the default browser.
"""
from __future__ import annotations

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


SAFE_NAME = re.compile(r"[^\w.\-\u0600-\u06FF ]+")


class Handler(BaseHTTPRequestHandler):
    server_version = "BasmaPro/1.0"

    def log_message(self, *_):  # quiet
        pass

    def _send(self, code: int, body: bytes, ctype: str = "application/json; charset=utf-8"):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.end_headers()
        self.wfile.write(body)

    def _json(self, obj, code: int = 200):
        self._send(code, json.dumps(obj, ensure_ascii=False).encode("utf-8"))

    def _body(self) -> bytes:
        n = int(self.headers.get("Content-Length") or 0)
        return self.rfile.read(n) if n else b""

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

    def do_OPTIONS(self):  # never grant cross-origin preflights
        self._json({"error": "forbidden"}, 403)

    def do_GET(self):
        if not self._local_only():
            return
        path = self.path.split("?")[0]
        if path == "/api/state":
            return self._send(200, read_state())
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
            try:
                write_state(self._body())
                return self._json({"ok": True})
            except Exception as e:  # noqa: BLE001
                return self._json({"error": str(e)}, 400)
        self._json({"error": "not found"}, 404)

    def do_POST(self):
        if not self._local_only():
            return
        try:
            body = json.loads(self._body() or b"{}")
        except ValueError:
            return self._json({"error": "طلب غير صالح"}, 400)
        try:
            if self.path == "/api/device/sync":
                return self._json(zk_bridge.pull(body["ip"], int(body.get("port") or 4370),
                                                 int(body.get("password") or 0)))
            if self.path == "/api/device/scan":
                nets = [str(n).strip() for n in body.get("networks") or [] if str(n).strip()]
                return self._json(zk_bridge.scan(nets or None, int(body.get("port") or 4370)))
            if self.path == "/api/device/info":
                return self._json(zk_bridge.device_info(body["ip"], int(body.get("port") or 4370),
                                                        int(body.get("password") or 0)))
            if self.path == "/api/device/time":
                zk_bridge.set_time(body["ip"], int(body.get("port") or 4370), int(body.get("password") or 0))
                return self._json({"ok": True})
            if self.path == "/api/device/users":
                n = zk_bridge.push_users(body["ip"], int(body.get("port") or 4370),
                                         int(body.get("password") or 0), body.get("users") or [])
                return self._json({"count": n})
            if self.path == "/api/export":
                name = SAFE_NAME.sub("_", str(body.get("name") or "export.txt"))[:120]
                out = export_dir() / name
                out.write_text(str(body.get("content") or ""), encoding="utf-8")
                open_folder(out.parent)
                return self._json({"path": str(out)})
            if self.path == "/api/open-data":
                open_folder(DATA)
                return self._json({"ok": True})
        except zk_bridge.AuthError as e:
            return self._json({"error": str(e), "auth": True}, 401)
        except zk_bridge.DeviceError as e:
            return self._json({"error": str(e)}, 502)
        except ValueError as e:  # bad IP / network text from the form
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
        with urllib.request.urlopen(url + "api/state", timeout=1) as r:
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
