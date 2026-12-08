# -*- mode: python ; coding: utf-8 -*-
# بناء ملف التشغيل لويندوز:  pyinstaller hudoori.spec
a = Analysis(
    ["main.py"],
    pathex=[],
    datas=[("assets/hudoori.png", "assets")],
    hiddenimports=["PySide6.QtSvg", "PySide6.QtPrintSupport"],
    excludes=["tkinter", "PySide6.QtWebEngineCore", "PySide6.QtQml", "PySide6.QtQuick"],
)
pyz = PYZ(a.pure)
exe = EXE(
    pyz, a.scripts, [],
    exclude_binaries=True,
    name="Hudoori",
    icon="assets/hudoori.png",
    console=False,
    version=None,
)
coll = COLLECT(exe, a.binaries, a.datas, name="Hudoori")
