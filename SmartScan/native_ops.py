"""Optional native operations. Resolve only the packaged library beside this module."""
import ctypes as c
import json
import os
from pathlib import Path

import numpy as np

try:
    dll = c.CDLL(str(Path(__file__).with_name("scan_pixels.dll").resolve()))
    dll.scan_markdown.argtypes = [c.c_char_p, c.c_size_t, c.POINTER(c.c_size_t)]
    dll.scan_markdown.restype = c.c_void_p
    dll.scan_free.argtypes = [c.c_void_p, c.c_size_t]
    dll.scan_free.restype = None
    dll.scan_shadow.argtypes = [c.c_void_p, c.c_void_p, c.c_void_p, c.c_size_t]
    dll.scan_shadow.restype = c.c_int
except (OSError, AttributeError):
    dll = None


def markdown(tsv, grids, headers):
    if dll is None or os.getenv("NAPS2_DISABLE_RUST") == "1":
        return None
    data = json.dumps([tsv, grids, headers], ensure_ascii=False).encode()
    size = c.c_size_t()
    ptr = dll.scan_markdown(data, len(data), c.byref(size))
    if not ptr:
        return None
    try:
        return c.string_at(ptr, size.value).decode()
    finally:
        dll.scan_free(ptr, size)


def shadow(im, light):
    if dll is None or os.getenv("NAPS2_DISABLE_RUST") == "1":
        return None
    if im.shape != (*light.shape, 3) or light.ndim != 2 or any(
            a.dtype != np.uint8 or not a.flags.c_contiguous for a in (im, light)):
        return None
    result = np.empty_like(im)
    if dll.scan_shadow(im.ctypes.data, light.ctypes.data, result.ctypes.data, light.size):
        return result
    return None
