; JeffBox Inno Setup Installer Script
; Usage (outputs to %TEMP% by default; never writes publish/ or publish-sc/):
;   iscc installer\JeffBox.iss
;   iscc /DSourceDir="C:\path\to\release" /DOutputDir="C:\path\to\out" installer\JeffBox.iss

#ifndef MyAppVersion
  #define MyAppVersion "1.5.0"
#endif
#ifndef SourceDir
  #define SourceDir GetEnv("TEMP") + "\jeffbox-publish"
#endif
#ifndef OutputDir
  #define OutputDir GetEnv("TEMP") + "\jeffbox-publish"
#endif

[Setup]
AppId={{8F6E6D8C-4E1B-4C7A-9E6D-1A2B3C4D5E6F}
AppName=JeffBox
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoTextVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}.0
VersionInfoProductTextVersion={#MyAppVersion}
AppVerName=JeffBox {#MyAppVersion}
AppPublisher=Jeffrey56400
AppPublisherURL=https://github.com/Jeffrey56400/JeffBox
AppSupportURL=https://github.com/Jeffrey56400/JeffBox/issues
AppUpdatesURL=https://github.com/Jeffrey56400/JeffBox/releases
AppMutex=Local\JeffBox.SingleInstance
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={localappdata}\Programs\JeffBox
DefaultGroupName=JeffBox
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir={#OutputDir}
OutputBaseFilename=JeffBox-Setup-{#MyAppVersion}
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\JeffBox.exe
UninstallDisplayName=JeffBox
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0.17763
CloseApplications=yes
CloseApplicationsFilter=JeffBox.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Start JeffBox silently in system tray on Windows sign-in"; GroupDescription: "Startup options:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\JeffBox-SelfContainedFast.exe"; DestDir: "{app}"; DestName: "JeffBox.exe"; Flags: ignoreversion

[INI]
Filename: "{app}\JeffBox.installed"; Section: "JeffBox"; Key: "Channel"; String: "Offline"

[UninstallDelete]
Type: files; Name: "{app}\JeffBox.installed"

[Icons]
Name: "{group}\JeffBox"; Filename: "{app}\JeffBox.exe"
Name: "{group}\{cm:UninstallProgram,JeffBox}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\JeffBox"; Filename: "{app}\JeffBox.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "JeffBox"; ValueData: """{app}\JeffBox.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "JeffBox"; Flags: dontcreatekey deletevalue; Tasks: not autostart
Root: HKCU; Subkey: "Software\JeffBox\Setup"; ValueType: string; ValueName: "ApplyStartupFor"; ValueData: "{app}\JeffBox.exe"; Flags: uninsdeletevalue uninsdeletekeyifempty
; Native fallback cleanup if the application executable is missing.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "JeffBox"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\Applications\JeffBox.exe"; ValueType: none; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\JeffBox.Markdown"; ValueType: none; Flags: dontcreatekey uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\.md\OpenWithProgids"; ValueType: none; ValueName: "JeffBox.Markdown"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\.markdown\OpenWithProgids"; ValueType: none; ValueName: "JeffBox.Markdown"; Flags: dontcreatekey uninsdeletevalue

[Run]
Filename: "{app}\JeffBox.exe"; Description: "{cm:LaunchProgram,JeffBox}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\JeffBox.exe"; Parameters: "--quit"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "JeffBoxQuit"
Filename: "{app}\JeffBox.exe"; Parameters: "--unregister"; Flags: runhidden waituntilterminated skipifdoesntexist; RunOnceId: "JeffBoxUnregister"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ExistingExe: String;
  ResultCode: Integer;
begin
  Result := '';
  ExistingExe := ExpandConstant('{app}\JeffBox.exe');
  if FileExists(ExistingExe) and CheckForMutexes('Local\JeffBox.SingleInstance') then
  begin
    if (not Exec(ExistingExe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode)) or (ResultCode <> 0) then
      Result := 'JeffBox could not save and exit. Check your files, close JeffBox, and try again.';
  end;
end;

procedure CleanupExtensionDefaultProgId(const Ext: String);
var
  KeyPath, CurVal: String;
begin
  KeyPath := 'Software\Classes\' + Ext;
  if RegQueryStringValue(HKCU, KeyPath, '', CurVal) then
  begin
    if (CurVal = 'JeffBox.Markdown') or (CurVal = '') then
      RegDeleteValue(HKCU, KeyPath, '');
  end;
  RegDeleteValue(HKCU, KeyPath + '\OpenWithProgids', 'JeffBox.Markdown');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'JeffBox');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\Applications\JeffBox.exe');
    CleanupExtensionDefaultProgId('.md');
    CleanupExtensionDefaultProgId('.markdown');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\JeffBox.Markdown');
  end;
end;
