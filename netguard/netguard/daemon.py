"""Headless background service: run the filtering DNS server without a GUI.

The daemon:
  * starts the DNS server from the saved config,
  * periodically refreshes the device table so IP->MAC mapping (used by
    per-device rules and schedules) stays current,
  * reloads the config file when it changes on disk, so edits made in the GUI
    take effect live, restarting the server only if the listen host/port moved,
  * shuts down cleanly on SIGINT/SIGTERM.

It imports no GUI code, so it runs on a server with no display or Qt libs.
"""

from __future__ import annotations

import logging
import signal
import threading
import time

from .app import AppState
from .storage import config_path

log = logging.getLogger("netguard.daemon")

REFRESH_EVERY = 30.0   # seconds between device-table refreshes
CONFIG_POLL = 2.0      # seconds between config mtime checks
STATS_SAVE_EVERY = 20.0  # seconds between stats snapshots to disk


class Daemon:
    def __init__(self, state: AppState | None = None):
        self.state = state or AppState()
        self._stop = threading.Event()
        self._config_mtime = self._current_mtime()

    @staticmethod
    def _current_mtime() -> float:
        try:
            return config_path().stat().st_mtime
        except OSError:
            return 0.0

    def request_stop(self, *_args) -> None:
        self._stop.set()

    def _maybe_reload(self) -> None:
        mtime = self._current_mtime()
        if mtime and mtime != self._config_mtime:
            self._config_mtime = mtime
            try:
                restart = self.state.reload_config()
            except Exception as exc:  # noqa: BLE001
                log.warning("config reload failed: %s", exc)
                return
            log.info("config reloaded")
            if restart and self.state.server.is_running:
                log.info("listen address changed; restarting server")
                self.state.stop_server()
                try:
                    self.state.start_server()
                except OSError as exc:
                    log.error("could not rebind server: %s", exc)

    def run(self, once: bool = False) -> None:
        """Run the service loop. With once=True, do a single iteration."""
        # Resume stats and timeline gathered by an earlier run.
        self.state.server.stats.load()
        self.state.server.timeline.load()
        self.state.refresh_devices()
        self.state.start_server()
        c = self.state.cfg
        log.info("serving DNS on %s:%s -> upstream %s",
                 c.listen_host, c.listen_port, c.upstream)
        last_refresh = time.monotonic()
        last_stats = time.monotonic()
        try:
            while not self._stop.is_set():
                self._maybe_reload()
                now = time.monotonic()
                if now - last_refresh >= REFRESH_EVERY:
                    try:
                        self.state.refresh_devices()
                    except Exception as exc:  # noqa: BLE001
                        log.debug("device refresh failed: %s", exc)
                    last_refresh = now
                if now - last_stats >= STATS_SAVE_EVERY:
                    self.state.server.stats.save()
                    self.state.server.timeline.save()
                    last_stats = now
                if once:
                    break
                self._stop.wait(CONFIG_POLL)
        finally:
            self.state.stop_server()
            self.state.server.stats.save()
            self.state.server.timeline.save()
            log.info("stopped")


def main() -> int:
    logging.basicConfig(
        level=logging.INFO,
        format="%(asctime)s %(levelname)s %(name)s: %(message)s",
    )
    daemon = Daemon()
    signal.signal(signal.SIGINT, daemon.request_stop)
    signal.signal(signal.SIGTERM, daemon.request_stop)
    daemon.run()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
