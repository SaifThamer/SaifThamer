"""PySide6 main window for NetGuard."""

from __future__ import annotations

import socket

from PySide6.QtCore import Qt, QTimer
from PySide6.QtGui import QColor
from PySide6.QtWidgets import (
    QComboBox, QFormLayout, QGroupBox, QHBoxLayout, QHeaderView, QInputDialog,
    QLabel, QLineEdit, QListWidget, QMainWindow, QMessageBox, QPushButton,
    QSpinBox, QTableWidget, QTableWidgetItem, QTabWidget, QVBoxLayout, QWidget,
)

from .. import __version__, blocklists
from ..app import AppState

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
        tabs.addTab(self._activity_tab(), "Activity")
        tabs.addTab(self._setup_tab(), "Setup")
        self.setCentralWidget(tabs)

        self._timer = QTimer(self)
        self._timer.timeout.connect(self._refresh_activity)
        self._timer.start(2000)

        self.refresh_devices()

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
        self.dev_table.horizontalHeader().setSectionResizeMode(
            2, QHeaderView.Stretch
        )
        layout.addWidget(self.dev_table)

        hint = QLabel(
            "Policies take effect for devices that use this computer as their "
            "DNS server. See the Setup tab to point your router there."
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
            combo.currentIndexChanged.connect(
                lambda _i, mac=d.mac_key, c=combo: self._on_mode_changed(mac, c)
            )
            self.dev_table.setCellWidget(row, 3, combo)

    def _on_mode_changed(self, mac: str, combo: QComboBox) -> None:
        self.state.set_device_mode(mac, combo.currentData())
        self.state.save()

    # -------------------------------------------------------------- Filtering
    def _filtering_tab(self) -> QWidget:
        w = QWidget()
        layout = QVBoxLayout(w)

        cat_box = QGroupBox("Categories to block (in Filter mode)")
        cat_layout = QVBoxLayout(cat_box)
        self.cat_checks = {}
        from PySide6.QtWidgets import QCheckBox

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
        layout.addStretch()
        return w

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
        form.addRow("Listen host:", self.host_edit)
        form.addRow("Listen port:", self.port_spin)
        form.addRow("Upstream resolver:", self.upstream_edit)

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

    def _start_server(self) -> None:
        self.state.cfg.listen_host = self.host_edit.text().strip() or "0.0.0.0"
        self.state.cfg.listen_port = self.port_spin.value()
        self.state.cfg.upstream = self.upstream_edit.text().strip() or "1.1.1.1"
        self.state.save()
        try:
            self.state.start_server()
        except OSError as exc:
            QMessageBox.critical(
                self,
                "Could not start server",
                f"{exc}\n\nPort may be in use or require admin rights.",
            )

    def _stop_server(self) -> None:
        self.state.stop_server()

    def closeEvent(self, event) -> None:  # noqa: N802
        self.state.stop_server()
        super().closeEvent(event)
