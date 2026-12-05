#define MyAppName "SideMon"
#define MyAppVersion "4.6.1"
#define MyAppExeName "SideMon.exe"

[Setup]
AppId={{B7E1C2D4-9A3F-4E5B-8C6D-2F1A0B9E7D53}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
DefaultDirName={code:GetInstallDir}
UsePreviousAppDir=no
DefaultGroupName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}
PrivilegesRequired=admin
OutputDir=.
OutputBaseFilename=SideMon-4.6.1-Setup
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern dynamic
SetupIconFile=..\SidebarDiagnostics\Sidebar.ico
DisableProgramGroupPage=yes
; Restart Manager's own app-detection (triggered by CloseApplications=yes) can
; stall the "Preparing to Install" page if the running app's window doesn't
; respond to RM's query promptly, even when the app itself isn't hung. The
; taskkill calls in CurStepChanged(ssInstall) below already force-close the
; app without needing its cooperation, so the built-in feature is redundant
; and disabled here to avoid that freeze.
CloseApplications=no
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; remove the pre-rename executable if upgrading an old install in place
Type: files; Name: "{app}\SidebarDiagnostics.exe"

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; shellexec (not plain CreateProcess) is required here: SideMon.exe's own manifest
; requires elevation, and only ShellExecute knows how to broker that UAC handshake.
; Without it, launching the freshly installed app immediately fails with error 740
; (ERROR_ELEVATION_REQUIRED), even though Setup itself is already running elevated.
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; Flags: nowait postinstall skipifsilent shellexec
; in-app update (SideMon started this setup with /AUTOUPDATE=1 and /SILENT, which skips the entry above):
; bring SideMon back after the files are replaced
Filename: "{app}\{#MyAppExeName}"; Flags: nowait shellexec; Check: IsAutoUpdate

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/f /im {#MyAppExeName}"; Flags: runhidden; RunOnceId: "KillApp"
Filename: "schtasks.exe"; Parameters: "/delete /f /tn ""SideMonStartup"""; Flags: runhidden; RunOnceId: "DelStartupTask"

[Code]
var
  PrevTempInstallPath: String;
  HadStartupTask: Boolean;
  PrevInstallEvaluated: Boolean;
  CachedInstallDir: String;

function IsAutoUpdate: Boolean;
begin
  Result := ExpandConstant('{param:AUTOUPDATE|0}') = '1';
end;

function NormalizeDirPath(const RawPath: String): String;
var
  S: String;
begin
  S := Trim(RawPath);
  if (Length(S) >= 2) and (S[1] = '"') and (S[Length(S)] = '"') then
    S := Copy(S, 2, Length(S) - 2);
  StringChangeEx(S, '/', '\', True);
  if S <> '' then
    S := RemoveBackslashUnlessRoot(S);
  Result := S;
end;

function EndsWithText(const Value, Suffix: String): Boolean;
var
  LVal, LSuf: Integer;
begin
  LVal := Length(Value);
  LSuf := Length(Suffix);
  if (LSuf = 0) or (LVal < LSuf) then
    Result := False
  else
    Result := CompareText(Copy(Value, LVal - LSuf + 1, LSuf), Suffix) = 0;
end;

function StartsWithPathPrefix(const PathLower, PrefixRaw: String): Boolean;
var
  Prefix: String;
begin
  Prefix := Lowercase(NormalizeDirPath(PrefixRaw));
  if Prefix = '' then
  begin
    Result := False;
    Exit;
  end;
  Result := (PathLower = Prefix) or (Pos(AddBackslash(Prefix), PathLower) = 1);
end;

function IsTempInstallPath(const Path: String): Boolean;
var
  Norm, Lower, LocalTemp: String;
begin
  Norm := NormalizeDirPath(Path);
  if Norm = '' then
  begin
    Result := False;
    Exit;
  end;

  Lower := Lowercase(Norm);
  if (Pos('\temp\', Lower) > 0) or (Pos('\tmp\', Lower) > 0) or
     EndsWithText(Lower, '\temp') or EndsWithText(Lower, '\tmp') then
  begin
    Result := True;
    Exit;
  end;

  LocalTemp := ExpandConstant('{localappdata}\Temp');
  if StartsWithPathPrefix(Lower, LocalTemp) or
     StartsWithPathPrefix(Lower, GetEnv('TEMP')) or
     StartsWithPathPrefix(Lower, GetEnv('TMP')) then
  begin
    Result := True;
    Exit;
  end;

  Result := False;
end;

function IsSafeTempSubfolderToDelete(const Path: String): Boolean;
var
  Norm, Lower, LocalTemp, EnvTemp, EnvTmp: String;
begin
  Result := False;
  Norm := NormalizeDirPath(Path);
  if (Norm = '') or (not IsTempInstallPath(Norm)) then
    Exit;

  { Never delete a Temp root folder itself; only delete a specific child folder that contains SideMon.exe }
  Lower := Lowercase(Norm);
  if EndsWithText(Lower, '\temp') or EndsWithText(Lower, '\tmp') then
    Exit;

  LocalTemp := Lowercase(NormalizeDirPath(ExpandConstant('{localappdata}\Temp')));
  EnvTemp := Lowercase(NormalizeDirPath(GetEnv('TEMP')));
  EnvTmp := Lowercase(NormalizeDirPath(GetEnv('TMP')));
  if (Lower = LocalTemp) or ((EnvTemp <> '') and (Lower = EnvTemp)) or ((EnvTmp <> '') and (Lower = EnvTmp)) then
    Exit;

  if not DirExists(Norm) then
    Exit;

  if not FileExists(AddBackslash(Norm) + '{#MyAppExeName}') then
    Exit;

  Result := True;
end;

function TryReadUninstallDir(const RootKey: Integer; const SubKey: String; var DirOut: String): Boolean;
var
  Val: String;
begin
  Result := False;
  if RegQueryStringValue(RootKey, SubKey, 'Inno Setup: App Path', Val) and (Trim(Val) <> '') then
  begin
    DirOut := NormalizeDirPath(Val);
    Result := DirOut <> '';
    Exit;
  end;
  if RegQueryStringValue(RootKey, SubKey, 'InstallLocation', Val) and (Trim(Val) <> '') then
  begin
    DirOut := NormalizeDirPath(Val);
    Result := DirOut <> '';
  end;
end;

function ReadPreviousInstallPath: String;
var
  SubKey, Found: String;
begin
  Result := '';
  SubKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{B7E1C2D4-9A3F-4E5B-8C6D-2F1A0B9E7D53}_is1';
  if TryReadUninstallDir(HKLM, SubKey, Found) or
     TryReadUninstallDir(HKCU, SubKey, Found) or
     TryReadUninstallDir(HKLM32, SubKey, Found) or
     TryReadUninstallDir(HKCU32, SubKey, Found) then
  begin
    Result := Found;
  end;
end;

function GetInstallDir(Param: String): String;
var
  DefaultDir, PrevPath: String;
begin
  if PrevInstallEvaluated then
  begin
    Result := CachedInstallDir;
    Exit;
  end;

  PrevInstallEvaluated := True;
  PrevTempInstallPath := '';
  DefaultDir := ExpandConstant('{autopf}\{#MyAppName}');
  PrevPath := ReadPreviousInstallPath;

  if PrevPath = '' then
  begin
    Log('No previous install path found; defaulting to ' + DefaultDir);
    CachedInstallDir := DefaultDir;
  end
  else if IsTempInstallPath(PrevPath) then
  begin
    Log('Previous install path is under a Temp folder (' + PrevPath + '); redirecting to ' + DefaultDir);
    PrevTempInstallPath := PrevPath;
    CachedInstallDir := DefaultDir;
  end
  else if not DirExists(PrevPath) then
  begin
    Log('Previous install path no longer exists (' + PrevPath + '); defaulting to ' + DefaultDir);
    CachedInstallDir := DefaultDir;
  end
  else
  begin
    Log('Reusing previous install path: ' + PrevPath);
    CachedInstallDir := PrevPath;
  end;

  Result := CachedInstallDir;
end;

function XmlEscape(const Value: String): String;
begin
  Result := Value;
  StringChangeEx(Result, '&', '&amp;', True);
  StringChangeEx(Result, '<', '&lt;', True);
  StringChangeEx(Result, '>', '&gt;', True);
  StringChangeEx(Result, '"', '&quot;', True);
  StringChangeEx(Result, '''', '&apos;', True);
end;

procedure RecreateStartupTask(const ExePath: String);
var
  XmlPath, XmlContent: String;
  ResultCode: Integer;
begin
  XmlPath := ExpandConstant('{tmp}\SideMonStartupTask.xml');
  XmlContent :=
    '<?xml version="1.0" encoding="UTF-8"?>' + #13#10 +
    '<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">' + #13#10 +
    '  <Triggers>' + #13#10 +
    '    <LogonTrigger>' + #13#10 +
    '      <Enabled>true</Enabled>' + #13#10 +
    '    </LogonTrigger>' + #13#10 +
    '  </Triggers>' + #13#10 +
    '  <Principals>' + #13#10 +
    '    <Principal id="Author">' + #13#10 +
    '      <RunLevel>HighestAvailable</RunLevel>' + #13#10 +
    '    </Principal>' + #13#10 +
    '  </Principals>' + #13#10 +
    '  <Settings>' + #13#10 +
    '    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>' + #13#10 +
    '    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>' + #13#10 +
    '    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>' + #13#10 +
    '    <AllowHardTerminate>false</AllowHardTerminate>' + #13#10 +
    '    <StartWhenAvailable>true</StartWhenAvailable>' + #13#10 +
    '    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>' + #13#10 +
    '  </Settings>' + #13#10 +
    '  <Actions Context="Author">' + #13#10 +
    '    <Exec>' + #13#10 +
    '      <Command>' + XmlEscape(ExePath) + '</Command>' + #13#10 +
    '    </Exec>' + #13#10 +
    '  </Actions>' + #13#10 +
    '</Task>';

  if SaveStringToFile(XmlPath, Utf8Encode(XmlContent), False) then
  begin
    if Exec('schtasks.exe', '/create /f /tn "SideMonStartup" /xml "' + XmlPath + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
      Log('Updated SideMonStartup scheduled task to point to ' + ExePath)
    else
      Log('Could not recreate SideMonStartup task during install (will be recreated on first launch).');
    DeleteFile(XmlPath);
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  NewAppDir, NewExePath: String;
begin
  if CurStep = ssInstall then
  begin
    { stop any running copy, old or new name, so files can be replaced }
    Exec('taskkill.exe', '/f /im SidebarDiagnostics.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec('taskkill.exe', '/f /im {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

    { remember whether auto-start was registered before removing stale tasks }
    HadStartupTask := False;
    if Exec('schtasks.exe', '/query /tn "SideMonStartup"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
      HadStartupTask := True;
    if (not HadStartupTask) and Exec('schtasks.exe', '/query /tn "SidebarStartup"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
      HadStartupTask := True;

    { drop existing startup tasks (old and new names); updated in ssPostInstall
      and also verified on first launch when Run At Startup is enabled }
    Exec('schtasks.exe', '/delete /f /tn "SidebarStartup"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec('schtasks.exe', '/delete /f /tn "SideMonStartup"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(500);
  end
  else if CurStep = ssPostInstall then
  begin
    NewAppDir := NormalizeDirPath(ExpandConstant('{app}'));
    NewExePath := AddBackslash(NewAppDir) + '{#MyAppExeName}';

    if HadStartupTask then
      RecreateStartupTask(NewExePath);

    { If we migrated out of a stale Temp install folder, remove the old copy
      only when it still contains SideMon.exe; %LOCALAPPDATA%\SideMon is untouched. }
    if (PrevTempInstallPath <> '') and
       (CompareText(NormalizeDirPath(PrevTempInstallPath), NewAppDir) <> 0) and
       IsSafeTempSubfolderToDelete(PrevTempInstallPath) then
    begin
      Log('Removing stale Temp install folder: ' + PrevTempInstallPath);
      if DelTree(PrevTempInstallPath, True, True, True) then
        Log('Removed stale Temp install folder successfully: ' + PrevTempInstallPath)
      else
        Log('Failed to completely remove stale Temp install folder: ' + PrevTempInstallPath);
    end;
  end;
end;

{ SideMon ships its own .NET runtime (self-contained) and never installs one
  system-wide, so there is nothing of .NET's to offer removing here.
  PawnIO is a separate, optionally-installed kernel driver (namazso.eu) that
  other hardware-monitoring tools may also depend on, so removing it is opt-in
  and defaults to No. }
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  UninstallString: String;
  ExePath, Params: String;
  SpacePos: Integer;
  ResultCode: Integer;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO', 'UninstallString', UninstallString) then
    begin
      if MsgBox('Also remove the PawnIO sensor driver?' + #13#10 + #13#10 +
                'PawnIO is a separate driver used for CPU/GPU sensor readings. Other hardware-monitoring apps on this PC may also depend on it, so only remove it if you are sure SideMon was the only thing using it.',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        { UninstallString looks like: "C:\Program Files\PawnIO\uninstall.exe" -uninstall }
        UninstallString := Trim(UninstallString);
        if (Length(UninstallString) > 0) and (UninstallString[1] = '"') then
        begin
          SpacePos := Pos('"', Copy(UninstallString, 2, Length(UninstallString) - 1)) + 1;
          ExePath := Copy(UninstallString, 2, SpacePos - 2);
          Params := Trim(Copy(UninstallString, SpacePos + 1, Length(UninstallString)));
        end
        else
        begin
          SpacePos := Pos(' ', UninstallString);
          if SpacePos = 0 then
          begin
            ExePath := UninstallString;
            Params := '';
          end
          else
          begin
            ExePath := Copy(UninstallString, 1, SpacePos - 1);
            Params := Trim(Copy(UninstallString, SpacePos + 1, Length(UninstallString)));
          end;
        end;

        { run PawnIO's own uninstaller as registered; it may show its own brief UI }
        Exec(ExePath, Params, '', SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode);
      end;
    end;
  end;
end;
