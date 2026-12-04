#!/usr/bin/env bash
# Install NetGuard as a macOS LaunchDaemon (starts at boot, binds port 53).
# Usage:  sudo ./scripts/install-service-macos.sh
set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
RUN_USER="${SUDO_USER:-$USER}"
USER_HOME="$(dscl . -read "/Users/$RUN_USER" NFSHomeDirectory | awk '{print $2}')"
CONFIG_HOME="${XDG_CONFIG_HOME:-$USER_HOME/.config}"

if [[ -x "$REPO_DIR/venv/bin/python" ]]; then
  PYTHON="$REPO_DIR/venv/bin/python"
else
  PYTHON="$(command -v python3)"
fi

PLIST=/Library/LaunchDaemons/com.netguard.daemon.plist
sed -e "s|@PYTHON@|$PYTHON|g" \
    -e "s|@WORKDIR@|$REPO_DIR|g" \
    -e "s|@CONFIGHOME@|$CONFIG_HOME|g" \
    "$REPO_DIR/packaging/com.netguard.daemon.plist.in" > "$PLIST"

chown root:wheel "$PLIST"
chmod 644 "$PLIST"
launchctl load -w "$PLIST"

echo "NetGuard LaunchDaemon installed and started (runs at every boot)."
echo "  logs   : tail -f /tmp/netguard.out.log /tmp/netguard.err.log"
echo "  stop   : sudo launchctl unload -w $PLIST"
