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
- **Filtering** — toggle categories and manage a custom blocked-domain list.
- **Schedules** — time-window blocking: pick days + start/end time to block a
  specific device or chosen categories only during those hours (e.g. bedtime
  22:00–07:00, study hours, weekend limits). Overnight windows are supported.
- **Activity** — live query log showing what was allowed or blocked, and counts.
- **Setup** — configure and start/stop the DNS server; router guidance.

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

## Tests

```bash
pytest -q
```

Covers blocklist matching, the filter-decision engine (categories, custom
domains, per-device allow/filter/block), and neighbour-table parsing.

## Layout

```
netguard/
  main.py                 entry point
  netguard/
    app.py                orchestration (discovery + filter + storage)
    discovery.py          read-only LAN device discovery
    dns_filter.py         filter engine + UDP DNS server
    blocklists.py         category domain lists
    schedule.py           time-window schedules (day/time, overnight)
    storage.py            config load/save
    ui/main_window.py     PySide6 window + schedule dialog
  tests/test_core.py
  tests/test_schedule.py
```
