"""Run with runtime/python.exe test_process.py. Uses the local models, no scanner."""
import sys
import unittest
from pathlib import Path

import cv2 as cv
import numpy as np

sys.path.insert(0, str(Path(__file__).parent))
from process import decode_photo, flatten, orient, perspective
from markdown_ocr import detect_grids, header_rules, layout, table


class ProcessingTests(unittest.TestCase):
    def test_photo_import(self):
        from io import BytesIO
        from PIL import Image
        from pillow_heif import register_heif_opener

        register_heif_opener()
        for fmt in ("HEIF", "AVIF", "JPEG2000"):
            with self.subTest(fmt=fmt):
                page = Image.new("RGBA", (120, 80), (0, 0, 0, 0))
                page.paste("red", (0, 0, 60, 80))
                data = BytesIO()
                page.save(data, fmt)
                with Image.open(BytesIO(decode_photo(data.getvalue()))) as decoded:
                    self.assertEqual(decoded.size, (120, 80))
                    self.assertGreater(decoded.getpixel((10, 10))[0], 230)
                    self.assertLess(decoded.getpixel((10, 10))[2], 20)
                    self.assertEqual(decoded.getpixel((100, 10)), (255, 255, 255))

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

    def test_paper_touching_bright_neighbor(self):
        canvas = np.full((1200, 900, 3), 22, np.uint8)
        cv.fillConvexPoly(canvas, np.int32([[75, 106], [786, 105], [807, 1032], [91, 1048]]), (210,)*3)
        cv.fillConvexPoly(canvas, np.int32([[818, 196], [899, 176], [899, 1199], [805, 1199], [812, 755]]), (185,)*3)
        cv.line(canvas, (795, 850), (840, 850), (190,)*3, 30)
        result = perspective(canvas)
        self.assertIsNot(result, canvas)
        self.assertGreater(np.mean(result[200:950, 160:720]), 195)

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


class MarkdownTests(unittest.TestCase):
    def test_reuse_ocr_engine(self):
        import markdown_ocr as ocr
        if ocr.tesserocr is None:
            self.skipTest("Run setup to install tesserocr")
        engines = []
        for number in [123, 456]:
            image = np.full((500,1200,3), 255, np.uint8)
            cv.putText(image, f"Scanner test {number}", (100,250), 0, 3, (0,0,0), 4)
            result = ocr.recognize(cv.imencode(".bmp", image)[1].tobytes(), None, None)
            self.assertIn(str(number), result)
            engines.append(ocr.engines[Path(ocr.__file__).parent / "runtime"])
        self.assertIs(engines[0], engines[1])

    def test_grid_shape(self):
        path = Path(__file__).parents[1] / "NAPS2.Sdk.Tests/Resources/autocrop_table.jpg"
        grids = detect_grids(cv.imread(str(path), cv.IMREAD_GRAYSCALE))
        self.assertEqual([(len(x)-1, len(y)-1) for x, y in grids], [(10, 8)])

    def test_empty_cells_and_pipe(self):
        words = [(20, 10, "A"), (120, 10, "B"), (220, 10, "C"), (20, 60, "1"), (220, 60, "x|y")]
        tsv = "header" + "".join(f"\n5\t1\t1\t1\t{y}\t1\t{x}\t{y}\t15\t12\t95\t{v}" for x,y,v in words)
        result = layout(tsv, [([0,100,200,300], [0,50,100])])
        self.assertEqual(result.splitlines()[-1], r"| 1   |     | x\|y |")

    def test_sparse_underlined_columns(self):
        page = np.full((800, 600), 255, np.uint8)
        for x in [20, 150, 280, 410]:
            cv.line(page, (x, 100), (x+50, 100), 0, 2)
        headers = header_rules(page)
        rows = [["A","B","C","D"], ["a","","c","d"], ["1","","3","4"]]
        tsv = "header" + "".join(f"\n5\t1\t1\t{x}\t{y}\t1\t{20+x*130}\t{86+y*20}\t15\t12\t95\t{v}"
                                 for y,row in enumerate(rows) for x,v in enumerate(row) if v)
        tsv = tsv.replace("\td\n", "\t$19.99 ’\n")
        rows[1][-1] = "$19.99"
        self.assertEqual(layout(tsv, [], headers), table(rows))

    def test_speck_before_row_does_not_split_table(self):
        headers = [(100, [(x,x+60) for x in range(0,400,100)])]
        rows = [["a", "b", "c", "d"]]*4
        tsv = "header" + "".join(f"\n5\t1\t1\t1\t{y}\t1\t{x*100}\t{70+y*45}\t15\t26\t95\t{v}"
                                 for y,row in enumerate(rows) for x,v in enumerate(row))
        tsv += "\n5\t1\t1\t1\t2\t1\t495\t149\t8\t8\t95\t."
        self.assertEqual(layout(tsv, [], headers), table(rows))

    def test_aligned_borderless(self):
        tsv = "header" + "".join(f"\n5\t1\t1\t1\t{y}\t1\t{x}\t{y}\t15\t12\t95\t{v}"
                               for y in [10,30,50] for x,v in [(15,"a"), (100,"b")])
        self.assertEqual(layout(tsv, []), table([["a", "b"]]*3))


if __name__ == "__main__":
    unittest.main()
