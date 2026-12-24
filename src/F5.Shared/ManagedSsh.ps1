$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$r=[Console]::In.ReadToEnd() | ConvertFrom-Json
$ssh=Join-Path $env:ProgramData 'ssh'
$marker=Join-Path $r.root 'managed-ssh.json'
$cap='OpenSSH.Server~~~~0.0.1.0'
# Some Windows images have DISM.exe but no working PowerShell DISM module.
# Never attempt a second installer after a pending restart or a partial install.
function CapabilityState {
    try {
        $entry=Get-WindowsCapability -Online -Name $cap -ErrorAction Stop
        if($entry -and [string]$entry.State){return [string]$entry.State}
    } catch {}
    return 'Unknown'
}
function DismCapability {
    $dism=Join-Path $env:SystemRoot 'System32\dism.exe'
    & $dism /Online /Add-Capability "/CapabilityName:$cap" /NoRestart /Quiet | Out-Null
    return $LASTEXITCODE
}
function InstallCapability($state){
    if($state -ne 'Unknown'){
        $result=Add-WindowsCapability -Online -Name $cap -ErrorAction Stop
        if($result.RestartNeeded){return 'Restart'}
    } else {
        $code=DismCapability
        if($code -in @(1641,3010)){return 'Restart'}
        if($code -ne 0){return 'Unavailable'}
    }
    $after=CapabilityState
    if($after -in @('InstallPending','UninstallPending')){return 'Restart'}
    # DISM success alone is not evidence. The caller verifies the exact service
    # path and account before configuring it, even with no capability listing.
    if($after -in @('Installed','Unknown')){return 'VerifyService'}
    return 'Unavailable'
}
function NoLink($p){if((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Reparse path rejected'}}
function ProtectFile($p){
    $acl=[Security.AccessControl.FileSecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    $admin=[Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $acl.SetOwner($admin)
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','Allow'))}
    Set-Acl -LiteralPath $p -AclObject $acl
}
function ProtectHostKeys($dir){
    # ssh-keygen -A can grant the interactive installer account access.
    # LocalSystem sshd rejects these keys even when the installer's -t succeeds.
    NoLink $dir
    foreach($key in (Get-ChildItem -LiteralPath $dir -Force -File -Filter 'ssh_host_*_key')){
        if($key.Name -cnotmatch '\Assh_host_[a-z0-9_]+_key\z'){continue}
        NoLink $key.FullName
        ProtectFile $key.FullName
    }
}
function ProtectDirectory($path){
    $acl=[Security.AccessControl.DirectorySecurity]::new()
    $acl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)')
    Set-Acl -LiteralPath $path -AclObject $acl
}
function TrustedPath($path){
    NoLink $path
    $acl=Get-Acl -LiteralPath $path
    $admins=@('S-1-5-18','S-1-5-32-544')
    if($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $admins){return $false}
    $system=$false;$administrator=$false
    foreach($ace in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){
        if($ace.AccessControlType -ne 'Allow'){continue}
        if($ace.IdentityReference.Value -notin $admins){return $false}
        if($ace.IdentityReference.Value -eq $admins[0]){$system=$true}
        if($ace.IdentityReference.Value -eq $admins[1]){$administrator=$true}
    }
    return $system -and $administrator
}
function LocalAdmin($user){
    try{
        $account=Get-LocalUser -Name $user -ErrorAction Stop
        if($account.Enabled -ne $true -or $account.Name -ine $user){return $false}
        $members=@(Get-LocalGroupMember -SID ([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')) -ErrorAction Stop)
        return @($members | Where-Object {$_.SID.Value -eq $account.SID.Value}).Count -eq 1
    }catch{
        # LocalAccounts can fail to enumerate a group containing orphaned domain SIDs.
        # Ask for the same direct SID membership starting at the local account.
        $accounts=@(Get-CimInstance Win32_UserAccount -Filter "LocalAccount=TRUE AND Name='$user'" -ErrorAction Stop)
        if($accounts.Count -ne 1 -or $accounts[0].Name -ine $user -or $accounts[0].Disabled -ne $false -or $accounts[0].Lockout -ne $false){return $false}
        $groups=@(Get-CimAssociatedInstance -InputObject $accounts[0] -Association Win32_GroupUser -ResultClassName Win32_Group -ErrorAction Stop)
        return @($groups | Where-Object {$_.LocalAccount -and $_.SID -eq 'S-1-5-32-544'}).Count -eq 1
    }
}
function ServiceMatches($bin){
    if(-not (AllowedBin $bin)){return $false}
    $exe=Join-Path $bin 'sshd.exe'
    NoLink $bin;NoLink $exe
    $svc=Get-CimInstance Win32_Service -Filter "Name='sshd'" -ErrorAction Stop
    $image=[Environment]::ExpandEnvironmentVariables([string]$svc.PathName)
    return $svc.StartName -eq 'LocalSystem' -and $image -in @($exe,('"'+$exe+'"')) -and (Test-Path -LiteralPath $exe -PathType Leaf)
}
function Digest($path){
    $sha=[Security.Cryptography.SHA256]::Create()
    try{
        $file=[IO.File]::OpenRead($path)
        try{return [BitConverter]::ToString($sha.ComputeHash($file)).Replace('-','')}
        finally{$file.Dispose()}
    }finally{$sha.Dispose()}
}
function EmptySshFolder($path){
    $item=Get-Item -Force -LiteralPath $path -ErrorAction Stop
    return ($item.PSIsContainer -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and
        [IO.Directory]::GetFileSystemEntries($path).Length -eq 0)
}
function StageEmptySsh($path,$backup){
    if(-not (EmptySshFolder $path)){throw 'Existing SSH data'}
    [IO.Directory]::Move($path,$backup)
    if(-not (EmptySshFolder $backup)){throw 'SSH folder changed'}
}
function FinishEmptySsh($path,$backup){
    if(-not [IO.Directory]::Exists($backup)){return}
    if(-not (Test-Path -LiteralPath $path)){[IO.Directory]::Move($backup,$path)}
    elseif(EmptySshFolder $backup){[IO.Directory]::Delete($backup,$false)}
}
function ConfigLines($p,$ip){
    return @('Port 22','PubkeyAuthentication yes','PasswordAuthentication no','AuthenticationMethods publickey','PermitEmptyPasswords no','AllowTcpForwarding no','AllowAgentForwarding no','GatewayPorts no',('AllowUsers '+$p.adminUser+'@'+$ip),'AuthorizedKeysFile __PROGRAMDATA__/ssh/administrators_authorized_keys','Subsystem sftp sftp-server.exe')
}
function StageConfig($p,$ip){
    # Authenticate in sshd itself. Never change Windows firewall policy.
    # The installer may start sshd. No login key exists until it is stopped.
    New-Item -ItemType Directory -Path $ssh -ErrorAction Stop | Out-Null
    NoLink $ssh
    ProtectDirectory $ssh
    if(-not (EmptySshFolder $ssh)){throw 'Unexpected SSH data'}
    $file=Join-Path $ssh 'sshd_config'
    [IO.File]::WriteAllLines($file,[string[]](ConfigLines $p $ip),[Text.UTF8Encoding]::new($false))
    ProtectFile $file
}
function StagedConfig($p,$ip){
    NoLink $ssh
    $file=Join-Path $ssh 'sshd_config'
    NoLink $file
    return (TrustedPath $ssh) -and (TrustedPath $file) -and
        [IO.File]::ReadAllText($file) -ceq (((ConfigLines $p $ip) -join [Environment]::NewLine)+[Environment]::NewLine)
}
function WriteConfig($p,$ip,$bin){
    $cfg=Join-Path $ssh 'sshd_config'
    $keys=Join-Path $ssh 'administrators_authorized_keys'
    NoLink $cfg;NoLink $keys
    $lines=ConfigLines $p $ip
    [IO.File]::WriteAllLines($cfg,[string[]]$lines,[Text.UTF8Encoding]::new($false));ProtectFile $cfg
    [IO.File]::WriteAllText($keys,('from="'+$ip+'" '+$p.publicKey+[Environment]::NewLine),[Text.UTF8Encoding]::new($false));ProtectFile $keys
    & (Join-Path $bin 'ssh-keygen.exe') -A
    if($LASTEXITCODE -ne 0){throw 'Host key generation failed'}
    ProtectHostKeys $ssh
    & (Join-Path $bin 'sshd.exe') -t -f $cfg
    if($LASTEXITCODE -ne 0){throw 'SSHD configuration invalid'}
}
function ValidProfile($p){
    return $p.adminUser -cmatch '\A[a-z0-9][a-z0-9_.-]{0,19}\z' -and $p.publicKey -cmatch '\Assh-ed25519 [A-Za-z0-9+/]{68}\z'
}
function CheckConfig($exe,$cfg){
    & $exe -t -f $cfg | Out-Null
    return $LASTEXITCODE -eq 0
}
function AutomaticStopped($service){
    return $service.StartType -eq 'Automatic' -and $service.Status -eq 'Stopped'
}
function CanResume($m,$ip){
    if(-not (ValidProfile $m.profile) -or -not (ServiceMatches $m.bin)){return $false}
    $cfg=Join-Path $ssh 'sshd_config'
    $keys=Join-Path $ssh 'administrators_authorized_keys'
    $pub=Join-Path $ssh 'ssh_host_ed25519_key.pub'
    $exe=Join-Path $m.bin 'sshd.exe'
    foreach($path in @($r.root,$marker,$ssh,$cfg,$keys,$pub,(Join-Path $ssh 'ssh_host_ed25519_key'))){
        if(-not (TrustedPath $path)){return $false}
    }
    if((Digest $exe) -ne $m.serverHash -or (Digest $pub) -ne $m.hostHash){return $false}
    if([IO.File]::ReadAllText($cfg) -cne (((ConfigLines $m.profile $ip) -join [Environment]::NewLine)+[Environment]::NewLine)){return $false}
    if([IO.File]::ReadAllText($keys) -cne ('from="'+$ip+'" '+$m.profile.publicKey+[Environment]::NewLine)){return $false}
    if(-not (LocalAdmin $m.profile.adminUser)){return $false}
    return (CheckConfig $exe $cfg)
}
# The release pins one Microsoft build. Never resolve "latest" on a workstation.
$packageVersion=[version]'10.4.0.0'
function MicrosoftFile($path){
    NoLink $path
    $sig=Get-AuthenticodeSignature -LiteralPath $path
    return $sig.Status -eq 'Valid' -and $sig.SignerCertificate.Subject -match '(^|,\s*)O=Microsoft Corporation(,|$)'
}
function FileVersion($path){
    $v=[Diagnostics.FileVersionInfo]::GetVersionInfo($path)
    if($v.FileMajorPart -lt 1){throw 'Unknown file version'}
    return [version]::new($v.FileMajorPart,$v.FileMinorPart,$v.FileBuildPart,$v.FilePrivatePart)
}
function AllowedBin($bin){
    if(-not $bin){return $false}
    if($bin -in @((Join-Path $env:SystemRoot 'System32\OpenSSH'),(Join-Path $env:ProgramFiles 'OpenSSH'),(Join-Path $env:ProgramFiles 'OpenSSH-Win64'))){return $true}
    return [IO.Path]::GetDirectoryName($bin) -eq $env:ProgramFiles -and
        [IO.Path]::GetFileName($bin) -cmatch '^F5-OpenSSH-\d+\.\d+\.\d+\.\d+-[0-9a-f]{32}$'
}
function ExpandPackage($archive,$dest){
    if((Get-Item -LiteralPath $archive).Length -ne 6021393 -or
       (Digest $archive) -ine 'b67ff8becd203502190ec42ac7787c24c2cd3325ed7700485fe7a1c83d2a7957'){throw 'OpenSSH ZIP digest mismatch'}
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead($archive)
    try{
        # Do not run install-sshd.ps1: it removes both existing Windows services.
        foreach($file in 'sshd.exe','sshd-auth.exe','sshd-session.exe','ssh-shellhost.exe','ssh-keygen.exe','ssh.exe','scp.exe','sftp.exe','sftp-server.exe','libcrypto.dll','moduli','sshd_config_default','LICENSE.txt','NOTICE.txt'){
            $entry=$zip.GetEntry('OpenSSH-Win64/'+$file)
            $out=Join-Path $dest $file
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$out,$false)
            if($file -match '\.(exe|dll)$' -and -not (MicrosoftFile $out)){throw 'Invalid Microsoft signature'}
        }
    }finally{$zip.Dispose()}
    if((FileVersion (Join-Path $dest 'sshd.exe')) -ne $packageVersion){throw 'OpenSSH version mismatch'}
}
function FetchPackage {
    $id=[guid]::NewGuid().ToString('N')
    $archive=Join-Path $r.root ('openssh-'+$id+'.zip')
    $dest=Join-Path $env:ProgramFiles ('F5-OpenSSH-'+$packageVersion+'-'+$id)
    $script:failure=33
    try{
        [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/PowerShell/Win32-OpenSSH/releases/download/10.4.0.0p1-Preview/OpenSSH-Win64.zip' -OutFile $archive -TimeoutSec 120
        $script:failure=34
        NoLink $env:ProgramFiles
        New-Item -ItemType Directory -Path $dest -ErrorAction Stop | Out-Null
        $script:staging=$dest
        NoLink $dest
        $acl=[Security.AccessControl.DirectorySecurity]::new()
        $acl.SetSecurityDescriptorSddlForm('O:BAG:BAD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;0x1200a9;;;AU)')
        Set-Acl -LiteralPath $dest -AclObject $acl
        ExpandPackage $archive $dest
        return $dest
    }finally{Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue}
}
function ClearStaging {
    if($script:staging){
        NoLink $script:staging
        [IO.Directory]::Delete($script:staging,$true)
        $script:staging=$null
    }
}
function RegisterPackage($bin){
    $path=Join-Path $bin 'sshd.exe'
    New-Service -Name sshd -DisplayName 'OpenSSH SSH Server' -BinaryPathName ('"'+$path+'"') -StartupType Disabled -ErrorAction Stop | Out-Null
    $script:staging=$null
    # Match the service privilege list from Microsoft's Win32-OpenSSH installer.
    & (Join-Path $env:SystemRoot 'System32\sc.exe') privs sshd SeAssignPrimaryTokenPrivilege/SeTcbPrivilege/SeBackupPrivilege/SeRestorePrivilege/SeImpersonatePrivilege | Out-Null
    if($LASTEXITCODE -ne 0){throw 'Failed to restrict service privileges'}
}
function ChangeImage($original,$image){
    $service=Get-CimInstance Win32_Service -Filter "Name='sshd'" -ErrorAction Stop
    if($service.PathName -cne $original -or $service.StartName -ne 'LocalSystem' -or $service.State -ne 'Stopped'){throw 'Service changed'}
    $change=Invoke-CimMethod -InputObject $service -MethodName Change -Arguments @{PathName=$image}
    if($change.ReturnValue -ne 0){throw 'Service change failed'}
}
function StartVerified {
    Start-Service sshd -ErrorAction Stop
    (Get-Service sshd -ErrorAction Stop).WaitForStatus('Running',[TimeSpan]::FromSeconds(10))
    Start-Sleep -Seconds 2
    if((Get-Service sshd).Status -ne 'Running'){throw 'Service exited'}
}
function CommitPackage($old,$bin,$running,$m){
    $next='"'+(Join-Path $bin 'sshd.exe')+'"'
    $changed=$false
    try{
        if($running){Stop-Service sshd -ErrorAction Stop}
        ChangeImage $old $next
        $changed=$true
        $script:staging=$null
        if(-not (ServiceMatches $bin)){throw 'Unexpected service image'}
        if($running){StartVerified}
        if($m){
            $m.bin=$bin
            $m.serverHash=Digest (Join-Path $bin 'sshd.exe')
            $temp=$marker+'.'+[guid]::NewGuid().ToString('N')
            try{
                [IO.File]::WriteAllText($temp,($m|ConvertTo-Json -Depth 4 -Compress))
                ProtectFile $temp
                [IO.File]::Replace($temp,$marker,($temp+'.previous'))
            }finally{
                Remove-Item -LiteralPath $temp,($temp+'.previous') -Force -ErrorAction SilentlyContinue
            }
        }
    }catch{
        $script:failure=44
        if($changed){
            Stop-Service sshd -ErrorAction Stop
            ChangeImage $next $old
            $script:staging=$bin
        }
        if($running -and (Get-Service sshd).Status -ne 'Running'){
            if((Get-CimInstance Win32_Service -Filter "Name='sshd'").PathName -cne $old){throw 'Service changed'}
            StartVerified
        }
        $script:failure=43
        throw
    }
}
function UpdatePackage($p){
    $script:failure=28
    $service=Get-CimInstance Win32_Service -Filter "Name='sshd'" -ErrorAction Stop
    $old=[string]$service.PathName
    $exe=[Environment]::ExpandEnvironmentVariables($old).Trim('"')
    $bin=[IO.Path]::GetDirectoryName($exe)
    if($service.State -notin @('Running','Stopped') -or -not (ServiceMatches $bin) -or
       -not (MicrosoftFile $exe)){throw 'Nonstandard service'}
    $cfg=Join-Path $ssh 'sshd_config'
    NoLink $cfg
    if(-not (Test-Path -LiteralPath $cfg -PathType Leaf)){throw 'Missing SSH configuration'}
    $m=$null
    if(Test-Path -LiteralPath $marker){
        if(-not (TrustedPath $r.root) -or -not (TrustedPath $marker) -or (Get-Item -LiteralPath $marker).Length -gt 4096){throw 'Unsafe marker'}
        $m=Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json
        if($m.machine -ine $env:COMPUTERNAME -or $m.schema -ne 1 -or $m.bin -ine $bin -or
           $m.profile.adminUser -ine $p.adminUser -or $m.profile.publicKey -cne $p.publicKey -or
           -not (CanResume $m $m.ip)){throw 'Ownership or configuration changed'}
    }
    $running=$service.State -eq 'Running'
    $version=FileVersion $exe
    if($p.useGitHubPackage -eq $true -and $version -lt $packageVersion){
        $new=FetchPackage
        $script:failure=37
        if(-not (CheckConfig (Join-Path $new 'sshd.exe') $cfg)){throw 'New server rejected configuration'}
        $script:failure=28
        if(-not (ServiceMatches $bin) -or (FileVersion $exe) -ne $version -or
           (Get-Service sshd).Status -ne $service.State -or ($m -and -not (CanResume $m $m.ip))){throw 'Service changed'}
        $script:failure=36
        CommitPackage $old $new $running $m
    }
    if(-not $running){return 42}
    if(-not $m){return 41}
    return 0
}
if($r.machine -ine $env:COMPUTERNAME -or -not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))){throw 'Administrator/machine check failed'}
NoLink $env:ProgramData;NoLink $ssh;NoLink $r.root;NoLink $marker
if($r.mode -eq 'disable'){
    if(-not (Test-Path -LiteralPath $marker)){throw 'Not F5 managed'}
    Set-Service sshd -StartupType Disabled;Stop-Service sshd -ErrorAction SilentlyContinue
    exit 0
}
$ip=[Net.IPAddress]::Parse($r.ip);$b=$ip.GetAddressBytes()
if($b.Length -ne 4 -or $ip.ToString() -ne $r.ip -or -not ($b[0] -eq 10 -or ($b[0] -eq 172 -and $b[1] -ge 16 -and $b[1] -le 31) -or ($b[0] -eq 192 -and $b[1] -eq 168))){throw 'Private IPv4 required'}
$ip=$ip.ToString()
if($r.mode -eq 'refresh'){
    if(-not (Test-Path -LiteralPath $marker)){exit 0}
    if(-not (TrustedPath $r.root) -or -not (TrustedPath $marker) -or (Get-Item -LiteralPath $marker).Length -gt 4096){exit 0}
    $m=Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json
    if($m.machine -ine $env:COMPUTERNAME -or $m.schema -ne 1){throw 'Invalid ownership marker'}
    if($r.profile -and ($m.profile.adminUser -ine $r.profile.adminUser -or $m.profile.publicKey -cne $r.profile.publicKey)){throw 'Policy changed'}
    $srv=Get-Service sshd
    if($srv.StartType -ne 'Automatic'){exit 0}
    if($m.ip -eq $ip){
        if((AutomaticStopped $srv) -and $m.serverHash -and $m.hostHash -and (CanResume $m $ip)){
            $srv=Get-Service sshd
            if((AutomaticStopped $srv) -and (ServiceMatches $m.bin)){Start-Service sshd}
        }
        exit 0
    }
    if($srv.Status -ne 'Running' -or -not (CanResume $m $m.ip)){exit 0}
    $p=$m.profile;$bin=$m.bin
    try{Stop-Service sshd;WriteConfig $p $ip $bin;Start-Service sshd;$m.ip=$ip;[IO.File]::WriteAllText($marker,($m|ConvertTo-Json -Depth 4 -Compress))}
    catch{Stop-Service sshd -ErrorAction SilentlyContinue;throw}
    exit 0
}
if($r.mode -ne 'install'){throw 'Invalid mode'}
$p=$r.profile
if(-not (ValidProfile $p)){throw 'Invalid SSH profile'}
try{if(-not (LocalAdmin $p.adminUser)){exit 27}}catch{exit 27}
if(Get-Service sshd -ErrorAction SilentlyContinue){
    # The scheduled repair must never upgrade or adopt an existing installation.
    if($r.missingOnly -eq $true){exit 28}
    try{$result=UpdatePackage $p}
    catch{exit $failure}
    finally{ClearStaging}
    exit $result
}
if(Test-Path -LiteralPath $marker){exit 28}
try{
    $stageEmpty=Test-Path -LiteralPath $ssh
    if($stageEmpty -and -not (EmptySshFolder $ssh)){exit 28}
    if([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 22){exit 28}
}catch{exit 28}
$bin=Join-Path $env:SystemRoot 'System32\OpenSSH'
$msiBin=Join-Path $env:ProgramFiles 'OpenSSH'
foreach($dir in @($bin,$msiBin,(Join-Path $env:ProgramFiles 'OpenSSH-Win64'))){if(Test-Path -LiteralPath (Join-Path $dir 'sshd.exe')){exit 28}}
$installed=$false
$attempted=$false
$backup=$null
# Report only a bounded stage code to Setup. Never relay exception text or command output.
$failure=31
try{
    if($p.useGitHubPackage -eq $true){
        $bin=FetchPackage
    }else{
        $state=CapabilityState
        if($state -in @('InstallPending','UninstallPending')){$failure=32;throw 'Restart required'}
        if($state -eq 'Installed'){$failure=28;throw 'Existing OpenSSH installation'}
    }
    $failure=28
    if($stageEmpty){
        $backup=$ssh+'.f5-empty-'+[guid]::NewGuid().ToString('N')
        StageEmptySsh $ssh $backup
    }
    if((Test-Path -LiteralPath $ssh) -or (Get-Service sshd -ErrorAction SilentlyContinue)){throw 'SSH installation changed'}
    $failure=37
    StageConfig $p $ip
    $attempted=$true
    if($p.useGitHubPackage -eq $true){
        $failure=36
        RegisterPackage $bin
    }else{
        $failure=if($state -eq 'Unknown'){39}else{31}
        $result=InstallCapability $state
        if($result -eq 'Restart'){$failure=32;throw 'Restart required'}
        if($result -ne 'VerifyService'){throw 'Capability unavailable'}
    }
    $failure=36
    for($i=0;$i -lt 20 -and -not (Get-Service sshd -ErrorAction SilentlyContinue);$i++){Start-Sleep -Milliseconds 500}
    if(-not (ServiceMatches $bin)){throw 'Unconfirmed SSH service'}
    $installed=$true
    Set-Service sshd -StartupType Disabled
    Stop-Service sshd -ErrorAction Stop
    $failure=37
    NoLink $bin
    if(-not (StagedConfig $p $ip)){$failure=28;throw 'Unexpected server configuration'}
    if(Test-Path -LiteralPath (Join-Path $ssh 'administrators_authorized_keys')){$failure=28;throw 'Unexpected authorized keys'}
    ProtectDirectory $ssh
    WriteConfig $p $ip $bin
    $pub=Join-Path $ssh 'ssh_host_ed25519_key.pub'
    NoLink $pub;ProtectFile $pub
    [IO.File]::WriteAllText($marker,(@{schema=1;machine=$env:COMPUTERNAME;ip=$ip;profile=$p;bin=$bin;serverHash=(Digest (Join-Path $bin 'sshd.exe'));hostHash=(Digest $pub)}|ConvertTo-Json -Depth 4 -Compress));ProtectFile $marker
    $failure=36
    Set-Service sshd -StartupType Automatic
    StartVerified
}catch{
    try{
        if($installed -and (ServiceMatches $bin)){Set-Service sshd -StartupType Disabled;Stop-Service sshd -ErrorAction SilentlyContinue}
        elseif($attempted -and $failure -notin @(28,32,36) -and -not (Get-Service sshd -ErrorAction SilentlyContinue) -and
               -not (Test-Path -LiteralPath (Join-Path $bin 'sshd.exe')) -and
               -not (Test-Path -LiteralPath (Join-Path $msiBin 'sshd.exe'))){
            if((StagedConfig $p $ip) -and [IO.Directory]::GetFileSystemEntries($ssh).Length -eq 1){
                [IO.File]::Delete((Join-Path $ssh 'sshd_config'))
                [IO.Directory]::Delete($ssh,$false)
            }
        }
    }
    catch{exit 36}
    exit $failure
}finally{
    ClearStaging
    if($backup){FinishEmptySsh $ssh $backup}
}
