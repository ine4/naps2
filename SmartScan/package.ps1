# Run from PowerShell 7 after setup.ps1. Requires .NET 11, Rust and Inno Setup 6.
[CmdletBinding()]
param(
    [string]$Compiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    [string]$Toolchain = '',
    [switch]$CompileOnly
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = (Resolve-Path "$PSScriptRoot\..").Path
$dist = Join-Path $PSScriptRoot 'dist'
$stage = Join-Path $dist 'app'
$manifest = "$PSScriptRoot\native\Cargo.toml"
$tools = @()
if ($Toolchain) { $tools += "+$Toolchain" }
$previousFlags = $env:RUSTFLAGS
$previousTarget = $env:CARGO_TARGET_DIR
Push-Location $root
try {
    if (!$CompileOnly) {
        if (Test-Path $stage) { throw "Use a fresh staging directory. Move $stage out of the way first." }
        New-Item -ItemType Directory -Path $stage -Force | Out-Null
        $env:RUSTFLAGS = "--remap-path-prefix=$HOME=/build"
        $env:CARGO_TARGET_DIR = "$dist\rust"
        cargo @tools build --release --locked --manifest-path $manifest
        $meta = cargo @tools metadata --format-version 1 --locked --manifest-path $manifest | ConvertFrom-Json
        foreach ($pkg in $meta.packages) {
            if (!$pkg.source) { continue }
            $notice = "$stage\licenses\rust\$($pkg.name)-$($pkg.version)"
            New-Item -ItemType Directory -Path $notice -Force | Out-Null
            Get-ChildItem (Split-Path $pkg.manifest_path) -Filter 'LICENSE*' -File | Copy-Item -Destination $notice
        }
        # Keep desktop and console apphosts separate, sharing all framework and model files.
        $build = [Guid]::NewGuid().ToString('N')
        foreach ($kind in 'Desktop','Cli') {
            $cli = $kind -eq 'Cli'
            $output = "bin/Package-$build-$kind/"
            dotnet build NAPS2.App.WinForms -r win-x64 -c Release "-p:BaseOutputPath=$output" "-p:SmartScanCli=$cli" "-p:PathMap=$root=/src"
            $from = (Resolve-Path "$root\NAPS2.App.WinForms\$($output)Release\net11.0-windows\win-x64").Path
            if ($cli) {
                foreach ($file in 'smartscan.exe','smartscan.dll','smartscan.deps.json','smartscan.runtimeconfig.json') {
                    Copy-Item -LiteralPath "$from\$file" -Destination $stage
                }
            } else {
                $PSNativeCommandUseErrorActionPreference = $false
                & robocopy $from $stage /E /R:1 /W:1 /NJH /NJS /NFL /NDL /NP /XD __pycache__ "$from\SmartScan\runtime\bin" /XF *.pdb *.pyc *.log scan_pixels.dll
                $PSNativeCommandUseErrorActionPreference = $true
                if ($LASTEXITCODE -gt 7) { throw "Staging failed ($LASTEXITCODE)" }
            }
        }
        Copy-Item "$dist\rust\release\scan_pixels.dll" "$stage\SmartScan\"
    }
    Copy-Item LICENSE,THIRD_PARTY,README.md,SmartScan\CLI.md,SmartScan\NOTICE.md -Destination $stage
    foreach ($file in 'smartscan.exe','ScannerApp.exe','SmartScan\scan_pixels.dll','SmartScan\runtime\python.exe',
        'SmartScan\runtime\UVDoc.onnx','SmartScan\runtime\PP-LCNet_x1_0_doc_ori.onnx',
        'SmartScan\runtime\PIL\Image.py','SmartScan\runtime\pillow_heif\__init__.py',
        'SmartScan\runtime\eng.traineddata','SmartScan\best\eng.traineddata') {
        if (!(Test-Path -LiteralPath "$stage\$file")) { throw "Missing $file" }
    }
    & $Compiler /Qp "$PSScriptRoot\ScannerApp.iss"
    $installer = "$dist\ScannerApp-Setup-x64.exe"
    "$((Get-FileHash $installer).Hash.ToLowerInvariant())  ScannerApp-Setup-x64.exe" |
        Set-Content "$dist\SHA256SUMS.txt" -Encoding ascii
} finally {
    Pop-Location
    $env:RUSTFLAGS = $previousFlags
    $env:CARGO_TARGET_DIR = $previousTarget
}
