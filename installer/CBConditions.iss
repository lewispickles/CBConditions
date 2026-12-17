; Inno Setup 6 script for CB Conditions.
; Built by build.ps1, which passes /DMyAppVersion=x.y.z

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#define MyAppName "CB Conditions"
#define MyAppExe "CBConditions.exe"

[Setup]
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
DefaultDirName={localappdata}\Programs\CBConditions
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
OutputDir=..\dist
OutputBaseFilename=CBConditions-Setup-{#MyAppVersion}
SetupIconFile=..\src\CBConditions\Assets\app.ico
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
Name: "autostart"; Description: "Start CB Conditions when Windows starts"; GroupDescription: "Options:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Options:"; Flags: unchecked

[Files]
Source: "..\publish\{#MyAppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Registry]
; Skipped during auto-updates so a user who turned autostart off in the widget keeps it off.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "CBConditions"; \
  ValueData: """{app}\{#MyAppExe}"""; Flags: uninsdeletevalue; Tasks: autostart; Check: not IsUpdate

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "Launch CB Conditions"; Flags: nowait postinstall skipifsilent
; After a silent self-update, start the widget again.
Filename: "{app}\{#MyAppExe}"; Flags: nowait; Check: IsUpdate

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyAppExe}"; Flags: runhidden; RunOnceId: "StopWidget"

[UninstallDelete]
Type: filesandordirs; Name: "{userappdata}\CBConditions"

[Code]
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;

function InitializeSetup: Boolean;
var
  i: Integer;
begin
  // When launched by the widget's updater, give it a moment to exit.
  if IsUpdate then
  begin
    i := 0;
    while CheckForMutexes('CBConditionsWidgetMutex') and (i < 40) do
    begin
      Sleep(250);
      i := i + 1;
    end;
  end;
  Result := True;
end;
