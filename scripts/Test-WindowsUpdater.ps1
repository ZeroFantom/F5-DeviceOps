# Disposable CI runner only; exercise the real updater and Windows SCM.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Requires a disposable GitHub-hosted Windows runner'}
$root=Split-Path $PSScriptRoot -Parent
$version=([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$previous='1.0.0';$target=$version
if($version -ne '1.1.0'){throw 'Review the upgrade fixture versions'}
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
$server=$null;$created=$false;$ownedService=$false;$ownedAgent=$false;$rsa=$null
function Require($condition,[string]$message){if(-not $condition){throw $message}}
function Admin([string]$path,[string]$method='GET',$body=$null){
    $request=@{Uri="$url/api/v1/admin/$path";Method=$method;Headers=@{Authorization="Bearer $env:F5_ADMIN_KEY"};TimeoutSec=10}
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
            if($h.version -eq $v -and $pc.Count -eq 1 -and $pc[0].serviceOnline -and $pc[0].serviceVersion -eq $v -and (Get-Service $svc).Status -eq 'Running'){return}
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
    if(Test-Path $release){Remove-Item -LiteralPath $release -Recurse -Force}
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
}
function Run-Updater([string]$label,[string]$expected){
    $updater=Join-Path $root 'out/updater/F5.Updater.exe'
    for($attempt=0;$attempt -lt 6;$attempt++){
        $p=Start-Process -FilePath $updater -WorkingDirectory (Split-Path $updater) -PassThru -RedirectStandardOutput (Join-Path $logs "$label-$attempt.log") -RedirectStandardError (Join-Path $logs "$label-$attempt-error.log")
        try{
            if(-not $p.WaitForExit(240000)){Stop-Process -Id $p.Id -Force;$p.WaitForExit();throw 'Updater timed out'}
            $exit=$p.ExitCode
        }finally{$p.Dispose()}
        $state=@((Admin 'releases').targets | Where-Object id -eq $a.id)
        Require ($state.Count -eq 1) 'Release assignment missing'
        if($state[0].state -eq $expected){
            Require (($expected -eq 'completed' -and $exit -eq 0) -or ($expected -eq 'rolled-back' -and $exit -ne 0)) 'Unexpected updater exit status'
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
    # The mandatory first-run gate is also active in this isolated fixture.
    # Use the same exclusive synthetic receipt as Test-WindowsService, not a bypass.
    & node (Join-Path $root 'tests/initialized_fixture.mjs') $data CI-UPDATER
    Require ($LASTEXITCODE -eq 0) 'Synthetic initialized updater test data failed'
    $server=Start-Process -FilePath (Join-Path $root 'out/server/F5.Server.exe') -WorkingDirectory (Join-Path $root 'out/server') -ArgumentList '--urls',$url -PassThru -RedirectStandardOutput (Join-Path $logs 'server.log') -RedirectStandardError (Join-Path $logs 'server-error.log')
    $ready=$false
    for($i=0;$i -lt 30;$i++){try{if((Invoke-RestMethod "$url/api/health" -TimeoutSec 2).status -eq 'ok'){$ready=$true;break}}catch{};if($server.HasExited){throw 'Server exited'};Start-Sleep -Seconds 1}
    if(-not $ready){
        try{$health=Invoke-RestMethod "$url/api/health" -TimeoutSec 2;Write-Host "Fixture health status=$($health.status) version=$($health.version)"}catch{Write-Host 'Fixture health endpoint unavailable'}
    }
    Require $ready 'Local server not ready'
    $null=Admin 'server-club' 'POST' @{name='CI-UPDATER';confirm=$true}
    $a=Admin 'agents' 'POST' @{name='CI-UPDATER';club='CI-UPDATER'}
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
    Wait-Heartbeat $previous
    Require ((Get-Content -LiteralPath (Join-Path $up 'version.txt') -Raw).Trim() -eq $previous) 'Rollback version marker mismatch'
    Require ((Get-FileHash -LiteralPath $liveExe).Hash -eq $oldServiceHash -and (Get-FileHash -LiteralPath $liveAgent).Hash -eq $oldAgentHash) 'Original launcher hash mismatch'
    Require (-not (Test-Path (Join-Path $up 'transaction.json'))) 'Rollback transaction not cleared'
    Require ((Get-FileHash -LiteralPath $settings).Hash -eq $settingsHash) 'Settings changed during rollback'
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
    Run-Updater 'idempotent' 'completed'
    Wait-Heartbeat $target
    Write-Host "PASS: signed $previous to $target upgrade, real SCM heartbeat, preserved settings and no-op retry"
}finally{
    try{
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
        if(Test-Path $work){Remove-Item -LiteralPath $work -Recurse -Force}
    }
}
