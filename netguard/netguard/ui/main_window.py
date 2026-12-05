"""PySide6 main window for NetGuard."""

from __future__ import annotations

import socket
from pathlib import Path

from PySide6.QtCore import Qt, QTimer
from PySide6.QtGui import QColor
from PySide6.QtWidgets import (
    QCheckBox, QComboBox, QDialog, QDialogButtonBox, QFileDialog, QFormLayout,
    QGroupBox, QHBoxLayout, QHeaderView, QInputDialog, QLabel, QLineEdit,
    QListWidget, QMainWindow, QMessageBox, QPushButton, QSpinBox, QTableWidget,
    QTableWidgetItem, QTabWidget, QTimeEdit, QVBoxLayout, QWidget,
)
from PySide6.QtCore import QTime

from .. import __version__, blocklists
from ..app import AppState
from ..schedule import (
    ACTION_BLOCK_CATEGORIES, ACTION_BLOCK_DEVICE, WEEKDAY_LABELS, Schedule,
)
from ..storage import export_config, import_config

MODES = ["allow", "filter", "block"]
MODE_LABELS = {
    "allow": "Allow (no filtering)",
    "filter": "Filter (apply categories)",
    "block": "Block (no internet via DNS)",
}


def _local_cidr_guess() -> str:
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(("8.8.8.8", 80))
        ip = s.getsockname()[0]
        s.close()
        parts = ip.split(".")
        return f"{parts[0]}.{parts[1]}.{parts[2]}.0/24"
    except OSError:
        return "192.168.1.0/24"


class MainWindow(QMainWindow):
    def __init__(self, state: AppState | None = None):
        super().__init__()
        self.state = state or AppState()
        self.setWindowTitle(f"NetGuard {__version__}")
        self.resize(900, 600)

        tabs = QTabWidget()
        tabs.addTab(self._devices_tab(), "Devices")
        tabs.addTab(self._filtering_tab(), "Filtering")
        tabs.addTab(self._schedules_tab(), "Schedules")
        tabs.addTab(self._stats_tab(), "Usage")
        tabs.addTab(self._timeline_tab(), "Timeline")
        tabs.addTab(self._activity_tab(), "Activity")
        tabs.addTab(self._setup_tab(), "Setup")
        self.setCentralWidget(tabs)

        self.tray = None
        self._quitting = False

        self._timer = QTimer(self)
        self._timer.timeout.connect(self._refresh_activity)
        self._timer.start(2000)

        self.refresh_devices()

    def set_tray(self, tray) -> None:
        self.tray = tray

    def _refresh_tray(self) -> None:
        if self.tray is not None:
            self.tray.refresh()

    def allow_quit(self) -> None:
        self._quitting = True

    # ---------------------------------------------------------------- Devices
    def _devices_tab(self) -> QWidget:
        w = QWidget()
        layout = QVBoxLayout(w)

        bar = QHBoxLayout()
        self.cidr_edit = QLineEdit(_local_cidr_guess())
        self.cidr_edit.setMaximumWidth(180)
        refresh_btn = QPushButton("Refresh (passive)")
        scan_btn = QPushButton("Active scan")
        refresh_btn.clicked.connect(lambda: self.refresh_devices(None))
        scan_btn.clicked.connect(
            lambda: self.refresh_devices(self.cidr_edit.text())
        )
        bar.addWidget(QLabel("Network:"))
        bar.addWidget(self.cidr_edit)
        bar.addWidget(refresh_btn)
        bar.addWidget(scan_btn)
        bar.addStretch()
        layout.addLayout(bar)

        self.dev_table = QTableWidget(0, 4)
        self.dev_table.setHorizontalHeaderLabels(
            ["IP", "MAC", "Name / host", "Policy"]
        )
        header = self.dev_table.horizontalHeader()
        header.setSectionResizeMode(2, QHeaderView.Stretch)
        # Make the Policy column wide and the rows tall so the policy
        # dropdowns are large and easy to read.
        self.dev_table.setColumnWidth(3, 260)
        self.dev_table.verticalHeader().setDefaultSectionSize(44)
        big = self.dev_table.font()
        big.setPointSize(big.pointSize() + 1)
        self.dev_table.setFont(big)
        layout.addWidget(self.dev_table)

        act_row = QHBoxLayout()
        self.block_site_btn = QPushButton("Block a site for this device…")
        self.block_site_btn.clicked.connect(self._block_site_for_device)
        act_row.addWidget(self.block_site_btn)
        act_row.addStretch()
        layout.addLayout(act_row)

        hint = QLabel(
            "Policies take effect for devices that use this computer as their "
            "DNS server. See the Setup tab to point your router there. "
            "\"Block a site for this device\" blocks a domain for the selected "
            "device only — other devices are unaffected."
        )
        hint.setWordWrap(True)
        hint.setStyleSheet("color: gray;")
        layout.addWidget(hint)
        return w

    def refresh_devices(self, cidr: str | None = "passive") -> None:
        if cidr == "passive":
            cidr = None
        try:
            devices = self.state.refresh_devices(cidr or None)
        except Exception as exc:  # noqa: BLE001
            QMessageBox.warning(self, "Discovery failed", str(exc))
            return
        self.dev_table.setRowCount(len(devices))
        for row, d in enumerate(devices):
            rule = self.state.cfg.device_rules.get(d.mac_key)
            name = rule.name if rule and rule.name else d.hostname
            mode = rule.mode if rule else "filter"
            self.dev_table.setItem(row, 0, QTableWidgetItem(d.ip))
            self.dev_table.setItem(row, 1, QTableWidgetItem(d.mac))
            self.dev_table.setItem(row, 2, QTableWidgetItem(name))

            combo = QComboBox()
            for m in MODES:
                combo.addItem(MODE_LABELS[m], m)
            combo.setCurrentIndex(MODES.index(mode) if mode in MODES else 1)
            combo.setMinimumHeight(34)
            cfont = combo.font()
            cfont.setPointSize(cfont.pointSize() + 1)
            combo.setFont(cfont)
            combo.currentIndexChanged.connect(
                lambda _i, mac=d.mac_key, c=combo: self._on_mode_changed(mac, c)
            )
            self.dev_table.setCellWidget(row, 3, combo)

    def _on_mode_changed(self, mac: str, combo: QComboBox) -> None:
        self.state.set_device_mode(mac, combo.currentData())
        self.state.save()

    def _block_site_for_device(self) -> None:
        row = self.dev_table.currentRow()
        if row < 0:
            QMessageBox.information(
                self, "No device selected",
                "Select a device row first, then choose this.",
            )
            return
        mac_item = self.dev_table.item(row, 1)
        name_item = self.dev_table.item(row, 2)
        if not mac_item:
            return
        mac = mac_item.text()
        name = (name_item.text() if name_item else "") or mac
        dlg = DeviceSitesDialog(self.state, mac, name, self)
        dlg.exec()
        self.refresh_devices()

    # -------------------------------------------------------------- Filtering
    def _filtering_tab(self) -> QWidget:
        w = QWidget()
        layout = QVBoxLayout(w)

        cat_box = QGroupBox("Categories to block (in Filter mode)")
        cat_layout = QVBoxLayout(cat_box)
        self.cat_checks = {}
        for key, (label, _domains) in blocklists.CATEGORIES.items():
            cb = QCheckBox(label)
            cb.setChecked(self.state.cfg.enabled_categories.get(key, False))
            cb.toggled.connect(
                lambda checked, k=key: self._on_category_toggled(k, checked)
            )
            self.cat_checks[key] = cb
            cat_layout.addWidget(cb)
        layout.addWidget(cat_box)

        custom_box = QGroupBox("Custom blocked domains")
        custom_layout = QVBoxLayout(custom_box)
        self.custom_list = QListWidget()
        self.custom_list.addItems(self.state.cfg.custom_blocklist)
        custom_layout.addWidget(self.custom_list)
        row = QHBoxLayout()
        add_btn = QPushButton("Add domain…")
        del_btn = QPushButton("Remove selected")
        add_btn.clicked.connect(self._add_custom)
        del_btn.clicked.connect(self._remove_custom)
        row.addWidget(add_btn)
        row.addWidget(del_btn)
        row.addStretch()
        custom_layout.addLayout(row)
        layout.addWidget(custom_box)

        # Reliable single-PC blocking via the hosts file.
        hosts_box = QGroupBox("Block on THIS computer (most reliable)")
        hosts_layout = QVBoxLayout(hosts_box)
        hosts_layout.addWidget(QLabel(
            "Writes the custom domains above to the Windows hosts file, which "
            "blocks them on this PC directly — no DNS server, port or network "
            "setup needed. Run NetGuard as administrator."
        ))
        hrow = QHBoxLayout()
        self.hosts_apply_btn = QPushButton("🛡  Block these on this computer")
        self.hosts_apply_btn.setStyleSheet("font-weight: bold;")
        self.hosts_clear_btn = QPushButton("Unblock")
        self.hosts_apply_btn.clicked.connect(self._hosts_apply)
        self.hosts_clear_btn.clicked.connect(self._hosts_clear)
        hrow.addWidget(self.hosts_apply_btn)
        hrow.addWidget(self.hosts_clear_btn)
        hrow.addStretch()
        hosts_layout.addLayout(hrow)
        self.hosts_status = QLabel("")
        self.hosts_status.setWordWrap(True)
        self.hosts_status.setStyleSheet("color: #555;")
        hosts_layout.addWidget(self.hosts_status)
        layout.addWidget(hosts_box)
        layout.addStretch()
        return w

    def _hosts_apply(self) -> None:
        ok, msg = self.state.block_on_this_computer()
        self.hosts_status.setText(("✅ " if ok else "⚠️ ") + msg)
        if not ok:
            QMessageBox.warning(self, "Could not block", msg)
        else:
            QMessageBox.information(
                self, "Blocked",
                msg + "\n\nIf a site is still open, fully close and reopen "
                "your browser (and turn off its \"Secure DNS\").",
            )

    def _hosts_clear(self) -> None:
        ok, msg = self.state.unblock_on_this_computer()
        self.hosts_status.setText(("✅ " if ok else "⚠️ ") + msg)

    def _on_category_toggled(self, key: str, checked: bool) -> None:
        self.state.set_category(key, checked)
        self.state.save()

    def _add_custom(self) -> None:
        text, ok = QInputDialog.getText(self, "Add domain", "Domain to block:")
        if ok and text.strip():
            self.state.add_custom_domain(text)
            self.state.save()
            self.custom_list.clear()
            self.custom_list.addItems(self.state.cfg.custom_blocklist)

    def _remove_custom(self) -> None:
        item = self.custom_list.currentItem()
        if item:
            self.state.remove_custom_domain(item.text())
            self.state.save()
            self.custom_list.takeItem(self.custom_list.row(item))

    # -------------------------------------------------------------- Schedules
    def _schedules_tab(self) -> QWidget:
        w = QWidget()
        layout = QVBoxLayout(w)
        layout.addWidget(QLabel(
            "Blocking that only applies during the chosen days and hours. "
            "Overnight windows (e.g. 22:00–07:00) are supported."
        ))
        self.sched_table = QTableWidget(0, 5)
        self.sched_table.setHorizontalHeaderLabels(
            ["On", "Name", "When", "Target", "What"]
        )
        self.sched_table.horizontalHeader().setSectionResizeMode(
            2, QHeaderView.Stretch
        )
        layout.addWidget(self.sched_table)

        row = QHBoxLayout()
        add_btn = QPushButton("Add schedule…")
        del_btn = QPushButton("Remove selected")
        add_btn.clicked.connect(self._add_schedule)
        del_btn.clicked.connect(self._remove_schedule)
        row.addWidget(add_btn)
        row.addWidget(del_btn)
        row.addStretch()
        layout.addLayout(row)
        self._reload_schedules()
        return w

    def _reload_schedules(self) -> None:
        schedules = self.state.cfg.schedules
        self.sched_table.setRowCount(len(schedules))
        for i, s in enumerate(schedules):
            cb = QCheckBox()
            cb.setChecked(s.enabled)
            cb.toggled.connect(
                lambda on, idx=i: self._toggle_schedule(idx, on)
            )
            self.sched_table.setCellWidget(i, 0, cb)
            self.sched_table.setItem(i, 1, QTableWidgetItem(s.name or "—"))
            self.sched_table.setItem(i, 2, QTableWidgetItem(s.describe_window()))
            if s.action == ACTION_BLOCK_DEVICE:
                target = self._device_label(s.target_mac)
                what = "Block device (all internet)"
            else:
                target = "—"
                what = "Block: " + ", ".join(
                    blocklists.category_label(c) for c in s.categories
                )
            self.sched_table.setItem(i, 3, QTableWidgetItem(target))
            self.sched_table.setItem(i, 4, QTableWidgetItem(what))

    def _device_label(self, mac: str) -> str:
        rule = self.state.cfg.device_rules.get(mac.lower())
        if rule and rule.name:
            return f"{rule.name} ({mac})"
        return mac

    def _toggle_schedule(self, index: int, enabled: bool) -> None:
        self.state.toggle_schedule(index, enabled)
        self.state.save()

    def _add_schedule(self) -> None:
        dlg = ScheduleDialog(self.state, self)
        if dlg.exec() == QDialog.Accepted:
            sched = dlg.build_schedule()
            if sched is None:
                return
            self.state.add_schedule(sched)
            self.state.save()
            self._reload_schedules()

    def _remove_schedule(self) -> None:
        row = self.sched_table.currentRow()
        if row < 0:
            return
        self.state.remove_schedule(row)
        self.state.save()
        self._reload_schedules()

    # ------------------------------------------------------------------ Usage
    def _stats_tab(self) -> QWidget:
        w = QWidget()
        layout = QVBoxLayout(w)
        layout.addWidget(QLabel(
            "DNS activity per device — how many names each device looked up and "
            "how many were blocked. (This counts lookups, not megabytes.)"
        ))
        self.stats_table = QTableWidget(0, 6)
        self.stats_table.setHorizontalHeaderLabels(
            ["Device", "Queries", "Allowed", "Blocked", "Block %", "Last seen"]
        )
        self.stats_table.horizontalHeader().setSectionResizeMode(
            0, QHeaderView.Stretch
        )
        self.stats_table.setSelectionBehavior(QTableWidget.SelectRows)
        self.stats_table.itemSelectionChanged.connect(self._show_stat_detail)
        layout.addWidget(self.stats_table)

        self.stat_detail = QLabel("Select a device to see its top domains.")
        self.stat_detail.setWordWrap(True)
        self.stat_detail.setStyleSheet("color: #333;")
        layout.addWidget(self.stat_detail)

        row = QHBoxLayout()
        reset_btn = QPushButton("Reset stats")
        reset_btn.clicked.connect(self._reset_stats)
        row.addWidget(reset_btn)
        row.addStretch()
        layout.addLayout(row)
        self._stat_keys: list[str] = []
        return w

    def _stat_source(self):
        """Live collector if we serve here, else the file the daemon wrote."""
        if self.state.server.is_running:
            return self.state.server.stats.snapshot()
        from ..stats import StatsCollector
        return StatsCollector.load_snapshot()

    def _device_name_for_key(self, key: str, last_ip: str) -> str:
        rule = self.state.cfg.device_rules.get(key)
        if rule and rule.name:
            return rule.name
        for d in self.state.devices:
            if d.mac_key == key:
                return d.hostname or d.ip or last_ip or key
        return last_ip or key

    def _refresh_stats(self) -> None:
        import time as _t
        stats = sorted(
            self._stat_source(), key=lambda s: s.queries, reverse=True
        )
        self._stat_keys = [s.key for s in stats]
        self.stats_table.setRowCount(len(stats))
        for row, s in enumerate(stats):
            name = self._device_name_for_key(s.key, s.last_ip)
            label = f"{name}  ({s.last_ip})" if s.last_ip else name
            pct = (s.blocked / s.queries * 100) if s.queries else 0
            when = _t.strftime("%H:%M:%S", _t.localtime(s.last_seen)) \
                if s.last_seen else "—"
            cells = [label, str(s.queries), str(s.allowed), str(s.blocked),
                     f"{pct:.0f}%", when]
            for col, text in enumerate(cells):
                item = QTableWidgetItem(text)
                if col == 3 and s.blocked:
                    item.setForeground(QColor("#c0392b"))
                self.stats_table.setItem(row, col, item)

    def _show_stat_detail(self) -> None:
        row = self.stats_table.currentRow()
        if row < 0 or row >= len(self._stat_keys):
            return
        key = self._stat_keys[row]
        by_key = {s.key: s for s in self._stat_source()}
        s = by_key.get(key)
        if not s:
            return
        top = ", ".join(f"{d} ({n})" for d, n in s.top_domains(8)) or "—"
        blocked = ", ".join(
            f"{blocklists.category_label(r.split('@')[0])} ({n})"
            for r, n in s.top_blocked_reasons(6)
        ) or "none"
        self.stat_detail.setText(
            f"<b>Top domains:</b> {top}<br><b>Blocked by:</b> {blocked}"
        )

    def _reset_stats(self) -> None:
        self.state.server.stats.reset()
        try:
            from ..stats import stats_path
            p = stats_path()
            if p.exists():
                p.unlink()
        except OSError:
            pass
        self._refresh_stats()
        self.stat_detail.setText("Stats reset.")

    # --------------------------------------------------------------- Timeline
    def _timeline_tab(self) -> QWidget:
        from .chart import TimelineChart

        w = QWidget()
        layout = QVBoxLayout(w)

        bar = QHBoxLayout()
        bar.addWidget(QLabel("Window:"))
        self.window_combo = QComboBox()
        for label, mins in [("Last 30 min", 30), ("Last hour", 60),
                            ("Last 3 hours", 180)]:
            self.window_combo.addItem(label, mins)
        self.window_combo.setCurrentIndex(1)
        self.window_combo.currentIndexChanged.connect(self._refresh_timeline)
        bar.addWidget(self.window_combo)
        bar.addStretch()
        self.timeline_summary = QLabel("")
        bar.addWidget(self.timeline_summary)
        layout.addLayout(bar)

        self.timeline_chart = TimelineChart()
        layout.addWidget(self.timeline_chart)
        layout.addWidget(QLabel(
            "Allowed (blue) and blocked (orange) DNS lookups per minute."
        ))
        self._refresh_timeline()
        return w

    def _timeline_source(self, buckets: int):
        if self.state.server.is_running:
            return self.state.server.timeline.series(buckets)
        from ..timeseries import TimeSeries
        return TimeSeries.load_series(buckets)

    def _refresh_timeline(self) -> None:
        if not hasattr(self, "timeline_chart"):
            return
        mins = self.window_combo.currentData() or 60
        series = self._timeline_source(mins)
        self.timeline_chart.set_data(series)
        allowed = sum(a for _t, a, _b in series)
        blocked = sum(b for _t, _a, b in series)
        total = allowed + blocked
        pct = (blocked / total * 100) if total else 0
        self.timeline_summary.setText(
            f"{total} lookups · {allowed} allowed · {blocked} blocked "
            f"({pct:.0f}% blocked)"
        )

    # --------------------------------------------------------------- Activity
    def _activity_tab(self) -> QWidget:
        w = QWidget()
        layout = QVBoxLayout(w)
        self.stats_label = QLabel("Server stopped.")
        layout.addWidget(self.stats_label)

        self.log_table = QTableWidget(0, 4)
        self.log_table.setHorizontalHeaderLabels(
            ["Time", "Client", "Domain", "Action"]
        )
        self.log_table.horizontalHeader().setSectionResizeMode(
            2, QHeaderView.Stretch
        )
        layout.addWidget(self.log_table)
        return w

    def _refresh_activity(self) -> None:
        self._refresh_stats()
        self._refresh_timeline()
        srv = self.state.server
        if srv.is_running:
            self.stats_label.setText(
                f"Running on {self.state.cfg.listen_host}:"
                f"{self.state.cfg.listen_port}  —  "
                f"allowed {srv.allowed_count}, blocked {srv.blocked_count}"
            )
        else:
            self.stats_label.setText("Server stopped.")
        entries = list(srv.log)[-200:][::-1]
        self.log_table.setRowCount(len(entries))
        import time as _t

        for row, e in enumerate(entries):
            ts = _t.strftime("%H:%M:%S", _t.localtime(e.ts))
            self.log_table.setItem(row, 0, QTableWidgetItem(ts))
            self.log_table.setItem(row, 1, QTableWidgetItem(e.client_ip))
            self.log_table.setItem(row, 2, QTableWidgetItem(e.qname))
            label = "BLOCK" if e.action == "block" else "allow"
            if e.reason:
                label += f" ({e.reason})"
            item = QTableWidgetItem(label)
            if e.action == "block":
                item.setForeground(QColor("#c0392b"))
            self.log_table.setItem(row, 3, item)

    # ------------------------------------------------------------------ Setup
    def _setup_tab(self) -> QWidget:
        w = QWidget()
        layout = QVBoxLayout(w)

        form_box = QGroupBox("DNS server")
        form = QFormLayout(form_box)
        self.host_edit = QLineEdit(self.state.cfg.listen_host)
        self.port_spin = QSpinBox()
        self.port_spin.setRange(1, 65535)
        self.port_spin.setValue(self.state.cfg.listen_port)
        self.upstream_edit = QLineEdit(self.state.cfg.upstream)
        self.upstream_port_spin = QSpinBox()
        self.upstream_port_spin.setRange(1, 65535)
        self.upstream_port_spin.setValue(self.state.cfg.upstream_port)
        self.acl_edit = QLineEdit(", ".join(self.state.cfg.allowed_client_cidrs))
        self.acl_edit.setToolTip(
            "Comma-separated networks allowed to query this resolver. "
            "Clients outside these are ignored, so the server is not an open "
            "resolver. Default: private/LAN ranges only."
        )
        form.addRow("Listen host:", self.host_edit)
        form.addRow("Listen port:", self.port_spin)
        form.addRow("Upstream resolver:", self.upstream_edit)
        form.addRow("Upstream port:", self.upstream_port_spin)
        form.addRow("Allowed clients:", self.acl_edit)

        btn_row = QHBoxLayout()
        self.start_btn = QPushButton("Start server")
        self.stop_btn = QPushButton("Stop server")
        self.start_btn.clicked.connect(self._start_server)
        self.stop_btn.clicked.connect(self._stop_server)
        btn_row.addWidget(self.start_btn)
        btn_row.addWidget(self.stop_btn)
        btn_row.addStretch()
        form.addRow(btn_row)
        layout.addWidget(form_box)

        # One-click protection for this computer.
        prot_box = QGroupBox("Protect this computer (automatic)")
        prot_layout = QVBoxLayout(prot_box)
        prot_row = QHBoxLayout()
        self.protect_btn = QPushButton("🛡  Protect this computer")
        self.protect_btn.setMinimumHeight(40)
        self.protect_btn.setStyleSheet("font-weight: bold;")
        self.unprotect_btn = QPushButton("Restore system DNS")
        self.protect_btn.clicked.connect(self._protect_computer)
        self.unprotect_btn.clicked.connect(self._unprotect_computer)
        prot_row.addWidget(self.protect_btn)
        prot_row.addWidget(self.unprotect_btn)
        prot_row.addStretch()
        prot_layout.addLayout(prot_row)
        self.protect_status = QLabel("")
        self.protect_status.setWordWrap(True)
        self.protect_status.setStyleSheet("color: #555;")
        prot_layout.addWidget(self.protect_status)
        self.autostart_check = QCheckBox("Start the DNS server when NetGuard opens")
        self.autoprotect_check = QCheckBox(
            "Protect this computer automatically on launch (needs admin)"
        )
        self.autostart_check.setChecked(self.state.cfg.autostart_server)
        self.autoprotect_check.setChecked(self.state.cfg.auto_protect)
        self.autostart_check.toggled.connect(self._on_autostart_toggled)
        self.autoprotect_check.toggled.connect(self._on_autoprotect_toggled)
        prot_layout.addWidget(self.autostart_check)
        prot_layout.addWidget(self.autoprotect_check)
        prot_layout.addWidget(QLabel(
            "This sets your DNS to 127.0.0.1 so lookups pass through NetGuard, "
            "on port 53, and flushes the DNS cache. Also turn off \"Secure DNS "
            "/ DNS over HTTPS\" in your browser, or it will bypass filtering."
        ))
        layout.addWidget(prot_box)

        # Whole-network filtering via the router.
        net_box = QGroupBox("Protect the WHOLE network (all devices)")
        net_layout = QVBoxLayout(net_box)
        nrow = QHBoxLayout()
        self.net_enable_btn = QPushButton("📡  Enable network filtering")
        self.net_enable_btn.setMinimumHeight(40)
        self.net_enable_btn.setStyleSheet("font-weight: bold;")
        self.net_disable_btn = QPushButton("Disable")
        self.net_enable_btn.clicked.connect(self._enable_network)
        self.net_disable_btn.clicked.connect(self._disable_network)
        nrow.addWidget(self.net_enable_btn)
        nrow.addWidget(self.net_disable_btn)
        nrow.addStretch()
        net_layout.addLayout(nrow)
        self.net_status = QLabel("")
        self.net_status.setWordWrap(True)
        self.net_status.setStyleSheet("color: #555;")
        net_layout.addWidget(self.net_status)
        self.router_hint = QLabel(
            "To cover every device: this starts the filter on port 53 and opens "
            "the firewall. Then, in your <b>router</b> admin page, set the "
            "DHCP / LAN <b>DNS server</b> to this computer's IP (shown above "
            "after you click), and reconnect the devices."
        )
        self.router_hint.setWordWrap(True)
        net_layout.addWidget(self.router_hint)
        layout.addWidget(net_box)

        io_box = QGroupBox("Backup / transfer settings")
        io_layout = QHBoxLayout(io_box)
        export_btn = QPushButton("Export settings…")
        import_btn = QPushButton("Import settings…")
        export_btn.clicked.connect(self._export_settings)
        import_btn.clicked.connect(self._import_settings)
        io_layout.addWidget(export_btn)
        io_layout.addWidget(import_btn)
        io_layout.addStretch()
        layout.addWidget(io_box)

        guide = QLabel(
            "<b>How enforcement works</b><br>"
            "This app blocks by answering DNS. Devices are filtered only while "
            "they use this computer as their DNS server.<br><br>"
            "<b>One device:</b> set its DNS manually to this computer's IP.<br>"
            "<b>Whole network:</b> in your router's admin page set the DHCP / "
            "LAN DNS server to this computer's IP, then reconnect devices.<br><br>"
            "Port 53 is the standard DNS port but needs admin rights and a free "
            "port. The default 5353 avoids that for testing; use 53 for real "
            "network-wide filtering.<br><br>"
            "For a hard cut-off that a device cannot bypass (e.g. by changing "
            "its own DNS), use your router's access-control / parental-control "
            "settings. This tool deliberately does not forge traffic or spoof "
            "ARP to force devices off the network."
        )
        guide.setWordWrap(True)
        layout.addWidget(guide)
        layout.addStretch()
        return w

    def _protect_computer(self) -> None:
        self.protect_status.setText("Applying…")
        self.protect_status.repaint()
        ok, msg = self.state.protect_computer()
        self.port_spin.setValue(self.state.cfg.listen_port)
        self._refresh_tray()
        if ok:
            self.protect_status.setText("✅ Protected. " + msg)
        else:
            self.protect_status.setText("⚠️ " + msg)
            QMessageBox.warning(self, "Could not protect computer", msg)

    def _unprotect_computer(self) -> None:
        ok, msg = self.state.unprotect_computer()
        self.protect_status.setText(("✅ " if ok else "⚠️ ") + msg)

    def _enable_network(self) -> None:
        ok, msg, ip = self.state.enable_network_filtering()
        self.port_spin.setValue(self.state.cfg.listen_port)
        self.host_edit.setText(self.state.cfg.listen_host)
        self._refresh_tray()
        if ok:
            self.net_status.setText(
                f"✅ {msg}<br><b>In your router, set the DNS server to: "
                f"<span style='color:#1a7f37;font-size:15px'>{ip}</span></b>  "
                f"then reconnect devices. Turn off \"Private DNS / Secure DNS\" "
                f"on the devices too."
            )
        else:
            self.net_status.setText(f"⚠️ {msg}")
            QMessageBox.warning(self, "Could not enable network filtering", msg)

    def _disable_network(self) -> None:
        ok, msg = self.state.disable_network_filtering()
        self.net_status.setText(("✅ " if ok else "⚠️ ") + msg)

    def _on_autostart_toggled(self, on: bool) -> None:
        self.state.cfg.autostart_server = on
        self.state.save()

    def _on_autoprotect_toggled(self, on: bool) -> None:
        self.state.cfg.auto_protect = on
        self.state.save()

    def _start_server(self) -> None:
        self.state.cfg.listen_host = self.host_edit.text().strip() or "0.0.0.0"
        self.state.cfg.listen_port = self.port_spin.value()
        self.state.cfg.upstream = self.upstream_edit.text().strip() or "1.1.1.1"
        self.state.cfg.upstream_port = self.upstream_port_spin.value()
        self.state.cfg.allowed_client_cidrs = [
            c.strip() for c in self.acl_edit.text().split(",") if c.strip()
        ]
        self.state.save()
        try:
            self.state.start_server()
        except OSError as exc:
            QMessageBox.critical(
                self,
                "Could not start server",
                f"{exc}\n\nPort may be in use or require admin rights.",
            )
        self._refresh_tray()

    def _stop_server(self) -> None:
        self.state.stop_server()
        self._refresh_tray()

    # --- export / import --------------------------------------------
    def _export_settings(self) -> None:
        path, _ = QFileDialog.getSaveFileName(
            self, "Export settings", "netguard-settings.json",
            "JSON files (*.json)",
        )
        if not path:
            return
        if not path.lower().endswith(".json"):
            path += ".json"
        try:
            export_config(self.state.cfg, Path(path))
        except OSError as exc:
            QMessageBox.critical(self, "Export failed", str(exc))
            return
        QMessageBox.information(
            self, "Exported", f"Settings saved to:\n{path}"
        )

    def _import_settings(self) -> None:
        path, _ = QFileDialog.getOpenFileName(
            self, "Import settings", "", "JSON files (*.json)"
        )
        if not path:
            return
        try:
            cfg = import_config(Path(path))
        except ValueError as exc:
            QMessageBox.critical(self, "Import failed", str(exc))
            return
        if QMessageBox.question(
            self, "Replace settings?",
            "This replaces your current categories, custom domains, device "
            "rules and schedules with the imported ones. Continue?",
        ) != QMessageBox.Yes:
            return

        running = self.state.server.is_running
        old_addr = (self.state.cfg.listen_host, self.state.cfg.listen_port)
        self.state.cfg = cfg
        self.state.engine.cfg = cfg
        self.state.save()
        # Rebind the server if the listen address changed.
        if running and (cfg.listen_host, cfg.listen_port) != old_addr:
            self.state.stop_server()
            try:
                self.state.start_server()
            except OSError as exc:
                QMessageBox.warning(
                    self, "Server not restarted",
                    f"Settings imported, but the server could not rebind:\n{exc}",
                )
        self._reload_all_from_config()
        QMessageBox.information(self, "Imported", "Settings imported.")

    def _reload_all_from_config(self) -> None:
        """Push the current config into every tab's widgets."""
        for key, cb in self.cat_checks.items():
            cb.blockSignals(True)
            cb.setChecked(self.state.cfg.enabled_categories.get(key, False))
            cb.blockSignals(False)
        self.custom_list.clear()
        self.custom_list.addItems(self.state.cfg.custom_blocklist)
        self.host_edit.setText(self.state.cfg.listen_host)
        self.port_spin.setValue(self.state.cfg.listen_port)
        self.upstream_edit.setText(self.state.cfg.upstream)
        self.upstream_port_spin.setValue(self.state.cfg.upstream_port)
        self.acl_edit.setText(", ".join(self.state.cfg.allowed_client_cidrs))
        self._reload_schedules()
        self.refresh_devices()
        self._refresh_tray()

    def closeEvent(self, event) -> None:  # noqa: N802
        # With a tray icon, closing the window hides it and keeps running.
        if self.tray is not None and not self._quitting:
            event.ignore()
            self.hide()
            self.tray.showMessage(
                "NetGuard",
                "Still running in the background. Click the tray icon to reopen.",
                self.tray.icon(),
                3000,
            )
            return
        self.state.stop_server()
        super().closeEvent(event)


class DeviceSitesDialog(QDialog):
    """Manage the list of domains blocked for one specific device."""

    def __init__(self, state: AppState, mac: str, name: str, parent=None):
        super().__init__(parent)
        self.state = state
        self.mac = mac
        self.setWindowTitle(f"Blocked sites — {name}")
        self.resize(420, 360)
        layout = QVBoxLayout(self)
        layout.addWidget(QLabel(
            f"Domains blocked for <b>{name}</b> only "
            f"({mac}).<br>Other devices can still reach them."
        ))
        self.list = QListWidget()
        self.list.addItems(self.state.device_blocked_domains(mac))
        layout.addWidget(self.list)

        row = QHBoxLayout()
        add_btn = QPushButton("Add site…")
        del_btn = QPushButton("Remove selected")
        add_btn.clicked.connect(self._add)
        del_btn.clicked.connect(self._remove)
        row.addWidget(add_btn)
        row.addWidget(del_btn)
        row.addStretch()
        layout.addLayout(row)

        buttons = QDialogButtonBox(QDialogButtonBox.Close)
        buttons.rejected.connect(self.reject)
        buttons.accepted.connect(self.accept)
        layout.addWidget(buttons)

    def _reload(self) -> None:
        self.list.clear()
        self.list.addItems(self.state.device_blocked_domains(self.mac))

    def _add(self) -> None:
        text, ok = QInputDialog.getText(
            self, "Block a site", "Domain to block (e.g. facebook.com):"
        )
        if ok and text.strip():
            self.state.add_device_blocked_domain(self.mac, text)
            self.state.save()
            self._reload()

    def _remove(self) -> None:
        item = self.list.currentItem()
        if item:
            self.state.remove_device_blocked_domain(self.mac, item.text())
            self.state.save()
            self._reload()


class ScheduleDialog(QDialog):
    """Dialog to create a time-window blocking schedule."""

    def __init__(self, state: AppState, parent=None):
        super().__init__(parent)
        self.state = state
        self.setWindowTitle("New schedule")
        layout = QVBoxLayout(self)
        form = QFormLayout()

        self.name_edit = QLineEdit()
        self.name_edit.setPlaceholderText("e.g. Bedtime, Homework")
        form.addRow("Name:", self.name_edit)

        self.start_edit = QTimeEdit(QTime(22, 0))
        self.end_edit = QTimeEdit(QTime(7, 0))
        self.start_edit.setDisplayFormat("HH:mm")
        self.end_edit.setDisplayFormat("HH:mm")
        form.addRow("Start:", self.start_edit)
        form.addRow("End:", self.end_edit)

        days_row = QHBoxLayout()
        self.day_checks = []
        for i, label in enumerate(WEEKDAY_LABELS):
            cb = QCheckBox(label)
            cb.setChecked(i < 5)  # Mon–Fri default
            self.day_checks.append(cb)
            days_row.addWidget(cb)
        days_box = QGroupBox("Days")
        days_box.setLayout(days_row)

        self.action_combo = QComboBox()
        self.action_combo.addItem("Block a device (all internet)", ACTION_BLOCK_DEVICE)
        self.action_combo.addItem("Block categories", ACTION_BLOCK_CATEGORIES)
        self.action_combo.currentIndexChanged.connect(self._update_target)
        form.addRow("Action:", self.action_combo)

        self.device_combo = QComboBox()
        for mac, rule in self.state.cfg.device_rules.items():
            self.device_combo.addItem(
                f"{rule.name or mac} ({mac})", mac
            )
        for d in self.state.devices:
            if d.mac_key not in self.state.cfg.device_rules:
                label = d.hostname or d.ip
                self.device_combo.addItem(f"{label} ({d.mac})", d.mac_key)
        form.addRow("Device:", self.device_combo)

        self.cat_box = QGroupBox("Categories")
        cat_layout = QVBoxLayout(self.cat_box)
        self.cat_checks = {}
        for key, (label, _d) in blocklists.CATEGORIES.items():
            cb = QCheckBox(label)
            self.cat_checks[key] = cb
            cat_layout.addWidget(cb)

        layout.addLayout(form)
        layout.addWidget(days_box)
        layout.addWidget(self.cat_box)

        buttons = QDialogButtonBox(
            QDialogButtonBox.Ok | QDialogButtonBox.Cancel
        )
        buttons.accepted.connect(self.accept)
        buttons.rejected.connect(self.reject)
        layout.addWidget(buttons)
        self._update_target()

    def _update_target(self) -> None:
        is_device = self.action_combo.currentData() == ACTION_BLOCK_DEVICE
        self.device_combo.setEnabled(is_device)
        self.cat_box.setEnabled(not is_device)

    def build_schedule(self) -> Schedule | None:
        days = [i for i, cb in enumerate(self.day_checks) if cb.isChecked()]
        if not days:
            QMessageBox.warning(self, "No days", "Pick at least one day.")
            return None
        action = self.action_combo.currentData()
        sched = Schedule(
            name=self.name_edit.text().strip(),
            days=days,
            start=self.start_edit.time().toString("HH:mm"),
            end=self.end_edit.time().toString("HH:mm"),
            action=action,
        )
        if action == ACTION_BLOCK_DEVICE:
            mac = self.device_combo.currentData()
            if not mac:
                QMessageBox.warning(
                    self, "No device",
                    "No devices available. Refresh the Devices tab first.",
                )
                return None
            sched.target_mac = mac
        else:
            cats = [k for k, cb in self.cat_checks.items() if cb.isChecked()]
            if not cats:
                QMessageBox.warning(
                    self, "No categories", "Pick at least one category."
                )
                return None
            sched.categories = cats
        return sched
