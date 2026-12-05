"""Tests for the hosts-file blocker."""

from __future__ import annotations

from netguard import hostsfile


def test_expand_adds_www_variant():
    assert hostsfile.expand_domains(["facebook.com"]) == [
        "facebook.com", "www.facebook.com"
    ]
    # Given www., still yields base + www, de-duplicated.
    assert hostsfile.expand_domains(["www.x.com"]) == ["x.com", "www.x.com"]


def test_build_section_has_markers_and_sink():
    s = hostsfile.build_block_section(["facebook.com"])
    assert hostsfile.START in s and hostsfile.END in s
    assert "0.0.0.0 facebook.com" in s
    assert "0.0.0.0 www.facebook.com" in s


def test_apply_and_clear_roundtrip(tmp_path):
    hosts = tmp_path / "hosts"
    hosts.write_text("127.0.0.1 localhost\n# user line\n", encoding="utf-8")

    ok, _ = hostsfile.apply_block(["facebook.com", "youtube.com"], path=hosts)
    assert ok
    text = hosts.read_text()
    assert "127.0.0.1 localhost" in text          # existing content preserved
    assert "0.0.0.0 facebook.com" in text
    assert "0.0.0.0 www.youtube.com" in text
    assert hostsfile.current_blocked(hosts) == [
        "facebook.com", "www.facebook.com", "youtube.com", "www.youtube.com"
    ]

    # Re-applying replaces the managed block (no duplication).
    hostsfile.apply_block(["facebook.com"], path=hosts)
    assert hosts.read_text().count("0.0.0.0 facebook.com") == 1

    ok, _ = hostsfile.clear_block(path=hosts)
    assert ok
    out = hosts.read_text()
    assert "127.0.0.1 localhost" in out           # user content kept
    assert hostsfile.START not in out             # managed block gone
    assert hostsfile.current_blocked(hosts) == []


def test_clear_when_absent(tmp_path):
    hosts = tmp_path / "hosts"
    hosts.write_text("127.0.0.1 localhost\n")
    ok, _ = hostsfile.clear_block(path=hosts)
    assert ok
    assert "127.0.0.1 localhost" in hosts.read_text()
