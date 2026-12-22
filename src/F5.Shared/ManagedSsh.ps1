$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$r=[Console]::In.ReadToEnd() | ConvertFrom-Json
$ssh=Join-Path $env:ProgramData 'ssh'
$marker=Join-Path $r.root 'managed-ssh.json'
$rule='F5DeviceOps-OpenSSH-Management'
$guard='F5DeviceOps-OpenSSH-InstallGuard'
$cap='OpenSSH.Server~~~~0.0.1.0'
function NoLink($p){if((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Reparse path rejected'}}
function ProtectFile($p){
    $acl=[Security.AccessControl.FileSecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    $admin=[Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    $acl.SetOwner($admin)
    foreach($sid in @('S-1-5-18','S-1-5-32-544')){$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','Allow'))}
    Set-Acl -LiteralPath $p -AclObject $acl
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
    if($bin -notin @((Join-Path $env:SystemRoot 'System32\OpenSSH'),(Join-Path $env:ProgramFiles 'OpenSSH'))){return $false}
    $exe=Join-Path $bin 'sshd.exe'
    NoLink $bin;NoLink $exe
    $svc=Get-CimInstance Win32_Service -Filter "Name='sshd'" -ErrorAction Stop
    $image=[Environment]::ExpandEnvironmentVariables([string]$svc.PathName)
    return $svc.StartName -eq 'LocalSystem' -and $image -in @($exe,('"'+$exe+'"')) -and (Test-Path -LiteralPath $exe -PathType Leaf)
}
function Digest($path){return (Get-FileHash -LiteralPath $path -Algorithm SHA256 -ErrorAction Stop).Hash}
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
function FirewallStoreReady{
    $profiles=@(Get-NetFirewallProfile -PolicyStore ActiveStore -ErrorAction Stop)
    # Profile state controls TCP reachability, not OpenSSH authentication.
    return $profiles.Count -eq 3 -and @($profiles|Where-Object {$_.Enabled -notin @('True','False')}).Count -eq 0
}
function Guard{
    if(-not (Get-NetFirewallRule -Name $guard -ErrorAction SilentlyContinue)){New-NetFirewallRule -Name $guard -DisplayName 'F5 SSH configuration guard' -Direction Inbound -Action Block -Protocol TCP -LocalPort 22 -Profile Any | Out-Null}
    else{Enable-NetFirewallRule -Name $guard}
}
function DisableDefaults{
    foreach($n in @('OpenSSH-Server-In-TCP','sshd')){Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue | Disable-NetFirewallRule}
}
function ConfigLines($p,$ip){
    return @('Port 22','PubkeyAuthentication yes','PasswordAuthentication no','AuthenticationMethods publickey','PermitEmptyPasswords no','AllowTcpForwarding no','AllowAgentForwarding no','GatewayPorts no',('AllowUsers '+$p.adminUser+'@'+$ip),'AuthorizedKeysFile __PROGRAMDATA__/ssh/administrators_authorized_keys','Subsystem sftp sftp-server.exe')
}
function StageConfig($p,$ip){
    # The installer can start sshd before returning. Do not rely on the install
    # guard when profiles are off. No login key exists until the service is stopped.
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
    if(-not (FirewallStoreReady)){return $false}
    $rules=@(Get-NetFirewallRule -PolicyStore ActiveStore -Direction Inbound -Enabled True -ErrorAction Stop)
    if(@($rules|Where-Object {$_.Name -in @($guard,'sshd','OpenSSH-Server-In-TCP')}).Count){return $false}
    $allowed=@($rules|Where-Object {$_.Name -eq $rule -and $_.Action -eq 'Allow'})
    if($allowed.Count -ne 1){return $false}
    $addresses=@(($allowed[0]|Get-NetFirewallAddressFilter -ErrorAction Stop).RemoteAddress)
    $port=$allowed[0]|Get-NetFirewallPortFilter -ErrorAction Stop
    if($addresses.Count -ne 1 -or $addresses[0] -ne $ip -or $port.Protocol -ne 'TCP' -or ($port.LocalPort -join ',') -ne '22'){return $false}
    return (CheckConfig $exe $cfg)
}
function ScopeRule($ip){
    DisableDefaults
    if(Get-NetFirewallRule -Name $rule -ErrorAction SilentlyContinue){Remove-NetFirewallRule -Name $rule}
    New-NetFirewallRule -Name $rule -DisplayName 'F5 OpenSSH trusted management host' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 22 -RemoteAddress $ip -Profile Any | Out-Null
}
if($r.machine -ine $env:COMPUTERNAME -or -not ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))){throw 'Administrator/machine check failed'}
NoLink $env:ProgramData;NoLink $ssh;NoLink $r.root;NoLink $marker
if($r.mode -eq 'disable'){
    if(-not (Test-Path -LiteralPath $marker)){throw 'Not F5 managed'}
    Guard;Set-Service sshd -StartupType Disabled;Stop-Service sshd -ErrorAction SilentlyContinue
    Get-NetFirewallRule -Name $rule -ErrorAction SilentlyContinue | Disable-NetFirewallRule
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
    Guard
    try{Stop-Service sshd;WriteConfig $p $ip $bin;ScopeRule $ip;Start-Service sshd;$m.ip=$ip;[IO.File]::WriteAllText($marker,($m|ConvertTo-Json -Depth 4 -Compress));Remove-NetFirewallRule -Name $guard}
    catch{Stop-Service sshd -ErrorAction SilentlyContinue;throw}
    exit 0
}
if($r.mode -ne 'install'){throw 'Invalid mode'}
$p=$r.profile
if(-not (ValidProfile $p)){throw 'Invalid SSH profile'}
try{if(-not (LocalAdmin $p.adminUser)){exit 27}}catch{exit 27}
if((Get-Service sshd -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $marker)){exit 28}
try{
    $stageEmpty=Test-Path -LiteralPath $ssh
    if($stageEmpty -and -not (EmptySshFolder $ssh)){exit 28}
    if([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 22){exit 28}
}catch{exit 28}
foreach($n in @($rule,$guard,'OpenSSH-Server-In-TCP','sshd')){if(Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue){exit 28}}
$bin=Join-Path $env:SystemRoot 'System32\OpenSSH'
$msiBin=Join-Path $env:ProgramFiles 'OpenSSH'
foreach($dir in @($bin,$msiBin)){if(Test-Path -LiteralPath (Join-Path $dir 'sshd.exe')){exit 28}}
try{
    if(-not (FirewallStoreReady)){exit 38}
    Guard
    $block=Get-NetFirewallRule -Name $guard -PolicyStore ActiveStore -ErrorAction Stop
    if($block.Enabled -ne 'True' -or $block.Direction -ne 'Inbound' -or $block.Action -ne 'Block'){exit 38}
}catch{exit 38}
$installed=$false
$attempted=$false
$backup=$null
# Report only a bounded stage code to Setup. Never relay exception text or command output.
$failure=31
try{
    try{
        $state=(Get-WindowsCapability -Online -Name $cap -ErrorAction Stop).State
        if($state -in @('InstallPending','UninstallPending')){$failure=32;throw 'Restart required'}
        if($state -eq 'Installed'){$failure=28;throw 'Existing OpenSSH installation'}
        # Do not inherit a pre-existing ProgramData directory or its ACL.
        if($stageEmpty){
            $failure=28
            $backup=$ssh+'.f5-empty-'+[guid]::NewGuid().ToString('N')
            StageEmptySsh $ssh $backup
            $failure=31
        }
        if(Test-Path -LiteralPath $ssh){$failure=28;throw 'SSH folder appeared'}
        $failure=28
        StageConfig $p $ip
        $attempted=$true
        $failure=31
        $result=Add-WindowsCapability -Online -Name $cap -ErrorAction Stop
        if($result.RestartNeeded){$failure=32;throw 'Restart required'}
        $state=(Get-WindowsCapability -Online -Name $cap).State
        if($state -eq 'InstallPending'){$failure=32;throw 'Restart required'}
        if($state -ne 'Installed'){throw 'Capability unavailable'}
    }catch{
        if($failure -in @(28,32)){throw}
        if(-not $p.allowPreviewMsi -or (Get-Service sshd -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath (Join-Path $bin 'sshd.exe'))){throw}
        if(-not $attempted){
            $failure=28
            if($stageEmpty){
                $backup=$ssh+'.f5-empty-'+[guid]::NewGuid().ToString('N')
                StageEmptySsh $ssh $backup
            }
            StageConfig $p $ip
            $attempted=$true
        }
        if(-not (StagedConfig $p $ip) -or [IO.Directory]::GetFileSystemEntries($ssh).Length -ne 1){$failure=28;throw 'Unexpected SSH data'}
        $failure=33
        $tmp=Join-Path $r.root ('openssh-'+[guid]::NewGuid().ToString('N')+'.msi')
        try{
            [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
            Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/PowerShell/Win32-OpenSSH/releases/download/10.4.0.0p1-Preview/OpenSSH-Win64-v10.4.0.0.msi' -OutFile $tmp -TimeoutSec 120
            $failure=34
            if((Get-Item -LiteralPath $tmp).Length -ne 6889472 -or (Get-FileHash -LiteralPath $tmp -Algorithm SHA256).Hash -ine '788d8643464a01eb63640a2fd746f9ed23d106b5a901a35f88dc8cd40e446ac9'){throw 'MSI digest mismatch'}
            $sig=Get-AuthenticodeSignature -LiteralPath $tmp
            if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)'){throw 'Microsoft signature not confirmed'}
            $failure=35
            $proc=Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\msiexec.exe') -ArgumentList @('/i',('"'+$tmp+'"'),'ADDLOCAL=Server','/qn','/norestart') -Wait -PassThru
            if($proc.ExitCode -in @(1641,3010)){$failure=32;throw 'Restart required'}
            if($proc.ExitCode -ne 0){throw 'MSI install not completed'}
        }finally{Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue}
        $bin=Join-Path $env:ProgramFiles 'OpenSSH'
    }
    $failure=36
    for($i=0;$i -lt 10 -and -not (Get-Service sshd -ErrorAction SilentlyContinue);$i++){Start-Sleep -Milliseconds 500}
    if(-not (ServiceMatches $bin)){throw 'Unconfirmed SSH service'}
    $installed=$true
    Set-Service sshd -StartupType Disabled
    Stop-Service sshd -ErrorAction Stop
    $failure=38
    DisableDefaults
    $failure=37
    NoLink $bin
    if(-not (StagedConfig $p $ip)){$failure=28;throw 'Unexpected server configuration'}
    if(Test-Path -LiteralPath (Join-Path $ssh 'administrators_authorized_keys')){$failure=28;throw 'Unexpected authorized keys'}
    ProtectDirectory $ssh
    WriteConfig $p $ip $bin
    $pub=Join-Path $ssh 'ssh_host_ed25519_key.pub'
    NoLink $pub;ProtectFile $pub
    $failure=38
    ScopeRule $ip
    $failure=37
    [IO.File]::WriteAllText($marker,(@{schema=1;machine=$env:COMPUTERNAME;ip=$ip;profile=$p;bin=$bin;serverHash=(Digest (Join-Path $bin 'sshd.exe'));hostHash=(Digest $pub)}|ConvertTo-Json -Depth 4 -Compress));ProtectFile $marker
    $failure=36
    Set-Service sshd -StartupType Automatic
    Start-Service sshd
    (Get-Service sshd -ErrorAction Stop).WaitForStatus('Running',[TimeSpan]::FromSeconds(10))
    $failure=38
    Remove-NetFirewallRule -Name $guard
}catch{
    try{
        if($installed -and (ServiceMatches $bin)){Set-Service sshd -StartupType Disabled;Stop-Service sshd -ErrorAction SilentlyContinue}
        # Only undo the guard created by this invocation before any server exists.
        elseif(-not $attempted){Remove-NetFirewallRule -Name $guard}
        elseif($failure -notin @(28,32) -and -not (Get-Service sshd -ErrorAction SilentlyContinue) -and
               -not (Test-Path -LiteralPath (Join-Path $bin 'sshd.exe')) -and
               -not (Test-Path -LiteralPath (Join-Path $msiBin 'sshd.exe'))){
            if((StagedConfig $p $ip) -and [IO.Directory]::GetFileSystemEntries($ssh).Length -eq 1){
                [IO.File]::Delete((Join-Path $ssh 'sshd_config'))
                [IO.Directory]::Delete($ssh,$false)
                Remove-NetFirewallRule -Name $guard
            }
        }
    }
    catch{exit 36}
    exit $failure
}finally{
    if($backup){FinishEmptySsh $ssh $backup}
}
