"""Per-device DNS activity statistics.

This measures DNS *activity* (how many names each device looked up, how many
were blocked, which domains), not raw bandwidth in bytes — a DNS resolver only
sees the questions, not the traffic that follows. Stats are keyed by MAC when
the device is known on the LAN, otherwise by client IP.

The collector is thread-safe and can persist to JSON so the GUI can display
figures gathered by the background daemon (a separate process).
"""

from __future__ import annotations

import json
import threading
import time
from collections import Counter
from dataclasses import dataclass, field
from pathlib import Path

from .storage import config_dir


def stats_path() -> Path:
    return config_dir() / "stats.json"


@dataclass
class DeviceStat:
    key: str                     # MAC (lower) or IP
    last_ip: str = ""
    queries: int = 0
    blocked: int = 0
    allowed: int = 0
    first_seen: float = 0.0
    last_seen: float = 0.0
    domains: Counter = field(default_factory=Counter)        # domain -> count
    categories: Counter = field(default_factory=Counter)     # reason -> count

    def top_domains(self, n: int = 5) -> list[tuple[str, int]]:
        return self.domains.most_common(n)

    def top_blocked_reasons(self, n: int = 5) -> list[tuple[str, int]]:
        return self.categories.most_common(n)

    def to_dict(self) -> dict:
        return {
            "key": self.key,
            "last_ip": self.last_ip,
            "queries": self.queries,
            "blocked": self.blocked,
            "allowed": self.allowed,
            "first_seen": self.first_seen,
            "last_seen": self.last_seen,
            "domains": dict(self.domains),
            "categories": dict(self.categories),
        }

    @classmethod
    def from_dict(cls, d: dict) -> "DeviceStat":
        s = cls(
            key=d.get("key", ""),
            last_ip=d.get("last_ip", ""),
            queries=int(d.get("queries", 0)),
            blocked=int(d.get("blocked", 0)),
            allowed=int(d.get("allowed", 0)),
            first_seen=float(d.get("first_seen", 0.0)),
            last_seen=float(d.get("last_seen", 0.0)),
        )
        s.domains = Counter(d.get("domains", {}))
        s.categories = Counter(d.get("categories", {}))
        return s


class StatsCollector:
    """Accumulates per-device DNS activity. Thread-safe."""

    def __init__(self, max_domains_per_device: int = 200):
        self._lock = threading.Lock()
        self._devices: dict[str, DeviceStat] = {}
        self._max_domains = max_domains_per_device

    def record(
        self,
        client_ip: str,
        mac: str | None,
        qname: str,
        action: str,
        reason: str,
    ) -> None:
        key = (mac or client_ip).lower()
        now = time.time()
        with self._lock:
            st = self._devices.get(key)
            if st is None:
                st = DeviceStat(key=key, first_seen=now)
                self._devices[key] = st
            st.last_ip = client_ip
            st.last_seen = now
            st.queries += 1
            if action == "block":
                st.blocked += 1
                if reason:
                    st.categories[reason] += 1
            else:
                st.allowed += 1
            if qname:
                st.domains[qname.lower()] += 1
                if len(st.domains) > self._max_domains:
                    # Keep only the most common to bound memory.
                    st.domains = Counter(
                        dict(st.domains.most_common(self._max_domains))
                    )

    def snapshot(self) -> list[DeviceStat]:
        with self._lock:
            return list(self._devices.values())

    def get(self, key: str) -> DeviceStat | None:
        with self._lock:
            return self._devices.get(key.lower())

    def reset(self) -> None:
        with self._lock:
            self._devices.clear()

    # --- persistence -------------------------------------------------
    def save(self, path: Path | None = None) -> None:
        path = path or stats_path()
        with self._lock:
            data = {
                "saved": time.time(),
                "devices": [s.to_dict() for s in self._devices.values()],
            }
        from .storage import _write_private
        _write_private(Path(path), json.dumps(data))

    def load(self, path: Path | None = None) -> None:
        path = path or stats_path()
        if not path.exists():
            return
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
        except (json.JSONDecodeError, OSError):
            return
        with self._lock:
            self._devices = {
                s["key"].lower(): DeviceStat.from_dict(s)
                for s in data.get("devices", [])
            }

    @staticmethod
    def load_snapshot(path: Path | None = None) -> list[DeviceStat]:
        c = StatsCollector()
        c.load(path)
        return c.snapshot()
