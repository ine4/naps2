# Install the self-contained x64 console build for the current user.
[CmdletBinding()]
param(
    [string]$Build = "$PSScriptRoot\..\NAPS2.App.WinForms\bin\Cli\Release\net11.0-windows\win-x64"
)
$ErrorActionPreference = 'Stop'
$destination = Join-Path $env:LOCALAPPDATA 'Programs\SmartScan'
foreach ($file in 'smartscan.exe','smartscan.dll','SmartScan\runtime\python.exe','SmartScan\runtime\eng.traineddata','SmartScan\process.py') {
    if (!(Test-Path -LiteralPath (Join-Path $Build $file) -PathType Leaf)) {
        throw "Missing $file. Run setup and build with -p:SmartScanCli=true first."
    }
}
if ((Test-Path -LiteralPath $destination) -and !(Test-Path -LiteralPath "$destination\smartscan.dll")) {
    throw "Another installation occupies $destination"
}
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Get-ChildItem -LiteralPath $Build -Force | Copy-Item -Destination $destination -Recurse -Force
& "$destination\smartscan.exe" --help | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Installed CLI failed to start.' }

# Keep unexpanded tokens such as %USERPROFILE% and the original registry type.
$key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment', $true)
try {
    $path = $key.GetValue('Path', '', [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
    if ($destination -notin ($path -split ';')) {
        $kind = if ($path) { $key.GetValueKind('Path') } else { [Microsoft.Win32.RegistryValueKind]::ExpandString }
        $updated = ($path.TrimEnd(';') + ';' + $destination).TrimStart(';')
        [Environment]::SetEnvironmentVariable('Path', $updated, 'User')
        $key.SetValue('Path', $updated, $kind)
    }
} finally {
    $key.Dispose()
}
if ($destination -notin ($env:Path -split ';')) { $env:Path += ";$destination" }
Write-Output "Installed $destination\smartscan.exe. Run smartscan --help from a new terminal."
