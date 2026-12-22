# Parse the embedded source and exercise its decision functions only. No service,
# account, network, OS capability or firewall operations run in this fixture.
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot '../src/F5.Shared/ManagedSsh.ps1'
$text=[IO.File]::ReadAllText($source)
$tokens=$null; $errors=$null
$ast=[Management.Automation.Language.Parser]::ParseInput($text,[ref]$tokens,[ref]$errors)
if($errors.Count -or $text.Length+($text.Split('"').Length)+1024 -gt 32767){throw 'Invalid or oversized embedded command'}
if($text -match 'NetFirewall|netsh|HNetCfg'){throw 'SSH must not depend on Windows firewall policy'}
foreach($name in 'CapabilityState','InstallCapability','NoLink','StageEmptySsh','EmptySshFolder','FinishEmptySsh','ConfigLines','ValidProfile','CanResume','LocalAdmin','StageConfig','StagedConfig','AutomaticStopped'){
    $fn=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$false)
    if(-not $fn){throw "Missing function $name"}
    . ([ScriptBlock]::Create($fn.Extent.Text))
}
# Run only decision code. Both Windows servicing entry points are replaced.
function Get-WindowsCapability {
    if($broken){throw 'DISM module unavailable'}
    if($listed){[pscustomobject]@{State=$listed}}
}
function Add-WindowsCapability { $script:added++;[pscustomobject]@{RestartNeeded=$restart} }
function DismCapability { $script:dismCalls++;return $dismCode }
$added=$dismCalls=0
$broken=$true;$dismCode=0
if((CapabilityState) -ne 'Unknown' -or (InstallCapability (CapabilityState)) -ne 'VerifyService'){throw 'Missing DISM module'}
$broken=$false;$listed=$null;$dismCode=3010
if((InstallCapability (CapabilityState)) -ne 'Restart'){throw 'DISM reboot lost'}
$dismCode=1
if((InstallCapability (CapabilityState)) -ne 'Unavailable'){throw 'Missing component accepted'}
$listed='NotPresent';$restart=$false
if((InstallCapability (CapabilityState)) -ne 'Unavailable'){throw 'Unconfirmed capability'}
$listed='Installed'
if((InstallCapability 'NotPresent') -ne 'VerifyService'){throw 'Post-install checks skipped'}
$restart=$true
if((InstallCapability 'NotPresent') -ne 'Restart' -or $added -ne 3 -or $dismCalls -ne 3){throw 'Unexpected installer retry'}
'PASS: missing capability, DISM fallback, mandatory service verification and pending reboot'
function Get-LocalUser {throw 'LocalAccounts unavailable'}
function Get-CimInstance {[pscustomobject]@{Name='admin';Disabled=$disabled;Lockout=$false}}
function Get-CimAssociatedInstance {[pscustomobject]@{SID=$sid;LocalAccount=$true}}
function ServiceMatches {return $serviceOk}
function TrustedPath {return $aclOk}
function Digest($path){if($path.EndsWith('.pub')){return 'host'}return 'server'}
function CheckConfig {return $configOk}
function ProtectDirectory {}
function ProtectFile {}
$ssh=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$null=[IO.Directory]::CreateDirectory($ssh)
try{
    $backup=$ssh+'.empty'
    StageEmptySsh $ssh $backup
    if(Test-Path -LiteralPath $ssh){throw 'Empty folder not staged'}
    FinishEmptySsh $ssh $backup
    if(-not (EmptySshFolder $ssh)){throw 'Empty folder not restored'}
    StageEmptySsh $ssh $backup
    $null=[IO.Directory]::CreateDirectory($ssh)
    $keep=Join-Path $ssh '.keep'
    [IO.File]::WriteAllText($keep,'owned')
    FinishEmptySsh $ssh $backup
    $rejected=$false
    try{StageEmptySsh $ssh $backup}catch{$rejected=$true}
    if(-not $rejected -or (Test-Path -LiteralPath $backup) -or [IO.File]::ReadAllText($keep) -ne 'owned'){throw 'Existing SSH data changed'}
    [IO.File]::Delete($keep)
    'PASS: empty SSH directory rollback and non-empty folder refusal'
    foreach($type in 'Disabled','Manual','Automatic'){
        foreach($status in 'Stopped','Running','Paused','StartPending'){
            $ok=AutomaticStopped @{StartType=$type;Status=$status}
            if($ok -ne ($type -eq 'Automatic' -and $status -eq 'Stopped')){throw 'Wrong service status accepted'}
        }
    }
    $marker='mock-marker'
    $r=@{root=$ssh}
    $ip='192.168.11.10'
    $p=@{adminUser='admin';publicKey=('ssh-ed25519 '+('A'*68))}
    $m=@{bin=$ssh;profile=$p;serverHash='server';hostHash='host'}
    $sid='S-1-5-32-544';$disabled=$false
    $aclOk=$true;$serviceOk=$true;$configOk=$true
    $cfg=Join-Path $ssh 'sshd_config'
    $keys=Join-Path $ssh 'administrators_authorized_keys'
    [IO.Directory]::Delete($ssh,$false)
    StageConfig $p $ip
    if(-not (StagedConfig $p $ip) -or (Test-Path $keys) -or (StagedConfig $p '10.0.0.2')){throw 'Wrong protection before installation'}
    $lines=Get-Content $cfg
    foreach($line in 'PasswordAuthentication no','AuthenticationMethods publickey',('AllowUsers admin@'+$ip)){
        if($line -notin $lines){throw 'Missing SSH access restriction'}
    }
    [IO.File]::WriteAllText($keys,('from="'+$ip+'" '+$p.publicKey+[Environment]::NewLine))
    if(-not (CanResume $m $ip)){throw 'Owned server rejected without firewall provider'}
    $configOk=$false;if(CanResume $m $ip){throw 'Invalid sshd config allowed'};$configOk=$true
    if(CanResume $m '10.3.2.1'){throw 'Unapproved address allowed with firewall off'}
    $sid='S-1-5-32-545';if(CanResume $m $ip){throw 'Non-admin allowed'};$sid='S-1-5-32-544'
    $disabled=$true;if(CanResume $m $ip){throw 'Disabled user allowed'};$disabled=$false
    $serviceOk=$false;if(CanResume $m $ip){throw 'Other service allowed'};$serviceOk=$true
    $aclOk=$false;if(CanResume $m $ip){throw 'Unsafe ACL allowed'};$aclOk=$true
    $m.hostHash='other';if(CanResume $m $ip){throw 'Other host key allowed'};$m.hostHash='host'
    $m.serverHash='other';if(CanResume $m $ip){throw 'Other executable allowed'};$m.serverHash='server'
    [IO.File]::AppendAllText($keys,'second key')
    if(CanResume $m $ip){throw 'Other keys allowed'}
    [IO.File]::WriteAllText($keys,('from="'+$ip+'" '+$p.publicKey+[Environment]::NewLine))
    [IO.File]::AppendAllText($cfg,'PasswordAuthentication yes')
    if(CanResume $m $ip){throw 'Changed config allowed'}
    'PASS: managed SSH identity, ACL, independent of firewall, profile, keys and configuration'
}finally{[IO.Directory]::Delete($ssh,$true)}

# Exercise the exact production version check and image swap with a fake SCM.
# A vendor update must never write a new key, change start mode or toggle the firewall.
foreach($name in 'CommitPackage','UpdatePackage','AllowedBin'){
    $fn=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$false)
    if(-not $fn){throw "Missing function $name"}
    . ([ScriptBlock]::Create($fn.Extent.Text))
}
function Get-CimInstance {[pscustomobject]@{PathName=$script:image;State=$script:serviceState}}
function Get-Service {[pscustomobject]@{Status=$script:serviceState}}
function MicrosoftFile {return $true}
function FileVersion {return $script:installedVersion}
function FetchPackage {$script:downloads++;return $script:newBin}
function Stop-Service {$script:serviceState='Stopped'}
function ChangeImage($original,$image){
    if($script:image -ne $original -or $script:serviceState -ne 'Stopped'){throw 'Invalid transition'}
    $script:image=$image
}
function StartVerified {
    if($script:rejectNew -and $script:image -ne $script:oldImage){throw 'Incompatible version'}
    $script:serviceState='Running'
}
$ssh=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$null=[IO.Directory]::CreateDirectory($ssh)
try{
    $marker=Join-Path $ssh 'no-marker'
    $cfg=Join-Path $ssh 'sshd_config'
    [IO.File]::WriteAllText($cfg,'original settings')
    $newBin=Join-Path $ssh 'new'
    $oldImage=Join-Path $ssh 'sshd.exe'
    $packageVersion=[version]'10.4.0.0'
    $p.useGitHubPackage=$true
    $downloads=0;$rejectNew=$false;$configOk=$true;$serviceOk=$true
    $image=$oldImage;$serviceState='Running'
    foreach($installedVersion in [version]'10.4.0.0',[version]'10.5.0.0'){
        if((UpdatePackage $p) -ne 41 -or $downloads -ne 0 -or $image -ne $oldImage){throw 'Unnecessary replacement'}
    }
    $installedVersion=[version]'9.8.0.0';$rejectNew=$true
    try{UpdatePackage $p;throw 'Missed failure'}catch{if($failure -ne 43){throw}}
    if($serviceState -ne 'Running' -or $image -ne $oldImage){throw 'Original service not restored'}
    $rejectNew=$false
    if((UpdatePackage $p) -ne 41 -or $image -eq $oldImage -or $serviceState -ne 'Running'){throw 'Upgrade failed'}
    $image=$oldImage;$serviceState='Stopped'
    if((UpdatePackage $p) -ne 42 -or $image -eq $oldImage -or $serviceState -ne 'Stopped'){throw 'Idle service started'}
    if([IO.File]::ReadAllText($cfg) -ne 'original settings' -or (Test-Path $marker)){throw 'External configuration replaced'}
    'PASS: older, equal, newer, stopped and failed OpenSSH service upgrades'
}finally{[IO.Directory]::Delete($ssh,$true)}

# A failed first install differs from an intentional stop. This test never
# imports the real service mutators or accesses the machine's SSH directory.
foreach($name in 'SetPending','Incomplete','StartPrepared','DisableFailed','ResumePackage'){
    $fn=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$false)
    if(-not $fn){throw "Missing function $name"}
    . ([ScriptBlock]::Create($fn.Extent.Text))
}
function Get-Service { [pscustomobject]@{Status=$script:serviceState;StartType=$script:startMode} }
function Set-Service($name,$StartupType){$script:startMode=$StartupType}
function PortFree {return $script:free}
function ServicePrivileges {$script:restricted=$true}
function PrepareKeys {$script:prepared++}
function StartVerified($port){
    if(-not $script:restricted -or $script:startMode -ne 'Manual' -or $port -ne 22){throw 'Wrong service start sequence'}
    $script:serviceState='Running'
    if($script:rejectNew){$script:failure=49;throw 'Listener failure'}
}
$root=Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
$null=[IO.Directory]::CreateDirectory($root)
try{
    $ssh=Join-Path $root 'ssh'
    $pending=Join-Path $root 'ssh-install-pending.json'
    $first=Join-Path $root 'first-preparation.json'
    $r=@{root=$root;localRetry=$false}
    $aclOk=$serviceOk=$free=$true
    $bin=Join-Path $root 'bin'
    $serviceState='Stopped';$startMode='Disabled'
    $prepared=0;$restricted=$false
    StageConfig $p $ip
    if(Incomplete $bin $p $ip $false){throw 'Disabled service without evidence accepted'}
    [IO.File]::WriteAllText($first,'{"schema":1,"sshPolicy":"failed","sshSetupIssue":"service","sshService":"stopped"}')
    if(-not (Incomplete $bin $p $ip $false)){throw 'Failed installation not recognized'}
    if(Incomplete $bin $p $ip $true){throw 'Legacy managed stop automatically overridden'}
    $r.localRetry=$true
    if(-not (Incomplete $bin $p $ip $true)){throw 'Explicit local retry blocked'}
    $r.localRetry=$false
    $aclOk=$false
    if(Incomplete $bin $p $ip $false){throw 'Untrusted report accepted'}
    $aclOk=$true
    $free=$false
    try{ResumePackage $bin $p $ip $null;throw 'Port conflict missed'}catch{if($_.Exception.Message -ne 'Configuration or port changed'){throw}}
    if($prepared -or $restricted){throw 'Attempted to reconfigure a busy service'}
    $free=$true;$rejectNew=$true
    try{ResumePackage $bin $p $ip $null;throw 'Bad listener accepted'}catch{if($_.Exception.Message -ne 'Listener failure'){throw}}
    if($prepared -ne 1 -or $serviceState -ne 'Stopped' -or $startMode -ne 'Disabled' -or $failure -ne 49){throw 'Failed rollback'}
    if(-not (Incomplete $bin $p $ip $true)){throw 'Lost pending marker'}
    try{Incomplete $bin $p '10.0.0.2' $true;throw 'Wrong IP accepted'}catch{if($_.Exception.Message -ne 'Pending policy changed'){throw}}
    $rejectNew=$false;$restricted=$false
    ResumePackage $bin $p $ip @{ip=$ip}
    if($prepared -ne 1 -or $serviceState -ne 'Running' -or $startMode -ne 'Automatic' -or (Test-Path $pending)){throw 'Pending installation not completed'}
    'PASS: interrupted registration, manual stop, busy port, failed listener, unchanged host keys on retry'
}finally{[IO.Directory]::Delete($root,$true)}
