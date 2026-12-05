#!/usr/bin/env bash
# Build a single-file NetGuard binary for the CURRENT OS (Linux or macOS).
# A Windows .exe must be built on Windows (use scripts/build-exe.ps1) or via
# the GitHub Actions workflow in .github/workflows/build-exe.yml.
set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$REPO_DIR"

python3 -m venv .buildenv
PY="$REPO_DIR/.buildenv/bin/python"
"$PY" -m pip install --upgrade pip
"$PY" -m pip install -r requirements.txt -r build-requirements.txt
"$PY" -m PyInstaller --clean --noconfirm netguard.spec

echo
echo "Done. Output is in: dist/"
ls -lh dist/ || true
