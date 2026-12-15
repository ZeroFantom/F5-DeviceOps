; Build only from validated self-contained output (scripts/Package-Windows.ps1).
#ifndef ReleaseVersion
  #error ReleaseVersion is required
#endif
#ifndef IncludeTestKit
  #error Only build the optional test kit from Package-Windows.ps1 -IncludeTestKit
#endif
#define KitName "F5 DeviceOps " + ReleaseVersion
[Setup]
AppId=F5.DeviceOps.Kit.Stable
AppName=F5 DeviceOps
AppVersion={#ReleaseVersion}
AppPublisher=F5 DeviceOps
DefaultDirName={autopf}\F5 DeviceOps\Current
DefaultGroupName=F5 DeviceOps
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
Compression=lzma2/fast
SolidCompression=yes
OutputDir=..\out\test-kit
OutputBaseFilename=F5-DeviceOps-{#ReleaseVersion}-win-x64-Setup
SetupIconFile=..\src\F5.Agent\f5.ico
UninstallDisplayIcon={app}\agent\F5.Agent.exe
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
Source: "..\out\START-WINDOWS.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\out\server\*"; DestDir: "{app}\server"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\out\agent\*"; DestDir: "{app}\agent"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\out\service\*"; DestDir: "{app}\service"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\out\updater\*"; DestDir: "{app}\updater"; Flags: ignoreversion recursesubdirs createallsubdirs
[Icons]
Name: "{group}\F5 Server"; Filename: "{app}\server\F5.Server.exe"; WorkingDir: "{app}\server"; IconFilename: "{app}\server\F5.Server.exe"; IconIndex: 0
Name: "{group}\F5 Agent"; Filename: "{app}\agent\F5.Agent.exe"; WorkingDir: "{app}\agent"
Name: "{group}\{cm:UninstallProgram,F5 DeviceOps}"; Filename: "{uninstallexe}"
[Run]
Filename: "{app}\agent\F5.Agent.exe"; WorkingDir: "{app}\agent"; Description: "F5 Agent (игровой ПК)"; Flags: postinstall nowait skipifsilent runasoriginaluser unchecked
Filename: "{app}\server\F5.Server.exe"; WorkingDir: "{app}\server"; Description: "F5 Server (административный ПК)"; Flags: postinstall nowait skipifsilent runasoriginaluser unchecked
[CustomMessages]
russian.KitOnly=Этот установщик копирует комплект приложений. Запустите F5 Server отдельно на административном ПК. На игровой станции установите клиентскую службу через F5 Agent. Удаление комплекта не удаляет уже установленные службы и данные.
english.KitOnly=This installer copies the application kit. Use F5 Agent to register PCs, install the client service; start the server separately. Removing the kit does not remove existing services or data.
[Code]
#include "PreviousInstallations.iss"
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then RetirePrevious('F5.DeviceOps.Kit.', ExpandConstant('{autopf}\F5 DeviceOps'), False);
end;

procedure InitializeWizard();
begin
  WizardForm.WelcomeLabel2.Caption := ExpandConstant('{cm:KitOnly}');
end;
