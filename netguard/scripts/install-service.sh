#!/usr/bin/env bash
# Install NetGuard as a systemd service that starts automatically at boot.
#
# Usage:  sudo ./scripts/install-service.sh
# Run it as the user you want the service to run as (via sudo, so $SUDO_USER
# is detected), or set NETGUARD_USER explicitly.
set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
RUN_USER="${NETGUARD_USER:-${SUDO_USER:-$USER}}"
USER_HOME="$(getent passwd "$RUN_USER" | cut -d: -f6)"
CONFIG_HOME="${XDG_CONFIG_HOME:-$USER_HOME/.config}"

# Prefer the project venv if present, else system python3.
if [[ -x "$REPO_DIR/venv/bin/python" ]]; then
  PYTHON="$REPO_DIR/venv/bin/python"
else
  PYTHON="$(command -v python3)"
fi

echo "Installing NetGuard service:"
echo "  user       : $RUN_USER"
echo "  working dir: $REPO_DIR"
echo "  python     : $PYTHON"
echo "  config home: $CONFIG_HOME"

UNIT=/etc/systemd/system/netguard.service
sed -e "s|@USER@|$RUN_USER|g" \
    -e "s|@WORKDIR@|$REPO_DIR|g" \
    -e "s|@PYTHON@|$PYTHON|g" \
    -e "s|@CONFIGHOME@|$CONFIG_HOME|g" \
    "$REPO_DIR/packaging/netguard.service.in" > "$UNIT"

systemctl daemon-reload
systemctl enable --now netguard.service

echo
echo "Done. The service is running and will start automatically at boot."
echo "  status : systemctl status netguard.service"
echo "  logs   : journalctl -u netguard.service -f"
echo "  stop   : sudo systemctl stop netguard.service"
echo
echo "To filter the whole network, set your router's DHCP DNS to this host's"
echo "IP and use listen port 53 (the service may bind it thanks to"
echo "CAP_NET_BIND_SERVICE). Change the port in the GUI Setup tab; the daemon"
echo "reloads config automatically."
