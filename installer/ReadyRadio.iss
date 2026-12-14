; Inno Setup script for Ready Radio (called Ready Internet Radio and Music Player before 1.1.0).
; Built by tools\publish.ps1, which passes the version:  ISCC.exe /DAppVersion=1.2.3 installer\ReadyRadio.iss
;
; Installs per user (no administrator prompt) into %LOCALAPPDATA%\Programs\Ready Radio. An update keeps the folder the
; app is already in, even one named for its old name.
; The app includes .NET, so nothing else needs installing. Stations, settings and covers live in
; %APPDATA%\InternetRadio and %LOCALAPPDATA%\InternetRadio, and recordings in Music\Internet Radio Recordings;
; installing, updating and uninstalling never touch them.
;
; Updates: the app downloads this installer from the newest GitHub release and runs it with /UPDATE=auto (nothing
; shown; the app comes back without taking the focus: /TRAY=1 in the notification area, /MINIMIZED=1 minimized,
; /RELAUNCH=autostart as Windows starts it), /UPDATE=click (its progress shown; the app comes back on Settings' Updates
; card, /RESUME=1 still playing) or /UPDATE=exit (nothing shown, as the app exits; it isn't started again), and
; /UPDATEPID=<its process ID>: the installer waits for that process to end before it puts anything in. The app is
; started again whether or not the update went in, and it tells by its own version.
; Versions before 1.6.0 run it with /VERYSILENT /SUPPRESSMSGBOXES /NORESTART and no /UPDATE, adding /RELAUNCH=autostart
; when the app should start again afterwards; that still works.
;
; /DTestBuild makes an installer for testing updates without touching a real install: another name, ID and folder, no
; Start with Windows entry, nothing that stops other copies, and the app is only started for a test copy (one with its
; own data folder: READYRADIO_DATA set). /DTestFail (with /DTestBuild) makes one that stops before installing.

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
; /DSourceDir=<folder> takes the app's files from elsewhere than dist\ReadyRadio
#ifndef SourceDir
  #define SourceDir "..\dist\ReadyRadio"
#endif
#define AppExe "ReadyRadio.exe"
#define OldName "Ready Internet Radio and Music Player"
#define RepoUrl "https://github.com/seenixh/ReadyRadio"
#ifdef TestBuild
  #define AppId "{{4C2B7E91-0D5A-4F3E-9A61-B8E3C7D2F105}"
  #define AppName "Ready Radio Test"
#else
  #define AppId "{{EB103815-52FA-4E50-B5C8-03A323F0F548}"
  #define AppName "Ready Radio"
#endif

[Setup]
AppId={#AppId}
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
#ifdef TestBuild
OutputBaseFilename=ReadyRadio-Setup-{#AppVersion}-TEST
#else
OutputBaseFilename=ReadyRadio-Setup-{#AppVersion}
#endif
SetupIconFile=..\src\InternetRadio\Assets\radio.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
#ifdef TestBuild
Compression=lzma2/fast
#else
Compression=lzma2/max
#endif
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 version 1809 or later, as the app requires
MinVersion=10.0.17763
; Close a running copy before replacing it (an update waits for the app that started it to close first)
CloseApplications=force
RestartApplications=no
VersionInfoVersion={#AppVersion}
; The app's updater checks this name (a test installer has it too)
VersionInfoProductName=Ready Radio
VersionInfoCompany=seenixh
VersionInfoDescription={#AppName} Setup

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; The audio engine's plugins and the visualizer's files are replaced whole, so none from an older version linger
Type: filesandordirs; Name: "{app}\libvlc"
Type: filesandordirs; Name: "{app}\visualizer"
#ifndef TestBuild
; The program and shortcuts from before the app was renamed
Type: files; Name: "{app}\ReadyInternetRadioAndMusicPlayer.*"
Type: files; Name: "{autoprograms}\{#OldName}.lnk"
Type: files; Name: "{autodesktop}\{#OldName}.lnk"
#endif

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

#ifndef TestBuild
[Registry]
; The app adds its own "Start with Windows" entry when you turn that on in Settings. Remove it on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "InternetRadio"; Flags: uninsdeletevalue dontcreatekey
; If it's on but points at a program that's gone (the old name's), point it at this one
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "InternetRadio"; ValueData: """{app}\{#AppExe}"" --autostart"; Flags: dontcreatekey; Check: StartupIsStale
#endif

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent; Check: MayStartApp
; A silent update from a version before 1.6.0, started as Windows started the app: the app starts again once it's in.
; (An update with /UPDATE starts the app in DeinitializeSetup instead.)
Filename: "{app}\{#AppExe}"; Parameters: "{code:RelaunchArgs}"; Flags: nowait; Check: Relaunching

#ifndef TestBuild
[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#AppExe}"; Flags: runhidden; RunOnceId: "StopReadyInternetRadio"
#endif

[Code]
var
  UpdateMode: String;  // /UPDATE=auto, click or exit: run by the app's own update (see the top)

function InitializeSetup(): Boolean;
begin
  UpdateMode := Lowercase(ExpandConstant('{param:UPDATE|}'));
  Result := True;
end;

// A test installer starts the app only for a test copy (one with its own data folder)
function MayStartApp: Boolean;
begin
#ifdef TestBuild
  Result := GetEnv('READYRADIO_DATA') <> '';
#else
  Result := True;
#endif
end;

// Started with /RELAUNCH=... by a version before 1.6.0 (no /UPDATE): start the app again afterwards
function Relaunching: Boolean;
begin
  Result := (UpdateMode = '') and (ExpandConstant('{param:relaunch|}') <> '') and MayStartApp;
end;

// An update: the app comes back when the installer is done, whether or not the update went in (it tells by its
// version), unless it was exiting
procedure DeinitializeSetup;
var
  Args: String;
  Code, Show: Integer;
begin
  Show := SW_SHOWNORMAL;
  if UpdateMode = 'auto' then
  begin
    Show := 4;  // SW_SHOWNOACTIVATE
    Args := '--updated --silent';
    if CompareText(ExpandConstant('{param:relaunch|}'), 'autostart') = 0 then Args := Args + ' --autostart';
    if ExpandConstant('{param:TRAY|0}') = '1' then Args := Args + ' --tray'
    else if ExpandConstant('{param:MINIMIZED|0}') = '1' then Args := Args + ' --minimized';
  end
  else if UpdateMode = 'click' then
  begin
    Args := '--updated --settings';
    if ExpandConstant('{param:RESUME|0}') = '1' then Args := Args + ' --resume';
  end
  else exit;
  if not MayStartApp then exit;
  try
    Exec(ExpandConstant('{app}\{#AppExe}'), Args, ExpandConstant('{app}'), Show, ewNoWait, Code);
  except
  end;
end;

function OpenProcess(dwDesiredAccess: Longword; bInheritHandle: Bool; dwProcessId: Longword): Longword;
external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(hHandle: Longword; dwMilliseconds: Longword): Longword;
external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(hObject: Longword): Bool;
external 'CloseHandle@kernel32.dll stdcall';

// An update: the app that started it exits right away; wait up to 30 seconds for it to be gone
procedure WaitForUpdatingCopy;
var
  Pid, H: Longword;
begin
  Pid := StrToIntDef(ExpandConstant('{param:UPDATEPID|0}'), 0);
  if Pid = 0 then exit;
  H := OpenProcess($00100000, False, Pid);  // SYNCHRONIZE
  if H = 0 then exit;                       // gone already
  WaitForSingleObject(H, 30000);
  CloseHandle(H);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if UpdateMode <> '' then WaitForUpdatingCopy;
#if defined(TestBuild) && defined(TestFail)
  // /DTestFail (test installers only): stops here, as an update that can't go in would
  Result := 'This test installer stops on purpose.';
#endif
end;

// /RELAUNCH=autostart starts it as Windows does (quietly in the notification area, if that's set)
function RelaunchArgs(Param: String): String;
begin
  if CompareText(ExpandConstant('{param:relaunch|}'), 'autostart') = 0 then Result := '--autostart' else Result := '';
end;

#ifndef TestBuild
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
#endif
