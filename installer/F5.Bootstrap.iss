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
OutputDir=..\dist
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
[Run]
Filename: "{app}\updater\F5.Updater.exe"; WorkingDir: "{app}\updater"; Check: FreshStation; Flags: waituntilterminated skipifsilent runascurrentuser
Filename: "{app}\agent\F5.Agent.exe"; Parameters: "--station-upgrade"; WorkingDir: "{app}\agent"; Check: ExistingStation; Flags: waituntilterminated skipifsilent runascurrentuser
[Code]
var
  InstalledAtStart: Boolean;

function ExistingStation(): Boolean;
begin
  Result := InstalledAtStart;
end;

function FreshStation(): Boolean;
begin
  Result := not InstalledAtStart;
end;

function InitializeSetup(): Boolean;
begin
  InstalledAtStart := DirExists(ExpandConstant('{autopf}\F5-DeviceOps-Service'));
  Result := True;
end;
