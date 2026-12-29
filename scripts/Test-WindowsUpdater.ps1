# Disposable CI runner only; exercise the real updater and Windows SCM.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Requires a disposable GitHub-hosted Windows runner'}
$root=Split-Path $PSScriptRoot -Parent
$version=([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$previous='1.4.9';$target=$version
if($version -ne '1.4.10'){throw 'Review the upgrade fixture versions'}
$svc='F5DeviceOpsService'
$serviceRoot=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
$agentRoot=Join-Path $env:ProgramFiles 'F5-DeviceOps-Agent'
if((Test-Path $serviceRoot) -or (Test-Path $agentRoot) -or (Get-Service -Name $svc,'F5DeviceOpsServer' -ErrorAction SilentlyContinue) -or (Get-Process -Name 'F5.Agent','F5.Updater','F5.Automation' -ErrorAction SilentlyContinue)){throw 'Existing F5 installation: refusing test'}
$logs=Join-Path $env:RUNNER_TEMP "f5-kit-$version/updater"
$work=Join-Path $env:RUNNER_TEMP ('f5-updater-fixture-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Force -Path $logs,$work
$data=Join-Path $work 'server-data'
$url='http://127.0.0.1:5275'
$names=@('F5_DATA_DIR','F5_ADMIN_KEY','F5_VENDOR_CATALOG','F5_LAN_DISCOVERY')
$saved=@{};foreach($n in $names){$saved[$n]=[Environment]::GetEnvironmentVariable($n,'Process')}
$server=$null;$created=$false;$ownedService=$false;$ownedAgent=$false;$rsa=$null;$ownedUpdaterTask=$false
# Explicit scenario evidence. A successful step is not proof of a skipped swap.
$coverage=[ordered]@{
    schema=1
    sourceSha=$env:GITHUB_SHA
    runId=$env:GITHUB_RUN_ID
    runAttempt=$env:GITHUB_RUN_ATTEMPT
    physicalAcceptance=$false
    wtsEvidence='not-observed'
    scenarios=[ordered]@{
        signedUpgradeRollback='not-run'
        signedUpgradeAndRetry='not-run'
        selfReleaseDistribution='not-run'
        selfUpdaterTransition='not-run'
        selfUpdaterCleanup='not-run'
        sameVersionMismatch='not-run'
        repairAuthorizationAndCorrelation='not-run'
        wtsGuard='not-run'
        sameVersionRepairRollback='not-run'
        sameVersionRepair='not-run'
        absentComponentsRollback='not-run'
        absentComponentsRepair='not-run'
    }
}
function Save-Coverage {
    $coverage | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $logs 'updater-coverage.json') -Encoding utf8
}
function Require($condition,[string]$message){if(-not $condition){throw $message}}
function Admin([string]$path,[string]$method='GET',$body=$null){
    $request=@{Uri="$url/api/v1/admin/$path";Method=$method;Headers=@{Authorization="Bearer $env:F5_ADMIN_KEY"};TimeoutSec=45}
    if($null -ne $body){$request.ContentType='application/json';$request.Body=ConvertTo-Json -InputObject $body -Depth 6 -Compress}
    $response = Invoke-RestMethod @request
    if ($response -is [array]) { foreach ($row in $response) { Write-Output $row } }
    else { Write-Output $response }
}
function Copy-Part([string]$source,[string]$destination){
    $null=New-Item -ItemType Directory -Path $destination
    Get-ChildItem -LiteralPath $source -Force | Copy-Item -Destination $destination -Recurse -Force
}
function Build-Fixture([string]$v){
    $base=Join-Path $work $v
    $null=New-Item -ItemType Directory -Path $base
    foreach($part in @('agent','service')){
        $dest=Join-Path $base $part
        $component=if($part -eq 'agent'){'F5.Agent'}else{'F5.Service'}
        if($v -eq $version){Copy-Part (Join-Path $root "out/$part") $dest}
        else{
            & dotnet publish (Join-Path $root "src/$component/$component.csproj") -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 -o $dest "-p:Version=$v" "-p:UseSharedCompilation=false" "-p:ArtifactsPath=$work/build-$v-$part" "-p:UseArtifactsOutput=true" | Out-Host
            if($LASTEXITCODE -ne 0){throw "Fixture publish failed: $part $v"}
        }
        foreach($assembly in @($component,'F5.Shared')){
            $metadata=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $dest "$assembly.dll"))
            Require ($metadata.Name -ceq $assembly -and $metadata.Version.ToString(3) -eq $v) "Wrong fixture identity: expected $assembly $v; got $($metadata.Name) $($metadata.Version)"
        }
    }
    return $base
}
function Wait-Heartbeat([string]$v){
    $health=Join-Path $serviceRoot 'service-health.json'
    for($i=0;$i -lt 60;$i++){
        try{
            $h=Get-Content -LiteralPath $health -Raw | ConvertFrom-Json
            $pc=@(Admin 'agents' | Where-Object id -eq $a.id)
            if($h.version -eq $v -and $pc.Count -eq 1 -and $pc[0].serviceOnline -and $pc[0].serviceVersion -eq $v -and (Get-Service $svc).Status -eq 'Running'){
                $policy=Admin "station-compatibility/$($a.id)/policy"
                if($policy.persistence.decision.state -eq 'ordinary-declared'){return}
            }
        }catch{}
        Start-Sleep -Seconds 1
    }
    $status=(Get-Service $svc -ErrorAction SilentlyContinue).Status
    $healthExists=Test-Path -LiteralPath $health
    Write-Host "Heartbeat diagnostic: SCM=$status; health file exists=$healthExists; expected=$v"
    if($healthExists){try{$lastHealth=Get-Content -LiteralPath $health -Raw | ConvertFrom-Json; Write-Host "Local health version=$($lastHealth.version) utc=$($lastHealth.utc)"}catch{Write-Host 'Local health file unreadable'}}
    try{$matches=@(Admin 'agents' | Where-Object id -eq $a.id);Write-Host "Matching registered stations=$($matches.Count)";if($matches.Count -eq 1){Write-Host "Server serviceOnline=$($matches[0].serviceOnline); serviceVersion=$($matches[0].serviceVersion)"}}catch{Write-Host 'Admin heartbeat query failed'}
    throw "Heartbeat not confirmed: $v"
}
function Publish-Fixture([string]$base,[bool]$broken){
    $release=Join-Path $data "releases/$target"
    # The fixture server may still be verifying bundle.zip. Build off-path, then
    # swap complete directories after the final reader releases its handle.
    $published=$release
    $release=Join-Path $work ('fixture-next-'+[Guid]::NewGuid().ToString('N'))
    $null=New-Item -ItemType Directory -Path $release
    $zip=Join-Path $release 'bundle.zip'
    $exe=Join-Path $base 'service/F5.Service.exe'
    $original=$exe+'.original'
    if($broken){[IO.File]::Move($exe,$original)}
    try{
        if($broken){[IO.File]::WriteAllBytes($exe,[byte[]]@(1,2,3,4))}
        # The invalid service launcher is signed intentionally, only with the ephemeral CI key.
        # Move the original outside the archive to keep the bundle structure identical.
        if($broken){[IO.File]::Move($original,(Join-Path $work 'service-original.exe'))}
        [IO.Compression.ZipFile]::CreateFromDirectory($base,$zip,[IO.Compression.CompressionLevel]::Fastest,$false)
    }finally{
        if($broken){
            $stored=Join-Path $work 'service-original.exe'
            if(Test-Path $stored){[IO.File]::Move($stored,$exe,$true)}
            elseif(Test-Path $original){[IO.File]::Move($original,$exe,$true)}
        }
    }
    $manifest=@{schema=1;version=$target;architecture='win-x64';size=(Get-Item -LiteralPath $zip).Length;sha256=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash;components=@('agent','service')}
    $bytes=[Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $manifest -Compress))
    [IO.File]::WriteAllBytes((Join-Path $release 'manifest.json'),$bytes)
    [IO.File]::WriteAllBytes((Join-Path $release 'manifest.sig'),$rsa.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1))
    $null=New-Item -ItemType Directory -Path (Split-Path -Parent $published) -Force
    $previous=Join-Path $work ('fixture-old-'+[Guid]::NewGuid().ToString('N'))
    if(Test-Path -LiteralPath $published){
        for($attempt=0;;$attempt++){
            try{[IO.Directory]::Move($published,$previous);break}
            catch [System.IO.IOException],[System.UnauthorizedAccessException]{
                if($attempt -ge 60){throw}
                Start-Sleep -Milliseconds 250
            }
        }
    }
    try{[IO.Directory]::Move($release,$published)}
    catch{
        if(Test-Path -LiteralPath $previous){[IO.Directory]::Move($previous,$published)}
        throw
    }
    # Keep retired fixtures inside the temporary work directory until the server stops.
}
function Start-FixtureServer {
    $proc=Start-Process -FilePath (Join-Path $root 'out/server/F5.Server.exe') -WorkingDirectory (Join-Path $root 'out/server') -ArgumentList '--urls',$url -PassThru -RedirectStandardOutput (Join-Path $logs ('server-'+[guid]::NewGuid().ToString('N')+'.log')) -RedirectStandardError (Join-Path $logs ('server-error-'+[guid]::NewGuid().ToString('N')+'.log'))
    try{
        for($i=0;$i -lt 30;$i++){try{if((Invoke-RestMethod "$url/api/health" -TimeoutSec 2).status -eq 'ok'){return $proc}}catch{};if($proc.HasExited){throw 'Server exited'};Start-Sleep -Seconds 1}
        try{$health=Invoke-RestMethod "$url/api/health" -TimeoutSec 2;Write-Host "Fixture health status=$($health.status) version=$($health.version)"}catch{Write-Host 'Fixture health endpoint unavailable'}
        throw 'Local server not ready'
    }catch{if(-not $proc.HasExited){Stop-Process -Id $proc.Id -Force;$proc.WaitForExit()};$proc.Dispose();throw}
}
function Assign-RepairFixture {
    $record=Admin "releases/repair/$($a.id)" 'POST' @{version=$target;confirm=$true;acceptOriginalRollback=$true;allowOffline=$true}
    Require ($record.id -eq $a.id -and $record.version -eq $target -and $record.state -eq 'queued' -and $record.repairId -match '^[a-f0-9]{32}$' -and [DateTimeOffset]$record.repairExpires -gt [DateTimeOffset]::UtcNow) 'Repair API assignment invalid'
    return $record.repairId
}
function Run-Updater([string]$label,[string]$expected,[string]$repairId=''){
    $updater=Join-Path $root 'out/updater/F5.Updater.exe'
    for($attempt=0;$attempt -lt 6;$attempt++){
        $p=Start-Process -FilePath $updater -WorkingDirectory (Split-Path $updater) -PassThru -RedirectStandardOutput (Join-Path $logs "$label-$attempt.log") -RedirectStandardError (Join-Path $logs "$label-$attempt-error.log")
        try{
            if(-not $p.WaitForExit(240000)){Stop-Process -Id $p.Id -Force;$p.WaitForExit();throw 'Updater timed out'}
            $exit=$p.ExitCode
        }finally{$p.Dispose()}
        $state=@((Admin 'releases').targets | Where-Object id -eq $a.id)
        Require ($state.Count -eq 1) 'Release assignment missing'
        if($repairId){Require ($state[0].repairId -eq $repairId) 'Repair correlation lost'}
        if($state[0].state -eq $expected){
            Require (($expected -in @('completed','failed','waiting') -and $exit -eq 0) -or ($expected -eq 'rolled-back' -and $exit -ne 0)) 'Unexpected updater exit status'
            return
        }
        if($state[0].state -ne 'waiting' -or $exit -ne 0){throw "Unexpected updater state: $($state[0].state); exit $exit"}
        Start-Sleep -Seconds 2
    }
    throw 'Updater could not obtain the operation lock'
}
try{
    $old=Build-Fixture $previous
    $new=Build-Fixture $target
    $env:F5_DATA_DIR=$data
    $env:F5_ADMIN_KEY=[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N')
    $env:F5_VENDOR_CATALOG='false';$env:F5_LAN_DISCOVERY='false'
    # Initialize the disposable RC7 fixture through the existing test-only receipt.
    & node (Join-Path $root 'tests/initialized_fixture.mjs') $data CI-UPDATER
    Require ($LASTEXITCODE -eq 0) 'Synthetic initialized updater test data failed'
    $server=Start-FixtureServer
    $null=Admin 'server-club' 'POST' @{name='CI-UPDATER';confirm=$true}
    $a=Admin 'agents' 'POST' @{name='CI-UPDATER';club='CI-UPDATER'}
    $null=Admin "station-compatibility/$($a.id)/policy" 'POST' @{revision=0;mode='ordinary';confirm=$true}
    $null=New-Item -ItemType Directory -Path $serviceRoot;$ownedService=$true
    $up=Join-Path $serviceRoot 'updater'
    $null=New-Item -ItemType Directory -Path $up
    Copy-Part (Join-Path $old 'service') (Join-Path $serviceRoot 'bin')
    # Mark ownership before copying so partial fixture copies are cleaned.
    $null=New-Item -ItemType Directory -Path $agentRoot;$ownedAgent=$true
    Get-ChildItem -LiteralPath (Join-Path $old 'agent') -Force | Copy-Item -Destination $agentRoot -Recurse -Force
    $settings=Join-Path $serviceRoot 'settings.json'
    @{Server=$url;Id=$a.id;Token=$a.serviceToken;AllowInsecureLab=$true;IncludeProcessNames=$false} | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding utf8
    $settingsHash=(Get-FileHash -LiteralPath $settings).Hash
    [IO.File]::WriteAllText((Join-Path $up 'version.txt'),$previous)
    $rsa=[Security.Cryptography.RSA]::Create(3072)
    [IO.File]::WriteAllText((Join-Path $up 'release-public.xml'),$rsa.ToXmlString($false))
    # A syntactically valid public SSH key is required by saved club defaults.
    # This fixture never uses SSH or creates a private SSH key.
    $ssh=[byte[]]::new(51)
    $ssh[3]=11
    [Text.Encoding]::ASCII.GetBytes('ssh-ed25519').CopyTo($ssh,4)
    $ssh[18]=32
    [Security.Cryptography.RandomNumberGenerator]::GetBytes(32).CopyTo($ssh,19)
    $null=Admin 'bootstrap/defaults' 'POST' @{club='CI-UPDATER';agentUser='USER';releasePublicKey=$rsa.ToXmlString($false);ssh=@{adminUser='admin';publicKey=('ssh-ed25519 '+[Convert]::ToBase64String($ssh))}}
    $liveExe=Join-Path $serviceRoot 'bin/F5.Service.exe'
    $liveAgent=Join-Path $agentRoot 'F5.Agent.exe'
    $oldServiceHash=(Get-FileHash -LiteralPath $liveExe).Hash
    $oldAgentHash=(Get-FileHash -LiteralPath $liveAgent).Hash
    $null=New-Service -Name $svc -BinaryPathName ('"'+$liveExe+'"') -StartupType Manual;$created=$true
    Start-Service $svc
    Wait-Heartbeat $previous
    Publish-Fixture $new $true
    Admin 'releases/assign' 'POST' @{version=$target;agentIds=@($a.id)} | Out-Null
    Run-Updater 'rollback' 'rolled-back'
    # This isolated HTTP fixture confirms actual rollback on the station, not
    # trusted HTTPS evidence for production quarantine. The terminal state must
    # still reach the server with the exact attempt and no countable marker.
    $rolled=@((Admin 'releases').targets | Where-Object id -eq $a.id)
    Require ($rolled.Count -eq 1 -and $rolled[0].attemptConfirmed -eq $true -and $rolled[0].attemptId -match '^[a-f0-9]{32}$' -and $rolled[0].rollbackVerified -eq $false) 'Loopback rollback must stay correlated but not count as HTTPS evidence'
    Wait-Heartbeat $previous
    Require ((Get-Content -LiteralPath (Join-Path $up 'version.txt') -Raw).Trim() -eq $previous) 'Rollback version marker mismatch'
    Require ((Get-FileHash -LiteralPath $liveExe).Hash -eq $oldServiceHash -and (Get-FileHash -LiteralPath $liveAgent).Hash -eq $oldAgentHash) 'Original launcher hash mismatch'
    Require (-not (Test-Path (Join-Path $up 'transaction.json'))) 'Rollback transaction not cleared'
    Require ((Get-FileHash -LiteralPath $settings).Hash -eq $settingsHash) 'Settings changed during rollback'
    $coverage.scenarios.signedUpgradeRollback='pass'
    Write-Host 'PASS: signed invalid-launcher package rolled back with previous real service heartbeat'
    Publish-Fixture $new $false
    Admin 'releases/assign' 'POST' @{version=$target;agentIds=@($a.id)} | Out-Null
    Run-Updater 'upgrade' 'completed'
    Wait-Heartbeat $target
    Require ((Get-Content -LiteralPath (Join-Path $up 'version.txt') -Raw).Trim() -eq $target) 'Upgrade version marker mismatch'
    Require ((Get-FileHash -LiteralPath $liveExe).Hash -eq (Get-FileHash -LiteralPath (Join-Path $new 'service/F5.Service.exe')).Hash) 'Target service hash mismatch'
    Require ((Get-FileHash -LiteralPath $liveAgent).Hash -eq (Get-FileHash -LiteralPath (Join-Path $new 'agent/F5.Agent.exe')).Hash) 'Target agent hash mismatch'
    Require ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $agentRoot 'F5.Agent.dll')).Version.ToString(3) -eq $target) 'Agent version mismatch'
    Require (-not (Test-Path (Join-Path $up 'transaction.json'))) 'Upgrade transaction not cleared'
    Require ((Get-FileHash -LiteralPath $settings).Hash -eq $settingsHash) 'Settings changed during upgrade'
    Admin 'releases/assign' 'POST' @{version=$target;agentIds=@($a.id)} | Out-Null
    Run-Updater 'idempotent' 'completed'
    Wait-Heartbeat $target
    $coverage.scenarios.signedUpgradeAndRetry='pass'
    Write-Host "PASS: signed $previous to $target upgrade, real SCM heartbeat, preserved settings and verified same-version retry"

    # Self-update uses a previous-version build of CURRENT source, not a published legacy binary.
    # Preserve WTS admission; never bypass it merely to obtain coverage.
    $selfDir=Join-Path $data 'updater-self-releases'
    $null=New-Item -ItemType Directory -Path $selfDir
    $signingKey=Join-Path $work 'ephemeral-transition-key.xml'
    [IO.File]::WriteAllText($signingKey,$rsa.ToXmlString($true))
    try{& (Join-Path $root 'scripts/New-UpdaterTransitionKit.ps1') -PrivateKeyFile $signingKey -OutputDirectory $selfDir}
    finally{Remove-Item -LiteralPath $signingKey -Force}
    $selfApi="$url/api/v1/service/$($a.id)/updater-release"
    $serviceHeaders=@{Authorization="Bearer $($a.serviceToken)"}
    $unauthorized=Invoke-WebRequest -Uri $selfApi -SkipHttpErrorCheck -TimeoutSec 15
    Require ($unauthorized.StatusCode -eq 401) 'Self-release available without Service token'
    $offerResponse=Invoke-WebRequest -Uri $selfApi -Headers $serviceHeaders -SkipHttpErrorCheck -TimeoutSec 20
    Require ($offerResponse.StatusCode -eq 200) ("Self-release offer missing: HTTP "+$offerResponse.StatusCode)
    $offer=$offerResponse.Content|ConvertFrom-Json
    Require ($offer.version -eq $target -and $offer.protocol -eq 1) 'Self-release offer contract mismatch'
    $wrongFile=Invoke-WebRequest -Uri "$selfApi/$target/bundle.zip" -Headers $serviceHeaders -SkipHttpErrorCheck -TimeoutSec 15
    Require ($wrongFile.StatusCode -eq 404) 'Unexpected self-release filename accepted'
    $metadata=Invoke-RestMethod -Uri "$selfApi/$target/transition.json" -Headers $serviceHeaders -TimeoutSec 20
    if($metadata -is [string]){$metadata=$metadata|ConvertFrom-Json}
    Require ($metadata.version -eq $target -and $metadata.purpose -eq 'f5-updater-transition') 'Self-release manifest response invalid'
    $coverage.scenarios.selfReleaseDistribution='pass'
    $session=Start-Process -FilePath (Join-Path $root 'out/updater/F5.Updater.exe') -ArgumentList '--session-evidence' -PassThru -Wait
    try{$selfEvidence=$session.ExitCode}finally{$session.Dispose()}
    Require ($selfEvidence -in @(0,4,5)) 'Invalid self-update WTS evidence'
    if($selfEvidence -ne 0){
        $coverage.scenarios.selfUpdaterTransition='blocked-wts'
        $coverage.scenarios.selfUpdaterCleanup='blocked-wts'
        Write-Host 'SKIP actual self-update handoff: interactive or unknown WTS sessions; signed distribution checked'
    }else{
        $liveUpdater=Join-Path $up 'bin'
        & dotnet publish (Join-Path $root 'src/F5.Updater/F5.Updater.csproj') -c Release -r win-x64 --self-contained true --disable-build-servers -m:1 -o $liveUpdater "-p:Version=$previous" "-p:UseSharedCompilation=false" "-p:ArtifactsPath=$work/build-self-updater" "-p:UseArtifactsOutput=true" | Out-Host
        Require ($LASTEXITCODE -eq 0) 'Synthetic previous updater publish failed'
        $updaterExe=Join-Path $liveUpdater 'F5.Updater.exe'
        Require ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $liveUpdater 'F5.Updater.dll')).Version.ToString(3) -eq $previous) 'Synthetic updater version mismatch'
        $taskName='F5DeviceOpsUpdater';$handoffName='F5DeviceOpsUpdaterHandoff'
        Require (-not (Get-ScheduledTask -TaskName $taskName,$handoffName -ErrorAction SilentlyContinue)) 'Unexpected existing updater task'
        $action=New-ScheduledTaskAction -Execute $updaterExe -WorkingDirectory $liveUpdater
        $trigger=New-ScheduledTaskTrigger -Once -At (Get-Date).AddDays(1)
        $principal=New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        $null=Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal
        $ownedUpdaterTask=$true
        Start-ScheduledTask -TaskName $taskName
        $pending=Join-Path $up 'self-stage/pending'
        for($i=0;$i -lt 180;$i++){
            $handoff=Get-ScheduledTask -TaskName $handoffName -ErrorAction SilentlyContinue
            if($handoff -and (Get-ScheduledTask -TaskName $taskName).State -ne 'Running'){break}
            Start-Sleep -Seconds 1
        }
        Require ($null -ne $handoff -and (Test-Path (Join-Path $pending 'verified.json'))) 'Verified handoff not armed'
        Require ($handoff.Actions.Count -eq 1 -and $handoff.Actions[0].Arguments -eq '--managed-updater-handoff') 'Unexpected handoff action'
        Start-ScheduledTask -TaskName $handoffName
        $resultPath=Join-Path $pending 'handoff-result.json'
        for($i=0;$i -lt 180;$i++){if(Test-Path $resultPath){break};Start-Sleep -Seconds 1}
        Require (Test-Path $resultPath) 'Self-update terminal result missing'
        $result=Get-Content -LiteralPath $resultPath -Raw|ConvertFrom-Json
        Require ($result.State -eq 'completed' -and $result.Version -eq $target) 'Self-update not completed'
        Require ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $liveUpdater 'F5.Updater.dll')).Version.ToString(3) -eq $target) 'Updater binary version not changed'
        Require ((Get-FileHash -LiteralPath $updaterExe).Hash -eq (Get-FileHash -LiteralPath (Join-Path $root 'out/updater/F5.Updater.exe')).Hash) 'Updater launcher hash mismatch'
        Require ((Get-FileHash -LiteralPath $settings).Hash -eq $settingsHash -and (Get-FileHash -LiteralPath $liveAgent).Hash -eq (Get-FileHash -LiteralPath (Join-Path $new 'agent/F5.Agent.exe')).Hash -and (Get-FileHash -LiteralPath $liveExe).Hash -eq (Get-FileHash -LiteralPath (Join-Path $new 'service/F5.Service.exe')).Hash) 'Self-update modified other components or registration'
        $coverage.scenarios.selfUpdaterTransition='pass'
        for($i=0;$i -lt 30;$i++){if((Get-ScheduledTask -TaskName $handoffName).State -ne 'Running'){break};Start-Sleep -Seconds 1}
        Start-ScheduledTask -TaskName $taskName
        for($i=0;$i -lt 90;$i++){
            if(-not (Get-ScheduledTask -TaskName $handoffName -ErrorAction SilentlyContinue) -and -not (Test-Path $pending)){break}
            Start-Sleep -Seconds 1
        }
        Require (-not (Get-ScheduledTask -TaskName $handoffName -ErrorAction SilentlyContinue) -and -not (Test-Path $pending)) 'Terminal handoff not cleaned'
        Require (Test-Path (Join-Path $up 'self-stage/last-result.json')) 'Self-update result not retained'
        $coverage.scenarios.selfUpdaterCleanup='pass'
        for($i=0;$i -lt 30;$i++){if((Get-ScheduledTask -TaskName $taskName).State -ne 'Running'){break};Start-Sleep -Seconds 1}
        Unregister-ScheduledTask -TaskName $taskName -Confirm:$false
        $ownedUpdaterTask=$false
        Write-Host 'PASS: signed self-update from synthetic prior version and independent SYSTEM task cleanup'
    }

    # Change an inactive Agent launcher only, leaving assembly identity and rollback structure intact.
    $goodAgent=(Get-FileHash -LiteralPath $liveAgent).Hash
    $goodService=(Get-FileHash -LiteralPath $liveExe).Hash
    $stream=[IO.File]::Open($liveAgent,[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try{$stream.Write([byte[]]@(1,2,3,4),0,4)}finally{$stream.Dispose()}
    $damaged=(Get-FileHash -LiteralPath $liveAgent).Hash
    Require ($damaged -ne $goodAgent) 'Fixture did not change Agent hash'
    Admin 'releases/assign' 'POST' @{version=$target;agentIds=@($a.id)} | Out-Null
    Run-Updater 'same-version-mismatch' 'failed'
    Require ((Get-FileHash -LiteralPath $liveAgent).Hash -eq $damaged) 'Verification unexpectedly modified Agent'
    Wait-Heartbeat $target

    $coverage.scenarios.sameVersionMismatch='pass'

    # Same-version repair with a signed but unlaunchable service must roll back
    # to the exact original bytes, including the damaged Agent; not claim integrity.
    Publish-Fixture $new $true
    # Offline recovery is explicit; ordinary assignment must reject the missing Agent heartbeat.
    $denied=Invoke-WebRequest -Uri "$url/api/v1/admin/releases/repair/$($a.id)" -Method POST -Headers @{Authorization="Bearer $env:F5_ADMIN_KEY"} -ContentType 'application/json' -Body (ConvertTo-Json @{version=$target;confirm=$true;acceptOriginalRollback=$true;allowOffline=$false} -Compress) -SkipHttpErrorCheck -TimeoutSec 40
    Require ($denied.StatusCode -eq 409) 'Implicit offline repair accepted'
    $repair=Assign-RepairFixture
    $poll="$url/api/v1/service/$($a.id)/release"
    $headers=@{Authorization="Bearer $($a.serviceToken)"}
    $oldPoll=Invoke-WebRequest -Uri $poll -Headers $headers -TimeoutSec 10
    Require ($oldPoll.StatusCode -eq 204) 'Legacy updater received repair assignment'
    $v1=Invoke-WebRequest -Uri $poll -Headers @{Authorization="Bearer $($a.serviceToken)";'X-F5-Repair-Protocol'='1'} -TimeoutSec 10
    Require ($v1.StatusCode -eq 204) 'Protocol 1 updater received WTS-required repair'
    $v2=Invoke-RestMethod -Uri $poll -Headers @{Authorization="Bearer $($a.serviceToken)";'X-F5-Repair-Protocol'='2'} -TimeoutSec 10
    Require ($v2.repairId -eq $repair -and $v2.version -eq $target) 'Protocol 2 assignment missing'
    $stale=Invoke-WebRequest -Uri "$poll/report" -Method POST -Headers $headers -ContentType 'application/json' -Body (ConvertTo-Json @{version=$target;state='completed';detail='stale fixture report'} -Compress) -SkipHttpErrorCheck -TimeoutSec 10
    Require ($stale.StatusCode -eq 409) 'Uncorrelated report confirmed repair'
    $premature=Invoke-WebRequest -Uri "$poll/report" -Method POST -Headers @{Authorization="Bearer $($a.serviceToken)";'X-F5-Repair-Protocol'='2'} -ContentType 'application/json' -Body (ConvertTo-Json @{version=$target;state='completed';detail='premature fixture report';repairId=$repair} -Compress) -SkipHttpErrorCheck -TimeoutSec 10
    Require ($premature.StatusCode -eq 409) 'Repair completed before applying'
    $coverage.scenarios.repairAuthorizationAndCorrelation='pass'
    $observation=Start-Process -FilePath (Join-Path $root 'out/updater/F5.Updater.exe') -ArgumentList '--session-evidence' -PassThru -Wait
    try{$evidence=$observation.ExitCode}finally{$observation.Dispose()}
    Require ($evidence -in @(0,4,5)) 'Invalid WTS evidence result'
    $coverage.wtsEvidence=switch($evidence){0{'clear'} 4{'present'} 5{'unknown'}}
    if($evidence -ne 0){
        Run-Updater 'repair-wts-blocked' 'waiting' $repair
        Require ((Get-FileHash -LiteralPath $liveAgent).Hash -eq $damaged -and (Get-FileHash -LiteralPath $liveExe).Hash -eq $goodService) 'WTS guard changed live files'
        Require (-not (Test-Path (Join-Path $up 'transaction.json'))) 'WTS guard created a transaction'
        Require ((Get-FileHash -LiteralPath $settings).Hash -eq $settingsHash) 'WTS guard changed settings'
        Admin "releases/targets/$($a.id)" 'DELETE' | Out-Null
        $coverage.scenarios.wtsGuard='pass'
        foreach($scenario in @('sameVersionRepairRollback','sameVersionRepair','absentComponentsRollback','absentComponentsRepair')){$coverage.scenarios[$scenario]='blocked-wts'}
        Write-Host 'PASS: real WTS guard blocks repair; SKIP binary swap cases on runner with interactive or unknown sessions'
        return
    }
    $coverage.scenarios.wtsGuard='not-exercised-clear'
    Run-Updater 'repair-rollback' 'rolled-back' $repair
    Wait-Heartbeat $target
    Require ((Get-FileHash -LiteralPath $liveAgent).Hash -eq $damaged -and (Get-FileHash -LiteralPath $liveExe).Hash -eq $goodService) 'Repair rollback did not preserve original bytes'
    Require (-not (Test-Path (Join-Path $up 'transaction.json'))) 'Repair rollback journal not cleared'
    Require ((Get-FileHash -LiteralPath $settings).Hash -eq $settingsHash) 'Settings changed during repair rollback'
    $coverage.scenarios.sameVersionRepairRollback='pass'

    Publish-Fixture $new $false
    $repair=Assign-RepairFixture
    Run-Updater 'repair-success' 'completed' $repair
    Wait-Heartbeat $target
    Require ((Get-FileHash -LiteralPath $liveAgent).Hash -eq $goodAgent -and (Get-FileHash -LiteralPath $liveExe).Hash -eq $goodService) 'Repair did not restore trusted hashes'
    Require ((Get-Content -LiteralPath (Join-Path $up 'version.txt') -Raw).Trim() -eq $target) 'Repair changed installed version'
    Require (-not (Test-Path (Join-Path $up 'transaction.json'))) 'Repair transaction not cleared'
    Require ((Get-FileHash -LiteralPath $settings).Hash -eq $settingsHash) 'Settings changed during repair'
    Require (@(Admin 'agents' | Where-Object id -eq $a.id).Count -eq 1) 'Registered station identity not preserved'
    $coverage.scenarios.sameVersionRepair='pass'
    Write-Host 'PASS: same-version mismatch, legacy protocol rejection, correlated rollback and repair, preserved registration'

    # Both component directories absent; preserve the existing service registration.
    Stop-Service -Name $svc
    Remove-Item -LiteralPath (Join-Path $serviceRoot 'bin') -Recurse -Force
    Remove-Item -LiteralPath $agentRoot -Recurse -Force
    for($i=0;$i -lt 65;$i++){
        $pc=@(Admin 'agents' | Where-Object id -eq $a.id)
        if($pc.Count -eq 1 -and -not $pc[0].serviceOnline){break}
        Start-Sleep -Seconds 1
    }
    Require ($pc.Count -eq 1 -and -not $pc[0].serviceOnline -and $pc[0].serviceVersion -eq $target) 'Historical offline service version unavailable'
    Publish-Fixture $new $true
    $repair=Assign-RepairFixture
    Run-Updater 'absent-components-rollback' 'rolled-back' $repair
    Require ((Get-Service $svc).Status -eq 'Stopped' -and -not (Test-Path (Join-Path $serviceRoot 'bin')) -and -not (Test-Path $agentRoot)) 'Absent original or stopped SCM state not preserved'
    Require (-not (Test-Path (Join-Path $up 'transaction.json'))) 'Absent component rollback journal not cleared'
    $coverage.scenarios.absentComponentsRollback='pass'
    Publish-Fixture $new $false
    $repair=Assign-RepairFixture
    Run-Updater 'absent-components-repair' 'completed' $repair
    Wait-Heartbeat $target
    Require ((Get-FileHash -LiteralPath $liveAgent).Hash -eq $goodAgent -and (Get-FileHash -LiteralPath $liveExe).Hash -eq $goodService) 'Missing components not restored'
    Require ((Get-FileHash -LiteralPath $settings).Hash -eq $settingsHash) 'Offline repair changed registration settings'
    $coverage.scenarios.absentComponentsRepair='pass'
    Write-Host 'PASS: offline Service and Agent directories restored; stopped-state rollback and original registration preserved'
}finally{
    try{
        if($ownedUpdaterTask){
            foreach($name in @('F5DeviceOpsUpdaterHandoff','F5DeviceOpsUpdater')){
                if(Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue){Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue;Unregister-ScheduledTask -TaskName $name -Confirm:$false}
            }
        }
        if($created){
            Stop-Service -Name $svc -ErrorAction Stop
            & sc.exe delete $svc | Out-Null
            if($LASTEXITCODE -ne 0){throw 'Fixture service removal failed'}
        }
        if($ownedAgent -and (Test-Path $agentRoot)){Remove-Item -LiteralPath $agentRoot -Recurse -Force}
        if($ownedService -and (Test-Path $serviceRoot)){Remove-Item -LiteralPath $serviceRoot -Recurse -Force}
    }finally{
        if($null -ne $server){if(-not $server.HasExited){Stop-Process -Id $server.Id -Force;$server.WaitForExit()};$server.Dispose()}
        if($null -ne $rsa){$rsa.Dispose()}
        foreach($n in $names){[Environment]::SetEnvironmentVariable($n,$saved[$n],'Process')}
        try{if(Test-Path $work){Remove-Item -LiteralPath $work -Recurse -Force}}finally{Save-Coverage}
    }
}
