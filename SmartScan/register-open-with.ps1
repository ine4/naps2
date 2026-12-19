# Run once per Windows user, or again after moving the build.
param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
$exe = (Get-Item -LiteralPath $Executable).FullName
if ([IO.Path]::GetFileName($exe) -ne 'ScannerApp.exe') { throw 'Choose the built ScannerApp.exe' }
function Set-ScannerValue($Path, $Name, $Data, $Kind = 'String') {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("Software\$Path")
    try { $key.SetValue($Name, $Data, [Microsoft.Win32.RegistryValueKind]$Kind) }
    finally { $key.Dispose() }
}
$app = 'Classes\Applications\ScannerApp.exe'
$id = 'ScannerApp.Document'
$cap = 'ScannerApp\Capabilities'
Set-ScannerValue $app FriendlyAppName ScannerApp
Set-ScannerValue "Classes\$id" '' 'ScannerApp document'
Set-ScannerValue "Classes\$id\Application" ApplicationName ScannerApp
foreach ($key in @($app, "Classes\$id")) {
    Set-ScannerValue "$key\shell\open\command" '' ('"{0}" "%1"' -f $exe)
    Set-ScannerValue "$key\DefaultIcon" '' ('"{0}",0' -f $exe)
}
Set-ScannerValue $cap ApplicationName ScannerApp
Set-ScannerValue $cap ApplicationDescription 'Review scans, recognize tables and export Markdown.'
foreach ($extension in '.pdf','.png','.jpg','.jpeg','.tif','.tiff','.bmp','.heic','.heif','.avif','.jp2','.jpx','.webp','.gif','.jxl') {
    Set-ScannerValue "$app\SupportedTypes" $extension ''
    Set-ScannerValue "Classes\$extension\OpenWithProgids" $id ([byte[]]@()) None
    Set-ScannerValue "$cap\FileAssociations" $extension $id
}
Set-ScannerValue RegisteredApplications ScannerApp "Software\$cap"
if (-not ('ScannerApp.Shell' -as [type])) {
    Add-Type -Namespace ScannerApp -Name Shell -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("shell32.dll")]
public static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
"@
}
[ScannerApp.Shell]::SHChangeNotify(0x08000000, 0, 0, 0)
