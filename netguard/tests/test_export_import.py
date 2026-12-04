"""Tests for settings export / import."""

from __future__ import annotations

import json

import pytest

from netguard.schedule import ACTION_BLOCK_DEVICE, Schedule
from netguard.storage import (
    Config, DeviceRule, export_config, import_config,
)


def _rich_config() -> Config:
    return Config(
        listen_port=53,
        upstream="9.9.9.9",
        enabled_categories={"social": True, "ads": False},
        custom_blocklist=["bad.example.com"],
        device_rules={"aa:bb:cc:dd:ee:ff": DeviceRule(name="Tablet", mode="block")},
        schedules=[
            Schedule(name="Bedtime", days=[0, 1], start="22:00", end="07:00",
                     action=ACTION_BLOCK_DEVICE, target_mac="aa:bb:cc:dd:ee:ff")
        ],
    )


def test_export_then_import_roundtrip(tmp_path):
    cfg = _rich_config()
    path = tmp_path / "settings.json"
    export_config(cfg, path)

    back = import_config(path)
    assert back.listen_port == 53
    assert back.upstream == "9.9.9.9"
    assert back.enabled_categories == {"social": True, "ads": False}
    assert back.custom_blocklist == ["bad.example.com"]
    assert back.device_rules["aa:bb:cc:dd:ee:ff"].name == "Tablet"
    assert back.device_rules["aa:bb:cc:dd:ee:ff"].mode == "block"
    assert back.schedules[0].name == "Bedtime"
    assert back.schedules[0].target_mac == "aa:bb:cc:dd:ee:ff"


def test_export_adds_version_marker(tmp_path):
    path = tmp_path / "s.json"
    export_config(Config(), path)
    data = json.loads(path.read_text())
    assert data["netguard_settings_version"] == 1


def test_import_plain_config_without_marker(tmp_path):
    path = tmp_path / "config.json"
    path.write_text(json.dumps({"upstream": "8.8.8.8"}))
    cfg = import_config(path)
    assert cfg.upstream == "8.8.8.8"


def test_import_invalid_json_raises(tmp_path):
    path = tmp_path / "broken.json"
    path.write_text("{ not json")
    with pytest.raises(ValueError):
        import_config(path)


def test_import_non_object_raises(tmp_path):
    path = tmp_path / "list.json"
    path.write_text("[1, 2, 3]")
    with pytest.raises(ValueError):
        import_config(path)


def test_import_missing_file_raises(tmp_path):
    with pytest.raises(ValueError):
        import_config(tmp_path / "nope.json")
