"""Discover devices on the local network.

Discovery is read-only. It prefers the OS neighbour/ARP table (no special
privileges, no packets sent to other hosts), and can optionally run an active
ARP scan via scapy when the app has the rights to do so.
"""

from __future__ import annotations

import ipaddress
import re
import socket
import subprocess
from dataclasses import dataclass


@dataclass
class Device:
    ip: str
    mac: str
    hostname: str = ""

    @property
    def mac_key(self) -> str:
        return self.mac.lower()


# Match MACs with ':' (Linux/macOS) or '-' (Windows `arp -a`) separators.
_MAC_RE = re.compile(r"([0-9a-fA-F]{2}(?:[:-][0-9a-fA-F]{2}){5})")


def _reverse_lookup(ip: str) -> str:
    try:
        return socket.gethostbyaddr(ip)[0]
    except (socket.herror, socket.gaierror, OSError):
        return ""


def parse_neigh_output(text: str) -> list[Device]:
    """Parse the output of `ip neigh` or `arp -a` into devices.

    Handles these formats:
      ip neigh:       192.168.1.10 dev wlan0 lladdr aa:bb:cc:dd:ee:ff REACHABLE
      arp -a (unix):  host (192.168.1.10) at aa:bb:cc:dd:ee:ff [ether] on wlan0
      arp -a (win):   192.168.1.10          aa-bb-cc-dd-ee-ff     dynamic
    """
    devices: dict[str, Device] = {}
    for line in text.splitlines():
        mac_match = _MAC_RE.search(line)
        if not mac_match:
            continue
        # Normalize Windows hyphen MACs to the ':' form used everywhere else.
        mac = mac_match.group(1).lower().replace("-", ":")
        if mac in ("00:00:00:00:00:00", "ff:ff:ff:ff:ff:ff"):
            continue
        ip = ""
        ip_match = re.search(r"\(?(\d{1,3}(?:\.\d{1,3}){3})\)?", line)
        if ip_match:
            ip = ip_match.group(1)
        if not ip:
            continue
        # Skip incomplete/failed entries.
        if "FAILED" in line.upper() or "INCOMPLETE" in line.upper():
            continue
        devices[mac] = Device(ip=ip, mac=mac)
    return list(devices.values())


def from_system_table() -> list[Device]:
    """Read the current neighbour table without sending any packets."""
    for cmd in (["ip", "neigh"], ["arp", "-a"]):
        try:
            out = subprocess.run(
                cmd, capture_output=True, text=True, timeout=5
            )
        except (FileNotFoundError, subprocess.SubprocessError):
            continue
        if out.returncode == 0 and out.stdout.strip():
            devices = parse_neigh_output(out.stdout)
            if devices:
                return devices
    return []


def active_scan(cidr: str, timeout: float = 3.0) -> list[Device]:
    """Active ARP sweep of *cidr* using scapy. Requires privileges.

    Raises RuntimeError if scapy is unavailable or the scan is not permitted.
    """
    try:
        from scapy.all import ARP, Ether, srp  # type: ignore
    except Exception as exc:  # pragma: no cover - import guard
        raise RuntimeError(f"scapy unavailable: {exc}") from exc

    try:
        ipaddress.ip_network(cidr, strict=False)
    except ValueError as exc:
        raise RuntimeError(f"invalid network {cidr!r}: {exc}") from exc

    pkt = Ether(dst="ff:ff:ff:ff:ff:ff") / ARP(pdst=cidr)
    try:
        answered, _ = srp(pkt, timeout=timeout, verbose=False)
    except PermissionError as exc:
        raise RuntimeError(
            "active scan needs elevated privileges (run as admin/root)"
        ) from exc
    devices: dict[str, Device] = {}
    for _, rcv in answered:
        mac = rcv.hwsrc.lower()
        devices[mac] = Device(ip=rcv.psrc, mac=mac)
    return list(devices.values())


def enrich_hostnames(devices: list[Device]) -> list[Device]:
    for d in devices:
        if not d.hostname:
            d.hostname = _reverse_lookup(d.ip)
    return devices
