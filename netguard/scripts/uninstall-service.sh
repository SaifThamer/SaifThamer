#!/usr/bin/env bash
# Remove the NetGuard systemd service.
# Usage:  sudo ./scripts/uninstall-service.sh
set -euo pipefail

UNIT=/etc/systemd/system/netguard.service
systemctl disable --now netguard.service 2>/dev/null || true
rm -f "$UNIT"
systemctl daemon-reload
echo "NetGuard service removed. Your config in ~/.config/netguard is kept."
