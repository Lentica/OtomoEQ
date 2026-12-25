; Build with installer\build.ps1, which publishes the app to installer\app first.
; build.ps1 -Test makes an installer that can't collide with an installed OtomoEQ.
#ifdef Test
  #define Id "OtomoEQ-test"
  #define Name "OtomoEQ-test"
  #define OldId "AppEQ-test"
  #define OldName "AppEQ-test"
#else
  #define Id "{5E59841F-3108-454B-ACF2-5B8A1A14685C}"
  #define Name "OtomoEQ"
  ; The app was called AppEQ up to version 1.1.0.
  #define OldId "{6B0D7C52-6C0E-4C53-9C7B-6E0B7D4A9E11}"
  #define OldName "AppEQ"
#endif
#define Version GetVersionNumbersString("app\OtomoEQ.exe")

[Setup]
AppId={#StringChange(Id, "{", "{{")}
AppName={#Name}
AppVersion={#Version}
AppVerName={#Name}
DefaultDirName={localappdata}\Programs\{#Name}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..
OutputBaseFilename={#Name}-Setup
SetupIconFile=..\src\OtomoEQ\OtomoEQ.ico
UninstallDisplayIcon={app}\OtomoEQ.exe
Compression=lzma2/max
SolidCompression=yes
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=6
WizardStyle=modern
; OtomoEQ is asked to close by the code below, so it can put the EQ back first.
CloseApplications=no

[Files]
Source: "app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "redist\rnnoise_mono.dll"; DestDir: "{app}\plugins"; Flags: ignoreversion
Source: "rnnoise-LICENSE.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "THIRD-PARTY.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "redist\EqualizerAPO-x64-1.4.2.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsApo

[Tasks]
; Only offered the first time. Updates keep whatever the tray menu says.
Name: startup; Description: "Start with Windows"; Flags: unchecked; Check: IsFirstInstall

[Icons]
Name: "{userprograms}\{#Name}"; Filename: "{app}\OtomoEQ.exe"

[Run]
Filename: "{tmp}\EqualizerAPO-x64-1.4.2.exe"; StatusMsg: "Installing Equalizer APO. Choose your devices when it asks."; Flags: shellexec waituntilterminated; Verb: runas; Check: NeedsApo
Filename: "{app}\OtomoEQ.exe"; Parameters: "--startup-on"; Tasks: startup
Filename: "{app}\OtomoEQ.exe"; Description: "Start OtomoEQ"; Flags: postinstall nowait skipifsilent

[Code]
var
  FirstInstall, ApoMissing, OldStartup: Boolean;

{ Tests must never start the real Equalizer APO installer. }
function NeedsApo: Boolean;
begin
  Result := ApoMissing and (GetEnv('OTOMOEQ_CONFIG') = '');
end;

function IsFirstInstall: Boolean;
begin
  Result := FirstInstall;
end;

function ApoFolder: String;
begin
  Result := '';
  if GetEnv('OTOMOEQ_CONFIG') <> '' then Result := GetEnv('OTOMOEQ_APO');
  if Result = '' then RegQueryStringValue(HKLM64, 'SOFTWARE\EqualizerAPO', 'InstallPath', Result);
end;

function ApoIsInstalled: Boolean;
begin
  Result := (ApoFolder <> '') and FileExists(AddBackslash(ApoFolder) + 'EqualizerAPO.dll');
end;

function ApoIsCurrent: Boolean;
var
  Found, Wanted: Int64;
begin
  Result := ApoIsInstalled
    and GetPackedVersion(AddBackslash(ApoFolder) + 'EqualizerAPO.dll', Found)
    and StrToVersion('1.4.2.0', Wanted)
    and (ComparePackedVersion(Found, Wanted) >= 0);
end;

{ The same names OtomoEQ uses; the second is for tests. }
function RunningName: String;
begin
  if GetEnv('OTOMOEQ_CONFIG') = '' then Result := 'Local\OtomoEQ' else Result := 'Local\OtomoEQ-test';
end;

function OldKey: String;
begin
  Result := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#OldId}_is1';
end;

function OldIsInstalled: Boolean;
begin
  Result := RegKeyExists(HKCU, OldKey);
end;

{ Task Manager leaves the Run entry in place when it turns a program off, and marks that here. }
function OldStartsWithWindows: Boolean;
var
  State: AnsiString;
begin
  Result := RegValueExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#OldName}');
  if Result and RegQueryBinaryValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', '{#OldName}', State) then
    if Length(State) > 0 then Result := Ord(State[1]) mod 2 = 0;
end;

{ AppEQ's own uninstaller closes it, takes its lines out of config.txt and keeps the profiles, which OtomoEQ picks up when it starts. }
procedure RemoveOld;
var
  Code, I: Integer;
  Uninstaller: String;
begin
  if not OldIsInstalled then exit;
  OldStartup := OldStartsWithWindows;
  if RegQueryStringValue(HKCU, OldKey, 'UninstallString', Uninstaller) then
    Exec(RemoveQuotes(Uninstaller), '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code);
  for I := 1 to 50 do
    if OldIsInstalled then Sleep(200);
  if OldIsInstalled then
    SuppressibleMsgBox('The old version, AppEQ, could not be removed. Uninstall it in Windows Settings > Apps, or both will change your sound.', mbError, MB_OK, IDOK)
  else if OldStartup then
    Exec(ExpandConstant('{app}\OtomoEQ.exe'), '--startup-on', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then RemoveOld;
end;

function InitializeSetup: Boolean;
var
  Key: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#Id}_is1';
  FirstInstall := not RegKeyExists(HKCU, Key) and not OldIsInstalled;
  ApoMissing := not ApoIsCurrent;
  Result := True;
end;

procedure InitializeWizard;
begin
  if ApoMissing then
    CreateOutputMsgPage(wpWelcome, 'Equalizer APO is needed',
      'OtomoEQ works on top of Equalizer APO 1.4.2 or newer.',
      'It will be installed first. Windows will ask for permission.' + #13#10#13#10 +
      'When its Device Selector opens, tick the headphones or speakers you use, and your microphone if you want noise suppression. ' +
      'If it asks you to restart, finish this setup first.');
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if CheckForMutexes(RunningName) and FileExists(ExpandConstant('{app}\OtomoEQ.exe')) then
    Exec(ExpandConstant('{app}\OtomoEQ.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  while CheckForMutexes(RunningName) do
    if SuppressibleMsgBox('OtomoEQ is running. Right-click its tray icon, choose Quit, then click Retry.', mbInformation, MB_RETRYCANCEL, IDCANCEL) = IDCANCEL then
    begin
      Result := 'OtomoEQ is still running.';
      exit;
    end;
end;

{ Everything has run by now, including Equalizer APO's own installer, which the user may have cancelled. }
procedure CurPageChanged(CurPageID: Integer);
var
  Code: Integer;
begin
  if (CurPageID <> wpFinished) or (WizardSilent and (GetEnv('OTOMOEQ_CONFIG') = '')) then exit;
  if not ApoIsInstalled then
  begin
    if WizardForm.RunList.Items.Count > 0 then WizardForm.RunList.Checked[0] := False;
    SuppressibleMsgBox('Equalizer APO was not installed, so OtomoEQ can''t work yet.' + #13#10#13#10 + 'Run this setup again to install it.', mbError, MB_OK, IDOK);
    exit;
  end;
  if not ApoIsCurrent then
    SuppressibleMsgBox('Equalizer APO is still older than 1.4.2. The EQ will work, but noise suppression stays off.' + #13#10#13#10 + 'Run this setup again to update it.', mbInformation, MB_OK, IDOK);
  if Exec(ExpandConstant('{app}\OtomoEQ.exe'), '--check-devices', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 2) then
    if SuppressibleMsgBox('None of your connected headphones or speakers are ticked in Equalizer APO, so you won''t hear any change yet.' + #13#10#13#10 + 'Open its Device Selector now?', mbConfirmation, MB_YESNO, IDNO) = IDYES then
      ShellExec('', AddBackslash(ApoFolder) + 'DeviceSelector.exe', '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;

function InitializeUninstall: Boolean;
var
  Code: Integer;
  Options: String;
begin
  Options := '--remove';
  if not UninstallSilent then
    case MsgBox('Keep your OtomoEQ profiles for a later install?', mbConfirmation, MB_YESNOCANCEL) of
      IDCANCEL: begin Result := False; exit; end;
      IDNO: Options := Options + ' --delete-profiles';
    end;
  { Must run before the files are deleted: it takes OtomoEQ's lines out of Equalizer APO's config.txt. }
  Result := Exec(ExpandConstant('{app}\OtomoEQ.exe'), Options, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  if not Result then
    Result := SuppressibleMsgBox('OtomoEQ''s lines could not be removed from Equalizer APO''s config.txt. Uninstall anyway?', mbError, MB_YESNO, IDNO) = IDYES;
end;
