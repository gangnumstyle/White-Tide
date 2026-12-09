; Build with publish-update.ps1 -Installer (passes /DMyAppVersion=x.y.z)
#define MyAppName "White Tide"
#ifndef MyAppVersion
  #define MyAppVersion "1.1.0"
#endif
#define MyAppPublisher "White Tide"
#define MyAppExeName "WhiteTide.exe"
; the folder this script is in
#define Src RemoveBackslash(SourcePath)

[Setup]
AppId={{C8E8D9A2-9D6A-4F4D-A4E7-4D2D3A3A7F10}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/gangnumstyle/White-Tide
AppSupportURL=https://github.com/gangnumstyle/White-Tide/issues
AppUpdatesURL=https://github.com/gangnumstyle/White-Tide/releases
; Per-user install (%LOCALAPPDATA%\Programs\White Tide) so the in-app updater can
; replace its own files without an admin prompt.
DefaultDirName={autopf}\{#MyAppName}
PrivilegesRequired=lowest
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir={#Src}\installer
OutputBaseFilename=WhiteTide-Setup-{#MyAppVersion}
SetupIconFile={#Src}\whitetide.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; files from 1.0.0 that are no longer used
Type: files; Name: "{app}\start.html"
Type: files; Name: "{app}\background.png"
Type: files; Name: "{app}\icon.png"

[Files]
Source: "{#Src}\publish-sc\WhiteTide.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Src}\publish-sc\whitetide.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Src}\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "{#Src}\publish-sc\web\*"; DestDir: "{app}\web"; Flags: ignoreversion recursesubdirs createallsubdirs
; WebView2 runtime bootstrapper for PCs that don't have it
Source: "{#Src}\MicrosoftEdgeWebView2Setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsWebView2

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\whitetide.ico"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\whitetide.ico"; Tasks: desktopicon

[Run]
Filename: "{tmp}\MicrosoftEdgeWebView2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing Microsoft Edge WebView2 Runtime (required)..."; Check: NeedsWebView2; Flags: waituntilterminated
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
; after a silent update started from inside the browser, reopen it
Filename: "{app}\{#MyAppExeName}"; Flags: nowait; Check: WizardSilent

[Code]
function NeedsWebView2(): Boolean;
var
  Version: string;
begin
  Result := not (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
    or RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version)
    or RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', Version));
end;
