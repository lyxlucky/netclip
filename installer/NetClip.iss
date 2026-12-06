; =============================================================================
; NetClip Windows Installer Script (Inno Setup 6)
; Default scope: Current User (%LocalAppData%\Programs\NetClip) - zero UAC for
; seamless in-app silent auto-updates. Users can switch to All Users via dialog.
; =============================================================================

#ifndef MyAppName
  #define MyAppName "NetClip"
#endif

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef MyAppPublisher
  #define MyAppPublisher "NetClip"
#endif

#ifndef MyAppURL
  #define MyAppURL "https://github.com/lyxlucky/netclip"
#endif

#ifndef MyAppExeName
  #define MyAppExeName "NetClip.exe"
#endif

#ifndef MySourceDir
  #define MySourceDir "..\dist\win-x64-sc"
#endif

#ifndef MyOutputDir
  #define MyOutputDir "..\dist"
#endif

#ifndef MyOutputBaseFilename
  #define MyOutputBaseFilename "NetClip-Setup-win-x64"
#endif

; Extract numeric major.minor.patch for Windows VersionInfo (strips -rc.1 etc.)
#define MyDashPos Pos("-", MyAppVersion)
#if MyDashPos > 0
  #define MyNumericVersion Copy(MyAppVersion, 1, MyDashPos - 1) + ".0"
#else
  #define MyNumericVersion MyAppVersion + ".0"
#endif

[Setup]
; NOTE: AppId uniquely identifies NetClip across upgrades. Never change this GUID.
AppId={{8E4D2C7A-9B31-4F58-A1C4-3D7E6B8F2A19}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
VersionInfoVersion={#MyNumericVersion}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoDescription={#MyAppName} Setup

; Per-user default (%LocalAppData%\Programs\NetClip) with optional All-Users dialog override
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
AllowNoIcons=yes

; Windows 10 (1809+) / Windows 11 x64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

; Branding & License
LicenseFile=..\LICENSE
SetupIconFile=..\src\NetClip.App\Assets\netclip-logo.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
WizardStyle=modern

; Compression & Output
OutputDir={#MyOutputDir}
OutputBaseFilename={#MyOutputBaseFilename}
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes

; Running instance coordination (matches SingleInstanceGuard.MutexName)
AppMutex=Local\NetClip_SingleInstance_Mutex_v1
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Default.isl,Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
english.TaskDesktopIcon=Create a &desktop shortcut
english.TaskAutoStart=Launch {#MyAppName} automatically at Windows sign-in (minimized to tray)
english.GroupAdditionalIcons=Additional shortcuts & startup:
english.UninstallKeepDataPrompt=Do you also want to remove your local NetClip clipboard history, settings, and logs (%1)?%n%nRecommended: Choose "No" to keep your clipboard history for future reinstallation.

chinesesimplified.TaskDesktopIcon=创建桌面快捷方式(&D)
chinesesimplified.TaskAutoStart=随 Windows 开机自动启动 {#MyAppName}（静默最小化到系统托盘）(&A)
chinesesimplified.GroupAdditionalIcons=附加快捷方式与启动项：
chinesesimplified.UninstallKeepDataPrompt=是否同时删除本地剪贴板历史、配置与日志数据（%1）？%n%n建议选择「否」保留数据，以便重新安装后恢复历史记录。

[Tasks]
Name: "desktopicon"; Description: "{cm:TaskDesktopIcon}"; GroupDescription: "{cm:GroupAdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:TaskAutoStart}"; GroupDescription: "{cm:GroupAdditionalIcons}"

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,portable.flag"

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
; Matches WindowsStartupService.BuildRunCommand(path, startMinimized: true)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "NetClip"; ValueData: """{app}\{#MyAppExeName}"" --minimized"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
; Interactive install: let user decide on finish page
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
; In-app silent auto-update: automatically relaunch when /LAUNCHAFTERUPDATE was passed
Filename: "{app}\{#MyAppExeName}"; Parameters: "--minimized"; Flags: nowait skipifnotsilent; Check: ShouldRelaunchSilentMinimized
Filename: "{app}\{#MyAppExeName}"; Flags: nowait skipifnotsilent; Check: ShouldRelaunchSilentNormal

[Code]
const
  SYNCHRONIZE = $00100000;
  WAIT_OBJECT_0 = $00000000;
  ParentExitWaitTimeoutMs = 15000;
  RunKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Run';
  StartupApprovedRunKeyPath = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';
  RunValueName = 'NetClip';

function OpenProcess(dwDesiredAccess: DWORD; bInheritHandle: BOOL; dwProcessId: DWORD): THandle;
  external 'OpenProcess@kernel32.dll stdcall';

function WaitForSingleObject(hHandle: THandle; dwMilliseconds: DWORD): DWORD;
  external 'WaitForSingleObject@kernel32.dll stdcall';

function CloseHandle(hObject: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function HasCmdLineSwitch(const SwitchName: string): Boolean;
var
  I: Integer;
  Arg: string;
  Prefix: string;
begin
  Result := False;
  Prefix := Uppercase('/' + SwitchName);
  for I := 1 to ParamCount do
  begin
    Arg := Uppercase(ParamStr(I));
    if (Arg = Prefix) or (Copy(Arg, 1, Length(Prefix) + 1) = Prefix + '=') then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function ShouldRelaunchSilentMinimized: Boolean;
begin
  Result := HasCmdLineSwitch('LAUNCHAFTERUPDATE') and HasCmdLineSwitch('LAUNCHMINIMIZED');
end;

function ShouldRelaunchSilentNormal: Boolean;
begin
  Result := HasCmdLineSwitch('LAUNCHAFTERUPDATE') and (not HasCmdLineSwitch('LAUNCHMINIMIZED'));
end;

procedure WaitForExitingParentProcess;
var
  RawPid: string;
  Pid: Integer;
  ProcessHandle: THandle;
begin
  RawPid := Trim(ExpandConstant('{param:WAITPID|0}'));
  Pid := StrToIntDef(RawPid, 0);
  if Pid <= 0 then
    Exit;

  ProcessHandle := OpenProcess(SYNCHRONIZE, False, Pid);
  if ProcessHandle <> 0 then
  begin
    try
      WaitForSingleObject(ProcessHandle, ParentExitWaitTimeoutMs);
    finally
      CloseHandle(ProcessHandle);
    end;
  end;
end;

function InitializeSetup(): Boolean;
begin
  // When triggered by NetClip's in-app auto-updater (/WAITPID=<pid>), wait briefly
  // for the exiting NetClip process to release SQLite pools, exe locks, and its mutex.
  WaitForExitingParentProcess();
  Result := True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ExistingRun: string;
  NewExePath: string;
  NewRunCmd: string;
begin
  if CurStep = ssPostInstall then
  begin
    // If NetClip startup was already enabled (possibly from inside app settings),
    // keep the Run registry path synchronized with the newly installed executable path.
    if RegQueryStringValue(HKEY_CURRENT_USER, RunKeyPath, RunValueName, ExistingRun) then
    begin
      if Pos('netclip.exe', Lowercase(ExistingRun)) > 0 then
      begin
        NewExePath := ExpandConstant('{app}\{#MyAppExeName}');
        if Pos('--minimized', Lowercase(ExistingRun)) > 0 then
          NewRunCmd := '"' + NewExePath + '" --minimized'
        else
          NewRunCmd := '"' + NewExePath + '"';

        if CompareText(ExistingRun, NewRunCmd) <> 0 then
          RegWriteStringValue(HKEY_CURRENT_USER, RunKeyPath, RunValueName, NewRunCmd);
      end;
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
  PromptText: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    // Always remove stale Run & StartupApproved entries even if enabled from app Settings
    RegDeleteValue(HKEY_CURRENT_USER, RunKeyPath, RunValueName);
    RegDeleteValue(HKEY_CURRENT_USER, StartupApprovedRunKeyPath, RunValueName);

    // Preserve user clipboard history by default; only ask during interactive uninstall
    if not UninstallSilent then
    begin
      DataDir := ExpandConstant('{localappdata}\NetClip');
      if DirExists(DataDir) then
      begin
        PromptText := FmtMessage(CustomMessage('UninstallKeepDataPrompt'), [DataDir]);
        if SuppressibleMsgBox(PromptText, mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
        begin
          DelTree(DataDir, True, True, True);
        end;
      end;
    end;
  end;
end;
