"""Bucketed time-series of DNS activity for the timeline chart.

Counts allowed and blocked queries into fixed-width time buckets (default one
minute). Only a bounded number of recent buckets are kept. Thread-safe, and
persistable to JSON so the GUI can draw a timeline the background daemon built.
"""

from __future__ import annotations

import json
import threading
import time
from pathlib import Path

from .storage import config_dir

BUCKET_SECONDS = 60
MAX_BUCKETS = 180  # keep the last 3 hours at 1-minute resolution


def timeseries_path() -> Path:
    return config_dir() / "timeline.json"


def bucket_start(ts: float, width: int = BUCKET_SECONDS) -> int:
    return int(ts // width) * width


class TimeSeries:
    def __init__(self, width: int = BUCKET_SECONDS, max_buckets: int = MAX_BUCKETS):
        self.width = width
        self.max_buckets = max_buckets
        self._lock = threading.Lock()
        # bucket_start_ts -> [allowed, blocked]
        self._buckets: dict[int, list[int]] = {}

    def record(self, action: str, now: float | None = None) -> None:
        now = time.time() if now is None else now
        b = bucket_start(now, self.width)
        with self._lock:
            cell = self._buckets.get(b)
            if cell is None:
                cell = [0, 0]
                self._buckets[b] = cell
                self._trim_locked()
            if action == "block":
                cell[1] += 1
            else:
                cell[0] += 1

    def _trim_locked(self) -> None:
        if len(self._buckets) > self.max_buckets:
            for b in sorted(self._buckets)[: -self.max_buckets]:
                del self._buckets[b]

    def series(
        self, buckets: int, now: float | None = None
    ) -> list[tuple[int, int, int]]:
        """Return the last *buckets* intervals ending at now as
        (bucket_start_ts, allowed, blocked), gaps filled with zeros.
        """
        now = time.time() if now is None else now
        end = bucket_start(now, self.width)
        start = end - (buckets - 1) * self.width
        with self._lock:
            out = []
            b = start
            while b <= end:
                cell = self._buckets.get(b, [0, 0])
                out.append((b, cell[0], cell[1]))
                b += self.width
            return out

    def totals(self, buckets: int, now: float | None = None) -> tuple[int, int]:
        allowed = blocked = 0
        for _b, a, bl in self.series(buckets, now):
            allowed += a
            blocked += bl
        return allowed, blocked

    def reset(self) -> None:
        with self._lock:
            self._buckets.clear()

    # --- persistence -------------------------------------------------
    def save(self, path: Path | None = None) -> None:
        path = path or timeseries_path()
        with self._lock:
            data = {
                "width": self.width,
                "buckets": {str(b): v for b, v in self._buckets.items()},
            }
        from .storage import _write_private
        _write_private(path, json.dumps(data))

    def load(self, path: Path | None = None) -> None:
        path = path or timeseries_path()
        if not path.exists():
            return
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
        except (json.JSONDecodeError, OSError):
            return
        with self._lock:
            self.width = int(data.get("width", self.width))
            self._buckets = {
                int(b): [int(v[0]), int(v[1])]
                for b, v in data.get("buckets", {}).items()
            }
            self._trim_locked()

    @staticmethod
    def load_series(buckets: int, path: Path | None = None) -> list[tuple[int, int, int]]:
        ts = TimeSeries()
        ts.load(path)
        return ts.series(buckets)
