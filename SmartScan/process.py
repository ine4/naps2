from pathlib import Path
import sys
import struct
import os

sys.path.insert(0, str(Path(__file__).parent))

import cv2 as cv
import numpy as np
import onnxruntime as ort

ROOT = Path(__file__).parent / "runtime"
ort.set_default_logger_severity(3)


sessions = {}


def predict(model, image):
    x = np.ascontiguousarray(image.transpose(2, 0, 1)[None], dtype=np.float32)
    for provider in ("DmlExecutionProvider", "CPUExecutionProvider"):
        try:
            key = model, provider
            if key not in sessions:
                opts = ort.SessionOptions()
                opts.enable_mem_pattern = False
                opts.intra_op_num_threads = 4
                sessions[key] = ort.InferenceSession(str(ROOT / (model + ".onnx")), opts, providers=[provider])
            session = sessions[key]
            return session.run(None, {session.get_inputs()[0].name: x})[0][0]
        except Exception:
            sessions.pop(key, None)
            if provider == "CPUExecutionProvider":
                raise


def perspective(im):
    h, w = im.shape[:2]
    scale = min(1., 1200 / max(h, w))
    gray = cv.resize(cv.cvtColor(im, cv.COLOR_BGR2GRAY), None, fx=scale, fy=scale)
    edges = cv.Canny(cv.GaussianBlur(gray, (5, 5), 0), 35, 100)
    contours, _ = cv.findContours(cv.dilate(edges, None), cv.RETR_EXTERNAL, cv.CHAIN_APPROX_SIMPLE)
    # A page touching the frame can leave its Canny outline open. Include
    # filled light regions as candidates, with the same exterior contrast test.
    _, light = cv.threshold(gray, 0, 255, cv.THRESH_BINARY | cv.THRESH_OTSU)
    regions, _ = cv.findContours(light, cv.RETR_EXTERNAL, cv.CHAIN_APPROX_SIMPLE)
    candidates = sorted(contours, key=cv.contourArea, reverse=True)[:5]
    for region in regions:
        if cv.contourArea(region) < .35 * gray.size:
            continue
        polygon = cv.approxPolyDP(region, .012 * cv.arcLength(region, True), True)
        if len(polygon) == 4:
            candidates.append(polygon)
        elif 4 < len(polygon) <= 16:
            # A neighboring object can merge with one side. Look for three
            # consecutive long sides with square corners, not their shared hull.
            matches = []
            for i in range(len(polygon)):
                quad = np.roll(polygon, -i, axis=0)[:4]
                edges = np.diff(quad[:, 0].astype(float), axis=0)
                lengths = np.linalg.norm(edges, axis=1)
                if min(lengths) < .4 * min(gray.shape):
                    continue
                unit = edges / lengths[:, None]
                if np.max(np.abs((unit[1:] * unit[:-1]).sum(axis=1))) < .18:
                    matches.append((abs(np.log(lengths[0] / lengths[2])), quad))
            if matches:
                candidates.append(min(matches, key=lambda item: item[0])[1])
    for c in candidates:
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
    turns = int(scores.argmax())
    if scores.max() < .8 or turns == 0:
        return im
    # A sparse landscape form can have all its text outside the center crop.
    # Confirm a half-turn using the whole page before flipping it upside down.
    if turns == 2 and w > h:
        whole = cv.resize(thumb, (224, 224), interpolation=cv.INTER_AREA)[:, :, ::-1] / 255.
        check = predict("PP-LCNet_x1_0_doc_ori", (whole - [.485, .456, .406]) / [.229, .224, .225])
        if check[2] < .8:
            return im
    return np.ascontiguousarray(np.rot90(im, turns))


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


def geometry(data):
    im = cv.imdecode(np.frombuffer(data, np.uint8), cv.IMREAD_COLOR)
    im = np.ascontiguousarray(flatten(orient(perspective(im))))
    # Normalize broad shadows while preserving ink and color.
    small = cv.resize(im, (max(1, im.shape[1]//12), max(1, im.shape[0]//12)), interpolation=cv.INTER_AREA)
    paper = cv.GaussianBlur(cv.dilate(cv.cvtColor(small, cv.COLOR_BGR2GRAY), None, iterations=3), (9, 9), 0)
    light = cv.resize(np.maximum(paper, 155), (im.shape[1], im.shape[0]))
    from native_ops import shadow
    result = shadow(im, light)
    if result is None:
        result = cv.divide(im, cv.cvtColor(light, cv.COLOR_GRAY2BGR), scale=249)
    return cv.imencode(".bmp", result)[1], cv.imencode(".bmp", im)[1]


def decode_photo(data):
    from io import BytesIO
    from PIL import Image, ImageOps
    from pillow_heif import register_heif_opener

    register_heif_opener(thumbnails=False, depth_images=False)
    # Import the primary still only. Flatten alpha onto paper before OCR.
    with Image.open(BytesIO(data), formats=["HEIF", "AVIF", "JPEG2000"]) as source:
        if source.width * source.height > 80_000_000:
            raise ValueError("Photo exceeds 80 megapixels")
        page = ImageOps.exif_transpose(source)
        if "A" in page.getbands():
            paper = Image.new("RGB", page.size, "white")
            paper.paste(page, mask=page.getchannel("A"))
            page = paper
        result = BytesIO()
        page.convert("RGB").save(result, "BMP", dpi=(300, 300))
        return result.getvalue()


def worker(stage):
    if stage == "ocr":
        from markdown_ocr import recognize
    source = sys.stdin.buffer
    # Native libraries may log to stdout. Reserve the original pipe for frames.
    sink = os.fdopen(os.dup(sys.stdout.fileno()), "wb")
    os.dup2(sys.stderr.fileno(), sys.stdout.fileno())

    def read():
        size, = struct.unpack("<I", source.read(4))
        data = source.read(size)
        if len(data) != size:
            raise EOFError()
        return data

    while flag := source.read(1):
        os.environ["NAPS2_DISABLE_RUST"] = "0" if flag[0] else "1"
        if stage == "geometry":
            frames = geometry(read())
        elif stage == "photo":
            frames = [decode_photo(read())]
        else:
            frames = [recognize(read(), read(), ROOT.parent.parent / "_win64" / "tesseract.exe").encode()]
        for frame in frames:
            sink.write(struct.pack("<I", len(frame)))
            sink.write(frame)
        sink.flush()


if __name__ == "__main__":
    if sys.argv[1] == "--worker":
        worker(sys.argv[2])
    else:
        folder = Path(sys.argv[1])
        for name, frame in zip(["geometry", "aligned"], geometry((folder / "input.bmp").read_bytes())):
            cv.imwrite(str(folder / (name + ".png")), cv.imdecode(frame, cv.IMREAD_COLOR))
