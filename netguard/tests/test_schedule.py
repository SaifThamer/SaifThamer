"""Tests for time-window scheduling."""

from __future__ import annotations

from datetime import datetime

from netguard import schedule
from netguard.dns_filter import FilterEngine
from netguard.schedule import (
    ACTION_BLOCK_CATEGORIES, ACTION_BLOCK_DEVICE, Schedule,
)
from netguard.storage import Config, DeviceRule

# A reference clock: Wednesday 2024-01-03 is weekday()==2.
WED = datetime(2024, 1, 3, 21, 0)   # 21:00
WED_MORNING = datetime(2024, 1, 3, 6, 30)
THU_EARLY = datetime(2024, 1, 4, 6, 30)


def test_same_day_window_active():
    s = Schedule(days=[2], start="20:00", end="22:00")
    assert s.is_active(datetime(2024, 1, 3, 21, 0))
    assert not s.is_active(datetime(2024, 1, 3, 19, 0))
    assert not s.is_active(datetime(2024, 1, 3, 22, 0))  # end exclusive


def test_wrong_day_inactive():
    s = Schedule(days=[0], start="20:00", end="22:00")  # Monday only
    assert not s.is_active(WED)


def test_overnight_window():
    # 22:00 -> 07:00, active Wednesday nights.
    s = Schedule(days=[2], start="22:00", end="07:00")
    assert s.is_active(datetime(2024, 1, 3, 23, 30))   # Wed late
    assert s.is_active(datetime(2024, 1, 4, 6, 0))      # Thu early (prev day)
    assert not s.is_active(datetime(2024, 1, 4, 8, 0))  # after end
    assert not s.is_active(datetime(2024, 1, 3, 21, 0)) # before start


def test_disabled_schedule_never_active():
    s = Schedule(days=[2], start="00:00", end="23:59", enabled=False)
    assert not s.is_active(WED)


def test_engine_blocks_device_during_window():
    cfg = Config(
        schedules=[
            Schedule(
                days=[2], start="20:00", end="22:00",
                action=ACTION_BLOCK_DEVICE, target_mac="aa:bb:cc:dd:ee:ff",
            )
        ]
    )
    eng = FilterEngine(
        cfg, lambda ip: "aa:bb:cc:dd:ee:ff", now_fn=lambda: WED
    )
    action, reason = eng.decide("10.0.0.5", "example.com")
    assert action == "block" and reason == "device-blocked@schedule"


def test_engine_allows_device_outside_window():
    cfg = Config(
        schedules=[
            Schedule(
                days=[2], start="20:00", end="22:00",
                action=ACTION_BLOCK_DEVICE, target_mac="aa:bb:cc:dd:ee:ff",
            )
        ]
    )
    eng = FilterEngine(
        cfg, lambda ip: "aa:bb:cc:dd:ee:ff", now_fn=lambda: WED_MORNING
    )
    assert eng.decide("10.0.0.5", "example.com")[0] == "allow"


def test_engine_scheduled_category_block():
    cfg = Config(
        schedules=[
            Schedule(
                days=[2], start="20:00", end="22:00",
                action=ACTION_BLOCK_CATEGORIES, categories=["social"],
            )
        ]
    )
    eng = FilterEngine(cfg, lambda ip: None, now_fn=lambda: WED)
    action, reason = eng.decide("10.0.0.5", "instagram.com")
    assert action == "block" and reason == "social@schedule"
    # Outside the window the same query is allowed.
    eng2 = FilterEngine(cfg, lambda ip: None, now_fn=lambda: WED_MORNING)
    assert eng2.decide("10.0.0.5", "instagram.com")[0] == "allow"


def test_schedule_roundtrip():
    s = Schedule(
        name="Bedtime", days=[0, 1, 2, 3, 4], start="22:00", end="07:00",
        action=ACTION_BLOCK_DEVICE, target_mac="AA:BB:CC:DD:EE:FF",
    )
    back = Schedule.from_dict(s.to_dict())
    assert back.name == "Bedtime"
    assert back.target_mac == "aa:bb:cc:dd:ee:ff"
    assert back.days == [0, 1, 2, 3, 4]
    assert back.describe_window() == "Mon,Tue,Wed,Thu,Fri 22:00–07:00"
