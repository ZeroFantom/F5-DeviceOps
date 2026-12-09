// Only retire registered, standard-path versions of the same product after installation.
// Never remove data folders, managed station components or unrelated installations.
const
  UninstallRoot = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall';

function F5Attributes(Path: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function SafeDirectory(Path: String): Boolean;
var A: LongWord;
begin
  A := F5Attributes(Path);
  Result := (A <> $FFFFFFFF) and ((A and $400) = 0) and ((A and $10) <> 0);
end;

function VersionFolder(Key, Prefix: String; Server: Boolean): String;
var S: String; I, LastDot: Integer;
begin
  Result := '';
  if (Pos(Prefix, Key) <> 1) or (Copy(Key, Length(Key)-3, 4) <> '_is1') then exit;
  S := Copy(Key, Length(Prefix)+1, Length(Key)-Length(Prefix)-4);
  if (Length(S) < 5) or (Length(S) > 40) then exit;
  LastDot := 0;
  for I := 1 to Length(S) do
  begin
    if S[I] = '.' then LastDot := I
    else if Pos(Copy(S,I,1), '0123456789abcdef') = 0 then exit;
  end;
  if Server then
  begin
    if (LastDot < 5) or (Length(S)-LastDot <> 16) then exit;
    S := Copy(S,1,LastDot-1) + '-' + Copy(S,LastDot+1,Length(S));
  end;
  Result := S;
end;

procedure RetirePrevious(Prefix, ProductRoot: String; Server: Boolean);
var Keys: TArrayOfString; I, Code: Integer; Folder, Expected, Registered, Publisher, Command, Exe, Key: String; Failed: Boolean;
begin
  Failed := False;
  if not SafeDirectory(ProductRoot) then exit;
  if not RegGetSubkeyNames(HKLM64, UninstallRoot, Keys) then exit;
  for I := 0 to GetArrayLength(Keys)-1 do
  begin
    Folder := VersionFolder(Keys[I], Prefix, Server);
    if Folder = '' then continue;
    Key := UninstallRoot + '\' + Keys[I];
    Expected := ProductRoot + '\' + Folder;
    if CompareText(Expected, ExpandConstant('{app}')) = 0 then continue;
    if not RegQueryStringValue(HKLM64, Key, 'Publisher', Publisher) or (Publisher <> 'F5 DeviceOps') then continue;
    if not RegQueryStringValue(HKLM64, Key, 'InstallLocation', Registered) then continue;
    if CompareText(RemoveBackslashUnlessRoot(Registered), Expected) <> 0 then continue;
    if not SafeDirectory(Expected) then begin Failed := True; continue; end;
    Exe := Expected + '\unins000.exe';
    if not FileExists(Exe) or ((F5Attributes(Exe) and $400) <> 0) then begin Failed := True; continue; end;
    if not RegQueryStringValue(HKLM64, Key, 'UninstallString', Command) then begin Failed := True; continue; end;
    if (CompareText(Command, '"' + Exe + '"') <> 0) and (CompareText(Command, Exe) <> 0) then begin Failed := True; continue; end;
    Log('Retiring previous F5 installation: ' + Expected);
    if not Exec(Exe, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', Expected, SW_HIDE, ewWaitUntilTerminated, Code) then Failed := True
    else if (Code <> 0) or RegKeyExists(HKLM64, Key) then Failed := True;
  end;
  if Failed then
  begin
    Log('Some previous F5 installations could not be retired. No forced deletion was attempted.');
    if not WizardSilent then MsgBox('Не все старые версии удалось удалить. Закройте старые окна F5 и удалите оставшиеся версии через установленные приложения Windows. Данные не удалены.', mbInformation, MB_OK);
  end;
end;
