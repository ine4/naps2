"""Local OCR with Markdown reconstruction from word boxes and page geometry."""
from bisect import bisect_right
from collections import defaultdict
from pathlib import Path
import re
import subprocess
import sys

import cv2 as cv
import numpy as np


def boundaries(mask, length):
    # Collapse each thick line to a single coordinate.
    mask = cv.dilate(mask, np.ones((1, max(3, length//180)), np.uint8))
    peaks = np.flatnonzero(np.count_nonzero(mask, axis=0) > .6 * length)
    return [int(g.mean()) for g in np.split(peaks, np.where(np.diff(peaks) > 5)[0] + 1) if g.size]


def detect_grids(gray):
    ink = cv.adaptiveThreshold(gray, 255, cv.ADAPTIVE_THRESH_GAUSSIAN_C, cv.THRESH_BINARY_INV, 31, 15)
    h, w = gray.shape
    horizontal = cv.morphologyEx(ink, cv.MORPH_OPEN, np.ones((1, max(24, w//35)), np.uint8))
    vertical = cv.morphologyEx(ink, cv.MORPH_OPEN, np.ones((max(24, h//50), 1), np.uint8))
    rules = cv.bitwise_or(horizontal, vertical)
    contours, _ = cv.findContours(rules, cv.RETR_LIST, cv.CHAIN_APPROX_SIMPLE)
    grids = []
    for c in sorted(contours, key=cv.contourArea, reverse=True):
        x, y, width, height = cv.boundingRect(c)
        if width < w/7 or height < h/40:
            continue
        if any(xs[0] <= x+width/2 <= xs[-1] and ys[0] <= y+height/2 <= ys[-1] for xs, ys in grids):
            continue
        region = np.s_[y:y+height, x:x+width]
        xs = [x+i for i in boundaries(vertical[region], height)]
        ys = [y+i for i in boundaries(horizontal[region].T, width)]
        if min(len(xs), len(ys)) < 3 or min(min(np.diff(xs)), min(np.diff(ys))) < 9:
            continue
        grids.append((xs, ys))
        # Clear the full stroke, including halos just outside the detected frame.
        region = np.s_[max(0,y-8):y+height+8, max(0,x-8):x+width+8]
        area = gray[region]
        area[cv.dilate(rules[region], np.ones((5, 5), np.uint8)) > 0] = 255
        _, area[:] = cv.threshold(area, 0, 255, cv.THRESH_BINARY | cv.THRESH_OTSU)
    return grids


def table(rows):
    escaped = [[cell.replace("\\", "\\\\").replace("|", "\\|") for cell in row] for row in rows]
    widths = [max(3, max(map(len, col))) for col in zip(*escaped)]

    def line(row):
        return "| " + " | ".join(cell.ljust(width) for cell, width in zip(row, widths)) + " |"

    return "\n".join([line(escaped[0]), line(["-" * w for w in widths]), *map(line, escaped[1:])])


def header_rules(gray):
    """Locate rows of separate underlines, including columns empty in every body row."""
    h, w = gray.shape
    ink = (gray < 145).astype(np.uint8)
    mask = cv.morphologyEx(ink, cv.MORPH_OPEN, np.ones((1, max(16, w//60)), np.uint8))
    strokes = sorted((y, x, width, height) for x, y, width, height in
                     map(cv.boundingRect, cv.findContours(mask, cv.RETR_EXTERNAL, cv.CHAIN_APPROX_SIMPLE)[0])
                     if height < h/120 and width < w/4 and width > height*5)
    groups = []
    for stroke in strokes:
        if not groups or stroke[0] - groups[-1][0][0] > max(5, w//90):
            groups.append([])
        groups[-1].append(stroke)
    headers = []
    for group in groups:
        if len(group) < 4:
            continue
        spans = sorted((x, x+width) for y,x,width,height in group)
        if spans[-1][1] - spans[0][0] < w*.45:
            continue
        headers.append((int(np.median([s[0] for s in group])), spans))
        for y,x,width,height in group:
            area = np.s_[max(0,y-1):y+height+2, max(0,x-1):x+width+2]
            gray[area][cv.dilate(mask[area], np.ones((2,2), np.uint8)) > 0] = 255
    return headers


def sparse_tables(lines, headers):
    blocks = []
    for baseline, spans in headers:
        # Reassemble visual rows even when OCR assigned separate line IDs per column.
        words = sorted((y+h/2, x, w, h, value) for line in lines.values() for x,y,w,h,value in line)
        if not words:
            continue
        size = max(1, int(np.median([w[3] for w in words])))
        rows = []
        for word in words:
            if word[0] < baseline - 1.6*size or max(word[2:4]) < size*.38 or not word[4].strip("~_"):
                continue
            if not rows or word[0]-rows[-1][0][0] > .7*size:
                rows.append([])
            rows[-1].append(word)
        if not rows or rows[0][0][0] > baseline:
            continue
        limits = [max((left[1]+right[0])/2, right[0]-size) for left,right in zip(spans, spans[1:])]
        records = []
        for row in rows:
            if records and row[0][0]-rows[len(records)-1][0][0] > 3*size:
                break
            cells = [[] for _ in spans]
            for cy,x,w,h,value in sorted(row, key=lambda item:item[1]):
                col = bisect_right(limits, x+w/2)
                cells[col].append(value)
            if sum(bool(c) for c in cells) < max(3, len(cells)*.4):
                break
            # Ignore isolated quotation-like scan specks after complete currency values.
            records.append([re.sub(r"^([$€£][\d,]+\.\d{2}) [’‘\x27]$", r"\1", " ".join(c))
                            for c in cells])
        if len(records) >= 3:
            end = rows[len(records)-1][0][0]+size*.7
            for key in list(lines):
                lines[key] = [v for v in lines[key] if not baseline-1.6*size <= v[1]+v[3]/2 <= end]
                if not lines[key]:
                    del lines[key]
            blocks.append((baseline, table(records)))
    return blocks


def layout(tsv, grids, headers=()):
    from native_ops import markdown
    result = markdown(tsv, grids, headers)
    return python_layout(tsv, grids, headers) if result is None else result


def python_layout(tsv, grids, headers=()):
    cells = [[[[] for _ in xs[1:]] for _ in ys[1:]] for xs, ys in grids]
    lines = defaultdict(list)
    for record in tsv.splitlines()[1:]:
        fields = record.split("\t", 11)
        if len(fields) != 12 or fields[0] != "5" or not fields[11].strip():
            continue
        x, y, w, h = map(int, fields[6:10])
        if max(w, h) <= 3 and float(fields[10]) < 10:
            continue
        word = fields[11].strip()
        cx, cy = x+w/2, y+h/2
        for (xs, ys), grid in zip(grids, cells):
            if xs[0] <= cx < xs[-1] and ys[0] <= cy < ys[-1]:
                # A fragment centered on a ruling is not a cell value.
                if w < h/5 and min(abs(cx-edge) for edge in xs) <= max(4, w):
                    break
                grid[bisect_right(ys, cy)-1][bisect_right(xs, cx)-1].append((y, x, word))
                break
        else:
            if word != "|":
                lines[tuple(fields[1:5])].append((x, y, w, h, word))

    blocks = sparse_tables(lines, headers)
    for (_, ys), grid in zip(grids, cells):
        rows = [[" ".join(t for _, _, t in cell) for cell in row] for row in grid]
        if any(any(row) for row in rows):
            blocks.append((ys[0], table(rows)))

    # Treat repeated, widely separated aligned fields as borderless columns.
    text = []
    for words in lines.values():
        words.sort()
        height = max(1, int(np.median([v[3] for v in words])))
        fields = []
        end = None
        for x, y, w, h, word in words:
            if end is None or x-end > 1.5 * height:
                fields.append([x, word])
            else:
                fields[-1][1] += " " + word
            end = x+w
        text.append((min(v[1] for v in words), height, fields))
    text.sort()
    i = 0
    while i < len(text):
        top, height, fields = text[i]
        j = i+1
        while len(fields) >= 2 and j < len(text):
            y, _, other = text[j]
            if y-text[j-1][0] > 4*height or len(fields) != len(other):
                break
            if any(abs(a[0]-b[0]) > height for a, b in zip(fields, other)):
                break
            j += 1
        if j-i >= 3:
            blocks.append((top, table([[v for x, v in row] for _, _, row in text[i:j]])))
            i = j
        else:
            blocks.append((top, " ".join(v for x, v in fields)))
            i += 1
    return "\n\n".join(body for _, body in sorted(blocks))


try:
    import tesserocr
except ImportError:
    tesserocr = None

# Requests are serialized by the OCR pipe. Keep separate language instances
# for fast and best, and release page data after each recognition.
engines = {}


def recognize(page, original, exe):
    gray = cv.imdecode(np.frombuffer(page, np.uint8), cv.IMREAD_GRAYSCALE)
    # Cleaned ink can join underlines to nearby text. Detect headers before
    # contrast enhancement when a registered source is available.
    candidate = cv.imdecode(np.frombuffer(original, np.uint8), cv.IMREAD_GRAYSCALE) if original else gray.copy()
    headers = header_rules(candidate)
    if headers:
        gray = candidate
        grids = []
    else:
        grids = detect_grids(gray)
    runtime = Path(__file__).parent / "runtime"
    if headers and (runtime.parent / "best" / "eng.traineddata").exists():
        runtime = runtime.parent / "best"
    if tesserocr is not None:
        if runtime not in engines:
            engines[runtime] = tesserocr.PyTessBaseAPI(path=str(runtime), lang="eng")
        api = engines[runtime]
        try:
            api.SetPageSegMode(tesserocr.PSM.SINGLE_BLOCK if grids or headers else tesserocr.PSM.AUTO)
            pixels = gray if grids or headers else cv.imdecode(np.frombuffer(page, np.uint8), cv.IMREAD_COLOR_RGB)
            height, width = pixels.shape[:2]
            api.SetImageBytes(pixels.tobytes(), width, height, 1 if pixels.ndim == 2 else 3, pixels.strides[0])
            if not api.Recognize(timeout=105000):
                raise RuntimeError("Tesseract recognition failed")
            return layout("header\n" + api.GetTSVText(0), grids, headers)
        finally:
            api.Clear()
            api.ClearAdaptiveClassifier()
    if grids or headers:
        page = cv.imencode(".png", gray)[1].tobytes()
    args = [str(exe), "stdin", "stdout", "--tessdata-dir", str(runtime),
            "-l", "eng", "-c", "tessedit_create_tsv=1"]
    if grids or headers:
        args.extend(["--psm", "6"])
    result = subprocess.run(args, input=page, capture_output=True, timeout=105, check=True,
                            creationflags=subprocess.CREATE_NO_WINDOW)
    return layout(result.stdout.decode("utf-8"), grids, headers)


if __name__ == "__main__":
    folder = Path(sys.argv[1])
    aligned = folder / "aligned.png"
    md = recognize((folder / "page.png").read_bytes(), aligned.read_bytes() if aligned.exists() else None,
                   sys.argv[2])
    (folder / "ocr.md").write_text(md, encoding="utf-8")
