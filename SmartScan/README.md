# Scan review for NAPS2 on Windows x64

Create a scanner profile in NAPS2 and use the normal Scan button. After acquisition the desktop shows one comparison per page. Click either page or its button. Close the review to keep the current version (initially the original). Double-click its thumbnail to compare again. Right-click an imported page and choose **Compare original and processed** to use the same processing manually.

The right panel reads the processed page in English. Select text and click Copy selection, double-click a word, or use Copy text. PDF export still uses the normal NAPS2 OCR settings and selected image. New installations default to English OCR. Existing PDF settings remain in effect.

Both versions are retained for the open page only. Export writes the chosen version. Undo supports switching. Auto-save runs after review and still honors clear-after-save. External edits and later manual transforms are not part of the two initial snapshots. The separate Batch Scan window and console keep upstream behavior.

## Build from the repository root

Use Windows x64, PowerShell 7, a Python installation with pip for setup, and the .NET 11 SDK.

```powershell
./SmartScan/setup.ps1
dotnet build NAPS2.App.WinForms -r win-x64
./NAPS2.App.WinForms/bin/Debug/net11.0-windows/win-x64/NAPS2.exe
```

Setup downloads a private embedded CPython 3.12 runtime, wheels, model files and English language data. Keep the entire build output together. Without runtime setup a clean build omits review. Processing is local, using temporary files under the NAPS2 session folder. No model loads at app startup. The external worker has a two-minute limit per invocation. Failure keeps the original available.

## Components and limitations

* [OpenCV](https://github.com/opencv/opencv) provides contour detection, perspective warp and illumination normalization. NAPS2 handles deskew, frame detection, background and contrast correction, faint bleed-through suppression and filtering. Faint ink can be suppressed too.
* [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) provides [orientation](https://huggingface.co/PaddlePaddle/PP-LCNet_x1_0_doc_ori_onnx) and [UVDoc](https://huggingface.co/PaddlePaddle/UVDoc_onnx) through [ONNX Runtime DirectML](https://github.com/microsoft/onnxruntime) with CPU fallback. The orientation threshold is 80%. Perspective correction needs a prominent quadrilateral against a darker surround. UVDoc runs when multiple text lines curve in the same direction. Photographs, handwriting and unusual layouts can be misclassified.
* NAPS2 bundles [Tesseract](https://github.com/tesseract-ocr/tesseract). Setup adds [fast](https://github.com/tesseract-ocr/tessdata_fast) and [best](https://github.com/tesseract-ocr/tessdata_best) English data. The text panel uses the fast model. OCR may be inaccurate.

## Smoke checks

```powershell
./SmartScan/runtime/python.exe SmartScan/test_process.py
$env:NAPS2_TEST_DATA = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
$env:NAPS2_TEST_SCENARIO = (Resolve-Path SmartScan/review.json).Path
$env:NAPS2_TEST_SCENARIO_KEEP_OPEN = '1'
./NAPS2.App.WinForms/bin/Debug/net11.0-windows/win-x64/NAPS2.exe
```

Use a fresh shell for normal launches. The debug scenario feeds a repository scan through NAPS2's simulated WIA driver. Verify the cropped page, OCR panel, both choices, thumbnail updates, and reopening the comparison.
