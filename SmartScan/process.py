from pathlib import Path
import sys

import cv2 as cv
import numpy as np
import onnxruntime as ort

ROOT = Path(__file__).parent / "runtime"
ort.set_default_logger_severity(3)


def predict(model, image):
    x = np.ascontiguousarray(image.transpose(2, 0, 1)[None], dtype=np.float32)
    for provider in ("DmlExecutionProvider", "CPUExecutionProvider"):
        try:
            opts = ort.SessionOptions()
            opts.enable_mem_pattern = False
            opts.intra_op_num_threads = 4
            session = ort.InferenceSession(str(ROOT / (model + ".onnx")), opts, providers=[provider])
            print(model, session.get_providers()[0])
            return session.run(None, {session.get_inputs()[0].name: x})[0][0]
        except Exception:
            if provider == "CPUExecutionProvider":
                raise


def perspective(im):
    h, w = im.shape[:2]
    scale = min(1., 1200 / max(h, w))
    gray = cv.resize(cv.cvtColor(im, cv.COLOR_BGR2GRAY), None, fx=scale, fy=scale)
    edges = cv.Canny(cv.GaussianBlur(gray, (5, 5), 0), 35, 100)
    contours, _ = cv.findContours(cv.dilate(edges, None), cv.RETR_EXTERNAL, cv.CHAIN_APPROX_SIMPLE)
    for c in sorted(contours, key=cv.contourArea, reverse=True)[:5]:
        q = cv.approxPolyDP(c, .02 * cv.arcLength(c, True), True)
        if len(q) != 4 or not cv.isContourConvex(q) or cv.contourArea(q) < .35 * gray.size:
            continue
        # Reject internal frames such as tables on white paper.
        mask = np.zeros_like(gray)
        cv.fillConvexPoly(mask, q, 255)
        outside = gray[cv.dilate(mask, None, iterations=5) == 0]
        if not outside.size or np.median(outside) > np.median(gray[mask > 0]) - 18:
            continue
        p = q[:, 0].astype(np.float32) / scale
        if cv.contourArea(p, oriented=True) < 0:
            p = p[::-1]
        p = np.roll(p, -p.sum(axis=1).argmin(), axis=0)
        a, b, c, d = np.linalg.norm(p - np.roll(p, -1, axis=0), axis=1)
        if min(a/c, c/a, b/d, d/b) < .55:
            continue
        W, H = round(float(max(a, c))), round(float(max(b, d)))
        corners = np.float32([[0, 0], [W-1, 0], [W-1, H-1], [0, H-1]])
        # Rectify the page while keeping the entire scanner bed in frame.
        matrix = cv.getPerspectiveTransform(p, corners)
        frame = np.float32([[[0, 0], [w-1, 0], [w-1, h-1], [0, h-1]]])
        mapped = cv.perspectiveTransform(frame, matrix)[0]
        span = np.ptp(mapped, axis=0)
        if not cv.isContourConvex(mapped) or min(span) < 1:
            continue
        ratio = min((w-1)/span[0], (h-1)/span[1])
        dx, dy = (np.array([w-1, h-1]) - span * ratio)/2 - mapped.min(axis=0) * ratio
        fit = np.array([[ratio, 0, dx], [0, ratio, dy], [0, 0, 1]])
        return cv.warpPerspective(im, fit @ matrix, (w, h), borderValue=(255, 255, 255))
    return im


def orient(im):
    h, w = im.shape[:2]
    s = 256 / min(h, w)
    thumb = cv.resize(im, (round(w*s), round(h*s)), interpolation=cv.INTER_AREA)
    y, x = (np.array(thumb.shape[:2]) - 224) // 2
    rgb = thumb[y:y+224, x:x+224, ::-1] / 255.
    scores = predict("PP-LCNet_x1_0_doc_ori", (rgb - [.485, .456, .406]) / [.229, .224, .225])
    print("Orientation", scores)
    return np.ascontiguousarray(np.rot90(im, int(scores.argmax()))) if scores.max() >= .8 else im


def flatten(im):
    # Detect a curved baseline in several text lines before allowing UVDoc
    # to resample the page. Straight pages should keep their original pixels.
    h, w = im.shape[:2]
    gray = cv.resize(cv.cvtColor(im, cv.COLOR_BGR2GRAY), (900, max(1, round(900*h/w))))
    ink = cv.adaptiveThreshold(gray, 255, cv.ADAPTIVE_THRESH_MEAN_C, cv.THRESH_BINARY_INV, 31, 30)
    lines, _ = cv.findContours(cv.dilate(ink, np.ones((3, 22), np.uint8)), cv.RETR_EXTERNAL, cv.CHAIN_APPROX_SIMPLE)
    curves = []
    for line in lines:
        x, y, width, height = cv.boundingRect(line)
        if width < 320 or not 12 < height < 85:
            continue
        row = ink[y:y+height, x:x+width]
        centers = [np.nonzero(seg)[0] for seg in np.array_split(row, 12, axis=1)]
        if min(map(len, centers)) < 12:
            continue
        middle = np.array([np.median(v) for v in centers])
        axis = np.linspace(-1, 1, len(middle))
        curve, tilt, offset = np.polyfit(axis, middle, 2)
        residual = middle - (curve * axis**2 + tilt * axis + offset)
        if abs(curve) > 7 and np.std(residual) < abs(curve) / 3:
            curves.append(np.sign(curve))
    if abs(sum(curves)) < 3:
        return im
    # Paddle's exported graph includes the full-resolution sampling step.
    result = predict("UVDoc", im.astype(np.float32) / 255)
    return (result.transpose(1, 2, 0) * 255).clip(0, 255).astype(np.uint8)


def process(folder):
    im = cv.imdecode(np.fromfile(folder / "input.bmp", np.uint8), cv.IMREAD_COLOR)
    im = flatten(orient(perspective(im)))
    # Keep a registered preview before tonal cleanup. Never overwrite the raw page.
    cv.imencode(".png", im, [cv.IMWRITE_PNG_COMPRESSION, 1])[1].tofile(folder / "aligned.png")
    # Normalize broad shadows while preserving ink and color.
    small = cv.resize(im, (max(1, im.shape[1]//12), max(1, im.shape[0]//12)), interpolation=cv.INTER_AREA)
    paper = cv.GaussianBlur(cv.dilate(cv.cvtColor(small, cv.COLOR_BGR2GRAY), None, iterations=3), (9, 9), 0)
    light = cv.resize(np.maximum(paper, 155), (im.shape[1], im.shape[0]))
    result = cv.divide(im, cv.cvtColor(light, cv.COLOR_GRAY2BGR), scale=249)
    cv.imencode(".png", result, [cv.IMWRITE_PNG_COMPRESSION, 1])[1].tofile(folder / "geometry.png")


if __name__ == "__main__":
    process(Path(sys.argv[1]))
