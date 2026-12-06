; Inno Setup script for Ready Internet Radio and Music Player.
; Built by tools\publish.ps1, which passes the version:  ISCC.exe /DAppVersion=1.2.3 installer\ReadyInternetRadioAndMusicPlayer.iss
;
; Installs per user (no administrator prompt) into %LOCALAPPDATA%\Programs\Ready Internet Radio and Music Player.
; The app includes .NET, so nothing else needs installing. Stations, settings and covers live in
; %APPDATA%\InternetRadio and %LOCALAPPDATA%\InternetRadio, and recordings in Music\Internet Radio Recordings;
; installing, updating and uninstalling never touch them.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define AppName "Ready Internet Radio and Music Player"
#define AppExe "ReadyInternetRadioAndMusicPlayer.exe"
#define RepoUrl "https://github.com/seenixh/ReadyInternetRadioAndMusicPlayer"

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
OutputBaseFilename=ReadyInternetRadioAndMusicPlayer-Setup-{#AppVersion}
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

[Files]
Source: "..\dist\ReadyInternetRadioAndMusicPlayer\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; The app adds its own "Start with Windows" entry when you turn that on in Settings. Remove it on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "InternetRadio"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#AppExe}"; Flags: runhidden; RunOnceId: "StopReadyInternetRadio"
