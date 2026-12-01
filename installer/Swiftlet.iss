; Swiftlet Inno Setup script (per-user install, no elevation).
;
; Build from the repository root after publishing the application:
;   dotnet publish src/Swiftlet.Desktop -c Release -r win-x64 --self-contained -o artifacts/installer-input
;   ISCC.exe /DAppVersion=1.2.3 installer\Swiftlet.iss
; The result is artifacts\installer\Swiftlet-Setup-v1.2.3.exe. The application's updater looks for
; that file name, and for the uninstaller (unins000.exe) beside the application.

; The defaults allow compiling locally without arguments.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#ifndef SourceDir
  #define SourceDir "..\artifacts\installer-input"
#endif

; Must match InstallerMutex.Name in src/Swiftlet.Desktop/Hosting.
#define AppMutexName "Swiftlet-Running-5D0E3B7A-2C64-4E0B-9C1F-8A6D7B3E4F21"
#define AppExeName "Swiftlet.exe"

[Setup]
; Never change the AppId: it is how an update finds the installation it replaces.
AppId={{C4A1F6D2-7B93-4E58-A0D6-3F2B9E815C74}
AppName=Swiftlet
AppVersion={#AppVersion}
AppPublisher=Swiftlet
AppPublisherURL=https://github.com/coldhighsun/Swiftlet
PrivilegesRequired=lowest
; With the lowest privileges {autopf} is %LocalAppData%\Programs. The mail data is kept elsewhere
; (%LocalAppData%\Swiftlet) and is neither touched by an update nor removed by uninstalling.
DefaultDirName={autopf}\Swiftlet
DisableProgramGroupPage=yes
OutputDir=..\artifacts\installer
OutputBaseFilename=Swiftlet-Setup-v{#AppVersion}
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex={#AppMutexName}
; A running Swiftlet is closed by the [Code] section below after the user is asked, so the Restart Manager is
; switched off (the application did not react to it). AppMutex stays as the last safety net.
CloseApplications=no
RestartApplications=no
SetupIconFile=..\src\Swiftlet.Desktop\Assets\swiftlet.ico
UninstallDisplayIcon={app}\{#AppExeName}
LicenseFile=..\LICENSE
WizardStyle=modern dynamic

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; The program was called Swiftlet.Desktop up to 0.1.0-alpha.1; an update would leave those files behind.
Type: files; Name: "{app}\Swiftlet.Desktop.exe"
Type: files; Name: "{app}\Swiftlet.Desktop.dll"
Type: files; Name: "{app}\Swiftlet.Desktop.deps.json"
Type: files; Name: "{app}\Swiftlet.Desktop.runtimeconfig.json"
Type: files; Name: "{app}\zh-Hans\Swiftlet.Desktop.resources.dll"
; Native symbol files that earlier packages shipped.
Type: files; Name: "{app}\libHarfBuzzSharp.pdb"
Type: files; Name: "{app}\libSkiaSharp.pdb"
; ImageMagick, which up to 0.1.0-alpha.1 decoded images.
Type: files; Name: "{app}\Magick.NET*.dll"
Type: files; Name: "{app}\Magick.Native*.dll"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Swiftlet"; Filename: "{app}\{#AppExeName}"
Name: "{autodesktop}\Swiftlet"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
; The application writes these when the user lets it start at sign-in (WindowsAutoStart); setup creates nothing,
; and uninstalling removes them.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Swiftlet"; Flags: dontcreatekey uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueType: none; ValueName: "Swiftlet"; Flags: dontcreatekey uninsdeletevalue

[Run]
; No "skipifsilent": a silent run is the application updating itself, and it must start again.
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,Swiftlet}"; Flags: nowait postinstall

[CustomMessages]
english.CloseRunningPrompt=Swiftlet is running. Setup has to close it before it can continue.%n%nUnsent message windows will be lost. Close Swiftlet now?
english.CloseRunningFailed=Swiftlet could not be closed. Please quit it yourself and run Setup again.
chinesesimplified.CloseRunningPrompt=Swiftlet 正在运行。安装程序需要先关闭它才能继续。%n%n尚未发送的写信窗口内容会丢失。现在关闭 Swiftlet 吗？
chinesesimplified.CloseRunningFailed=无法关闭 Swiftlet。请手动退出后重新运行安装程序。

[Code]
const
  // The key Setup wrote for an earlier installation: the AppId above plus "_is1".
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{C4A1F6D2-7B93-4E58-A0D6-3F2B9E815C74}_is1';
  // A silent run is started by the application just before it quits, so it is given a short time to do so.
  SilentExitTimeoutMs = 10000;
  // How long the application may take to end after it was asked to quit, and after it was terminated.
  QuitTimeoutMs = 8000;
  KillTimeoutMs = 5000;
  PollIntervalMs = 250;

// Whether the application runs: it holds the mutex for as long as it lives.
function IsAppRunning(): Boolean;
begin
  Result := CheckForMutexes('{#AppMutexName}');
end;

// Waits until the application has ended; False when it still runs after the timeout.
function WaitForExit(TimeoutMs: Integer): Boolean;
var
  Elapsed: Integer;
begin
  Elapsed := 0;
  while IsAppRunning() and (Elapsed < TimeoutMs) do
  begin
    Sleep(PollIntervalMs);
    Elapsed := Elapsed + PollIntervalMs;
  end;
  Result := not IsAppRunning();
end;

// Closes the running application. First the way "Quit" in the tray does: the installed program is started with
// --quit and asks the running one through its pipe. Only when that does not end it (an older version does not know
// the argument) is the process terminated.
function CloseApplication(): Boolean;
var
  InstallDir: String;
  ExePath: String;
  ResultCode: Integer;
begin
  if RegQueryStringValue(HKCU, UninstallKey, 'Inno Setup: App Path', InstallDir) then
  begin
    ExePath := AddBackslash(InstallDir) + '{#AppExeName}';
    if FileExists(ExePath) then
      Exec(ExePath, '--quit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;

  Result := WaitForExit(QuitTimeoutMs);
  if not Result then
  begin
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Result := WaitForExit(KillTimeoutMs);
  end;
end;

// Runs before Setup checks AppMutex. An interactive run asks the user and then closes the application; a silent
// run (the application updating itself) waits a moment for it to end and closes it when it has not.
function InitializeSetup(): Boolean;
begin
  Result := True;

  if WizardSilent() and WaitForExit(SilentExitTimeoutMs) then
    exit;

  if not IsAppRunning() then
    exit;

  if not WizardSilent() then
  begin
    if MsgBox(CustomMessage('CloseRunningPrompt'), mbConfirmation, MB_YESNO or MB_DEFBUTTON1) <> IDYES then
    begin
      Result := False;
      exit;
    end;
  end;

  if not CloseApplication() then
  begin
    if not WizardSilent() then
      MsgBox(CustomMessage('CloseRunningFailed'), mbError, MB_OK);
    Result := False;
  end;
end;
