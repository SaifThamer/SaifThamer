"""Tests for per-device DNS activity statistics."""

from __future__ import annotations

from netguard.stats import DeviceStat, StatsCollector


def test_record_counts_allowed_and_blocked():
    c = StatsCollector()
    c.record("10.0.0.5", "aa:bb:cc:dd:ee:ff", "example.com", "allow", "")
    c.record("10.0.0.5", "aa:bb:cc:dd:ee:ff", "tiktok.com", "block", "social")
    c.record("10.0.0.5", "aa:bb:cc:dd:ee:ff", "tiktok.com", "block", "social")
    st = c.get("aa:bb:cc:dd:ee:ff")
    assert st is not None
    assert st.queries == 3
    assert st.allowed == 1
    assert st.blocked == 2
    assert st.top_domains(1) == [("tiktok.com", 2)]
    assert st.top_blocked_reasons(1) == [("social", 2)]


def test_keys_by_ip_when_mac_unknown():
    c = StatsCollector()
    c.record("10.0.0.9", None, "example.com", "allow", "")
    assert c.get("10.0.0.9") is not None
    assert c.get("aa:bb:cc:dd:ee:ff") is None


def test_separate_devices_tracked_independently():
    c = StatsCollector()
    c.record("10.0.0.1", "aa:aa:aa:aa:aa:aa", "a.com", "allow", "")
    c.record("10.0.0.2", "bb:bb:bb:bb:bb:bb", "b.com", "block", "ads")
    snap = {s.key: s for s in c.snapshot()}
    assert snap["aa:aa:aa:aa:aa:aa"].allowed == 1
    assert snap["bb:bb:bb:bb:bb:bb"].blocked == 1


def test_domain_cap_bounds_memory():
    c = StatsCollector(max_domains_per_device=10)
    for i in range(50):
        c.record("10.0.0.1", "aa:aa:aa:aa:aa:aa", f"d{i}.com", "allow", "")
    st = c.get("aa:aa:aa:aa:aa:aa")
    assert len(st.domains) <= 10
    assert st.queries == 50


def test_persistence_roundtrip(tmp_path):
    path = tmp_path / "stats.json"
    c = StatsCollector()
    c.record("10.0.0.5", "aa:bb:cc:dd:ee:ff", "tiktok.com", "block", "social")
    c.save(path)

    loaded = StatsCollector.load_snapshot(path)
    assert len(loaded) == 1
    assert loaded[0].blocked == 1
    assert loaded[0].key == "aa:bb:cc:dd:ee:ff"


def test_reset_clears():
    c = StatsCollector()
    c.record("10.0.0.5", None, "x.com", "allow", "")
    c.reset()
    assert c.snapshot() == []


def test_devicestat_dict_roundtrip():
    s = DeviceStat(key="aa", queries=5, blocked=2, allowed=3)
    s.domains.update({"x.com": 3, "y.com": 2})
    back = DeviceStat.from_dict(s.to_dict())
    assert back.queries == 5 and back.blocked == 2
    assert back.domains["x.com"] == 3
