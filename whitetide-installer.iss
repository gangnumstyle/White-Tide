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
; refresh Explorer after registering White Tide as a browser
ChangesAssociations=yes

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

[Registry]
; Register White Tide with Windows as a web browser so it is listed in
; Settings > Apps > Default apps. Windows does not let an installer make itself
; the default; the user picks it there (see the [Run] checkbox below).
; HKA = HKCU for a per-user install, HKLM if run as admin.
Root: HKA; Subkey: "Software\Classes\WhiteTideHTML"; ValueType: string; ValueName: ""; ValueData: "White Tide HTML Document"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\WhiteTideHTML\Application"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"
Root: HKA; Subkey: "Software\Classes\WhiteTideHTML\Application"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Classes\WhiteTideHTML\Application"; ValueType: string; ValueName: "ApplicationCompany"; ValueData: "{#MyAppPublisher}"
Root: HKA; Subkey: "Software\Classes\WhiteTideHTML\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Classes\WhiteTideHTML\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide"; ValueType: string; ValueName: ""; ValueData: "{#MyAppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"""
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "White Tide web browser"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: "{app}\{#MyAppExeName},0"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities\StartMenu"; ValueType: string; ValueName: "StartMenuInternet"; ValueData: "WhiteTide"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities\URLAssociations"; ValueType: string; ValueName: "http"; ValueData: "WhiteTideHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities\URLAssociations"; ValueType: string; ValueName: "https"; ValueData: "WhiteTideHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities\FileAssociations"; ValueType: string; ValueName: ".htm"; ValueData: "WhiteTideHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities\FileAssociations"; ValueType: string; ValueName: ".html"; ValueData: "WhiteTideHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities\FileAssociations"; ValueType: string; ValueName: ".shtml"; ValueData: "WhiteTideHTML"
Root: HKA; Subkey: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities\FileAssociations"; ValueType: string; ValueName: ".xhtml"; ValueData: "WhiteTideHTML"

Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: "Software\Clients\StartMenuInternet\WhiteTide\Capabilities"; Flags: uninsdeletevalue

[Run]
Filename: "{tmp}\MicrosoftEdgeWebView2Setup.exe"; Parameters: "/silent /install"; StatusMsg: "Installing Microsoft Edge WebView2 Runtime (required)..."; Check: NeedsWebView2; Flags: waituntilterminated
; Finish-page checkbox: opens Settings on White Tide's Default apps page, where
; the user clicks "Set default". Only shown when White Tide isn't already the default.
Filename: "ms-settings:defaultapps?registeredAppUser=White%20Tide"; Description: "Make {#MyAppName} my default browser"; Flags: shellexec nowait postinstall skipifsilent; Check: NotDefaultBrowser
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

function NotDefaultBrowser(): Boolean;
var
  Key, ProgId: string;
begin
  // Newer Windows 11 builds keep the choice in UserChoiceLatest\ProgId; older ones in UserChoice.
  Key := 'Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\';
  if not RegQueryStringValue(HKCU, Key + 'UserChoiceLatest\ProgId', 'ProgId', ProgId) then
    if not RegQueryStringValue(HKCU, Key + 'UserChoiceLatest', 'ProgId', ProgId) then
      if not RegQueryStringValue(HKCU, Key + 'UserChoice', 'ProgId', ProgId) then
        ProgId := '';
  Result := ProgId <> 'WhiteTideHTML';
end;
