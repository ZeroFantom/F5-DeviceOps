; First installation or in-place maintenance of an enrolled station.
#ifndef ReleaseVersion
  #error ReleaseVersion required
#endif
[Setup]
AppId=F5.DeviceOps.Bootstrap.Stable
AppName=F5 DeviceOps Updater / Bootstrap
AppVersion={#ReleaseVersion}
AppPublisher=F5 DeviceOps
DefaultDirName={autopf}\F5 DeviceOps Bootstrap\Current
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Uninstallable=no
CreateUninstallRegKey=no
Compression=lzma2/fast
SolidCompression=yes
OutputDir=..\out\station-installer
OutputBaseFilename=F5-DeviceOps-{#ReleaseVersion}-win-x64-Updater
SetupIconFile=..\src\F5.Agent\f5.ico
CloseApplications=no
RestartApplications=no
SetupLogging=yes
[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
[Files]
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE-PolyForm.txt"; Flags: ignoreversion
Source: "..\docs\legal\LICENSE-MIT.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\legal\commercial.md"; DestDir: "{app}"; DestName: "COMMERCIAL-LICENSE.md"; Flags: ignoreversion
Source: "..\out\agent\*"; DestDir: "{app}\agent"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\out\service\*"; DestDir: "{app}\service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\out\updater\*"; DestDir: "{app}\updater"; Flags: ignoreversion recursesubdirs createallsubdirs
[Code]
const
  UpgradeExistingStation = 110;
var
  HasTicket: Boolean;
  StationExitCode: Integer;

function EnrollmentFile(): String;
begin
  Result := ExpandConstant('{src}\F5-enrollment.json');
end;

function InstalledStation(): Boolean;
begin
  Result := FileExists(ExpandConstant('{autopf}\F5-DeviceOps-Service\settings.json'));
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if WizardSilent then Exit;
  HasTicket := FileExists(EnrollmentFile);
  if (not HasTicket) and (not InstalledStation) then
  begin
    MsgBox('Не найден файл F5-enrollment.json.' + #13#10#13#10 +
      'В веб-панели F5 откройте «Развёртывание» и скачайте комплект Updater клуба. ' +
      'Распакуйте ZIP целиком и запустите EXE из папки рядом с F5-enrollment.json.',
      mbError, MB_OK);
    Result := False;
  end;
end;

// Only the bounded diagnostic file from the station installer may be shown.
// Snapshot its tail before each step so a failed launch cannot show an earlier attempt.
function InstallSummary(const Path: String): String;
var
  Lines: TArrayOfString;
  Size: Int64;
  I, Count: Integer;
  Line: String;
begin
  Result := '';
  if not FileSize64(Path, Size) then Exit;
  if (Size <= 0) or (Size > 262144) then Exit;
  if not LoadStringsFromFile(Path, Lines) then Exit;
  Count := 0;
  for I := GetArrayLength(Lines) - 1 downto 0 do
  begin
    Line := Trim(Lines[I]);
    if Line <> '' then
    begin
      if Result <> '' then Result := #13#10 + Result;
      Result := Copy(Line, 1, 500) + Result;
      Count := Count + 1;
      if Count = 4 then Break;
    end;
  end;
end;

function RunStationStep(const Component, Params: String): Integer;
var
  Exe, LogPath, Before, Reason: String;
  Code: Integer;
begin
  Result := 1;
  Exe := ExpandConstant('{app}\') + Component;
  LogPath := ExpandConstant('{app}\install.log');
  Before := InstallSummary(LogPath);
  if not Exec(Exe, Params, ExtractFileDir(Exe), SW_HIDE, ewWaitUntilTerminated, Code) then
  begin
    Reason := 'Не удалось запустить ' + ExtractFileName(Exe) + '. Код Windows ' + IntToStr(Code) + '.';
    LogPath := ExpandConstant('{log}');
  end
  else
  begin
    Result := Code;
    if (Code = 0) or ((Code = UpgradeExistingStation) and (Component = 'updater\F5.Updater.exe')) then Exit;
    Reason := InstallSummary(LogPath);
    if (Reason = '') or (Reason = Before) then
    begin
      Reason := ExtractFileName(Exe) + ' завершил работу без новой записи в журнале. Код ' + IntToStr(Code) + '.';
      LogPath := ExpandConstant('{log}');
    end;
  end;
  Log('F5 station installation failed in ' + ExtractFileName(Exe) + ', code ' + IntToStr(Code));
  MsgBox('Не удалось завершить установку станции F5.' + #13#10#13#10 +
    Reason + #13#10#13#10 + 'Журнал: ' + LogPath, mbError, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  // Silent mode is a passive extraction used by the installer inventory test.
  if (CurStep <> ssPostInstall) or WizardSilent then Exit;
  WizardForm.StatusLabel.Caption := 'Установка компонентов F5…';
  if HasTicket or FileExists(EnrollmentFile) then
  begin
    StationExitCode := RunStationStep('updater\F5.Updater.exe', '--bootstrap-bundle "' + EnrollmentFile + '"');
    if StationExitCode <> UpgradeExistingStation then Exit;
  end;
  StationExitCode := RunStationStep('agent\F5.Agent.exe', '--station-upgrade');
end;

function GetCustomSetupExitCode(): Integer;
begin
  Result := StationExitCode;
end;
