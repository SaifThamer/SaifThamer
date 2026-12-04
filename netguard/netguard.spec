# PyInstaller spec for NetGuard — builds a single-file app for the current OS.
# Windows:  pyinstaller netguard.spec   -> dist/NetGuard.exe
# Linux:    pyinstaller netguard.spec   -> dist/NetGuard
# macOS:    pyinstaller netguard.spec   -> dist/NetGuard.app (see windowed below)

import sys

from PyInstaller.utils.hooks import collect_submodules

# These are imported lazily inside functions, so PyInstaller's static analysis
# needs them listed explicitly.
hiddenimports = ["dnslib"] + collect_submodules("scapy")

a = Analysis(
    ["main.py"],
    pathex=["."],
    binaries=[],
    datas=[],
    hiddenimports=hiddenimports,
    hookspath=[],
    hooksconfig={},
    runtime_hooks=[],
    excludes=[
        # Trim large optional deps we do not use, to keep the binary smaller.
        "tkinter", "matplotlib", "numpy", "PySide6.QtWebEngineCore",
        "PySide6.QtWebEngineWidgets", "PySide6.Qt3DCore", "PySide6.QtCharts",
        "PySide6.QtMultimedia", "PySide6.QtQuick", "PySide6.QtQml",
    ],
    noarchive=False,
)
pyz = PYZ(a.pure)

exe = EXE(
    pyz,
    a.scripts,
    a.binaries,
    a.datas,
    [],
    name="NetGuard",
    debug=False,
    bootloader_ignore_signals=False,
    strip=False,
    upx=True,
    runtime_tmpdir=None,
    console=False,          # GUI app: no console window on Windows
    disable_windowed_traceback=False,
    argv_emulation=False,
    target_arch=None,
    codesign_identity=None,
    entitlements_file=None,
    icon=None,
)

# macOS only: wrap the exe in a .app bundle.
if sys.platform == "darwin":
    app = BUNDLE(
        exe,
        name="NetGuard.app",
        icon=None,
        bundle_identifier="com.netguard.app",
    )
