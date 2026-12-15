; Standalone administrative server; no station components, no service installation.
#ifndef ReleaseVersion
  #error ReleaseVersion required
#endif
#ifndef ServerBuild
  #error ServerBuild required
#endif
#define ServerName "F5 DeviceOps Server " + ReleaseVersion + " (" + ServerBuild + ")"
[Setup]
AppId=F5.DeviceOps.Server.Stable
AppName=F5 DeviceOps Server
AppVersion={#ReleaseVersion}
AppPublisher=F5 DeviceOps
DefaultDirName={autopf}\F5 DeviceOps Server\Current
DefaultGroupName=F5 DeviceOps Server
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
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE-PolyForm.txt"; Flags: ignoreversion
Source: "..\docs\legal\LICENSE-MIT.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\legal\commercial.md"; DestDir: "{app}"; DestName: "COMMERCIAL-LICENSE.md"; Flags: ignoreversion
Source: "..\out\server\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Keep the embedded installer available offline for existing and new club stations.
Source: "..\out\station-installer\F5-DeviceOps-{#ReleaseVersion}-win-x64-Updater.exe"; DestDir: "{app}\station-installer"; Flags: ignoreversion
; Passive deployment payload only; no client service or task is installed here.
Source: "..\out\agent\*"; DestDir: "{app}\deployment-kit\agent"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\out\service\*"; DestDir: "{app}\deployment-kit\service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\out\updater\*"; DestDir: "{app}\deployment-kit\updater"; Flags: ignoreversion recursesubdirs createallsubdirs
[Tasks]
Name: "opensshclient"; Description: "{cm:OpenSshTask}"; Check: NeedsOpenSshClient
[Icons]
Name: "{group}\F5 Server"; Filename: "{app}\F5.Server.exe"; WorkingDir: "{app}"; IconFilename: "{app}\F5.Server.exe"; IconIndex: 0
Name: "{group}\{cm:OpenSshShortcut}"; Filename: "{app}\F5.Server.exe"; Parameters: "--prepare-openssh-client --interactive"; WorkingDir: "{app}"; IconFilename: "{app}\F5.Server.exe"; IconIndex: 0
Name: "{group}\Backup server data"; Filename: "{app}\F5.Server.exe"; Parameters: "--backup-data --interactive"; WorkingDir: "{app}"; IconFilename: "{app}\F5.Server.exe"; IconIndex: 0
Name: "{group}\{cm:UninstallProgram,F5 DeviceOps Server}"; Filename: "{uninstallexe}"
Name: "{group}\{cm:ScenarioTrustShortcut}"; Filename: "{app}\F5.Server.exe"; Parameters: "--configure-guest-scenario-trust"; WorkingDir: "{app}"; IconFilename: "{app}\F5.Server.exe"; IconIndex: 0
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
russian.ServerOnly=Устанавливается административный сервер F5 и файлы для удалённого развёртывания. Клиентские службы на сервере не устанавливаются. Данные сервера хранятся отдельно и не удаляются при удалении комплекта.
english.ServerOnly=Installs the administrative F5 server with a passive remote-deployment payload. No client service is installed on the server. Server data is separate and is not removed by uninstalling this kit.
[InstallDelete]
Type: files; Name: "{app}\wwwroot\app.js"
Type: files; Name: "{app}\wwwroot\scenario-studio.js"
Type: files; Name: "{app}\wwwroot\scenario-graph.js"
Type: files; Name: "{app}\wwwroot\scenario-studio.css"
Type: files; Name: "{app}\wwwroot\telegram-admin.js"
Type: files; Name: "{app}\wwwroot\guest-support.js"
Type: files; Name: "{app}\wwwroot\guest-scenarios.js"
Type: files; Name: "{app}\wwwroot\realtime.js"
Type: files; Name: "{app}\wwwroot\visuals.js"
[Code]
#include "PreviousInstallations.iss"
function NeedsOpenSshClient(): Boolean;
begin
  Result := not FileExists(ExpandConstant('{sys}\OpenSSH\ssh.exe')) or not FileExists(ExpandConstant('{sys}\OpenSSH\ssh-keygen.exe'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Started: Boolean;
begin
  if CurStep = ssPostInstall then
  begin
    Started := Exec(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall delete rule name="F5 DeviceOps LAN HTTPS" program="' + ExpandConstant('{app}\F5.Server.exe') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Started := Exec(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall add rule name="F5 DeviceOps LAN HTTPS" dir=in action=allow protocol=TCP localport=5275 remoteip=LocalSubnet profile=any program="' + ExpandConstant('{app}\F5.Server.exe') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if not Started or (ResultCode <> 0) then Log('F5 LAN HTTPS firewall rule could not be prepared');
    Started := Exec(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall delete rule name="F5 DeviceOps LAN Discovery" program="' + ExpandConstant('{app}\F5.Server.exe') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Started := Exec(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall add rule name="F5 DeviceOps LAN Discovery" dir=in action=allow protocol=UDP localport=5276 remoteip=LocalSubnet profile=any program="' + ExpandConstant('{app}\F5.Server.exe') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    if not Started or (ResultCode <> 0) then Log('F5 LAN Discovery firewall rule could not be prepared');
  end;
  if CurStep = ssPostInstall then RetirePrevious('F5.DeviceOps.Server.', ExpandConstant('{autopf}\F5 DeviceOps Server'), True);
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

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    Exec(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall delete rule name="F5 DeviceOps LAN HTTPS" program="' + ExpandConstant('{app}\F5.Server.exe') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Exec(ExpandConstant('{sys}\netsh.exe'), 'advfirewall firewall delete rule name="F5 DeviceOps LAN Discovery" program="' + ExpandConstant('{app}\F5.Server.exe') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;
