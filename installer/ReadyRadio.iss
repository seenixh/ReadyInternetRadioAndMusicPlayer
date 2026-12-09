; Inno Setup script for Ready Radio (called Ready Internet Radio and Music Player before 1.1.0).
; Built by tools\publish.ps1, which passes the version:  ISCC.exe /DAppVersion=1.2.3 installer\ReadyRadio.iss
;
; Installs per user (no administrator prompt) into %LOCALAPPDATA%\Programs\Ready Radio. An update keeps the folder the
; app is already in, even one named for its old name.
; The app updates itself: it downloads this installer from the newest GitHub release and runs it with
; /VERYSILENT /SUPPRESSMSGBOXES /NORESTART, adding /RELAUNCH=autostart when it should start again afterwards.
; The app includes .NET, so nothing else needs installing. Stations, settings and covers live in
; %APPDATA%\InternetRadio and %LOCALAPPDATA%\InternetRadio, and recordings in Music\Internet Radio Recordings;
; installing, updating and uninstalling never touch them.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define AppName "Ready Radio"
#define AppExe "ReadyRadio.exe"
#define OldName "Ready Internet Radio and Music Player"
#define RepoUrl "https://github.com/seenixh/ReadyRadio"

[Setup]
AppId={{EB103815-52FA-4E50-B5C8-03A323F0F548}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=seenixh
AppPublisherURL={#RepoUrl}
AppSupportURL={#RepoUrl}/issues
AppUpdatesURL={#RepoUrl}/releases
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=ReadyRadio-Setup-{#AppVersion}
SetupIconFile=..\src\InternetRadio\Assets\radio.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 version 1809 or later, as the app requires
MinVersion=10.0.17763
; Close a running copy before replacing it
CloseApplications=force
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoCompany=seenixh
VersionInfoDescription={#AppName} Setup

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; The audio engine's plugins and the visualizer's files are replaced whole, so none from an older version linger
Type: filesandordirs; Name: "{app}\libvlc"
Type: filesandordirs; Name: "{app}\visualizer"
; The program and shortcuts from before the app was renamed
Type: files; Name: "{app}\ReadyInternetRadioAndMusicPlayer.*"
Type: files; Name: "{autoprograms}\{#OldName}.lnk"
Type: files; Name: "{autodesktop}\{#OldName}.lnk"

[Files]
Source: "..\dist\ReadyRadio\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The app adds its own "Start with Windows" entry when you turn that on in Settings. Remove it on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "InternetRadio"; Flags: uninsdeletevalue dontcreatekey
; If it's on but points at a program that's gone (the old name's), point it at this one
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "InternetRadio"; ValueData: """{app}\{#AppExe}"" --autostart"; Flags: dontcreatekey; Check: StartupIsStale

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; A silent update the app started as Windows started it: the app starts again once the update is in
Filename: "{app}\{#AppExe}"; Parameters: "{code:RelaunchArgs}"; Flags: nowait; Check: Relaunching

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#AppExe}"; Flags: runhidden; RunOnceId: "StopReadyInternetRadio"

[Code]
// Started with /RELAUNCH=... (by the app's silent update): start the app again afterwards
function Relaunching: Boolean;
begin
  Result := ExpandConstant('{param:relaunch|}') <> '';
end;

// /RELAUNCH=autostart starts it as Windows does (quietly in the notification area, if that's set)
function RelaunchArgs(Param: String): String;
begin
  if CompareText(ExpandConstant('{param:relaunch|}'), 'autostart') = 0 then Result := '--autostart' else Result := '';
end;

// "Start with Windows" is on, but the program it starts is gone
function StartupIsStale: Boolean;
var
  Command, Path: String;
  Quote: Integer;
begin
  Result := False;
  if not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'InternetRadio', Command) then Exit;
  Path := Command;
  if Copy(Path, 1, 1) = '"' then
  begin
    Delete(Path, 1, 1);
    Quote := Pos('"', Path);
    if Quote > 0 then Path := Copy(Path, 1, Quote - 1);
  end;
  Result := not FileExists(Path);
end;
