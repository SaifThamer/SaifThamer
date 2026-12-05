"""Tests for the non-GUI core: blocklists, filter engine, discovery parsing."""

from __future__ import annotations

from netguard import blocklists, discovery
from netguard.dns_filter import FilterEngine
from netguard.storage import Config, DeviceRule


def test_suffix_match():
    s = {"facebook.com"}
    assert blocklists.is_blocked_by("facebook.com", s)
    assert blocklists.is_blocked_by("www.facebook.com", s)
    assert blocklists.is_blocked_by("m.facebook.com", s)
    assert not blocklists.is_blocked_by("notfacebook.com", s)
    assert not blocklists.is_blocked_by("facebook.com.evil.com", s)


def test_normalize():
    assert blocklists.normalize("WWW.Example.COM.") == "example.com"


def _engine(cfg: Config, mac_map=None):
    mac_map = mac_map or {}
    return FilterEngine(cfg, lambda ip: mac_map.get(ip))


def test_category_blocking():
    cfg = Config(enabled_categories={"social": True})
    eng = _engine(cfg)
    assert eng.decide("10.0.0.5", "instagram.com")[0] == "block"
    assert eng.decide("10.0.0.5", "example.com")[0] == "allow"


def test_category_disabled_allows():
    cfg = Config(enabled_categories={"social": False})
    eng = _engine(cfg)
    assert eng.decide("10.0.0.5", "instagram.com")[0] == "allow"


def test_custom_blocklist():
    cfg = Config(custom_blocklist=["example.net"])
    eng = _engine(cfg)
    assert eng.decide("10.0.0.5", "api.example.net")[0] == "block"


def test_device_block_mode_blocks_everything():
    cfg = Config(device_rules={"aa:bb:cc:dd:ee:ff": DeviceRule(mode="block")})
    eng = _engine(cfg, {"10.0.0.9": "aa:bb:cc:dd:ee:ff"})
    action, reason = eng.decide("10.0.0.9", "example.com")
    assert action == "block" and reason == "device-blocked"


def test_device_allow_mode_bypasses_categories():
    cfg = Config(
        enabled_categories={"social": True},
        device_rules={"aa:bb:cc:dd:ee:ff": DeviceRule(mode="allow")},
    )
    eng = _engine(cfg, {"10.0.0.9": "aa:bb:cc:dd:ee:ff"})
    assert eng.decide("10.0.0.9", "instagram.com")[0] == "allow"


def test_unknown_device_defaults_to_filter():
    cfg = Config(enabled_categories={"social": True})
    eng = _engine(cfg)
    assert eng.decide("10.0.0.99", "tiktok.com")[0] == "block"


def test_parse_ip_neigh():
    text = (
        "192.168.1.10 dev wlan0 lladdr aa:bb:cc:dd:ee:ff REACHABLE\n"
        "192.168.1.20 dev wlan0 lladdr 11:22:33:44:55:66 STALE\n"
        "192.168.1.30 dev wlan0  FAILED\n"
    )
    devs = discovery.parse_neigh_output(text)
    macs = {d.mac for d in devs}
    assert macs == {"aa:bb:cc:dd:ee:ff", "11:22:33:44:55:66"}


def test_parse_arp_a():
    text = "router (192.168.1.1) at a0:b1:c2:d3:e4:f5 [ether] on en0\n"
    devs = discovery.parse_neigh_output(text)
    assert devs[0].ip == "192.168.1.1"
    assert devs[0].mac == "a0:b1:c2:d3:e4:f5"


def test_device_specific_domain_block():
    from netguard.dns_filter import FilterEngine
    from netguard.storage import Config, DeviceRule
    cfg = Config(device_rules={
        "aa:bb:cc:dd:ee:01": DeviceRule(name="Kid", blocked_domains=["facebook.com"]),
    })
    mac_map = {"10.0.0.1": "aa:bb:cc:dd:ee:01", "10.0.0.2": "bb:bb:bb:bb:bb:bb"}
    eng = FilterEngine(cfg, lambda ip: mac_map.get(ip))
    # Blocked for the targeted device (and its subdomains)...
    assert eng.decide("10.0.0.1", "facebook.com") == ("block", "device-site")
    assert eng.decide("10.0.0.1", "www.facebook.com")[0] == "block"
    # ...but allowed for every other device.
    assert eng.decide("10.0.0.2", "facebook.com")[0] == "allow"
    # Other domains for the targeted device are unaffected.
    assert eng.decide("10.0.0.1", "example.com")[0] == "allow"


def test_device_blocked_domain_roundtrip():
    from netguard.storage import Config, DeviceRule
    cfg = Config(device_rules={"aa": DeviceRule(blocked_domains=["x.com", "y.com"])})
    back = Config.from_dict(cfg.to_dict())
    assert back.device_rules["aa"].blocked_domains == ["x.com", "y.com"]


def test_parse_windows_arp():
    # Windows `arp -a` uses hyphen-separated MACs and an interface header.
    text = (
        "Interface: 192.168.1.10 --- 0x5\n"
        "  Internet Address      Physical Address      Type\n"
        "  192.168.1.1           a0-b1-c2-d3-e4-f5     dynamic\n"
        "  192.168.1.77          aa-bb-cc-dd-ee-03     dynamic\n"
        "  192.168.1.255         ff-ff-ff-ff-ff-ff     static\n"
    )
    devs = {d.ip: d.mac for d in discovery.parse_neigh_output(text)}
    assert devs["192.168.1.1"] == "a0:b1:c2:d3:e4:f5"   # normalized to colons
    assert devs["192.168.1.77"] == "aa:bb:cc:dd:ee:03"
    assert "255.255.255.255" not in devs                 # broadcast skipped
