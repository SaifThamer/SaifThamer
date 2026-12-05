#!/usr/bin/env bash
# One-click launcher for NetGuard on Linux/macOS.
# Requires Python 3.10+ (python3).
set -e
cd "$(dirname "$0")"

if [ ! -x ".venv/bin/python" ]; then
  echo "Creating environment (first run only)..."
  python3 -m venv .venv
fi

./.venv/bin/python -m pip install --upgrade pip
./.venv/bin/python -m pip install -r requirements.txt
exec ./.venv/bin/python main.py
