; JeffBox Inno Setup Installer Script
; Usage (outputs to %TEMP% by default; never writes publish/ or publish-sc/):
;   iscc installer\JeffBox.iss
;   iscc /DSourceDir="C:\path\to\fd" /DOutputDir="C:\path\to\out" installer\JeffBox.iss

#ifndef MyAppVersion
  #define MyAppVersion "1.1.0"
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
AppVerName=JeffBox {#MyAppVersion}
AppPublisher=Jeffrey56400
AppPublisherURL=https://github.com/Jeffrey56400/JeffBox
AppSupportURL=https://github.com/Jeffrey56400/JeffBox/issues
AppUpdatesURL=https://github.com/Jeffrey56400/JeffBox/releases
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
Source: "{#SourceDir}\JeffBox.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\JeffBox"; Filename: "{app}\JeffBox.exe"
Name: "{group}\{cm:UninstallProgram,JeffBox}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\JeffBox"; Filename: "{app}\JeffBox.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "JeffBox"; ValueData: """{app}\JeffBox.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\JeffBox.exe"; Description: "{cm:LaunchProgram,JeffBox}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\JeffBox.exe"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "JeffBoxUnregister"

[Code]
function HasDotNet9DesktopInReg(const RootKey: Integer): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey,
    'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos('9.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function HasDotNet9DesktopInDir(const BaseDir: String): Boolean;
var
  FindRec: TFindRec;
  SearchPath: String;
begin
  Result := False;
  if BaseDir = '' then
    Exit;
  SearchPath := AddBackslash(BaseDir) + 'shared\Microsoft.WindowsDesktop.App\9.*';
  if FindFirst(SearchPath, FindRec) then
  begin
    try
      Result := True;
    finally
      FindClose(FindRec);
    end;
  end;
end;

function IsDotNet9DesktopInstalled(): Boolean;
var
  Dir: String;
begin
  Result := HasDotNet9DesktopInReg(HKLM32);
  if (not Result) and IsWin64 then
    Result := HasDotNet9DesktopInReg(HKLM64);
  if not Result then
    Result := HasDotNet9DesktopInDir(GetEnv('DOTNET_ROOT'));
  if not Result then
  begin
    Dir := GetEnv('ProgramW6432');
    if Dir <> '' then
      Result := HasDotNet9DesktopInDir(AddBackslash(Dir) + 'dotnet');
  end;
  if not Result then
  begin
    Dir := GetEnv('ProgramFiles');
    if Dir <> '' then
      Result := HasDotNet9DesktopInDir(AddBackslash(Dir) + 'dotnet');
  end;
end;

function InitializeSetup(): Boolean;
var
  ErrCode: Integer;
begin
  Result := True;
  if (not IsDotNet9DesktopInstalled()) and (not WizardSilent()) then
  begin
    if SuppressibleMsgBox(
      'JeffBox (Framework-Dependent) requires .NET 9 Desktop Runtime (x64), which was not detected on this PC.' + #13#10 + #13#10 +
      'Would you like to open the official Microsoft .NET 9 download page in your browser?' + #13#10 +
      '(You can still continue installing JeffBox now.)',
      mbConfirmation, MB_YESNO, IDNO) = IDYES then
    begin
      ShellExec('open', 'https://dotnet.microsoft.com/en-us/download/dotnet/9.0', '', '', SW_SHOWNORMAL, ewNoWait, ErrCode);
    end;
  end;
end;
