; PearUI installer (Inno Setup 6). Built by installer\build-installer.ps1 / the GitHub release workflow.
;   ISCC.exe /DAppVersion=1.0.0 /DSourceDir=..\dist\publish PearUI.iss

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef AppVersionNumeric
  ; The numeric part only (1.6.7 for 1.6.7-rc1): Windows file versions cannot carry a suffix.
  #define AppVersionNumeric AppVersion
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\publish"
#endif

#ifndef Publisher
  #define Publisher "Guru Swarupa"
#endif
#ifndef DisplayName
  #define DisplayName "PearUI"
#endif

[Setup]
AppId={{7B1F6D2E-4C1A-4E7B-9A63-5E0C2D4F8A11}
AppName={#DisplayName}
AppVersion={#AppVersion}
AppVerName={#DisplayName} {#AppVersion}
AppPublisher={#Publisher}
VersionInfoVersion={#AppVersionNumeric}
VersionInfoCompany={#Publisher}
VersionInfoDescription=PearUI Setup
VersionInfoProductName=PearUI
; Per-user install: no administrator rights needed for PearUI itself.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\PearUI\app
DisableDirPage=yes
DisableProgramGroupPage=yes
DefaultGroupName=PearUI
UninstallDisplayName={#DisplayName}
UninstallDisplayIcon={app}\PearUI.exe
SetupIconFile=..\src\PearUI\PearUI.ico
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=PearUI-Setup-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
MinVersion=10.0.19041

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "startup";    Description: "Start PearUI as soon as I sign in (highest priority)"; GroupDescription: "Startup:"
Name: "terminal";   Description: "macOS-style Terminal: Windows Terminal with Command Prompt as the default, translucent look"; GroupDescription: "Terminal and Linux commands:"
Name: "linuxtools"; Description: "Linux commands in Command Prompt (ls, grep, cat, touch, sed, awk, ...) - installs Git for Windows if needed"; GroupDescription: "Terminal and Linux commands:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "configure.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\PearUI\PearUI.ico"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\PearUI"; Filename: "{app}\PearUI.exe"; WorkingDir: "{app}"; IconFilename: "{app}\PearUI.ico"; Comment: "macOS-style menu bar, Dock, search and Control Center"

[Run]
Filename: "powershell.exe"; \
  Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\configure.ps1"" -InstallDir ""{app}""{code:ConfigureArgs}"; \
  StatusMsg: "Setting up Terminal, Linux commands and start-up..."; Flags: runhidden waituntilterminated
; An automatic update (PearUI itself starts the installer with /restart=1) brings PearUI back up when it is done.
Filename: "{app}\PearUI.exe"; Flags: nowait; Check: RestartAfterUpdate
Filename: "{app}\PearUI.exe"; Description: "Start PearUI now"; Flags: nowait postinstall skipifsilent

; The Claude Duet widget keeps its own sign-in there.
[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\PearUI\duet"

[UninstallRun]
Filename: "powershell.exe"; \
  Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\configure.ps1"" -InstallDir ""{app}"" -Uninstall"; \
  RunOnceId: "PearUIConfigureUninstall"; Flags: runhidden waituntilterminated

[Code]
function RestartAfterUpdate: Boolean;
begin
  Result := ExpandConstant('{param:restart|0}') = '1';
end;

function ConfigureArgs(Param: String): String;
begin
  Result := '';
  if not WizardIsTaskSelected('startup')    then Result := Result + ' -NoAutoStart';
  if not WizardIsTaskSelected('terminal')   then Result := Result + ' -SkipTerminal';
  if not WizardIsTaskSelected('linuxtools') then Result := Result + ' -SkipLinuxTools';
end;

// Windows does not let anyone open a program for writing while it runs. Nothing is written here.
function IsRunning(FileName: String): Boolean;
var
  F: TFileStream;
begin
  Result := False;
  try
    F := TFileStream.Create(FileName, 18);   // fmOpenReadWrite or fmShareExclusive
    F.Free;
  except
    Result := True;
  end;
end;

// Upgrading: stop the running PearUI so its files can be replaced (this also gives the taskbar back).
// It puts windows and the taskbar back first, so wait until it has really ended. A text returned here stops Setup before any file is changed.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  App: String;
  ResultCode, Waited: Integer;
begin
  Result := '';
  App := ExpandConstant('{app}\PearUI.exe');
  if not FileExists(App) then Exit;
  Exec(App, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Waited := 0;
  while IsRunning(App) and (Waited < 30000) do
  begin
    Sleep(250);
    Waited := Waited + 250;
  end;
  if IsRunning(App) then
  begin
    Log('PearUI.exe was still in use after 30 seconds.');
    Result := 'PearUI is still running, so nothing was changed. Quit it from its icon in the notification area (or end PearUI in Task Manager), then run this again.';
    // An automatic update: should the old copy still end, start it again, as [Run] will not. --restarted waits for the old one.
    if RestartAfterUpdate then Exec(App, '--restarted', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
  end;
end;
