; Inno Setup 6 script for Widget Master (formerly CB Conditions).
; Built by build.ps1, which passes /DMyAppVersion=x.y.z

#ifndef MyAppVersion
  #define MyAppVersion "2.0.0"
#endif
#define MyAppName "Widget Master"
#define MyAppExe "WidgetMaster.exe"

[Setup]
; Same AppId as CB Conditions, so installing this upgrades it in place (one entry in Apps & features).
AppId={{8C5E2B7A-3F1D-4A6E-9B2C-1D7E4F5A6B3C}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher=lewispickles
AppPublisherURL=https://github.com/lewispickles/CBConditions
AppSupportURL=https://github.com/lewispickles/CBConditions/issues
AppUpdatesURL=https://github.com/lewispickles/CBConditions/releases
; Per-user install: no admin prompt, and the widget can update itself silently.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\WidgetMaster
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
OutputDir=..\dist
OutputBaseFilename=WidgetMaster-Setup-{#MyAppVersion}
SetupIconFile=..\src\WidgetMaster\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=force
RestartApplications=no

[Tasks]
Name: "autostart"; Description: "Start Widget Master when Windows starts"; GroupDescription: "Options:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Options:"; Flags: unchecked

[InstallDelete]
; Leftovers from CB Conditions (v1)
Type: filesandordirs; Name: "{localappdata}\Programs\CBConditions"
Type: files; Name: "{autoprograms}\CB Conditions.lnk"
Type: files; Name: "{autodesktop}\CB Conditions.lnk"

[Files]
Source: "..\publish\{#MyAppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; AppUserModelID: "lewispickles.WidgetMaster"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Registry]
; Skipped during auto-updates so a user who turned autostart off keeps it off.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "WidgetMaster"; \
  ValueData: """{app}\{#MyAppExe}"""; Flags: uninsdeletevalue; Tasks: autostart; Check: not IsUpdate
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "CBConditions"; Flags: deletevalue

; Written by the app for its Windows notifications.
Root: HKCU; Subkey: "Software\Classes\AppUserModelId\lewispickles.WidgetMaster"; ValueType: none; Flags: dontcreatekey uninsdeletekey

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "Launch Widget Master"; Flags: nowait postinstall skipifsilent
; After a silent self-update, start the widget again.
Filename: "{app}\{#MyAppExe}"; Flags: nowait; Check: IsUpdate

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyAppExe}"; Flags: runhidden; RunOnceId: "StopWidget"

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\WidgetMaster"
Type: filesandordirs; Name: "{localappdata}\WidgetMaster"
Type: filesandordirs; Name: "{userappdata}\CBConditions"

[Code]
var
  HadLegacyAutostart: Boolean;

function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;

procedure WaitForMutex(const Name: String);
var
  i: Integer;
begin
  i := 0;
  while CheckForMutexes(Name) and (i < 40) do
  begin
    Sleep(250);
    i := i + 1;
  end;
end;

function InitializeSetup: Boolean;
var
  Code: Integer;
begin
  // v1 used a different name for its autostart entry: carry the user's choice over.
  HadLegacyAutostart := RegValueExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'CBConditions');

  // When launched by the widget's updater, give it a moment to exit.
  if IsUpdate then
  begin
    WaitForMutex('CBConditionsWidgetMutex');
    WaitForMutex('WidgetMasterMutex');
  end;

  // An old CB Conditions widget can't be closed by Restart Manager (different exe): stop it.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM CBConditions.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and IsUpdate and HadLegacyAutostart then
    RegWriteStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'WidgetMaster',
      '"' + ExpandConstant('{app}\{#MyAppExe}') + '"');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  HelperDir: String;
begin
  // The optional CPU temperature helper lives in Program Files and runs from a scheduled task:
  // removing it needs admin, so ask only if it's actually installed.
  if CurUninstallStep = usUninstall then
  begin
    HelperDir := ExpandConstant('{commonpf64}\WidgetMaster');
    if FileExists(HelperDir + '\WidgetMasterSensors.exe') then
      ShellExec('runas', ExpandConstant('{cmd}'),
        '/c schtasks /Delete /TN "WidgetMaster Sensors" /F & taskkill /F /IM WidgetMasterSensors.exe & timeout /t 2 /nobreak >nul & rmdir /s /q "' + HelperDir + '"',
        '', SW_HIDE, ewWaitUntilTerminated, Code);
  end;
end;
