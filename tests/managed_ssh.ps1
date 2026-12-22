# Parse the embedded source and exercise its decision functions only. No service,
# account, network, OS capability or firewall operations run in this fixture.
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot '../src/F5.Shared/ManagedSsh.ps1'
$text=[IO.File]::ReadAllText($source)
$tokens=$null; $errors=$null
$ast=[Management.Automation.Language.Parser]::ParseInput($text,[ref]$tokens,[ref]$errors)
if($errors.Count -or $text.Length+($text.Split('"').Length)+1024 -gt 32767){throw 'Invalid or oversized embedded command'}
foreach($name in 'StageEmptySsh','EmptySshFolder','FinishEmptySsh','ConfigLines','ValidProfile','CanResume','LocalAdmin','ActiveFirewall','AutomaticStopped'){
    $fn=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name},$false)
    if(-not $fn){throw "Missing function $name"}
    . ([ScriptBlock]::Create($fn.Extent.Text))
}
function Get-LocalUser {throw 'LocalAccounts unavailable'}
function Get-CimInstance {[pscustomobject]@{Name='admin';Disabled=$disabled;Lockout=$false}}
function Get-CimAssociatedInstance {[pscustomobject]@{SID=$sid;LocalAccount=$true}}
function ServiceMatches {return $serviceOk}
function TrustedPath {return $aclOk}
function Digest($path){if($path.EndsWith('.pub')){return 'host'}return 'server'}
function CheckConfig {return $configOk}
function Get-NetFirewallProfile {1..3|ForEach-Object {[pscustomobject]@{Enabled='True'}}}
function Get-NetFirewallRule {[pscustomobject]@{Name=$rule;Action='Allow'}}
function Get-NetFirewallPortFilter {process{[pscustomobject]@{Protocol='TCP';LocalPort=22}}}
function Get-NetFirewallAddressFilter {process{[pscustomobject]@{RemoteAddress=$scope}}}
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
    $rule='mock-F5'; $guard='mock-guard'; $marker='mock-marker'
    $r=@{root=$ssh}
    $ip='192.168.11.10';$scope=$ip
    $p=@{adminUser='admin';publicKey=('ssh-ed25519 '+('A'*68))}
    $m=@{bin=$ssh;profile=$p;serverHash='server';hostHash='host'}
    $sid='S-1-5-32-544';$disabled=$false
    $aclOk=$true;$serviceOk=$true;$configOk=$true
    $cfg=Join-Path $ssh 'sshd_config'
    $keys=Join-Path $ssh 'administrators_authorized_keys'
    [IO.File]::WriteAllLines($cfg,[string[]](ConfigLines $p $ip))
    [IO.File]::WriteAllText($keys,('from="'+$ip+'" '+$p.publicKey+[Environment]::NewLine))
    if(-not (CanResume $m $ip)){throw 'Valid owned automatic server rejected'}
    $sid='S-1-5-32-545';if(CanResume $m $ip){throw 'Non-admin allowed'};$sid='S-1-5-32-544'
    $disabled=$true;if(CanResume $m $ip){throw 'Disabled user allowed'};$disabled=$false
    $serviceOk=$false;if(CanResume $m $ip){throw 'Other service allowed'};$serviceOk=$true
    $aclOk=$false;if(CanResume $m $ip){throw 'Unsafe ACL allowed'};$aclOk=$true
    $m.hostHash='other';if(CanResume $m $ip){throw 'Other host key allowed'};$m.hostHash='host'
    $m.serverHash='other';if(CanResume $m $ip){throw 'Other executable allowed'};$m.serverHash='server'
    $scope='Any';if(CanResume $m $ip){throw 'Unscoped rule allowed'};$scope=$ip
    [IO.File]::AppendAllText($keys,'second key')
    if(CanResume $m $ip){throw 'Other keys allowed'}
    [IO.File]::WriteAllText($keys,('from="'+$ip+'" '+$p.publicKey+[Environment]::NewLine))
    [IO.File]::AppendAllText($cfg,'PasswordAuthentication yes')
    if(CanResume $m $ip){throw 'Changed config allowed'}
    'PASS: managed SSH identity, ACL, firewall, profile, keys and configuration'
}finally{[IO.Directory]::Delete($ssh,$true)}
