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
function Guard{
    if(-not (Get-NetFirewallRule -Name $guard -ErrorAction SilentlyContinue)){New-NetFirewallRule -Name $guard -DisplayName 'F5 SSH configuration guard' -Direction Inbound -Action Block -Protocol TCP -LocalPort 22 -Profile Any | Out-Null}
    else{Enable-NetFirewallRule -Name $guard}
}
function DisableDefaults{
    foreach($n in @('OpenSSH-Server-In-TCP','sshd')){Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue | Disable-NetFirewallRule}
}
function WriteConfig($p,$ip,$bin){
    $cfg=Join-Path $ssh 'sshd_config'
    $keys=Join-Path $ssh 'administrators_authorized_keys'
    NoLink $cfg;NoLink $keys
    $lines=@('Port 22','PubkeyAuthentication yes','PasswordAuthentication no','AuthenticationMethods publickey','PermitEmptyPasswords no','AllowTcpForwarding no','AllowAgentForwarding no','GatewayPorts no',('AllowUsers '+$p.adminUser+'@'+$ip),'AuthorizedKeysFile __PROGRAMDATA__/ssh/administrators_authorized_keys','Subsystem sftp sftp-server.exe')
    [IO.File]::WriteAllLines($cfg,[string[]]$lines,[Text.UTF8Encoding]::new($false));ProtectFile $cfg
    [IO.File]::WriteAllText($keys,('from="'+$ip+'" '+$p.publicKey+[Environment]::NewLine),[Text.UTF8Encoding]::new($false));ProtectFile $keys
    & (Join-Path $bin 'ssh-keygen.exe') -A
    if($LASTEXITCODE -ne 0){throw 'Host key generation failed'}
    & (Join-Path $bin 'sshd.exe') -t -f $cfg
    if($LASTEXITCODE -ne 0){throw 'SSHD configuration invalid'}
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
    $m=Get-Content -LiteralPath $marker -Raw | ConvertFrom-Json
    if($m.machine -ine $env:COMPUTERNAME -or $m.schema -ne 1){throw 'Invalid ownership marker'}
    if((Get-Service sshd).StartType -eq 'Disabled'){exit 0}
    if($m.ip -eq $ip){exit 0}
    $p=$m.profile;$bin=$m.bin
    Guard
    try{Stop-Service sshd;WriteConfig $p $ip $bin;ScopeRule $ip;Start-Service sshd;$m.ip=$ip;[IO.File]::WriteAllText($marker,($m|ConvertTo-Json -Depth 4 -Compress));Remove-NetFirewallRule -Name $guard}
    catch{Stop-Service sshd -ErrorAction SilentlyContinue;throw}
    exit 0
}
if($r.mode -ne 'install'){throw 'Invalid mode'}
$p=$r.profile
if($p.adminUser -cnotmatch '^[a-z0-9][a-z0-9_.-]{0,19}$' -or $p.publicKey -cnotmatch '^ssh-ed25519 [A-Za-z0-9+/]{68}$'){throw 'Invalid SSH profile'}
try{
    $account=Get-LocalUser -Name $p.adminUser -ErrorAction Stop
    if(-not $account.Enabled -or -not @(Get-LocalGroupMember -SID ([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')) | Where-Object {$_.SID -eq $account.SID}).Count){exit 27}
}catch{exit 27}
if((Get-Service sshd -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $ssh) -or (Test-Path -LiteralPath $marker)){exit 28}
foreach($n in @($rule,$guard,'OpenSSH-Server-In-TCP','sshd')){if(Get-NetFirewallRule -Name $n -ErrorAction SilentlyContinue){exit 28}}
try{Guard}catch{exit 38}
# Report only a bounded stage code to Setup. Never relay exception text or command output.
$failure=31
try{
    $bin=Join-Path $env:SystemRoot 'System32\OpenSSH'
    try{
        $result=Add-WindowsCapability -Online -Name $cap
        if($result.RestartNeeded){$failure=32;throw 'Restart required'}
        $state=(Get-WindowsCapability -Online -Name $cap).State
        if($state -eq 'InstallPending'){$failure=32;throw 'Restart required'}
        if($state -ne 'Installed'){throw 'Capability unavailable'}
    }catch{
        if($failure -eq 32){throw}
        if(-not $p.allowPreviewMsi -or (Get-Service sshd -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $ssh) -or (Test-Path -LiteralPath (Join-Path $bin 'sshd.exe'))){throw}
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
    Set-Service sshd -StartupType Disabled
    Stop-Service sshd -ErrorAction SilentlyContinue
    $failure=38
    DisableDefaults
    $failure=37
    NoLink $bin
    if(-not (Test-Path -LiteralPath $ssh)){New-Item -ItemType Directory -Path $ssh | Out-Null}
    NoLink $ssh
    WriteConfig $p $ip $bin
    $failure=38
    ScopeRule $ip
    $failure=37
    [IO.File]::WriteAllText($marker,(@{schema=1;machine=$env:COMPUTERNAME;ip=$ip;profile=$p;bin=$bin}|ConvertTo-Json -Depth 4 -Compress));ProtectFile $marker
    $failure=36
    Set-Service sshd -StartupType Automatic
    Start-Service sshd
    (Get-Service sshd -ErrorAction Stop).WaitForStatus('Running',[TimeSpan]::FromSeconds(10))
    $failure=38
    Remove-NetFirewallRule -Name $guard
}catch{
    try{if(Get-Service sshd -ErrorAction SilentlyContinue){Set-Service sshd -StartupType Disabled;Stop-Service sshd -ErrorAction SilentlyContinue}}
    catch{exit 36}
    exit $failure
}
