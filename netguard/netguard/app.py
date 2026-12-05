"""Application state tying discovery, filtering and storage together."""

from __future__ import annotations

from typing import Optional

from . import discovery
from .discovery import Device
import subprocess
import sys

from . import hostsfile, sysdns
from .dns_filter import DNSFilterServer, FilterEngine
from .schedule import Schedule
from .storage import Config, DeviceRule, load_config, save_config


class AppState:
    def __init__(self, cfg: Optional[Config] = None):
        self.cfg = cfg or load_config()
        self.devices: list[Device] = []
        self._ip_to_mac: dict[str, str] = {}
        self.engine = FilterEngine(self.cfg, self._resolve_mac)
        self.server = DNSFilterServer(self.engine)

    # --- discovery ---------------------------------------------------
    def _resolve_mac(self, ip: str) -> Optional[str]:
        return self._ip_to_mac.get(ip)

    def refresh_devices(self, active_cidr: Optional[str] = None) -> list[Device]:
        found = discovery.from_system_table()
        if active_cidr:
            try:
                scanned = discovery.active_scan(active_cidr)
                by_mac = {d.mac_key: d for d in found}
                for d in scanned:
                    by_mac.setdefault(d.mac_key, d)
                found = list(by_mac.values())
            except RuntimeError:
                pass
        discovery.enrich_hostnames(found)
        found.sort(key=lambda d: tuple(int(p) for p in d.ip.split(".")))
        self.devices = found
        self._ip_to_mac = {d.ip: d.mac_key for d in found}
        return found

    # --- rules & settings -------------------------------------------
    def set_device_mode(self, mac: str, mode: str, name: str = "") -> None:
        mac = mac.lower()
        rule = self.cfg.device_rules.get(mac) or DeviceRule()
        rule.mode = mode
        if name:
            rule.name = name
        self.cfg.device_rules[mac] = rule

    def add_device_blocked_domain(self, mac: str, domain: str) -> None:
        mac = mac.lower()
        domain = domain.strip().lower().rstrip(".")
        if not domain:
            return
        rule = self.cfg.device_rules.get(mac) or DeviceRule()
        if domain not in rule.blocked_domains:
            rule.blocked_domains.append(domain)
        self.cfg.device_rules[mac] = rule

    def remove_device_blocked_domain(self, mac: str, domain: str) -> None:
        rule = self.cfg.device_rules.get(mac.lower())
        if rule and domain in rule.blocked_domains:
            rule.blocked_domains.remove(domain)

    def device_blocked_domains(self, mac: str) -> list[str]:
        rule = self.cfg.device_rules.get(mac.lower())
        return list(rule.blocked_domains) if rule else []

    def set_category(self, key: str, enabled: bool) -> None:
        self.cfg.enabled_categories[key] = enabled

    def add_custom_domain(self, domain: str) -> None:
        domain = domain.strip().lower().rstrip(".")
        if domain and domain not in self.cfg.custom_blocklist:
            self.cfg.custom_blocklist.append(domain)

    def remove_custom_domain(self, domain: str) -> None:
        if domain in self.cfg.custom_blocklist:
            self.cfg.custom_blocklist.remove(domain)

    # --- schedules ---------------------------------------------------
    def add_schedule(self, schedule: Schedule) -> None:
        self.cfg.schedules.append(schedule)

    def remove_schedule(self, index: int) -> None:
        if 0 <= index < len(self.cfg.schedules):
            del self.cfg.schedules[index]

    def toggle_schedule(self, index: int, enabled: bool) -> None:
        if 0 <= index < len(self.cfg.schedules):
            self.cfg.schedules[index].enabled = enabled

    def set_paused(self, paused: bool) -> None:
        self.cfg.paused = paused

    def save(self) -> None:
        save_config(self.cfg)

    def reload_config(self) -> bool:
        """Re-read config from disk into the live engine.

        Returns True when the listen host/port changed (caller must restart
        the server for it to take effect). Rules, categories, custom domains
        and schedules apply immediately via the shared engine reference.
        """
        new = load_config()
        host_or_port_changed = (
            new.listen_host != self.cfg.listen_host
            or new.listen_port != self.cfg.listen_port
        )
        self.cfg = new
        self.engine.cfg = new
        return host_or_port_changed

    # --- server ------------------------------------------------------
    def start_server(self) -> None:
        self.server.start()

    def stop_server(self) -> None:
        self.server.stop()

    # --- one-click protection ---------------------------------------
    def protect_computer(self) -> tuple[bool, str]:
        """Ensure the server is up on port 53, then point system DNS at it.

        Returns (ok, message). DNS is only changed if the server is actually
        listening, so networking is never pointed at a dead resolver.
        """
        if self.cfg.listen_port != 53:
            self.cfg.listen_port = 53
        if not self.server.is_running:
            try:
                self.start_server()
            except OSError as exc:
                return False, (
                    f"Could not bind DNS port 53: {exc}. "
                    "Run NetGuard as administrator."
                )
        ok, msg = sysdns.apply_protection()
        if not ok:
            # Leave the server running but report the DNS failure.
            return False, msg
        self.save()
        return True, msg

    def unprotect_computer(self) -> tuple[bool, str]:
        return sysdns.restore_protection()

    # --- whole-network filtering (via the router) -------------------
    def enable_network_filtering(self) -> tuple[bool, str, str]:
        """Prepare this PC to filter the whole network: bind 0.0.0.0:53 and
        open the firewall. Returns (ok, message, lan_ip). The router still has
        to point its DNS at lan_ip (that part is done on the router).
        """
        self.cfg.listen_host = "0.0.0.0"
        self.cfg.listen_port = 53
        ip = sysdns.local_ip()
        if not self.server.is_running:
            try:
                self.start_server()
            except OSError as exc:
                return False, (
                    f"Could not bind DNS port 53: {exc}. "
                    "Run NetGuard as administrator."
                ), ip
        ok, msg = sysdns.allow_dns_through_firewall()
        self.save()
        return ok, msg, ip

    def disable_network_filtering(self) -> tuple[bool, str]:
        return sysdns.remove_dns_firewall()

    # --- reliable local blocking via the hosts file -----------------
    def block_on_this_computer(self) -> tuple[bool, str]:
        """Write the custom blocklist to the system hosts file (needs admin).

        This is the most reliable way to block sites on a single machine,
        independent of any DNS server or network settings.
        """
        if not self.cfg.custom_blocklist:
            return False, (
                "Add the sites to block in the Filtering tab "
                "(Custom blocked domains) first."
            )
        ok, msg = hostsfile.apply_block(self.cfg.custom_blocklist)
        if ok and sys.platform == "win32":
            try:
                subprocess.run(["ipconfig", "/flushdns"], capture_output=True,
                               timeout=15)
            except (FileNotFoundError, subprocess.SubprocessError):
                pass
        return ok, msg

    def unblock_on_this_computer(self) -> tuple[bool, str]:
        ok, msg = hostsfile.clear_block()
        if ok and sys.platform == "win32":
            try:
                subprocess.run(["ipconfig", "/flushdns"], capture_output=True,
                               timeout=15)
            except (FileNotFoundError, subprocess.SubprocessError):
                pass
        return ok, msg
