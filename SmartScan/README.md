# Scan review for NAPS2 on Windows x64

Choose **Pre-process** below Bit depth. On applies cleanup by default. Off keeps the original. Either setting runs local OCR. The choice persists between sessions.

Click **Scan** and pages appear immediately in the desktop. A rotating ring shows the page number while queued or working. An amber exclamation indicates that processing failed and the original was kept. Output commands wait for processing to finish.

Double-click a thumbnail for an in-window comparison. With cleanup off, opening review generates an optional processed preview. Click a page to use that version and advance. Previous and Next browse without changing the choice. Click the dark background or press Escape to exit. Use Select all, select a passage and click Copy selection, or use Copy .md. PDF export uses the chosen image with OCR enabled.

Both versions are retained for the open page only. Undo supports switching. Auto-save profiles process before saving and still honor clear-after-save. Manual edits are separate from the two snapshots. The main desktop skips automatic cropping. The separate Batch Scan window and console retain their own profile controls.

## Review and table export

Scroll over either image to zoom both previews around the pointer. Drag to pan both. Fit or a middle click resets the view. Both previews are cached at fit size during processing and drawn in the same frame. Zoom loads full-resolution detail for both in the background. Zoom does not change the saved scan.

Both previews share orientation, perspective, flattening and deskew. Choosing Original still uses the unaltered source page. Save PDF exports the chosen versions. Its arrow opens Save as images. Save ZIP creates original.pdf and processed.pdf with all pages in order. Its arrow opens Save ZIP as images for numbered PNG files in original/ and processed/. Both archive formats include one Markdown file per page in markdown/ regardless of which version you chose for PDF export.

Use Expand for wide Markdown tables or Save .md for a per-page file. The local worker uses OpenCV line masks and Tesseract TSV word coordinates. It detects separately underlined headers, including columns with empty bodies, and ruled tables and estimates borderless tables when at least three consecutive rows have consistent column positions. The first row is the header. Check numbers and complex layouts against the scan. Merged cells, uncertain text and multi-column reading order can be incorrect. The [example](table-example.md) was saved from the processed NAPS2 autocrop_table.jpg fixture.

## Build from the repository root

Use Windows x64, PowerShell 7, a Python installation with pip for setup, and the .NET 11 SDK.

```powershell
./SmartScan/setup.ps1
dotnet build NAPS2.App.WinForms -r win-x64
./NAPS2.App.WinForms/bin/Debug/net11.0-windows/win-x64/NAPS2.exe
```

Setup downloads a private embedded CPython 3.12 runtime, wheels, model files and English language data. Keep the entire build output together. Without runtime setup a clean build omits review. Processing is local, using temporary files under the NAPS2 session folder. No model loads at app startup. The external worker has a two-minute limit per invocation. Failure keeps the original available.

To list ScannerApp under Windows Open with for PDF, JPEG, PNG, BMP and TIFF files, run the following from the repository root after building. This registers the current path for your user and preserves existing defaults. Repeat after moving the build.

```powershell
./SmartScan/register-open-with.ps1 -Executable ./NAPS2.App.WinForms/bin/Debug/net11.0-windows/win-x64/ScannerApp.exe
```

## Components and limitations

* [OpenCV](https://github.com/opencv/opencv) provides contour detection, perspective warp and illumination normalization. NAPS2 handles deskew, frame detection, background and contrast correction, faint bleed-through suppression and filtering. Faint ink can be suppressed too.
* [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) provides [orientation](https://huggingface.co/PaddlePaddle/PP-LCNet_x1_0_doc_ori_onnx) and [UVDoc](https://huggingface.co/PaddlePaddle/UVDoc_onnx) through [ONNX Runtime DirectML](https://github.com/microsoft/onnxruntime) with CPU fallback. The orientation threshold is 80%. Perspective correction needs a prominent quadrilateral against a darker surround. UVDoc runs when multiple text lines curve in the same direction. Photographs, handwriting and unusual layouts can be misclassified.
* NAPS2 bundles [Tesseract](https://github.com/tesseract-ocr/tesseract). Setup adds [fast](https://github.com/tesseract-ocr/tessdata_fast) and [best](https://github.com/tesseract-ocr/tessdata_best) English data. The Markdown panel uses the best model for separately underlined tables and fast otherwise. OCR may be inaccurate.

## Smoke checks

```powershell
./SmartScan/runtime/python.exe SmartScan/test_process.py
$env:NAPS2_TEST_DATA = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
$env:NAPS2_TEST_SCENARIO = (Resolve-Path SmartScan/review.json).Path
$env:NAPS2_TEST_SCENARIO_KEEP_OPEN = '1'
./NAPS2.App.WinForms/bin/Debug/net11.0-windows/win-x64/NAPS2.exe
```

Use a fresh shell for normal launches. The debug scenario feeds two repository scans through NAPS2's simulated WIA driver. Verify full-page thumbnails, numbered progress rings, both choices, next-page navigation, background dismissal and OCR with cleanup on and off.
