"""Compare warm local OCR on the same upright image. No document text is logged."""
import json
import re
import shutil
import tesserocr
import sys
import tempfile
import time
from collections import Counter
from pathlib import Path
from statistics import median

import cv2 as cv

deps, image, reference = sys.argv[1:4]
sys.path.insert(0, deps)
from rapidocr_onnxruntime import RapidOCR
from rapidocr_onnxruntime.utils import infer_engine

runtime = Path(__file__).parent / "runtime"
im = cv.imread(image)
if "--rotate" in sys.argv:
    im = cv.rotate(im, cv.ROTATE_180)
rgb = cv.cvtColor(im, cv.COLOR_BGR2RGB).tobytes()


def amounts(text):
    return Counter(re.findall(r"\d+\.\d{2}(?!\d)", text.replace(",", "")))


expected = amounts(Path(reference).read_text(encoding="utf8"))


def measure(label, read):
    times = []
    for i in range(4):
        start = time.perf_counter()
        result = read()
        times.append(time.perf_counter() - start)
    found = amounts(result)
    print(label, "first %.3fs median %.3fs" % (times[0], median(times[1:])),
          "matched", (expected & found).total(), "of", expected.total(), "found", found.total(), flush=True)


with tempfile.TemporaryDirectory() as folder:
    # Profile a separate run to verify actual GPU execution without timing instrumentation.
    sessions = []
    original = infer_engine.InferenceSession

    def capture(path, sess_options, providers):
        sess_options.enable_profiling = True
        sess_options.profile_file_prefix = str(Path(folder) / str(len(sessions)))
        session = original(path, sess_options=sess_options, providers=providers)
        sessions.append(session)
        return session

    infer_engine.InferenceSession = capture
    options = dict(det_use_dml=True, rec_use_dml=True, cls_use_dml=True, use_cls=False)
    RapidOCR(**options)(im)
    infer_engine.InferenceSession = original
    counts = Counter()
    for session in sessions:
        for event in json.loads(Path(session.end_profiling()).read_text()):
            if provider := event.get("args", {}).get("provider"):
                counts[provider] += 1
    print(counts, flush=True)
    assert counts["DmlExecutionProvider"]
    engine = RapidOCR(**options)
    measure("RapidOCR", lambda: " ".join(v[1] for v in engine(im)[0]))
    shutil.copyfile(runtime / "eng.best", Path(folder) / "eng.traineddata")
    for name, data in [("fast", runtime), ("best", folder)]:
        with tesserocr.PyTessBaseAPI(path=str(data), lang="eng", psm=tesserocr.PSM.SINGLE_BLOCK) as api:
            def read_page():
                api.SetImageBytes(rgb, im.shape[1], im.shape[0], 3, im.shape[1]*3)
                if not api.Recognize(timeout=105000):
                    raise RuntimeError("Recognition failed")
                text = api.GetUTF8Text()
                api.Clear()
                api.ClearAdaptiveClassifier()
                return text

            measure("Tesseract " + name, read_page)
