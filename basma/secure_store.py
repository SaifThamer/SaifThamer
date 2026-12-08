"""Encrypt files at rest for the current Windows user (DPAPI).

Fingerprint templates are biometric data: on Windows they are sealed with
CryptProtectData, so only this Windows account on this computer can read them,
even if the file is copied. Other systems (development) store them unsealed.
"""
from __future__ import annotations

import ctypes
import os
import sys

_DPAPI, _PLAIN = b"BSMDPAPI1", b"BSMPLAIN1"


class _Blob(ctypes.Structure):
    _fields_ = [("cbData", ctypes.c_uint32), ("pbData", ctypes.POINTER(ctypes.c_char))]


def _dpapi(data: bytes, protect: bool) -> bytes:
    crypt32, kernel32 = ctypes.windll.crypt32, ctypes.windll.kernel32  # type: ignore[attr-defined]
    buf = ctypes.create_string_buffer(data, len(data))
    src, out = _Blob(len(data), ctypes.cast(buf, ctypes.POINTER(ctypes.c_char))), _Blob()
    fn = crypt32.CryptProtectData if protect else crypt32.CryptUnprotectData
    ok = fn(ctypes.byref(src), None, None, None, None, 0x1, ctypes.byref(out))  # 0x1: no UI
    if not ok:
        raise OSError("DPAPI failed")
    try:
        return ctypes.string_at(out.pbData, out.cbData)
    finally:
        kernel32.LocalFree(out.pbData)


def seal(data: bytes) -> bytes:
    if os.name == "nt":
        return _DPAPI + _dpapi(data, True)
    return _PLAIN + data


def unseal(raw: bytes) -> bytes:
    if raw.startswith(_DPAPI):
        if os.name != "nt":
            raise OSError("this file was sealed on Windows")
        return _dpapi(raw[len(_DPAPI):], False)
    if raw.startswith(_PLAIN):
        return raw[len(_PLAIN):]
    raise ValueError("unknown file format")


if __name__ == "__main__":  # manual check: python secure_store.py
    s = seal(b"hello")
    print(sys.platform, s[:9], unseal(s))
