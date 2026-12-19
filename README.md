# ScannerApp

**Scan paper or open a PDF, compare the original with a cleaned page, and save searchable PDFs or Markdown.** ScannerApp is a Windows x64 fork of [NAPS2](https://github.com/cyanfish/naps2) with a simplified desktop workflow and a headless command-line tool. English OCR and image processing run locally.

Open HEIC/HEIF, AVIF and JPEG 2000 (.jp2, compatible .jpx) photos offline in the app or with `smartscan process`. ScannerApp imports the primary still at its original pixel dimensions, applies orientation and places transparent areas on white paper. These formats are input only, with a limit of 80 megapixels per photo.

[**Download the Windows x64 installer**](https://github.com/ine4/naps2/releases/latest/download/ScannerApp-Setup-x64.exe) · [Release notes and SHA-256](https://github.com/ine4/naps2/releases/latest) · [CLI guide](SmartScan/CLI.md) · [Build from source](SmartScan/README.md)

## Install

Run `ScannerApp-Setup-x64.exe` from the latest release. The installer includes the desktop app, the `smartscan` command, the .NET and Python runtimes, and the OCR and document models. No separate development tools or cloud account are required.

* Use 64-bit Windows 10 (2004 or later) or Windows 11. Install a compatible scanner driver for hardware scanning. You can process existing documents without a scanner.
* Setup installs for the current user, adds a Start menu shortcut and registers **Open with** for PDFs and common image formats. Leave the PATH option enabled to use the CLI in a new terminal.
* The installer is unsigned. Check the download against `SHA256SUMS.txt` in the same release with `Get-FileHash .\ScannerApp-Setup-x64.exe -Algorithm SHA256`.
* Close the desktop app and any workers before updating. Uninstall through **Settings → Apps → Installed apps**. ScannerApp shares NAPS2 profile storage, so keep a backup of existing NAPS2 settings if you use both.

## Scan and review

1. Select your scanner and paper settings. Leave **Pre-process** on for automatic cleanup or turn it off to keep the original. OCR runs either way. Check **Auto crop** to trim blank margins on new processed pages.
2. Click **Scan**, or right-click an existing PDF or image and choose **Open with → ScannerApp**. Numbered progress rings show which pages are processing.
3. Double-click a thumbnail to compare the aligned original and processed page. Scroll to zoom, drag to pan both views, and click the version you want. Reopen a page to change the selection. Toggle **Auto crop** for that page, then drag any edge or corner on the right. The full-color region is kept, and the darkened original shows what will be excluded.
4. Copy Markdown from the review panel or use **Save PDF** or **Save ZIP**. Each save button has a dropdown for image output.

| Output | What you get |
| --- | --- |
| PDF | Searchable document using the selected version of each page |
| ZIP | Original and processed PDFs plus one Markdown file per page |
| ZIP as images | Numbered original and processed PNGs plus Markdown |
| Markdown | Recognized text and reconstructed tables with aligned columns |

See an [example Markdown table](SmartScan/table-example.md). Check important numbers and reading order against the scan, especially for faint text, handwriting or merged cells.

## Run without a window

```powershell
smartscan devices
smartscan process "invoice.pdf" -o "invoice.md"
smartscan process "receipt.jpg" -o "receipt.pdf"
smartscan scan --device "Your WIA scanner name" -o "review.zip"
```

Use `smartscan process input.pdf` to print Markdown. Add `--json` for automation, or start `smartscan worker` to process repeated requests with the models loaded. See the [CLI guide](SmartScan/CLI.md) for scanner settings, batch processing, exit codes and the worker protocol.

## What changed from upstream

This fork adds local orientation detection, perspective correction, selective book flattening, shadow reduction and gentle text contrast. The original always keeps the full frame. Optional Rust cropping trims the processed version and refreshes its Markdown. The desktop comparison and CLI share Rust image processing and Markdown reconstruction. ONNX Runtime uses DirectML for supported models with CPU fallback. Tesseract handles English OCR.

This is an independent Windows build. For the original cross-platform application, SDK and upstream documentation, visit [NAPS2](https://www.naps2.com/). The [developer guide](SmartScan/README.md) covers dependencies, tests and packaging.

## License

NAPS2 is licensed under the GNU GPL 2.0 (or later). Some projects have additional license options:
- NAPS2.Escl.* - GNU LGPL 2.1 (or later)
- NAPS2.Images.* - GNU LGPL 2.1 (or later)
- NAPS2.Internals - GNU LGPL 2.1 (or later)
- NAPS2.Sdk - GNU LGPL 2.1 (or later)
- NAPS2.Sdk.Samples - MIT

Additional processing dependencies and model credits are listed in [ScannerApp notices](SmartScan/NOTICE.md) and [third-party notices](THIRD_PARTY).
