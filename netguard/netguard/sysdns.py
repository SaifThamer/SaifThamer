"""Automatically point this computer's DNS at NetGuard (and restore it).

"Protecting" the computer means setting the active network adapter's DNS server
to NetGuard's address so the OS resolver sends every lookup through the filter.
This is an OS-level change that needs administrator/root rights; it is fully
reversible via restore (back to DHCP/automatic).

The command builders and the interface parser are pure functions so they can be
unit-tested on any platform; only run() actually executes anything.
"""

from __future__ import annotations

import socket
import subprocess
import sys

LOCAL_IP = "127.0.0.1"
FW_RULE_NAME = "NetGuard DNS"


def local_ip() -> str:
    """This machine's LAN IP (the one other devices would point their DNS at)."""
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("8.8.8.8", 80))
        ip = s.getsockname()[0]
        s.close()
        return ip
    except OSError:
        return "127.0.0.1"


def firewall_commands(platform: str, action: str) -> list[list[str]]:
    """Commands to allow/remove inbound UDP 53 so other devices can reach us."""
    if platform == "win32":
        if action == "allow":
            return [[
                "netsh", "advfirewall", "firewall", "add", "rule",
                f"name={FW_RULE_NAME}", "dir=in", "action=allow",
                "protocol=UDP", "localport=53",
            ]]
        return [[
            "netsh", "advfirewall", "firewall", "delete", "rule",
            f"name={FW_RULE_NAME}",
        ]]
    # Linux/macOS firewalls vary; handled as best-effort / documented.
    return []


def allow_dns_through_firewall(platform: str | None = None) -> tuple[bool, str]:
    platform = platform or sys.platform
    cmds = firewall_commands(platform, "allow")
    if not cmds:
        return True, "No firewall change needed on this platform."
    for cmd in cmds:
        ok, msg = _run(cmd)
        if not ok:
            hint = " (run as administrator)" if platform == "win32" else ""
            return False, f"{msg}{hint}"
    return True, "Firewall now allows devices to use this filter (UDP 53)."


def remove_dns_firewall(platform: str | None = None) -> tuple[bool, str]:
    platform = platform or sys.platform
    for cmd in firewall_commands(platform, "remove"):
        _run(cmd)
    return True, "Firewall rule removed."


# --- pure helpers (testable) -----------------------------------------
def parse_windows_interfaces(text: str) -> list[str]:
    """Return the names of connected interfaces from `netsh interface show
    interface` output."""
    names = []
    for line in text.splitlines():
        parts = line.split()
        if len(parts) < 4:
            continue
        if parts[0].lower() in ("admin", "admin state") or "---" in line:
            continue
        state = parts[1]
        # Columns: Admin-State  State  Type  Interface-Name(may have spaces)
        name = line.split(None, 3)[3].strip()
        if state.lower() == "connected" and name.lower() != "loopback":
            names.append(name)
    return names


def apply_commands(platform: str, interface: str, ip: str = LOCAL_IP) -> list[list[str]]:
    """Commands that set DNS to *ip* on the given platform/interface."""
    if platform == "win32":
        return [
            ["netsh", "interface", "ip", "set", "dns",
             f"name={interface}", "static", ip, "primary"],
            ["ipconfig", "/flushdns"],
        ]
    if platform == "darwin":
        return [
            ["networksetup", "-setdnsservers", interface, ip],
            ["dscacheutil", "-flushcache"],
        ]
    # linux / other
    return [["__write_resolv__", ip]]


def restore_commands(platform: str, interface: str) -> list[list[str]]:
    """Commands that revert DNS to automatic (DHCP)."""
    if platform == "win32":
        return [
            ["netsh", "interface", "ip", "set", "dns",
             f"name={interface}", "dhcp"],
            ["ipconfig", "/flushdns"],
        ]
    if platform == "darwin":
        return [
            ["networksetup", "-setdnsservers", interface, "Empty"],
            ["dscacheutil", "-flushcache"],
        ]
    return [["__restore_resolv__"]]


# --- execution -------------------------------------------------------
def _run(cmd: list[str]) -> tuple[bool, str]:
    try:
        r = subprocess.run(cmd, capture_output=True, text=True, timeout=20)
    except (FileNotFoundError, subprocess.SubprocessError) as exc:
        return False, f"{cmd[0]}: {exc}"
    if r.returncode != 0:
        return False, (r.stderr or r.stdout or f"{cmd[0]} failed").strip()
    return True, ""


def _linux_write_resolv(ip: str) -> tuple[bool, str]:
    from pathlib import Path
    resolv = Path("/etc/resolv.conf")
    backup = Path("/etc/resolv.conf.netguard.bak")
    try:
        if resolv.exists() and not backup.exists():
            backup.write_text(resolv.read_text())
        resolv.write_text(f"nameserver {ip}\n")
        return True, ""
    except OSError as exc:
        return False, f"/etc/resolv.conf: {exc} (need root)"


def _linux_restore_resolv() -> tuple[bool, str]:
    from pathlib import Path
    resolv = Path("/etc/resolv.conf")
    backup = Path("/etc/resolv.conf.netguard.bak")
    try:
        if backup.exists():
            resolv.write_text(backup.read_text())
            backup.unlink()
        return True, ""
    except OSError as exc:
        return False, f"/etc/resolv.conf: {exc} (need root)"


def active_interface(platform: str | None = None) -> str | None:
    platform = platform or sys.platform
    if platform == "win32":
        ok, _ = True, None
        try:
            r = subprocess.run(
                ["netsh", "interface", "show", "interface"],
                capture_output=True, text=True, timeout=15,
            )
        except (FileNotFoundError, subprocess.SubprocessError):
            return None
        names = parse_windows_interfaces(r.stdout)
        return names[0] if names else None
    if platform == "darwin":
        # Prefer Wi-Fi, else the first active service.
        try:
            r = subprocess.run(
                ["networksetup", "-listallnetworkservices"],
                capture_output=True, text=True, timeout=15,
            )
        except (FileNotFoundError, subprocess.SubprocessError):
            return None
        services = [s for s in r.stdout.splitlines()[1:] if s and "*" not in s]
        for pref in ("Wi-Fi", "Ethernet"):
            if pref in services:
                return pref
        return services[0] if services else None
    return "linux"  # placeholder; resolv.conf is interface-agnostic


def apply_protection(platform: str | None = None) -> tuple[bool, str]:
    """Point the system resolver at NetGuard. Returns (ok, message)."""
    platform = platform or sys.platform
    iface = active_interface(platform)
    if iface is None:
        return False, "Could not find an active network adapter."
    for cmd in apply_commands(platform, iface):
        if cmd[0] == "__write_resolv__":
            ok, msg = _linux_write_resolv(cmd[1])
        else:
            ok, msg = _run(cmd)
        if not ok:
            hint = " (run NetGuard as administrator)" if platform == "win32" else ""
            return False, f"{msg}{hint}"
    return True, f"DNS on '{iface}' set to {LOCAL_IP}."


def restore_protection(platform: str | None = None) -> tuple[bool, str]:
    """Revert the system resolver to automatic (DHCP)."""
    platform = platform or sys.platform
    iface = active_interface(platform) or ""
    for cmd in restore_commands(platform, iface):
        if cmd[0] == "__restore_resolv__":
            ok, msg = _linux_restore_resolv()
        else:
            ok, msg = _run(cmd)
        if not ok:
            return False, msg
    return True, "System DNS restored to automatic."
