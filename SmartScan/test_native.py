"""Check the native PNG boundary with the same OpenCV decoder used by OCR."""
import ctypes as ct
from pathlib import Path
import unittest
import sys
sys.path.insert(0, str(Path(__file__).parent))
import native_ops

import cv2 as cv
import numpy as np


class NativePixels(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        path = Path(__file__).parent / "native/target/release/scan_pixels.dll"
        cls.dll = ct.CDLL(str(path))
        cls.dll.scan_png.restype = ct.c_void_p
        cls.dll.scan_png.argtypes = [ct.c_void_p, *([ct.c_uint32]*6), ct.POINTER(ct.c_size_t)]
        cls.dll.scan_free.restype = None
        cls.dll.scan_free.argtypes = [ct.c_void_p, ct.c_size_t]

        cls.dll.scan_shadow.argtypes = [ct.c_void_p]*3 + [ct.c_size_t]
        cls.dll.scan_markdown.argtypes = [ct.c_char_p, ct.c_size_t, ct.POINTER(ct.c_size_t)]
        cls.dll.scan_markdown.restype = ct.c_void_p
        native_ops.dll = cls.dll

    def test_shadow(self):
        light = np.repeat(np.arange(155,256,dtype=np.uint8)[:,None],256,axis=1)
        image = np.tile(np.arange(256,dtype=np.uint8)[None,:,None], (101,1,3))
        expected = cv.divide(image, cv.cvtColor(light, cv.COLOR_GRAY2BGR), scale=249)
        np.testing.assert_array_equal(native_ops.shadow(image, light), expected)

    def test_layout(self):
        from test_process import MarkdownTests
        self.assertIsNotNone(native_ops.markdown("header", [], []))
        for name in unittest.defaultTestLoader.getTestCaseNames(MarkdownTests):
            with self.subTest(name=name):
                getattr(MarkdownTests(name), name)()

    def encode(self, image, w, h):
        size = ct.c_size_t()
        ptr = self.dll.scan_png(image.ctypes.data, image.strides[0], image.shape[1], image.shape[0],
                                image.shape[2], w, h, ct.byref(size))
        self.assertTrue(ptr)
        try:
            return ct.string_at(ptr, size.value)
        finally:
            self.dll.scan_free(ptr, size)

    def test_ocr_color_and_stride(self):
        for channels in (3, 4):
            image = np.random.default_rng(1).integers(0, 256, (113, 148, channels), np.uint8)[:, :147]
            encoded = self.encode(image, 147, 113)
            # GDI's sRGB and gAMA chunks affect libpng grayscale conversion.
            self.assertIn(b"sRGB", encoded[:80])
            self.assertIn(b"gAMA" + (45455).to_bytes(4, "big"), encoded[:80])
            decoded = cv.imdecode(np.frombuffer(encoded, np.uint8), cv.IMREAD_UNCHANGED)
            np.testing.assert_array_equal(decoded, image)
            thumb = self.encode(image, 42, 30)
            self.assertEqual(cv.imdecode(np.frombuffer(thumb, np.uint8), cv.IMREAD_UNCHANGED).shape,
                             (30, 42, channels))


if __name__ == "__main__":
    unittest.main()
