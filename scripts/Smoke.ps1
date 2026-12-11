param([string]$Url = 'http://127.0.0.1:5275', [string]$Key = $env:F5_ADMIN_KEY)
$ErrorActionPreference = 'Stop'
if (-not $Key) { throw 'F5_ADMIN_KEY missing' }
$origin=[Uri]$Url
if(-not $origin.IsAbsoluteUri -or $origin.Scheme -notin @('http','https') -or $origin.UserInfo -or $origin.Query -or $origin.Fragment -or $origin.AbsolutePath -ne '/') { throw 'Invalid smoke API origin' }
Set-Variable -Name SmokeApiOrigin -Value $origin -Option ReadOnly -Scope Script
function Assert($Condition, $Message) { if (-not $Condition) { throw $Message } }
function Call($Path, $Method = 'GET', $Token = $Key, $Body = $null) {
    if(-not $Path.StartsWith('/') -or $Path.StartsWith('//') -or $Path.Contains('\')) { throw 'Invalid smoke API route' }
    $target=[Uri]::new($script:SmokeApiOrigin,$Path)
    if($target.GetLeftPart([UriPartial]::Authority) -ne $script:SmokeApiOrigin.GetLeftPart([UriPartial]::Authority)) { throw 'Smoke API origin mismatch' }
    $p = @{Uri = $target; Method = $Method; Headers = @{Authorization="Bearer $Token"}; ErrorAction='Stop'; MaximumRedirection=0}
    if ($null -ne $Body) { $p.ContentType = 'application/json'; $p.Body = ConvertTo-Json -InputObject $Body -Depth 10 -Compress }
    # Invoke-RestMethod can emit a JSON array as a single pipeline object.
    # Enumerate it explicitly so Where-Object filters records, not the array.
    # Keep route/method in CI logs, without tokens or request bodies.
    Write-Host "[SMOKE] $Method $Path"
    try { $response = Invoke-RestMethod @p }
    catch {
        if ($_.Exception.Response) { Write-Host "[SMOKE] HTTP $([int]$_.Exception.Response.StatusCode) $Method $Path" }
        throw
    }
    if ($response -is [array]) { foreach ($item in $response) { Write-Output $item } }
    else { Write-Output $response }
}
Assert ((Call '/api/health').status -eq 'ok') 'Health check failed'
try { Call '/api/v1/admin/lan' 'GET' 'invalid'; throw 'LAN view leaked' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
if ($env:F5_LAN_DISCOVERY -eq 'false') {
    Assert ((Call '/api/v1/admin/lan').enabled -eq $false) 'LAN discovery not disabled'
    try { Call '/api/v1/admin/lan/approvals' 'POST' $Key @{ip='192.168.77.1';machine='LAB-PC';club='LAB';channel='WinRM HTTPS'}; throw 'Unknown LAN target approved' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
}

try { Call '/api/v1/admin/agents' 'GET' 'invalid'; throw 'Invalid key accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
$null = Call '/api/v1/admin/server-club' 'POST' $Key @{name='LAB';confirm=$true}
$a = Call '/api/v1/admin/agents' 'POST' $Key @{name='SMOKE-PC';club='LAB'}
try {
    $ap = "/api/v1/agent/$($a.id)"
    $sp = "/api/v1/service/$($a.id)"
    Assert ($a.serviceToken -and $a.serviceToken -ne $a.token) 'Missing independent service token'
    try { Call "$sp/heartbeat" 'POST' $a.token @{}; throw 'Tray token accepted on service route' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    try { Call "$ap/heartbeat" 'POST' $a.serviceToken @{snapshot=$null}; throw 'Service token accepted on tray route' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    $admin = "/api/v1/admin/agents/$($a.id)"
    try { Call "$ap/heartbeat" 'POST' 'invalid' @{snapshot=$null}; throw 'Invalid token accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    $hw = @{cpu='Test CPU';cpuLoad=30;cpuTemperature=$null;ramTotal=17179869184;ramFree=8589934592;board='Test board';bios='1.0';windows='Windows test';gpus=@();disks=@();volumes=@();warnings=@('CPU sensor absent')}
    try { Call "$sp/hardware" 'POST' $a.token $hw; throw 'Tray token submitted telemetry' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    try { Call "$admin/hardware" 'GET' $a.serviceToken; throw 'Service read admin telemetry' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    $badHw=$hw.Clone();$badHw.cpuLoad=110
    try { Call "$sp/hardware" 'POST' $a.serviceToken $badHw; throw 'Invalid CPU load accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
    Call "$sp/hardware" 'POST' $a.serviceToken $hw | Out-Null
    $readHw=Call "$admin/hardware"
    Assert ($readHw.latest.sample.cpuLoad -eq 30 -and $readHw.history.Count -eq 1 -and $readHw.history[0].ramLoad -eq 50 -and $null -eq $readHw.history[0].gpuTemperature) 'Hardware measurement mismatch'
    try { Call "$sp/hardware" 'POST' $a.serviceToken $hw; throw 'Telemetry rate limit missing' } catch { if ([int]$_.Exception.Response.StatusCode -ne 429) { throw } }
    $snapshot = @{machine='SMOKE';os='Windows test';devices=@(@{class='Mouse';name='Test mouse';status='OK'});inventoryError=$null;agentVersion='0.3.1';maintenanceAllowed=$true;elevated=$false}
    Call "$ap/heartbeat" 'POST' $a.token @{snapshot=$snapshot} | Out-Null
    $oldSnapshot = $snapshot.Clone(); $oldSnapshot.agentVersion = '0.3.0'
    Call "$ap/heartbeat" 'POST' $a.token @{snapshot=$oldSnapshot} | Out-Null
    try { Call "$admin/jobs/device-test" 'POST'; throw 'Old agent accepted auto-launch' } catch { if ([int]$_.Exception.Response.StatusCode -ne 409) { throw } }
    Call "$ap/heartbeat" 'POST' $a.token @{snapshot=$snapshot} | Out-Null
    $j = Call "$admin/jobs/device-test" 'POST'
    $noServiceJob = Call "$sp/heartbeat" 'POST' $a.serviceToken @{}
    Assert ($null -eq $noServiceJob.job) 'Manual check leaked to service session' 
    try { Call "$admin/jobs/inventory" 'POST'; throw 'Concurrent job accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 409) { throw } }
    $p = Call "$ap/heartbeat" 'POST' $a.token @{snapshot=$snapshot}
    Assert ($p.job.id -eq $j.id) 'Job delivery failed'
    $p2 = Call "$ap/heartbeat" 'POST' $a.token @{snapshot=$snapshot}
    Assert ($p2.job.id -eq $j.id) 'Job redelivery failed'
    $result = @{state='completed';summary='Manual test fixture'}
    Call "$ap/jobs/$($j.id)/result" 'POST' $a.token $result | Out-Null
    Call "$ap/jobs/$($j.id)/result" 'POST' $a.token $result | Out-Null
    $v = (Call '/api/v1/admin/agents' | Where-Object id -eq $a.id)
    Assert ($null -ne $v -and $v.id -eq $a.id) 'Fleet record missing'
    Assert ($v.online -eq $true) 'Agent heartbeat not saved'
    Assert ($v.snapshot.devices[0].name -eq 'Test mouse') 'Snapshot not saved'
    Assert ($v.jobs[-1].id -eq $j.id -and $v.jobs[-1].state -eq 'completed' -and $v.jobs[-1].result -eq $result.summary) 'Job result not saved'
    $batch = '/api/v1/admin/jobs/batch'
    foreach ($invalid in @(@{agentIds=@($a.id);kind='shell'},@{agentIds=@($a.id);kind='rgb-pc';color='bad'})) {
        try { Call $batch 'POST' $Key $invalid; throw 'Invalid batch accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
    }
    $off = Call '/api/v1/admin/agents' 'POST' $Key @{name='OFFLINE-02';club='LAB'}
    try {
        $testBatch = @(Call $batch 'POST' $Key @{agentIds=@($a.id,$off.id);kind='device-test'})
        Assert (($testBatch | Where-Object id -eq $off.id).status -eq 'offline') 'Offline manual test not skipped'
        Assert (($testBatch | Where-Object id -eq $a.id).status -eq 'queued') 'Manual test batch not queued'
        $manual = Call "$ap/heartbeat" 'POST' $a.token @{snapshot=$snapshot}
        Assert ($manual.job.kind -eq 'device-test') 'Wrong batch task'
        Call "$ap/jobs/$($manual.job.id)/result" 'POST' $a.token @{state='completed';summary='Mock manual check'} | Out-Null
        $r = @(Call $batch 'POST' $Key @{agentIds=@($a.id,$off.id,$a.id);kind='rgb-pc';color='#F54927'})
        Assert ($r.Count -eq 2) 'Batch dedup failed'
        Assert (($r | Where-Object id -eq $off.id).status -eq 'offline') 'Offline was not skipped'
        Assert (($r | Where-Object id -eq $a.id).status -eq 'queued') 'Batch not queued'
        $r2 = @(Call $batch 'POST' $Key @{agentIds=@($a.id);kind='browser-normal'})
        Assert ($r2[0].status -eq 'busy') 'Busy agent accepted'
        $rgb = Call "$ap/heartbeat" 'POST' $a.token @{snapshot=$snapshot}
        Assert ($rgb.job.kind -eq 'rgb-pc' -and $rgb.job.color -eq '#F54927') 'RGB payload mismatch'
        Call "$ap/jobs/$($rgb.job.id)/result" 'POST' $a.token @{state='completed';summary='Mock only'} | Out-Null
        $r = @(Call $batch 'POST' $Key @{agentIds=@($off.id);kind='browser-normal'})
        Assert ($r[0].status -eq 'service-offline') 'Offline service accepted' 
        Call "$sp/heartbeat" 'POST' $a.serviceToken @{} | Out-Null
        $r = @(Call $batch 'POST' $Key @{agentIds=@($a.id);kind='browser-normal'})
        Assert ($r[0].status -eq 'queued') 'Service job not queued'
        $wrong = Call "$ap/heartbeat" 'POST' $a.token @{snapshot=$snapshot}
        Assert ($null -eq $wrong.job) 'Privileged job leaked to tray'
        $sj = Call "$sp/heartbeat" 'POST' $a.serviceToken @{}
        Assert ($sj.job.kind -eq 'browser-normal') 'Service job not delivered'
        try { Call "$ap/jobs/$($sj.job.id)/result" 'POST' $a.token @{state='completed';summary='Wrong role'}; throw 'Wrong role completed service job' } catch { if ([int]$_.Exception.Response.StatusCode -ne 404) { throw } }
        Call "$sp/jobs/$($sj.job.id)/result" 'POST' $a.serviceToken @{state='completed';summary='Mock policy'} | Out-Null
        $v = (Call '/api/v1/admin/agents' | Where-Object id -eq $a.id)
        Assert ($v.serviceOnline -and $v.jobs[-1].state -eq 'completed') 'Service status/result not saved'

        $r = @(Call $batch 'POST' $Key @{agentIds=@($a.id);kind='update-nvidia-check'})
        Assert ($r[0].status -eq 'old-service') 'Old service accepted vendor update'
        Call "$sp/heartbeat" 'POST' $a.serviceToken @{version='0.4.3'} | Out-Null
        $r = @(Call $batch 'POST' $Key @{agentIds=@($a.id);kind='update-ghub'})
        Assert ($r[0].status -eq 'automation-not-ready') 'Update accepted without worker'
        $r = @(Call $batch 'POST' $Key @{agentIds=@($a.id);kind='update-nvidia-check'})
        Assert ($r[0].status -eq 'queued') 'Check-only job rejected'
        $check = Call "$sp/heartbeat" 'POST' $a.serviceToken @{version='0.4.3'}
        Assert ($check.job.kind -eq 'update-nvidia-check') 'Incorrect driver check job'
        Call "$sp/heartbeat" 'POST' $a.serviceToken @{version='0.4.3';jobId=$check.job.id;progress='Searching vendor catalog'} | Out-Null
        $v = (Call '/api/v1/admin/agents' | Where-Object id -eq $a.id)
        Assert ($v.serviceVersion -eq '0.4.3' -and $v.jobs[-1].progress -eq 'Searching vendor catalog') 'Progress missing'
        Call "$sp/jobs/$($check.job.id)/result" 'POST' $a.serviceToken @{state='completed';summary='Mock check only'} | Out-Null
        Call "$sp/heartbeat" 'POST' $a.serviceToken @{version='0.4.3';automationReady=$true} | Out-Null
        $r = @(Call $batch 'POST' $Key @{agentIds=@($a.id);kind='update-ghub'})
        Assert ($r[0].status -eq 'queued') 'Ready worker not accepted'
        $update = Call "$sp/heartbeat" 'POST' $a.serviceToken @{version='0.4.3';automationReady=$true}
        Assert ($update.job.kind -eq 'update-ghub') 'Worker job routing failed'
        # No vendor downloads in the smoke test: reject foreign sources before any HTTP request.
        $pkg = "$sp/jobs/$($update.job.id)/package"
        $sha = 'A' * 64
        $scenarioPath = "$sp/jobs/$($update.job.id)/scenario/$sha"
        foreach ($vendorUrl in @('http://download01.logi.com/web/ftp/pub/techsupport/gaming/lghub_installer.exe','https://example.org/installer.exe','https://download01.logi.com/other.exe','https://download01.logi.com/web/ftp/pub/techsupport/gaming/lghub_installer.exe?x=1')) {
            try { Call $pkg 'POST' $a.serviceToken @{url=$vendorUrl}; throw 'Invalid vendor source accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
        }
        try { Call $pkg 'POST' $a.token @{url='https://example.org/installer.exe'}; throw 'Tray token accepted on package route' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
        try { Call "$sp/jobs/00000000000000000000000000000000/package" 'POST' $a.serviceToken @{url='https://example.org/installer.exe'}; throw 'Package request accepted without job' } catch { if ([int]$_.Exception.Response.StatusCode -ne 404) { throw } }
        $scenario = @{schema=1;kind='update-ghub';sha256=$sha;steps=@(@{window='G HUB Installer';name='Install';automationId='install'})}
        $bad = $scenario.Clone(); $bad.steps=@(@{window='G HUB Installer';name='Uninstall';automationId='uninstall'})
        try { Call '/api/v1/admin/scenarios' 'POST' $Key $bad; throw 'Forbidden scenario accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
        try { Call '/api/v1/admin/scenarios' 'POST' $a.serviceToken $scenario; throw 'Service published scenario' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
        try {
            Call '/api/v1/admin/scenarios' 'POST' $Key $scenario | Out-Null
            $fetched=Call $scenarioPath 'GET' $a.serviceToken
            Assert ($fetched.sha256 -eq $sha -and $fetched.steps[0].name -eq 'Install') 'Central scenario mismatch'
            Assert ((Call '/api/v1/admin/assets').scenarios -ge 1) 'Scenario stats missing'
            try { Call $scenarioPath 'GET' $a.token; throw 'Tray read central scenario' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
            try { Call "/api/v1/service/$($off.id)/jobs/$($update.job.id)/scenario/$sha" 'GET' $off.serviceToken; throw 'Cross-agent scenario read' } catch { if ([int]$_.Exception.Response.StatusCode -ne 404) { throw } }
        } finally { Call "/api/v1/admin/scenarios/update-ghub/$sha" 'DELETE' | Out-Null }
        try { Call $scenarioPath 'GET' $a.serviceToken; throw 'Revoked scenario still served' } catch { if ([int]$_.Exception.Response.StatusCode -ne 404) { throw } }
        Call "$sp/jobs/$($update.job.id)/result" 'POST' $a.serviceToken @{state='failed';summary='Mock only: no installer executed'} | Out-Null
    } finally { Call "/api/v1/admin/agents/$($off.id)" 'DELETE' | Out-Null }
    # Release API rejects unauthorized/unknown package access. No executable files are used.
    $catalog = Call '/api/v1/admin/releases'
    Assert ($null -ne $catalog.versions -and $null -ne $catalog.targets) 'Release catalog missing'
    try { Call '/api/v1/admin/releases' 'GET' $a.serviceToken; throw 'Service token read admin releases' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    try { Call "$sp/release" 'GET' $a.token; throw 'Tray token accessed update' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    try { Call "$sp/release/0.5.99999/bundle.zip" 'GET' $a.serviceToken; throw 'Unassigned release accessible' } catch { if ([int]$_.Exception.Response.StatusCode -ne 404) { throw } }
    try { Call '/api/v1/admin/releases/assign' 'POST' $Key @{version='../bad';agentIds=@($a.id)}; throw 'Bad release version accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
    try { Call "$sp/release/report" 'POST' $a.serviceToken @{version='0.5.99999';state='completed';detail='mock'}; throw 'Unassigned report accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 409) { throw } }
    Write-Host 'PASS: authentication, registration, heartbeat, job queue, retry, result' -ForegroundColor Green
} finally { Call "/api/v1/admin/agents/$($a.id)" 'DELETE' | Out-Null }

# 0.7.1: batch enrollment refuses duplicate rows and keeps separate credentials.
$batchRows=@(@{machine='F5-SMOKE-01';name='SMOKE-01';club='LAB'},@{machine='F5-SMOKE-02';name='SMOKE-02';club='LAB'})
try { Call '/api/v1/admin/deployment/enroll' 'POST' 'invalid' $batchRows; throw 'Unauthorized enrollment accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
$batchResult=@(Call '/api/v1/admin/deployment/enroll' 'POST' $Key $batchRows)
try {
 Assert ($batchResult.Count -eq 2 -and $batchResult[0].token -ne $batchResult[0].serviceToken -and $batchResult[0].id -ne $batchResult[1].id) 'Batch enrollment credentials mismatch'
 try { Call '/api/v1/admin/deployment/enroll' 'POST' $Key $batchRows; throw 'Duplicate enrollment accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 409) { throw } }
} finally { foreach($row in $batchResult){Call "/api/v1/admin/agents/$($row.id)" 'DELETE' | Out-Null} }

# 0.7.2: process snapshots are accepted only in an explicit active lease.
$pc=Call '/api/v1/admin/agents' 'POST' $Key @{name='Inspection smoke';club='LAB'}
try {
 $ap="/api/v1/agent/$($pc.id)"; $sp="/api/v1/service/$($pc.id)"; $view="/api/v1/admin/agents/$($pc.id)/process-view"
 $lease=[guid]::NewGuid().ToString('N'); $ticks='638999999999999999'
 $row=@{pid=123;name='test';startedUtcTicks=$ticks;memoryBytes=1048576;canClose=$true}
 $report=@{leaseId=$lease;processes=@($row)}
 try { Call "$ap/process-view" 'POST' $pc.token $report; throw 'Snapshot accepted without lease' } catch { if ([int]$_.Exception.Response.StatusCode -ne 409) { throw } }
 Call $view 'POST' $Key @{leaseId=$lease} | Out-Null
 try { Call "$ap/process-view" 'POST' $pc.serviceToken $report; throw 'Service token accepted on tray route' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
 $poll=Call "$ap/heartbeat" 'POST' $pc.token @{snapshot=$null}
 Assert ($poll.inspection.id -eq $lease) 'Lease not delivered'
 Call "$ap/process-view" 'POST' $pc.token $report | Out-Null
 try { Call "$view/close" 'POST' $Key @{leaseId=$lease;pid=123;startedUtcTicks='1'}; throw 'Stale PID accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 409) { throw } }
 Call "$view/close" 'POST' $Key @{leaseId=$lease;pid=123;startedUtcTicks=$ticks} | Out-Null
 $poll=Call "$ap/heartbeat" 'POST' $pc.token @{snapshot=$null}
 Assert ($poll.inspection.close.startedUtcTicks -eq $ticks) 'Close identity lost'
 Call "$view/stop" 'POST' $Key @{leaseId=$lease} | Out-Null
 $poll=Call "$ap/heartbeat" 'POST' $pc.token @{snapshot=$null}
 Assert ($null -eq $poll.inspection) 'Stopped lease still delivered'
} finally { Call "/api/v1/admin/agents/$($pc.id)" 'DELETE' | Out-Null }

# 0.7.5: deployment routes are administrative and network HTTPS is mandatory.
$unknown=[guid]::NewGuid().ToString('N')
$remote="/api/v1/admin/lan/approvals/$unknown/execute"
$body=@{hostname='LAB-PC';username='';password='';confirmed=$true}
try { Call $remote 'POST' 'invalid' $body; throw 'Unauthorized remote deployment accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
if($Url.StartsWith('http://')) {
    try { Call $remote 'POST' $Key $body; throw 'Remote deployment accepted on HTTP' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
}
try { Call "/api/v1/admin/lan/approvals/$unknown/reviewed" 'POST' $Key; throw 'Unknown plan reviewed' } catch { if ([int]$_.Exception.Response.StatusCode -ne 409) { throw } }

# Apex network: simulated heartbeat only, never start or restart a Windows service.
$apexPc = Call '/api/v1/admin/agents' 'POST' $Key @{name='SMOKE-APEX';club='LAB'}
try {
    $sp="/api/v1/service/$($apexPc.id)"; $ap="/api/v1/agent/$($apexPc.id)"
    $batch='/api/v1/admin/jobs/batch'
    $body=@{agentIds=@($apexPc.id);kind='fix-apex-network';confirmNetwork=$true}
    try { Call $batch 'POST' $Key @{agentIds=@($apexPc.id);kind='fix-apex-network'}; throw 'Network action without confirmation accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
    Call "$sp/heartbeat" 'POST' $apexPc.serviceToken @{version='0.9.9'} | Out-Null
    $r=@(Call $batch 'POST' $Key $body); Assert ($r[0].status -eq 'old-service') 'Old service accepted Apex network'
    Call "$sp/heartbeat" 'POST' $apexPc.serviceToken @{version='0.9.9';fixesReady=$true} | Out-Null
    $r=@(Call $batch 'POST' $Key $body); Assert ($r[0].status -eq 'network-profile-not-ready') 'Unapproved profile accepted'
    Call "$sp/heartbeat" 'POST' $apexPc.serviceToken @{version='0.9.9';fixesReady=$true;apexNetworkReady=$true} | Out-Null
    $r=@(Call $batch 'POST' $Key $body); Assert ($r[0].status -eq 'queued') 'Approved network job not queued'
    $poll=Call "$ap/heartbeat" 'POST' $apexPc.token @{snapshot=$null}; Assert ($null -eq $poll.job) 'Privileged network job leaked to guest agent'
    $poll=Call "$sp/heartbeat" 'POST' $apexPc.serviceToken @{version='0.9.9';fixesReady=$true}; Assert ($null -eq $poll.job) 'Revoked network profile received queued job'
    $poll=Call "$sp/heartbeat" 'POST' $apexPc.serviceToken @{version='0.9.9';fixesReady=$true;apexNetworkReady=$true}
    Assert ($poll.job.kind -eq 'fix-apex-network' -and $poll.job.id -eq $r[0].jobId) 'Apex network job mismatch'
    Call "$sp/jobs/$($poll.job.id)/result" 'POST' $apexPc.serviceToken @{state='completed';summary='Mock only: service running'} | Out-Null
    $view=Call '/api/v1/admin/agents' | Where-Object id -eq $apexPc.id
    Assert ($view.jobs[-1].state -eq 'completed') 'Apex network result not saved'
} finally { Call "/api/v1/admin/agents/$($apexPc.id)" 'DELETE' | Out-Null }

# Restart jobs: simulate service heartbeats only; never invoke shutdown on CI.
$restartPc = Call '/api/v1/admin/agents' 'POST' $Key @{name='SMOKE-RESTART';club='LAB'}
try {
    $servicePath = "/api/v1/service/$($restartPc.id)"
    $agentPath = "/api/v1/agent/$($restartPc.id)"
    $restartBatch = @{agentIds=@($restartPc.id);kind='restart-pc';confirmRestart=$true}
    try { Call '/api/v1/admin/jobs/batch' 'POST' $Key @{agentIds=@($restartPc.id);kind='restart-pc'}; throw 'Restart without confirmation accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
    $r = @(Call '/api/v1/admin/jobs/batch' 'POST' $Key $restartBatch)
    Assert ($r[0].status -eq 'service-offline') 'Offline service accepted restart'
    Call "$servicePath/heartbeat" 'POST' $restartPc.serviceToken @{version='0.7.5'} | Out-Null
    $r = @(Call '/api/v1/admin/jobs/batch' 'POST' $Key $restartBatch)
    Assert ($r[0].status -eq 'old-service') 'Old service accepted restart'
    Call "$servicePath/heartbeat" 'POST' $restartPc.serviceToken @{version='0.7.6'} | Out-Null
    $r = @(Call '/api/v1/admin/jobs/batch' 'POST' $Key $restartBatch)
    Assert ($r[0].status -eq 'old-service') 'Unattended normal restart accepted by old service'
    $urgent=$restartBatch.Clone();$urgent.urgentRestart=$true
    try { Call '/api/v1/admin/jobs/batch' 'POST' $Key $urgent;throw 'Urgent without reason accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
    $urgent.restartReason='CI simulated emergency'
    $u=@(Call '/api/v1/admin/jobs/batch' 'POST' $Key $urgent)
    Assert ($u[0].status -eq 'queued') 'Explicit emergency blocked by old service'
    $up=Call "$servicePath/heartbeat" 'POST' $restartPc.serviceToken @{version='0.7.6'}
    Assert ($up.job.id -eq $u[0].jobId -and $up.job.restartConsent -eq 'urgent' -and $up.job.restartReason -eq $urgent.restartReason) 'Urgent job attribution mismatch'
    Call "$servicePath/jobs/$($up.job.id)/result" 'POST' $restartPc.serviceToken @{state='completed';summary='Mock only: urgent restart'} | Out-Null
    Call "$servicePath/heartbeat" 'POST' $restartPc.serviceToken @{version='0.7.6';restartConsentReady=$true} | Out-Null
    $r = @(Call '/api/v1/admin/jobs/batch' 'POST' $Key $restartBatch)
    Assert ($r[0].status -eq 'queued') 'Restart not queued'
    $r2 = @(Call '/api/v1/admin/jobs/batch' 'POST' $Key $restartBatch)
    Assert ($r2[0].status -eq 'busy') 'Duplicate active restart accepted'
    $agentPoll = Call "$agentPath/heartbeat" 'POST' $restartPc.token @{snapshot=$null}
    Assert ($null -eq $agentPoll.job) 'Restart leaked to tray agent'
    $oldPoll = Call "$servicePath/heartbeat" 'POST' $restartPc.serviceToken @{version='0.7.5'}
    Assert ($null -eq $oldPoll.job) 'Restart delivered to old service'
    $view = Call '/api/v1/admin/agents' | Where-Object id -eq $restartPc.id
    Assert ($view.jobs[-1].state -eq 'declined') 'Consent capability lost but request not declined'
    Call "$servicePath/heartbeat" 'POST' $restartPc.serviceToken @{version='0.7.6';restartConsentReady=$true} | Out-Null
    $r = @(Call '/api/v1/admin/jobs/batch' 'POST' $Key $restartBatch)
    Assert ($r[0].status -eq 'queued') 'Restart requeue after capability recovery failed'
    $poll = Call "$servicePath/heartbeat" 'POST' $restartPc.serviceToken @{version='0.7.6';restartConsentReady=$true}
    Assert ($poll.job.kind -eq 'restart-pc' -and $poll.job.id -eq $r[0].jobId -and $poll.job.restartConsent -eq 'ask') 'Restart delivery mismatch'
    Call "$servicePath/jobs/$($poll.job.id)/result" 'POST' $restartPc.serviceToken @{state='completed';summary='Mock only: new boot'} | Out-Null
    $view = Call '/api/v1/admin/agents' | Where-Object id -eq $restartPc.id
    Assert ($view.jobs[-1].state -eq 'completed') 'Restart result not saved'
    $at=[DateTimeOffset]::UtcNow.ToString('o')
    $e=@{recordId=123;at=$at;provider='User32';eventId=1074;process='shutdown.exe';jobId=$poll.job.id}
    $k=@{recordId=124;at=$at;provider='Microsoft-Windows-Kernel-Power';eventId=41;bugCheckCode=278}
    $batch=@{at=$at;events=@($e,$k)}
    try { Call "$servicePath/restart-evidence" 'POST' $restartPc.token $batch;throw 'Agent token accepted restart evidence' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    Call "$servicePath/restart-evidence" 'POST' $restartPc.serviceToken $batch | Out-Null
    Call "$servicePath/restart-evidence" 'POST' $restartPc.serviceToken $batch | Out-Null
    $report=Call "/api/v1/admin/incidents?id=$($restartPc.id)"
    Assert ($report.total -eq 2) 'Restart evidence duplicated or lost'
    $match=$report.rows | Where-Object {$_.detail.evidence.eventId -eq 1074}
    Assert ($match.detail.origin -eq 'admin-api' -and $match.detail.restartConsent -eq 'ask' -and $match.detail.jobState -eq 'completed') 'Restart evidence attribution missing'
    $bug=$report.rows | Where-Object {$_.detail.evidence.eventId -eq 41}
    Assert ($bug.detail.evidence.bugCheckCode -eq 278) 'BugCheck code lost'
} finally { Call "/api/v1/admin/agents/$($restartPc.id)" 'DELETE' | Out-Null }

# 0.7.8: component sources are distinct, service-authenticated, bounded and deduplicated.
$logsPc=Call '/api/v1/admin/agents' 'POST' $Key @{name='SMOKE-LOGS';club='LAB'}
try {
 $sp="/api/v1/service/$($logsPc.id)"; $ap="/api/v1/agent/$($logsPc.id)"; $view="/api/v1/admin/agents/$($logsPc.id)/events"
 $event=@{id=[guid]::NewGuid().ToString('N');at=[DateTimeOffset]::UtcNow.ToString('o');code='worker-step-3';jobId=[guid]::NewGuid().ToString('N')};$batch=@{events=@($event)}
 try { Call "$sp/component-events/worker" 'POST' $logsPc.token $batch;throw 'Agent token accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 401) { throw } }
 try { Call "$sp/component-events/invalid" 'POST' $logsPc.serviceToken $batch;throw 'Unknown source accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
 try { Call "$sp/component-events/updater" 'POST' $logsPc.serviceToken $batch;throw 'Wrong source accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
 try { Call "$ap/events" 'POST' $logsPc.token $batch;throw 'Agent spoofed Worker code' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
 $invalid=$event.Clone();$invalid.code='worker-step-41'
 try { Call "$sp/component-events/worker" 'POST' $logsPc.serviceToken @{events=@($invalid)};throw 'Out of range step accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
 Call "$sp/component-events/worker" 'POST' $logsPc.serviceToken $batch | Out-Null
 $update=$event.Clone();$update.code='updater-rolled-back';$update.id=[guid]::NewGuid().ToString('N')
 Call "$sp/component-events/updater" 'POST' $logsPc.serviceToken @{events=@($update)} | Out-Null
 Start-Sleep -Seconds 5
 Call "$sp/component-events/worker" 'POST' $logsPc.serviceToken $batch | Out-Null
 $rows=@(Call $view)
 Assert ($rows.Count -eq 2) 'Duplicate events persisted'
 Assert (@($rows|Where-Object {$_.source -eq 'worker' -and $_.code -eq 'worker-step-3'}).Count -eq 1) 'Worker event missing'
 Assert (@($rows|Where-Object {$_.source -eq 'updater' -and $_.code -eq 'updater-rolled-back'}).Count -eq 1) 'Updater event missing'
} finally { Call "/api/v1/admin/agents/$($logsPc.id)" 'DELETE' | Out-Null }

# 0.8.0: snapshot negotiation and cached version for launcher jobs.
$deltaPc=Call '/api/v1/admin/agents' 'POST' $Key @{name='SMOKE-DELTA';club='LAB'}
try {
 $ap="/api/v1/agent/$($deltaPc.id)"; $sp="/api/v1/service/$($deltaPc.id)"; $admin="/api/v1/admin/agents/$($deltaPc.id)"
 $first=Call "$ap/heartbeat" 'POST' $deltaPc.token @{snapshot=$null}
 Assert ($first.snapshotStored -eq $false) 'New agent incorrectly acknowledged a snapshot'
 $s=@{machine='SMOKE-DELTA';os='Windows test';devices=@(@{class='Mouse';name='Test mouse';status='OK'});inventoryError=$null;agentVersion='0.8.0';maintenanceAllowed=$true;elevated=$false}
 $full=Call "$ap/heartbeat" 'POST' $deltaPc.token @{snapshot=$s}
 Assert ($full.snapshotStored -eq $true) 'Snapshot not acknowledged'
 Call "$admin/launcher-review/steam" 'POST' $Key | Out-Null
 $short=Call "$ap/heartbeat" 'POST' $deltaPc.token @{snapshot=$null}
 Assert ($short.snapshotStored -eq $true -and $short.job.kind -eq 'launcher-review-steam') 'Cached version or job delivery lost on short heartbeat'
 Call "$ap/jobs/$($short.job.id)/result" 'POST' $deltaPc.token @{state='completed';summary='Mock'} | Out-Null
 Call "$sp/heartbeat" 'POST' $deltaPc.serviceToken @{version='0.8.0'} | Out-Null
 $r=@(Call '/api/v1/admin/jobs/batch' 'POST' $Key @{agentIds=@($deltaPc.id);kind='update-software-scan'})
 Assert ($r[0].status -eq 'queued') '0.8.0 software refresh rejected'
 $v=Call '/api/v1/admin/agents' | Where-Object id -eq $deltaPc.id
 Assert ($v.snapshot.devices[0].name -eq 'Test mouse') 'Short heartbeat erased inventory'
} finally { Call "/api/v1/admin/agents/$($deltaPc.id)" 'DELETE' | Out-Null }

# 0.8.3: Steam update requires approval and a compatible service; no external downloads in smoke.
$steamPc=Call '/api/v1/admin/agents' 'POST' $Key @{name='SMOKE-STEAM';club='LAB'}
try {
 $sp="/api/v1/service/$($steamPc.id)"; $ap="/api/v1/agent/$($steamPc.id)"; $admin="/api/v1/admin/agents/$($steamPc.id)"
 $body=@{agentIds=@($steamPc.id);kind='update-steam';confirmInstallation=$true}
 try { Call '/api/v1/admin/jobs/batch' 'POST' $Key @{agentIds=@($steamPc.id);kind='update-steam'};throw 'Steam without approval accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
 Call "$sp/heartbeat" 'POST' $steamPc.serviceToken @{version='0.8.2';automationReady=$true} | Out-Null
 $r=@(Call '/api/v1/admin/jobs/batch' 'POST' $Key $body); Assert ($r[0].status -eq 'old-service') 'Old service accepted Steam'
 Call "$sp/heartbeat" 'POST' $steamPc.serviceToken @{version='0.8.3';automationReady=$false} | Out-Null
 $r=@(Call '/api/v1/admin/jobs/batch' 'POST' $Key $body); Assert ($r[0].status -eq 'automation-not-ready') 'Steam accepted without Worker'
 Call "$sp/heartbeat" 'POST' $steamPc.serviceToken @{version='0.8.3';automationReady=$true} | Out-Null
 $r=@(Call '/api/v1/admin/jobs/batch' 'POST' $Key $body); Assert ($r[0].status -eq 'queued') 'Approved Steam update not queued'
 $poll=Call "$sp/heartbeat" 'POST' $steamPc.serviceToken @{version='0.8.2';automationReady=$true}; Assert ($null -eq $poll.job) 'Steam delivered to old service'
 $poll=Call "$sp/heartbeat" 'POST' $steamPc.serviceToken @{version='0.8.3';automationReady=$true}; Assert ($poll.job.kind -eq 'update-steam') 'Steam delivery mismatch'
 try { Call "$sp/jobs/$($poll.job.id)/package" 'POST' $steamPc.serviceToken @{url='https://example.com/SteamSetup.exe'};throw 'Unapproved Steam source accepted' } catch { if ([int]$_.Exception.Response.StatusCode -ne 400) { throw } }
 Call "$sp/jobs/$($poll.job.id)/result" 'POST' $steamPc.serviceToken @{state='completed';summary='Mock only'} | Out-Null
 $s=@{machine='SMOKE-STEAM';os='Windows test';devices=@();agentVersion='0.8.2';maintenanceAllowed=$true}
 Call "$ap/heartbeat" 'POST' $steamPc.token @{snapshot=$s} | Out-Null
 try { Call "$admin/software-review/msi" 'POST';throw 'Old agent accepted MSI review' } catch { if ([int]$_.Exception.Response.StatusCode -ne 409) { throw } }
 $s.agentVersion='0.8.3';Call "$ap/heartbeat" 'POST' $steamPc.token @{snapshot=$s} | Out-Null
 Call "$admin/software-review/msi" 'POST' | Out-Null
 $poll=Call "$ap/heartbeat" 'POST' $steamPc.token @{snapshot=$null}; Assert ($poll.job.kind -eq 'software-review-msi') 'MSI review delivery mismatch'
} finally { Call "/api/v1/admin/agents/$($steamPc.id)" 'DELETE' | Out-Null }
