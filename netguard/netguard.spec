# PyInstaller spec for NetGuard — builds a single-file app for the current OS.
# Windows:  pyinstaller netguard.spec   -> dist/NetGuard.exe
# Linux:    pyinstaller netguard.spec   -> dist/NetGuard
# macOS:    pyinstaller netguard.spec   -> dist/NetGuard.app (see windowed below)

import os
import sys

from PyInstaller.utils.hooks import collect_submodules

# These are imported lazily inside functions, so PyInstaller's static analysis
# needs them listed explicitly.
hiddenimports = ["dnslib"] + collect_submodules("scapy")

# App icon: .ico on Windows, .png elsewhere; also bundled so the running app
# can set its window/taskbar icon.
_ICO = os.path.join("assets", "icon.ico")
_PNG = os.path.join("assets", "icon.png")
app_icon = _ICO if sys.platform == "win32" else _PNG
icon_datas = [(_PNG, "assets")]

a = Analysis(
    ["main.py"],
    pathex=["."],
    binaries=[],
    datas=icon_datas,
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
    icon=app_icon,
    # Windows: request elevation (admin) at launch, needed to bind DNS port 53
    # and to change the system DNS for "Protect this computer".
    uac_admin=True,
)

# macOS only: wrap the exe in a .app bundle.
if sys.platform == "darwin":
    app = BUNDLE(
        exe,
        name="NetGuard.app",
        icon=_PNG,
        bundle_identifier="com.netguard.app",
    )
