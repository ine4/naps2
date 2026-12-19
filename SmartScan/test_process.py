"""Run with runtime/python.exe test_process.py. Uses the local models, no scanner."""
import sys
import unittest
from pathlib import Path

import cv2 as cv
import numpy as np

sys.path.insert(0, str(Path(__file__).parent))
from process import flatten, orient, perspective


class ProcessingTests(unittest.TestCase):
    def test_orientation(self):
        path = Path(__file__).parents[1] / "NAPS2.Sdk.Tests/Resources/autocrop_doc.jpg"
        page = cv.resize(cv.imread(str(path)), (570, 800))
        for n in range(4):
            self.assertTrue(np.array_equal(orient(np.rot90(page, n)), page))

    def test_perspective(self):
        canvas = np.full((900, 900, 3), 60, np.uint8)
        cv.fillConvexPoly(canvas, np.int32([[100, 90], [790, 130], [830, 820], [65, 830]]), (240, 240, 240))
        result = perspective(canvas)
        self.assertEqual(result.shape, canvas.shape)
        self.assertFalse(np.array_equal(result, canvas))
        self.assertGreater(np.count_nonzero(result[:, :, 0] < 100), 100000)

    def test_book_gate(self):
        page = np.full((980, 900, 3), 245, np.uint8)
        for i in range(14):
            cv.putText(page, "The quick brown fox jumps over the lazy dog.", (55, 70+i*60), 0, 1, (30, 30, 30), 2)
        self.assertIs(flatten(page), page)
        y, x = np.indices(page.shape[:2], np.float32)
        curve = cv.remap(page, x, y+30*((x-450)/450)**2, cv.INTER_CUBIC, borderMode=cv.BORDER_REPLICATE)
        result = flatten(curve)
        self.assertIsNot(result, curve)
        self.assertEqual(result.shape, page.shape)


if __name__ == "__main__":
    unittest.main()
