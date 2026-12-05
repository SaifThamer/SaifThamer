"""Block sites on THIS computer by editing the system hosts file.

For a single machine this is far more reliable than running a DNS server:
the OS consults the hosts file directly, so there is no port 53, no network
config and no DNS-server bypass. Entries are kept inside a managed block so we
never disturb the rest of the file. Needs administrator/root rights to write.
"""

from __future__ import annotations

import os
import re
import sys
from pathlib import Path

START = "# >>> NetGuard managed block >>>"
END = "# <<< NetGuard managed block <<<"
SINK = "0.0.0.0"


def hosts_path() -> Path:
    if sys.platform == "win32":
        root = os.environ.get("SystemRoot", r"C:\Windows")
        return Path(root) / "System32" / "drivers" / "etc" / "hosts"
    return Path("/etc/hosts")


def expand_domains(domains: list[str]) -> list[str]:
    """Normalize and add the www. variant, de-duplicated, order preserved."""
    out: list[str] = []
    for d in domains:
        d = d.strip().lower().rstrip(".")
        if not d:
            continue
        base = d[4:] if d.startswith("www.") else d
        for name in (base, "www." + base):
            if name not in out:
                out.append(name)
    return out


def build_block_section(domains: list[str]) -> str:
    lines = [START]
    for name in expand_domains(domains):
        lines.append(f"{SINK} {name}")
    lines.append(END)
    return "\n".join(lines)


def strip_managed(text: str) -> str:
    """Remove any existing NetGuard managed block from hosts text."""
    pattern = re.compile(
        re.escape(START) + r".*?" + re.escape(END) + r"\n?", re.S
    )
    return pattern.sub("", text)


def apply_block(domains: list[str], path: Path | None = None) -> tuple[bool, str]:
    path = path or hosts_path()
    names = expand_domains(domains)
    try:
        text = path.read_text(encoding="utf-8", errors="ignore") if path.exists() else ""
        text = strip_managed(text).rstrip("\n")
        section = build_block_section(domains)
        new = (text + "\n\n" + section + "\n") if text else (section + "\n")
        path.write_text(new, encoding="utf-8")
        return True, f"Blocked {len(names)} host(s) on this computer."
    except OSError as exc:
        hint = " (run NetGuard as administrator)" if sys.platform == "win32" else " (need root)"
        return False, f"{path}: {exc}{hint}"


def clear_block(path: Path | None = None) -> tuple[bool, str]:
    path = path or hosts_path()
    try:
        if not path.exists():
            return True, "Nothing to remove."
        text = path.read_text(encoding="utf-8", errors="ignore")
        path.write_text(strip_managed(text).rstrip("\n") + "\n", encoding="utf-8")
        return True, "Removed NetGuard block from this computer."
    except OSError as exc:
        return False, f"{path}: {exc}"


def current_blocked(path: Path | None = None) -> list[str]:
    path = path or hosts_path()
    if not path.exists():
        return []
    text = path.read_text(encoding="utf-8", errors="ignore")
    m = re.search(re.escape(START) + r"(.*?)" + re.escape(END), text, re.S)
    if not m:
        return []
    names = []
    for line in m.group(1).splitlines():
        parts = line.split()
        if len(parts) == 2 and parts[0] == SINK:
            names.append(parts[1])
    return names
