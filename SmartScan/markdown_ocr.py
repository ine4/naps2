"""Local OCR with Markdown reconstruction from word boxes and page geometry."""
from bisect import bisect_right
from collections import defaultdict
from pathlib import Path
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


def layout(tsv, grids):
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

    blocks = []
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


def recognize(folder, exe):
    gray = cv.imdecode(np.fromfile(folder / "page.png", np.uint8), cv.IMREAD_GRAYSCALE)
    grids = detect_grids(gray)
    if grids:
        cv.imencode(".png", gray)[1].tofile(folder / "page.png")
    args = [exe, str(folder / "page.png"), str(folder / "ocr"), "--tessdata-dir",
            str(Path(__file__).parent / "runtime"), "-l", "eng",
            "-c", "tessedit_create_txt=1", "-c", "tessedit_create_tsv=1"]
    if grids:
        args.extend(["--psm", "6"])
    subprocess.run(args, timeout=105, check=True, creationflags=subprocess.CREATE_NO_WINDOW)
    md = layout((folder / "ocr.tsv").read_text(encoding="utf-8"), grids)
    (folder / "ocr.md").write_text(md, encoding="utf-8")


if __name__ == "__main__":
    recognize(Path(sys.argv[1]), sys.argv[2])
