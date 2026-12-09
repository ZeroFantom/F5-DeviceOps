; Standalone administrative server; no station components, no service installation.
#ifndef ReleaseVersion
  #error ReleaseVersion required
#endif
#ifndef ServerBuild
  #error ServerBuild required
#endif
#define ServerName "F5 DeviceOps Server " + ReleaseVersion + " (" + ServerBuild + ")"
[Setup]
AppId=F5.DeviceOps.Server.{#ReleaseVersion}.{#ServerBuild}
AppName={#ServerName}
AppVersion={#ReleaseVersion}
AppPublisher=F5 DeviceOps
DefaultDirName={autopf}\F5 DeviceOps Server\{#ReleaseVersion}-{#ServerBuild}
DefaultGroupName={#ServerName}
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
Compression=lzma2/fast
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=F5-DeviceOps-{#ReleaseVersion}-win-x64-Server
SetupIconFile=..\src\F5.Agent\f5.ico
UninstallDisplayIcon={app}\F5.Server.exe
CloseApplications=no
RestartApplications=no
SetupLogging=yes
[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
[Files]
Source: "..\out\server\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
[Tasks]
Name: "opensshclient"; Description: "{cm:OpenSshTask}"; Check: NeedsOpenSshClient
[Icons]
Name: "{group}\F5 Server"; Filename: "{app}\F5.Server.exe"; WorkingDir: "{app}"
Name: "{group}\{cm:OpenSshShortcut}"; Filename: "{app}\F5.Server.exe"; Parameters: "--prepare-openssh-client --interactive"; WorkingDir: "{app}"
Name: "{group}\Backup server data"; Filename: "{app}\F5.Server.exe"; Parameters: "--backup-data --interactive"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallProgram,{#ServerName}}"; Filename: "{uninstallexe}"
Name: "{group}\{cm:ScenarioTrustShortcut}"; Filename: "{app}\F5.Server.exe"; Parameters: "--configure-guest-scenario-trust"; WorkingDir: "{app}"
[Run]
Filename: "{app}\F5.Server.exe"; WorkingDir: "{app}"; Description: "F5 Server"; Flags: postinstall nowait skipifsilent runasoriginaluser unchecked
[CustomMessages]
russian.ScenarioTrustShortcut=Настроить доверие гостевых сценариев
english.ScenarioTrustShortcut=Configure guest scenario trust
russian.OpenSshTask=Подготовить штатный Windows OpenSSH Client (для удалённого развёртывания)
english.OpenSshTask=Prepare Windows OpenSSH Client (for remote deployment)
russian.OpenSshShortcut=Подготовить OpenSSH Client
english.OpenSshShortcut=Prepare OpenSSH Client
russian.OpenSshRestart=Windows требует перезагрузку для завершения настройки OpenSSH. Сервер установлен; перезагрузите компьютер в согласованное окно обслуживания.
english.OpenSshRestart=Windows requires a restart to finish OpenSSH setup. Server installation is complete; restart during a maintenance window.
russian.OpenSshFailed=OpenSSH Client пока не подтверждён. Сервер установлен. Проверьте компоненты Windows перед повторной подготовкой.
english.OpenSshFailed=OpenSSH Client is not confirmed. Server installation is complete. Check Windows servicing before retrying setup.
russian.ServerOnly=Устанавливается только административный сервер F5. Клиентские компоненты и службы не устанавливаются. Данные сервера хранятся отдельно и не удаляются при удалении комплекта.
english.ServerOnly=Only the administrative F5 server is installed. No client or services are installed. Server data is separate and is not removed by uninstalling this kit.
[Code]
function NeedsOpenSshClient(): Boolean;
begin
  Result := not FileExists(ExpandConstant('{sys}\OpenSSH\ssh.exe')) or not FileExists(ExpandConstant('{sys}\OpenSSH\ssh-keygen.exe'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Started: Boolean;
begin
  if (CurStep = ssPostInstall) and (not WizardSilent) and WizardIsTaskSelected('opensshclient') and NeedsOpenSshClient() then
  begin
    WizardForm.StatusLabel.Caption := ExpandConstant('{cm:OpenSshTask}');
    Started := Exec(ExpandConstant('{app}\F5.Server.exe'), '--prepare-openssh-client', ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if not Started then
      MsgBox(ExpandConstant('{cm:OpenSshFailed}'), mbInformation, MB_OK)
    else if ResultCode = 3010 then
      MsgBox(ExpandConstant('{cm:OpenSshRestart}'), mbInformation, MB_OK)
    else if ResultCode <> 0 then
      MsgBox(ExpandConstant('{cm:OpenSshFailed}'), mbInformation, MB_OK);
  end;
end;

procedure InitializeWizard();
begin
  WizardForm.WelcomeLabel2.Caption := ExpandConstant('{cm:ServerOnly}');
end;
