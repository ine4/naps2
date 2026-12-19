# SmartScan command-line guide

The [Windows x64 installer](https://github.com/ine4/naps2/releases/latest/download/ScannerApp-Setup-x64.exe) includes `smartscan.exe` and the offline English OCR models. Leave **Add smartscan to my PATH** selected and open a new terminal after setup. If PATH is disabled, invoke the installed executable directly in PowerShell.

```powershell
& "$env:LOCALAPPDATA\Programs\ScannerApp\smartscan.exe" --help
```

## Process an existing PDF or image

Open HEIC/HEIF, AVIF and JPEG 2000 (.jp2, compatible .jpx) photos offline in the app or with `smartscan process`. ScannerApp imports the primary still at its original pixel dimensions, applies orientation and places transparent areas on white paper. These formats are input only, with a limit of 80 megapixels per photo.

```powershell
smartscan process "invoice.pdf"
smartscan process "photo.HEIC" --auto-crop -o "photo.pdf"
smartscan process "invoice.pdf" -o "invoice.md"
smartscan process "receipt.jpg" --auto-crop -o "receipt-searchable.pdf"
smartscan process "book.tif" -o "review.zip" --json
```

Pass `--auto-crop` to `process` or `scan` to trim blank margins before OCR. The default keeps the full page. ZIP always retains an uncropped original.

The CLI runs automatic cleanup and English OCR without a review window. Omit `-o` to print Markdown. Use `-o` or `--output` to save a file. Create the destination folder first. Existing files are never overwritten.

| Extension | Contents |
| --- | --- |
| `.md` | UTF-8 Markdown with a horizontal rule between pages |
| `.pdf` | Processed pages with a searchable text layer |
| `.zip` | `original.pdf`, `processed.pdf` and per-page files such as `markdown/page-0001.md` |

Use the desktop app to review versions visually or export individual page images. Check important values against the original scan. Handwriting, merged cells and unusual reading order can affect OCR.

## Scan from a device

```powershell
smartscan devices
smartscan devices --json
smartscan scan --device "Your scanner name" -o "scan.pdf"
smartscan scan --device "Your scanner name" --source feeder --dpi 300 -o "stack.zip"
```

Use an exact name or ID from `devices`. If names repeat, use the ID. Only `scan` starts acquisition. It requires both a device and an output file. The CLI uses Windows Image Acquisition (WIA) with color and US Letter paper. Install the manufacturer's WIA driver if the device is missing.

| Option | Default | Allowed values |
| --- | --- | --- |
| `--source` | `glass` | `glass`, `feeder`, `duplex` |
| `--dpi` | `300` | Integer from 50 through 1200 |

The scanner must support the chosen settings.

## PowerShell automation

```powershell
$result = smartscan process "invoice.pdf" --json | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw $result.error }
$result.markdown
$result.pages
$result.elapsedMs
```

A file job with `--json` returns `ok`, `pages`, `output`, `markdown` and `elapsedMs`. With a destination, `output` holds its absolute path and `markdown` is null. Without a destination the response includes the document text, so take care when logging it.

| Exit code | Meaning |
| --- | --- |
| 0 | Success |
| 1 | Input, processing, scanner or output error |
| 2 | Invalid arguments or ambiguous device selection |

Ordinary errors go to standard error. JSON errors include `ok: false`, `code` and `error` on standard output.

## Process multiple files with one worker

`smartscan worker` reads one UTF-8 JSON array of arguments per line from standard input. Each line gets one JSON response on standard output, in order. The worker retains loaded models and releases each job's scanning context. A failed job returns its own error code. Closing standard input ends the worker.

```powershell
# PowerShell 7. Skip files that already have a Markdown sibling.
Get-ChildItem -File -Filter *.pdf | ForEach-Object {
    $out = [IO.Path]::ChangeExtension($_.FullName, '.md')
    if (!(Test-Path -LiteralPath $out)) {
        ConvertTo-Json -InputObject @('process', $_.FullName, '-o', $out) -Compress
    }
} | smartscan worker | ForEach-Object { $_ | ConvertFrom-Json }
```

A supervisor can keep stdin open and write requests such as `["process","invoice.pdf","-o","invoice.md"]`. Relative paths use the worker's working directory. Give access only to trusted callers with permission to use the local files and scanner. The worker is a local subprocess. Setup does not register a Windows service or start a network listener.

[Back to ScannerApp](../README.md) · [Build and test instructions](README.md)
