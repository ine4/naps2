# Scan review for NAPS2 on Windows x64

Choose **Pre-process** below Bit depth. On applies cleanup by default. Off keeps the original. Either setting runs local OCR. The choice persists between sessions.

Click **Scan** and pages appear immediately in the desktop. A rotating ring shows the page number while queued or working. An amber exclamation indicates that processing failed and the original was kept. Output commands wait for processing to finish.

Double-click a thumbnail for an in-window comparison. With cleanup off, opening review generates an optional processed preview. Click a page to use that version and advance. Previous and Next browse without changing the choice. Click the dark background or press Escape to exit. Use Select all, select a passage and click Copy selection, or use Copy .md. PDF export uses the chosen image with OCR enabled.

Both versions are retained for the open page only. Undo supports switching. Auto-save profiles process before saving and still honor clear-after-save. Manual edits are separate from the two snapshots. The main desktop skips automatic cropping. The separate Batch Scan window and console retain their own profile controls.

## Review and table export

Scroll over either image to zoom both previews around the pointer. Drag to pan both. Fit or a middle click resets the view. Both previews are cached at fit size during processing and drawn in the same frame. Zoom loads full-resolution detail for both in the background. Zoom does not change the saved scan.

Both previews share orientation, perspective, flattening and deskew. Choosing Original still uses the unaltered source page. Save PDF exports the chosen versions. Its arrow opens Save as images. Save ZIP creates original.pdf and processed.pdf with all pages in order. Its arrow opens Save ZIP as images for numbered PNG files in original/ and processed/. Both archive formats include one Markdown file per page in markdown/ regardless of which version you chose for PDF export.

Use Expand for wide Markdown tables or Save .md for a per-page file. The local worker uses OpenCV line masks and Tesseract TSV word coordinates. It detects separately underlined headers, including columns with empty bodies, and ruled tables and estimates borderless tables when at least three consecutive rows have consistent column positions. The first row is the header. Check numbers and complex layouts against the scan. Merged cells, uncertain text and multi-column reading order can be incorrect. The [example](table-example.md) was saved from the processed NAPS2 autocrop_table.jpg fixture.

## Headless Windows CLI

Run these commands from PowerShell or Command Prompt after installation. The CLI uses the same page cleanup and Markdown recognition as the desktop app, without opening a window. For neutral paper, both builds protect gray letter edges from clipping to black.

```powershell
smartscan --help
smartscan devices
smartscan process "invoice.pdf"
smartscan process "invoice.pdf" -o "invoice.md"
smartscan process "photo.jpg" -o "clean.pdf"
smartscan process "document.tif" -o "review.zip" --json
smartscan scan --device "Your WIA scanner name" --source glass --dpi 300 -o "scan.pdf"
```

* Use the exact device name or ID printed by `devices`. Only `scan` triggers hardware acquisition. The defaults are WIA, flatbed, Letter, color and 300 dpi. Other sources are `feeder` and `duplex` if supported by your device.
* A file input without `-o` prints Markdown to standard output. Output directories must exist. Existing files are protected. Markdown separates pages with a horizontal rule. PDF saves searchable processed pages. ZIP saves original.pdf, processed.pdf and numbered Markdown files.
* Use `--json` for one machine-readable response. Exit codes are 0 for success, 1 for a processing or I/O problem and 2 for usage errors. Without JSON, errors go to standard error.

### Long-running worker

Start `smartscan worker` with redirected UTF-8 stdin and stdout. Send a JSON array of command arguments per line. Wait for a single JSON response per line. Jobs run in order, reuse models and release their scanning contexts. Output paths are relative to the worker's working directory unless absolute. Close stdin to exit. A failed job returns `ok: false` and a numeric code, and the next request can continue.

```powershell
@('["devices"]', '["process","invoice.pdf","-o","invoice.md"]') | smartscan worker
```

This is a local process for trusted callers. No network listener or Windows service is installed. A future service wrapper should restrict file access and test scanner availability under its actual Windows account.

### Build and install the CLI

After the runtime setup and native build below, run from the repository root in PowerShell. Stop any existing CLI workers before updating the installation.

```powershell
dotnet build NAPS2.App.WinForms -c Release -r win-x64 -p:SmartScanCli=true -p:BaseOutputPath=bin/Cli/
./SmartScan/install-cli.ps1
python SmartScan/test_cli.py
```

The installer copies the self-contained app to `%LOCALAPPDATA%\Programs\SmartScan` and appends that directory to your user PATH. Open a fresh terminal after installation.

## Build from the repository root

Use Windows x64, PowerShell 7, a Python installation with pip for setup, and the .NET 11 SDK.

```powershell
./SmartScan/setup.ps1
cargo build --locked --release --manifest-path SmartScan/native/Cargo.toml
dotnet build NAPS2.App.WinForms -r win-x64
./NAPS2.App.WinForms/bin/Debug/net11.0-windows/win-x64/NAPS2.exe
```

Setup downloads a private embedded CPython 3.12 runtime, wheels, model files and English language data. Keep the entire build output together. Without runtime setup a clean build omits review. Processing is local. Two workers start on demand for geometry and OCR. They exchange length-prefixed image buffers and Markdown over pipes. Each stage has a two-minute timeout. Closing ScannerApp closes the pipes. ONNX sessions and [tesserocr](https://github.com/sirfz/tesserocr) language models stay loaded between pages. Older runtimes without tesserocr can use the bundled Tesseract executable through standard input and output. Failure keeps the original available.

For a single vertically reflected full-page scan, PDFium now renders at the embedded resolution, preserving the flip. The PDF itself remains available for original export. A small deskew angle below 0.2 degrees can blur punctuation. For table detection on pages up to 3600 pixels, OCR then uses the registered scan before that rotation.

To list ScannerApp under Windows Open with for PDF, JPEG, PNG, BMP and TIFF files, run the following from the repository root after building. This registers the current path for your user and preserves existing defaults. Repeat after moving the build.

```powershell
./SmartScan/register-open-with.ps1 -Executable ./NAPS2.App.WinForms/bin/Debug/net11.0-windows/win-x64/ScannerApp.exe
```

## Rust acceleration

Build the native library before the Windows app. The default Cargo command assumes a Windows x64 Rust toolchain and linker. On a station without MSVC, install the GNU toolchain with `rustup toolchain install stable-x86_64-pc-windows-gnu --profile minimal` and use `cargo +stable-x86_64-pc-windows-gnu` in place of `cargo`.

SmartScan loads scan_pixels.dll from its own directory on first use. It parallelizes line voting for deskew, compresses the aligned page with [png](https://github.com/image-rs/image-png), and uses [fast_image_resize](https://github.com/Cykooz/fast_image_resize) for fit previews. The SDK still computes the angle from the histogram. Rust also applies the illumination map, color curves and bilateral filter. Windows x64 machines with AVX2 use a 15-row cache for the filter. Rust reconstructs ruled, underlined and borderless tables from word coordinates. Only the small display previews use the new resampling filter. PNG metadata matches the sRGB and gamma settings used by Windows for OCR. The original path remains available for unsupported layouts, builds without the library, and sessions launched with `NAPS2_DISABLE_RUST=1`.

### Compare the two paths

Use a separate output directory for the console benchmark. Give it a local 24-bit RGB image. The first integer specifies timed pairs after one warmup pair per operation. The optional second integer specifies complete page processing pairs including OCR, excluding scanner acquisition and file import. Each pair swaps order relative to the previous pair. Times are milliseconds. False selects the original implementation and True selects Rust. The runner checks skew, decoded full-size pixels, preview dimensions and Markdown equality and reports preview differences. It prints no recognized text.

```powershell
cargo test --release --locked --manifest-path SmartScan/native/Cargo.toml
./SmartScan/runtime/python.exe SmartScan/test_native.py
dotnet build NAPS2.App.WinForms -r win-x64 -c Release -p:ScanBenchmark=true -p:BaseOutputPath=bin/RustBench/
./NAPS2.App.WinForms/bin/RustBench/Release/net11.0-windows/win-x64/NAPS2.exe NAPS2.Sdk.Tests/Resources/autocrop_table.jpg 6 3
```

For a local PDF, pass `--pdf path.pdf 4` to the benchmark runner. The first run starts the workers. An optional fourth argument writes the last page’s Markdown to a specified output path. Use a new path for private data.

### Optional GPU OCR benchmark

[RapidOCR](https://github.com/RapidAI/RapidOCR) is only needed for this benchmark. Provide an upright page image and a matching Markdown reference containing decimal amounts. Add `--rotate` for upside-down input. A separate ONNX profile verifies DirectML execution. The benchmark times one first call and three subsequent calls per engine, reporting the median of the latter. The decimal comparison counts duplicates but does not evaluate cell placement or general recognition accuracy. All engines use loaded models and in-memory pixels.

```powershell
$deps = Join-Path $env:TEMP ScannerOcrBenchmark
python -m pip install --target $deps --only-binary=:all: --no-deps --python-version 3.12 rapidocr_onnxruntime==1.4.4 pyclipper shapely pyyaml pillow six tqdm colorama
./SmartScan/runtime/python.exe SmartScan/benchmark_ocr.py $deps page.png reference.md
```

## Components and limitations

* [OpenCV](https://github.com/opencv/opencv) provides contour detection, perspective warp and lighting estimation. NAPS2 handles deskew, frame detection and histogram calibration. Faint ink can be suppressed too.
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
