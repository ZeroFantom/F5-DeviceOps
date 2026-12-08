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
[Icons]
Name: "{group}\F5 Server"; Filename: "{app}\F5.Server.exe"; WorkingDir: "{app}"
Name: "{group}\Backup server data"; Filename: "{app}\F5.Server.exe"; Parameters: "--backup-data --interactive"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallProgram,{#ServerName}}"; Filename: "{uninstallexe}"
[Run]
Filename: "{app}\F5.Server.exe"; WorkingDir: "{app}"; Description: "F5 Server"; Flags: postinstall nowait skipifsilent runasoriginaluser unchecked
[CustomMessages]
russian.ServerOnly=Устанавливается только административный сервер F5. Клиентские компоненты и службы не устанавливаются. Данные сервера хранятся отдельно и не удаляются при удалении комплекта.
english.ServerOnly=Only the administrative F5 server is installed. No client or services are installed. Server data is separate and is not removed by uninstalling this kit.
[Code]
procedure InitializeWizard();
begin
  WizardForm.WelcomeLabel2.Caption := ExpandConstant('{cm:ServerOnly}');
end;
