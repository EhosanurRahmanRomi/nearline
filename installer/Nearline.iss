#ifndef PublishDir
  #define PublishDir "..\publish"
#endif
#define ProductVersion "1.7.0"

[Setup]
AppId={{6EBA1C38-984D-448C-A6AB-CA3387650686}
AppName=Nearline
AppVersion={#ProductVersion}
AppPublisher=Nearline
DefaultDirName={localappdata}\Programs\Nearline
DefaultGroupName=Nearline
UninstallDisplayIcon={app}\Nearline.exe
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
MinVersion=10.0.19041
DisableProgramGroupPage=yes
DisableWelcomePage=no
SetupIconFile=..\Nearline.Desktop\Nearline.ico
OutputBaseFilename=Nearline-Setup-x64
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#ProductVersion}
VersionInfoDescription=Nearline Setup

[Tasks]
Name: "explorerdrive"; Description: "Enable a read-only drive in File Explorer (signed Dokan driver, requires administrator approval)"; Check: NeedsDokan
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}\Licenses"; DestName: "Nearline-MIT.txt"; Flags: ignoreversion
Source: "Licenses\*"; DestDir: "{app}\Licenses"; Flags: ignoreversion
Source: "Extras\Dokan_x64.msi"; DestDir: "{app}\Extras"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Nearline"; Filename: "{app}\Nearline.exe"
Name: "{userdesktop}\Nearline"; Filename: "{app}\Nearline.exe"; Tasks: desktopicon

[Run]
Filename: "{sys}\msiexec.exe"; Parameters: "/i ""{app}\Extras\Dokan_x64.msi"" /passive /norestart"; Verb: "runas"; Flags: shellexec waituntilterminated skipifsilent; Tasks: explorerdrive; Check: DriverVerified; StatusMsg: "Enabling File Explorer support…"
Filename: "{app}\Nearline.exe"; Description: "Launch Nearline"; Flags: nowait postinstall skipifsilent

[Code]
function NeedsDokan: Boolean;
begin
  Result := not FileExists(ExpandConstant('{sys}\dokan2.dll'));
end;

function DriverVerified: Boolean;
begin
  Result := NeedsDokan and (CompareText(GetSHA256OfFile(ExpandConstant('{app}\Extras\Dokan_x64.msi')),
    '69FF8CB37BFEC3A75921C85FFD1C6370B50A9EC4ECEF2CF3A009D488DCBF5465') = 0);
end;
