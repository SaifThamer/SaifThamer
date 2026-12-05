"""Load and save configuration to the user's config directory."""

from __future__ import annotations

import json
import os
from dataclasses import dataclass, field, asdict
from pathlib import Path

from .schedule import Schedule

# By default the DNS server answers only clients on local/private networks,
# so it is not an open resolver that could be abused for amplification.
DEFAULT_CLIENT_CIDRS = [
    "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16",
    "169.254.0.0/16", "::1/128", "fc00::/7", "fe80::/10",
]


def _write_private(path: Path, text: str) -> None:
    """Write text, then restrict the file to the owner (0600) where supported."""
    path.write_text(text, encoding="utf-8")
    try:
        os.chmod(path, 0o600)
    except OSError:
        pass  # e.g. Windows / unusual filesystems


def config_dir() -> Path:
    base = os.environ.get("XDG_CONFIG_HOME") or os.path.join(
        os.path.expanduser("~"), ".config"
    )
    d = Path(base) / "netguard"
    d.mkdir(parents=True, exist_ok=True)
    return d


def config_path() -> Path:
    return config_dir() / "config.json"


@dataclass
class DeviceRule:
    """A per-device policy, keyed by MAC address elsewhere.

    mode:
        "allow"   - no filtering for this device
        "filter"  - apply the globally enabled categories + custom list
        "block"   - refuse all DNS lookups (device cannot resolve names)
    """

    name: str = ""
    mode: str = "filter"
    # Domains blocked for THIS device only (regardless of mode, except a
    # whole-device block which blocks everything anyway).
    blocked_domains: list[str] = field(default_factory=list)


@dataclass
class Config:
    listen_host: str = "0.0.0.0"
    listen_port: int = 5353
    upstream: str = "1.1.1.1"
    upstream_port: int = 53
    # When True all filtering is paused: every query is allowed (forwarded).
    paused: bool = False
    # Auto-start the DNS server when the app launches.
    autostart_server: bool = False
    # Auto-point this computer's DNS at NetGuard on launch (needs admin/root).
    auto_protect: bool = False
    # Category key -> enabled globally
    enabled_categories: dict[str, bool] = field(default_factory=dict)
    # Extra base domains the user added, applied in "filter" mode
    custom_blocklist: list[str] = field(default_factory=list)
    # MAC (lower-case) -> DeviceRule
    device_rules: dict[str, DeviceRule] = field(default_factory=dict)
    # Time-window blocking schedules
    schedules: list[Schedule] = field(default_factory=list)
    # Client networks allowed to query this resolver (CIDRs). Default: private.
    allowed_client_cidrs: list[str] = field(
        default_factory=lambda: list(DEFAULT_CLIENT_CIDRS)
    )

    def to_dict(self) -> dict:
        d = asdict(self)
        d["schedules"] = [s.to_dict() for s in self.schedules]
        return d

    @classmethod
    def from_dict(cls, data: dict) -> "Config":
        cfg = cls(
            listen_host=data.get("listen_host", "0.0.0.0"),
            listen_port=int(data.get("listen_port", 5353)),
            upstream=data.get("upstream", "1.1.1.1"),
            upstream_port=int(data.get("upstream_port", 53)),
            paused=bool(data.get("paused", False)),
            autostart_server=bool(data.get("autostart_server", False)),
            auto_protect=bool(data.get("auto_protect", False)),
            allowed_client_cidrs=list(
                data.get("allowed_client_cidrs", DEFAULT_CLIENT_CIDRS)
            ),
            enabled_categories=dict(data.get("enabled_categories", {})),
            custom_blocklist=list(data.get("custom_blocklist", [])),
        )
        for mac, rule in data.get("device_rules", {}).items():
            cfg.device_rules[mac.lower()] = DeviceRule(
                name=rule.get("name", ""),
                mode=rule.get("mode", "filter"),
                blocked_domains=list(rule.get("blocked_domains", [])),
            )
        cfg.schedules = [
            Schedule.from_dict(s) for s in data.get("schedules", [])
        ]
        return cfg


def load_config(path: Path | None = None) -> Config:
    path = path or config_path()
    if not path.exists():
        return Config()
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        return Config.from_dict(data)
    except (json.JSONDecodeError, ValueError, OSError):
        return Config()


def save_config(cfg: Config, path: Path | None = None) -> None:
    path = path or config_path()
    _write_private(
        path, json.dumps(cfg.to_dict(), indent=2, ensure_ascii=False)
    )


def export_config(cfg: Config, path: Path) -> None:
    """Write the current settings to an arbitrary file for sharing/backup."""
    payload = {"netguard_settings_version": 1, **cfg.to_dict()}
    _write_private(
        Path(path), json.dumps(payload, indent=2, ensure_ascii=False)
    )


def import_config(path: Path) -> Config:
    """Load settings from an exported file.

    Raises ValueError if the file is not valid NetGuard settings JSON.
    """
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
    except (json.JSONDecodeError, OSError) as exc:
        raise ValueError(f"cannot read settings file: {exc}") from exc
    if not isinstance(data, dict):
        raise ValueError("settings file must contain a JSON object")
    # Accept both exported files and plain config.json (no version marker).
    return Config.from_dict(data)
