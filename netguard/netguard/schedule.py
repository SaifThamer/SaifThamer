"""Time-window scheduling for blocking.

A Schedule is active on certain weekdays between a start and end time. While it
is active it either blocks a specific device or enables extra blocked
categories. Windows may cross midnight (start > end), e.g. 22:00–07:00.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from datetime import datetime, time

# 0 = Monday ... 6 = Sunday (matches datetime.weekday()).
WEEKDAY_LABELS = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"]

ACTION_BLOCK_DEVICE = "block_device"
ACTION_BLOCK_CATEGORIES = "block_categories"


def parse_hhmm(value: str) -> time:
    hh, mm = value.strip().split(":")
    return time(int(hh), int(mm))


@dataclass
class Schedule:
    name: str = ""
    days: list[int] = field(default_factory=list)  # weekday ints
    start: str = "00:00"  # "HH:MM"
    end: str = "00:00"    # "HH:MM"
    action: str = ACTION_BLOCK_CATEGORIES
    target_mac: str = ""            # for ACTION_BLOCK_DEVICE
    categories: list[str] = field(default_factory=list)  # for categories
    enabled: bool = True

    def is_active(self, now: datetime) -> bool:
        if not self.enabled or not self.days:
            return False
        start = parse_hhmm(self.start)
        end = parse_hhmm(self.end)
        cur = now.time()
        wd = now.weekday()
        if start == end:
            return False  # empty window
        if start < end:
            # Same-day window.
            return wd in self.days and start <= cur < end
        # Overnight window: active from start today, or before end "today"
        # which belongs to the previous day's schedule entry.
        prev_wd = (wd - 1) % 7
        if cur >= start:
            return wd in self.days
        if cur < end:
            return prev_wd in self.days
        return False

    def to_dict(self) -> dict:
        return {
            "name": self.name,
            "days": list(self.days),
            "start": self.start,
            "end": self.end,
            "action": self.action,
            "target_mac": self.target_mac.lower(),
            "categories": list(self.categories),
            "enabled": self.enabled,
        }

    @classmethod
    def from_dict(cls, data: dict) -> "Schedule":
        return cls(
            name=data.get("name", ""),
            days=[int(d) for d in data.get("days", [])],
            start=data.get("start", "00:00"),
            end=data.get("end", "00:00"),
            action=data.get("action", ACTION_BLOCK_CATEGORIES),
            target_mac=str(data.get("target_mac", "")).lower(),
            categories=list(data.get("categories", [])),
            enabled=bool(data.get("enabled", True)),
        )

    def describe_window(self) -> str:
        days = ",".join(WEEKDAY_LABELS[d] for d in sorted(self.days))
        return f"{days} {self.start}–{self.end}"


def active_schedules(schedules: list[Schedule], now: datetime) -> list[Schedule]:
    return [s for s in schedules if s.is_active(now)]
