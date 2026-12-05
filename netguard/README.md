# NetGuard

A desktop app (PySide6) to see the devices on **your own** network and control
their internet access by filtering DNS: block whole categories (social media,
ads, adult, video, gaming), block custom domains, or cut a device off
completely — all for a network you administer.

> NetGuard controls access by **answering DNS**, the same approach Pi-hole uses.
> It never forges packets or spoofs ARP to force other devices offline. For a
> hard block a device cannot bypass, use your router's access-control settings
> (see **Enforcement** below).

## Features

- **Devices** — discover devices on the LAN (passive neighbour-table read, or an
  optional active ARP scan) and set a per-device policy:
  - *Allow* — no filtering
  - *Filter* — apply the enabled categories + your custom blocklist
  - *Block* — refuse all DNS lookups (no internet via DNS)

  Also **block a specific site for one device only** ("Block a site for this
  device…"): the chosen domain is blocked for that device while every other
  device can still reach it.
- **Filtering** — toggle categories and manage a custom blocked-domain list.
- **Schedules** — time-window blocking: pick days + start/end time to block a
  specific device or chosen categories only during those hours (e.g. bedtime
  22:00–07:00, study hours, weekend limits). Overnight windows are supported.
- **Usage** — per-device DNS activity: total lookups, allowed vs blocked, block
  %, last seen, and per-device top domains and block reasons. These count DNS
  *lookups*, not megabytes — a DNS resolver sees the questions, not the traffic
  that follows (true byte-level bandwidth needs the gateway/router). Stats are
  saved to disk by the background daemon, so the GUI shows figures it gathered.
- **Timeline** — a per-minute activity chart (allowed vs blocked) over the last
  30 min / hour / 3 hours, painted with QPainter (no extra dependencies), using
  a colour-blind-safe blue/orange pair. Persisted by the daemon like the stats.
- **Activity** — live query log showing what was allowed or blocked, and counts.
- **Setup** — configure and start/stop the DNS server; **one-click "Protect
  this computer"** that sets port 53, starts the server, points the OS resolver
  at NetGuard and flushes the DNS cache (with a Restore button and optional
  auto-apply on launch); export/import all settings (categories, custom domains,
  device rules and schedules) as a JSON file; router guidance.
- **System tray** — a shield icon (green = protecting, grey = paused) with a
  menu to open the window, pause/resume all filtering instantly, start/stop the
  DNS server, or quit. Closing the window hides it to the tray; the server keeps
  running. Pausing is saved to config, so the background service honours it too.

## Install & run

```bash
cd netguard
python3 -m venv venv && . venv/bin/activate
pip install -r requirements.txt
python main.py
```

Linux GUI also needs system Qt libs: `libegl1 libgl1 libxkbcommon0 libdbus-1-3`.

## Enforcement — how blocking actually reaches a device

Filtering applies to a device **only while it uses this computer as its DNS
server**:

- **One device:** set that device's DNS manually to this computer's IP.
- **Whole network:** in your router's admin page, set the DHCP/LAN DNS server to
  this computer's IP, then reconnect devices.

Use port **53** (standard DNS) for real network-wide filtering — it needs admin
rights and a free port. The default **5353** is for testing without privileges.

A technical user can escape DNS filtering by setting their own DNS. For a block
they cannot bypass, use your **router's** parental-control / access-control
features. NetGuard intentionally does not use ARP spoofing or packet injection,
which on a shared network are indistinguishable from an attack and are
unreliable.

## Build a standalone installer (.exe / app)

NetGuard bundles into a single self-contained file with **PyInstaller** — no
Python needed on the target machine.

### Windows (.exe)

A Windows `.exe` must be built on Windows. On a Windows PC with Python:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-exe.ps1
```

Output: `dist\NetGuard.exe` (with the app's shield icon; it requests admin
automatically). Copy it to any Windows PC and double-click.

The icon lives in `assets/icon.ico` / `assets/icon.png` and can be
regenerated with `python scripts/make_icon.py`.

#### Windows installer (setup.exe)

For a proper installer with a Start Menu shortcut, an optional desktop icon
and an optional "start with Windows" entry, install
[Inno Setup 6](https://jrsoftware.org/isdl.php) (free), then double-click
**`build-installer.bat`** (or run `scripts\build-installer.ps1`). It builds the
exe and compiles `packaging\netguard.iss` into:

```
dist\NetGuard-Setup.exe
```

Share that single setup file; running it installs NetGuard like any Windows app
(uninstaller included).

### No Windows machine? Let GitHub build it

Push a version tag and the included GitHub Actions workflow
(`.github/workflows/build-exe.yml`) builds `NetGuard.exe` (plus Linux and
macOS binaries) on hosted runners and attaches them to a Release:

```bash
git tag v0.1.0 && git push origin v0.1.0
```

You can also run it on demand from the repo's **Actions** tab (Build NetGuard
binaries → Run workflow) and download the `NetGuard-windows` artifact.

### Linux / macOS

```bash
./scripts/build-exe.sh      # -> dist/NetGuard  (Linux)  or  dist/NetGuard.app (macOS)
```

Build tooling (PyInstaller, Pillow) is pinned in `build-requirements.txt`:

```bash
pip install -r requirements.txt -r build-requirements.txt
pyinstaller --clean --noconfirm netguard.spec
```

## Run as a background service (auto-start at boot)

The GUI is optional. A headless daemon (`python -m netguard.daemon`) runs the
DNS server without a display, refreshes the device list every 30 s, and
**hot-reloads the config** when you change it in the GUI — so you can tune rules
and schedules while the service keeps running.

### Linux (systemd)

```bash
sudo ./scripts/install-service.sh      # enable + start now, and at every boot
journalctl -u netguard.service -f      # watch logs
sudo ./scripts/uninstall-service.sh    # remove
```

The unit grants `CAP_NET_BIND_SERVICE`, so it can bind privileged port 53
without running as root. Config is read from the installing user's
`~/.config/netguard`.

### macOS (launchd)

```bash
sudo ./scripts/install-service-macos.sh
sudo launchctl unload -w /Library/LaunchDaemons/com.netguard.daemon.plist  # stop
```

### Windows (Scheduled Task, run as Administrator)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\install-service.ps1
```

Registers a task named **NetGuard** that starts at boot as SYSTEM (needed to
bind port 53). Remove with
`Unregister-ScheduledTask -TaskName NetGuard -Confirm:$false`.

> Run the GUI and the service together: edit rules/schedules in the GUI, the
> service picks them up within a couple of seconds. Use port **53** in the
> service for network-wide filtering (point your router's DHCP DNS at this host).

## Security

NetGuard runs a DNS server, so it is treated as a network-facing service:

- **Client allow-list (not an open resolver).** The server answers only clients
  on local/private networks by default (`127/8`, `10/8`, `172.16/12`,
  `192.168/16`, link-local, IPv6 ULA/loopback). Queries from any other address
  are dropped with no reply, so even when bound to `0.0.0.0` the server cannot
  be abused as an open resolver for DNS amplification. Edit **Allowed clients**
  in the Setup tab to widen or narrow this.
- **Spoof-resistant forwarding.** Upstream queries use a `connect()`ed socket
  (the kernel drops datagrams from any other source) and the reply's DNS
  transaction ID is verified, so off-path forged answers are discarded.
- **Owner-only files.** `config.json`, `stats.json` and `timeline.json` (which
  contain device names and looked-up domains) are written `0600`.
- **Hardened service.** The systemd unit drops to `CAP_NET_BIND_SERVICE` only,
  with `NoNewPrivileges`, `ProtectSystem=strict`, `ProtectHome=read-only`,
  `PrivateTmp` and namespace/address-family restrictions.
- **Malformed input is ignored.** Unparseable DNS packets are skipped; device
  discovery uses fixed argument lists (no shell), and CIDRs are validated.

Known limitations (by design): a client can still escape DNS filtering by
setting its own resolver — use the router for enforcement; the resolver is
UDP-only (no DoT/DoH termination, though the upstream host/port is
configurable, e.g. to a local encrypting proxy); and there is no per-client
query-rate limiting yet.

## Tests

```bash
pytest -q
```

Covers blocklist matching, the filter-decision engine (categories, custom
domains, per-device allow/filter/block), and neighbour-table parsing.

## Layout

```
netguard/
  main.py                 GUI entry point
  netguard/
    app.py                orchestration (discovery + filter + storage + reload)
    daemon.py             headless background service
    discovery.py          read-only LAN device discovery
    dns_filter.py         filter engine + UDP DNS server
    blocklists.py         category domain lists
    schedule.py           time-window schedules (day/time, overnight)
    stats.py              per-device DNS activity stats (+ persistence)
    timeseries.py         bucketed activity time-series (+ persistence)
    storage.py            config load/save/export/import
    ui/main_window.py     PySide6 window + schedule dialog
    ui/chart.py           QPainter timeline chart
    ui/tray.py            system-tray icon and quick controls
  packaging/              systemd unit + launchd plist templates
  scripts/                install/uninstall service (Linux/macOS/Windows)
  tests/                  core, schedule and daemon tests
```
