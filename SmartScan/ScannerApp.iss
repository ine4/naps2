#define Version "1.1.1"
#define Repo "https://github.com/ine4/naps2"
[Setup]
AppId=ine4.ScannerApp
AppName=ScannerApp
AppVersion={#Version}
AppPublisher=ine4
AppPublisherURL={#Repo}
AppSupportURL={#Repo}/blob/master/SmartScan/CLI.md
AppUpdatesURL={#Repo}/releases/latest
VersionInfoVersion={#Version}.0
VersionInfoDescription=ScannerApp desktop and SmartScan CLI
DefaultDirName={localappdata}\Programs\ScannerApp
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19041
UninstallDisplayIcon={app}\ScannerApp.exe
SetupIconFile=..\NAPS2.Lib\Icons\favicon.ico
OutputDir=dist
OutputBaseFilename=ScannerApp-Setup-x64
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
ChangesEnvironment=yes
ChangesAssociations=yes
DisableProgramGroupPage=yes
DisableDirPage=yes
CloseApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
Name: "path"; Description: "Add smartscan to my PATH"

[Files]
Source: "dist\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs; Excludes: "SmartScan\runtime\bin\*,__pycache__,*.pyc,*.pdb"

[Icons]
Name: "{userprograms}\ScannerApp"; Filename: "{app}\ScannerApp.exe"
Name: "{userdesktop}\ScannerApp"; Filename: "{app}\ScannerApp.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Classes\Applications\ScannerApp.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "ScannerApp"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Applications\ScannerApp.exe\shell\open\command"; ValueType: string; ValueData: """{app}\ScannerApp.exe"" ""%1"""
Root: HKCU; Subkey: "Software\Classes\ScannerApp.Document"; ValueType: string; ValueData: "ScannerApp document"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\ScannerApp.Document\Application"; ValueType: string; ValueName: "ApplicationName"; ValueData: "ScannerApp"
Root: HKCU; Subkey: "Software\Classes\ScannerApp.Document\DefaultIcon"; ValueType: string; ValueData: """{app}\ScannerApp.exe"",0"
Root: HKCU; Subkey: "Software\Classes\ScannerApp.Document\shell\open\command"; ValueType: string; ValueData: """{app}\ScannerApp.exe"" ""%1"""
Root: HKCU; Subkey: "Software\ScannerApp\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "ScannerApp"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\ScannerApp\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Review scans, recognize tables and export Markdown."
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "ScannerApp"; ValueData: "Software\ScannerApp\Capabilities"; Flags: uninsdeletevalue
#sub RegisterType
Root: HKCU; Subkey: "Software\Classes\Applications\ScannerApp.exe\SupportedTypes"; ValueType: string; ValueName: ".{#Ext}"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\.{#Ext}\OpenWithProgids"; ValueType: binary; ValueData: ""; ValueName: "ScannerApp.Document"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\ScannerApp\Capabilities\FileAssociations"; ValueType: string; ValueName: ".{#Ext}"; ValueData: "ScannerApp.Document"
#endsub
#define Ext ""
#expr Ext = "pdf", RegisterType
#expr Ext = "png", RegisterType
#expr Ext = "jpg", RegisterType
#expr Ext = "jpeg", RegisterType
#expr Ext = "tif", RegisterType
#expr Ext = "tiff", RegisterType
#expr Ext = "bmp", RegisterType
#expr Ext = "heic", RegisterType
#expr Ext = "heif", RegisterType
#expr Ext = "avif", RegisterType
#expr Ext = "jp2", RegisterType
#expr Ext = "jpx", RegisterType
#expr Ext = "webp", RegisterType
#expr Ext = "gif", RegisterType
#expr Ext = "jxl", RegisterType

[Run]
Filename: "{app}\ScannerApp.exe"; Description: "Open ScannerApp"; Flags: nowait postinstall skipifsilent

[Code]
procedure UpdatePath(Add: Boolean);
var
  Path, Item, Target, NewPath: String;
  Sep: Integer;
  Found: Boolean;
begin
  Target := ExpandConstant('{app}');
  Found := False;
  NewPath := '';
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Path) then Path := '';
  while Path <> '' do begin
    Sep := Pos(';', Path);
    if Sep = 0 then Sep := Length(Path) + 1;
    Item := Copy(Path, 1, Sep - 1);
    Delete(Path, 1, Sep);
    if CompareText(Item, Target) = 0 then Found := True
    else begin
      if NewPath <> '' then NewPath := NewPath + ';';
      NewPath := NewPath + Item;
    end;
  end;
  if Add = Found then exit;
  if Add then begin
    if NewPath <> '' then NewPath := NewPath + ';';
    NewPath := NewPath + Target;
  end;
  if not RegWriteExpandStringValue(HKCU, 'Environment', 'Path', NewPath) then
    RaiseException('Could not update your user PATH.');
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if Step = ssPostInstall then UpdatePath(WizardIsTaskSelected('path'));
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then UpdatePath(False);
end;
