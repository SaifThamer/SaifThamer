"""Tests for the system-DNS command builders and parsers (pure functions)."""

from __future__ import annotations

from netguard import sysdns


def test_apply_commands_windows():
    cmds = sysdns.apply_commands("win32", "Wi-Fi")
    assert ["netsh", "interface", "ip", "set", "dns",
            "name=Wi-Fi", "static", "127.0.0.1", "primary"] in cmds
    assert ["ipconfig", "/flushdns"] in cmds


def test_restore_commands_windows_uses_dhcp():
    cmds = sysdns.restore_commands("win32", "Wi-Fi")
    assert any("dhcp" in c for c in cmds)


def test_apply_commands_macos():
    cmds = sysdns.apply_commands("darwin", "Wi-Fi")
    assert ["networksetup", "-setdnsservers", "Wi-Fi", "127.0.0.1"] in cmds


def test_restore_commands_macos_uses_empty():
    cmds = sysdns.restore_commands("darwin", "Wi-Fi")
    assert ["networksetup", "-setdnsservers", "Wi-Fi", "Empty"] in cmds


def test_linux_uses_resolv_marker():
    assert sysdns.apply_commands("linux", "x")[0][0] == "__write_resolv__"
    assert sysdns.restore_commands("linux", "x")[0][0] == "__restore_resolv__"


def test_parse_windows_interfaces():
    text = (
        "Admin State    State          Type             Interface Name\n"
        "-------------------------------------------------------------\n"
        "Enabled        Connected      Dedicated        Wi-Fi\n"
        "Enabled        Disconnected   Dedicated        Ethernet 2\n"
        "Enabled        Connected      Loopback         Loopback\n"
        "Enabled        Connected      Dedicated        Ethernet\n"
    )
    names = sysdns.parse_windows_interfaces(text)
    assert "Wi-Fi" in names
    assert "Ethernet" in names
    assert "Ethernet 2" not in names   # disconnected
    assert "Loopback" not in names     # loopback skipped


def test_parse_windows_interface_with_spaces():
    text = (
        "Admin State    State          Type             Interface Name\n"
        "-------------------------------------------------------------\n"
        "Enabled        Connected      Dedicated        Local Area Connection 3\n"
    )
    assert sysdns.parse_windows_interfaces(text) == ["Local Area Connection 3"]


def test_firewall_commands_windows_allow():
    cmds = sysdns.firewall_commands("win32", "allow")
    assert cmds and "add" in cmds[0] and "protocol=UDP" in cmds[0]
    assert "localport=53" in cmds[0]


def test_firewall_commands_windows_remove():
    cmds = sysdns.firewall_commands("win32", "remove")
    assert cmds and "delete" in cmds[0]


def test_firewall_commands_other_platform_empty():
    assert sysdns.firewall_commands("linux", "allow") == []
