"""Tests for the activity time-series."""

from __future__ import annotations

from netguard.timeseries import TimeSeries, bucket_start


def test_bucket_start_aligns():
    assert bucket_start(1000, 60) == 960
    assert bucket_start(1019, 60) == 960
    assert bucket_start(1020, 60) == 1020


def test_record_into_buckets():
    ts = TimeSeries(width=60)
    base = 10_000 * 60  # aligned
    ts.record("allow", base + 5)
    ts.record("allow", base + 10)
    ts.record("block", base + 20)
    ts.record("block", base + 65)   # next bucket
    s = ts.series(2, now=base + 65)
    assert s[0][1:] == (2, 1)        # first bucket: 2 allowed, 1 blocked
    assert s[1][1:] == (0, 1)        # second bucket: 0 allowed, 1 blocked


def test_series_fills_gaps_with_zero():
    ts = TimeSeries(width=60)
    base = 10_000 * 60
    ts.record("allow", base)
    s = ts.series(3, now=base + 2 * 60)
    assert len(s) == 3
    assert s[0][1:] == (1, 0)
    assert s[1][1:] == (0, 0)
    assert s[2][1:] == (0, 0)


def test_totals():
    ts = TimeSeries(width=60)
    base = 10_000 * 60
    for _ in range(3):
        ts.record("allow", base)
    ts.record("block", base + 60)
    assert ts.totals(2, now=base + 60) == (3, 1)


def test_trim_bounds_buckets():
    ts = TimeSeries(width=60, max_buckets=5)
    base = 10_000 * 60
    for i in range(20):
        ts.record("allow", base + i * 60)
    # Only the most recent buckets are kept.
    assert len(ts._buckets) <= 5


def test_persistence_roundtrip(tmp_path):
    path = tmp_path / "timeline.json"
    ts = TimeSeries(width=60)
    base = 10_000 * 60
    ts.record("allow", base)
    ts.record("block", base)
    ts.save(path)

    series = TimeSeries.load_series(1, path)[-1]
    # Note: load_series uses real 'now', so just check the bucket survived.
    loaded = TimeSeries()
    loaded.load(path)
    assert loaded.series(1, now=base)[-1][1:] == (1, 1)


def test_reset():
    ts = TimeSeries()
    ts.record("allow")
    ts.reset()
    assert ts._buckets == {}
