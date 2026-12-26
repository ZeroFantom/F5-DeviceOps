# CI-only isolated test; copies/removes the kit, never starts F5 services.
param([switch]$IncludeTestKit)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$kit = Join-Path $env:ProgramFiles "F5 DeviceOps\Current"
$dist = Join-Path $root 'dist'
$exe = Join-Path $root "out/test-kit/F5-DeviceOps-$version-win-x64-Setup.exe"
$bootstrap = Join-Path $root "out/station-installer/F5-DeviceOps-$version-win-x64-Updater.exe"
$bootstrapDir = Join-Path $env:ProgramFiles "F5 DeviceOps Bootstrap\Current"
$serverExe = Join-Path $dist "F5-DeviceOps-$version-win-x64-Server.exe"
$build=(Get-Content -LiteralPath (Join-Path $root 'out/server/build-id.txt') -Raw).Trim()
if($build -notmatch '^[a-f0-9]{16}$'){throw 'Invalid server build ID'}
$serverDir = Join-Path $env:ProgramFiles "F5 DeviceOps Server\Current"
$logs = Join-Path $env:RUNNER_TEMP "f5-kit-$version"
if ((Test-Path $kit) -or (Test-Path $serverDir) -or (Test-Path $bootstrapDir)) { throw 'Test requires a clean runner; never replace an existing kit' }
if (Get-Service -Name 'F5DeviceOpsService','F5DeviceOpsServer' -ErrorAction SilentlyContinue) { throw 'Test requires a clean runner without F5 services' }
$null = New-Item -ItemType Directory -Force -Path $logs
# Verify the actual installed license documents, not merely the installer declarations.
function Assert-LicenseFiles([string]$actual,[switch]$Web,[switch]$Standalone) {
    $licenses = @{
        'LICENSE-PolyForm.txt' = 'LICENSE'
        'LICENSE-MIT.txt' = 'docs/legal/LICENSE-MIT.txt'
        'COMMERCIAL-LICENSE.md' = 'docs/legal/commercial.md'
    }
    foreach ($name in $licenses.Keys) {
        $source = Join-Path $root $licenses[$name]
        $destination = Join-Path $actual $name
        if (-not (Test-Path -LiteralPath $destination -PathType Leaf) -or
            (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash) {
            throw "Missing or altered installed license: $name"
        }
    }
    if ($Web) {
        $relative = 'wwwroot/react/THIRD-PARTY-NOTICES.txt'
        $source = Join-Path $root ('out/server/'+$relative)
        $destination = if ($Standalone) { Join-Path $actual $relative } else { Join-Path $actual ('server/'+$relative) }
        if (-not (Test-Path -LiteralPath $destination -PathType Leaf) -or
            (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash) {
            throw 'Missing or altered installed Web notices'
        }
        $lock = Get-Content -LiteralPath (Join-Path $root 'src/F5.Web/package-lock.json') -Raw | ConvertFrom-Json -AsHashtable
        $notice = Get-Content -LiteralPath $destination -Raw
        foreach ($entry in $lock.packages.GetEnumerator()) {
            if ($entry.Key -and $entry.Value['dev'] -ne $true) {
                $label = $entry.Key+' @ '+$entry.Value.version+' ('+$entry.Value.license+')'
                if (-not $notice.Contains($label)) { throw "Missing runtime license entry: $($entry.Key)" }
            }
        }
    }
}
# Compare exact relative file inventories, as well as hashes, for passive client payloads.
function Assert-ExactPayload([string]$source,[string]$destination) {
    $sourceFiles = @(Get-ChildItem -LiteralPath $source -File -Recurse -Force)
    $actualFiles = @(Get-ChildItem -LiteralPath $destination -File -Recurse -Force)
    if ($sourceFiles.Count -ne $actualFiles.Count) { throw 'Installed payload file count differs' }
    foreach ($file in $sourceFiles) {
        $relative = [IO.Path]::GetRelativePath($source,$file.FullName)
        $other = Join-Path $destination $relative
        if (-not (Test-Path -LiteralPath $other -PathType Leaf) -or
            (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $other -Algorithm SHA256).Hash) {
            throw "Installed payload differs: $relative"
        }
    }
}
$script:standaloneKey=$null
function Test-StandaloneServer([switch]$Restored) {
    $data=Join-Path $logs 'server-data'
    $work=Join-Path $logs 'different-working-directory'
    $null=New-Item -ItemType Directory -Force -Path $work
    $names=@('F5_DATA_DIR','F5_ADMIN_KEY','F5_VENDOR_CATALOG','F5_LAN_DISCOVERY')
    $saved=@{}
    foreach($name in $names){$saved[$name]=[Environment]::GetEnvironmentVariable($name,'Process')}
    $p=$null
    try {
        $env:F5_DATA_DIR=$data
        if (-not $Restored) {
            & node (Join-Path $root 'tests/initialized_fixture.mjs') $data 'INSTALLER-LAB'
            if ($LASTEXITCODE -ne 0) { throw 'Synthetic initialized installer test data failed' }
        }
        # Exercise the actual on-disk admin.key path, rather than bypassing it with an environment key.
        [Environment]::SetEnvironmentVariable('F5_ADMIN_KEY',$null,'Process')
        $env:F5_VENDOR_CATALOG='false'
        $env:F5_LAN_DISCOVERY='false'
        $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $listener.Start()
        try{$port=$listener.LocalEndpoint.Port}finally{$listener.Stop()}
        $url="http://127.0.0.1:$port"
        $p=Start-Process -FilePath (Join-Path $serverDir 'F5.Server.exe') -WorkingDirectory $work -ArgumentList '--urls',$url -PassThru -RedirectStandardOutput (Join-Path $logs 'standalone-server.log') -RedirectStandardError (Join-Path $logs 'standalone-server-error.log')
        $ready=$false
        for($i=0;$i -lt 30;$i++){
            if($p.HasExited){throw "Standalone server exited: $($p.ExitCode)"}
            try{if((Invoke-RestMethod "$url/api/health" -TimeoutSec 2).status -eq 'ok'){$ready=$true;break}}catch{}
            Start-Sleep -Seconds 1
        }
        if(-not $ready){throw 'Standalone server health check failed'}
        $page=Invoke-WebRequest "$url/" -TimeoutSec 5
        if($page.StatusCode -ne 200 -or $page.Content -notmatch 'id="root"' -or $page.Content -notmatch '/favicon.ico'){throw 'Standalone web root unavailable'}
        $icon=Invoke-WebRequest "$url/favicon.ico" -TimeoutSec 5
        if($icon.StatusCode -ne 200 -or $icon.RawContentLength -lt 100){throw 'Missing favicon'}
        foreach($old in @('app.js','scenario-studio.js','scenario-graph.js')) {
            $r=Invoke-WebRequest "$url/$old" -TimeoutSec 5 -SkipHttpErrorCheck
            if($r.StatusCode -ne 404){throw "Retired admin interface still served: $old"}
        }
        $schema=Invoke-RestMethod "$url/openapi.json" -TimeoutSec 5
        if($schema.info.version -ne $version){throw 'Standalone API schema version mismatch'}
        if(-not (Test-Path $data -PathType Container)){throw 'Standalone server data directory missing'}
        $keyPath=Join-Path $data 'admin.key'
        if(-not (Test-Path -LiteralPath $keyPath -PathType Leaf)){throw 'Server did not create its persistent key'}
        $actualKey=(Get-Content -LiteralPath $keyPath -Raw).Trim()
        if($actualKey.Length -ne 64){throw 'Invalid persistent key length'}
        if($Restored){
            if($actualKey -cne $script:standaloneKey){throw 'Persistent key changed after reinstall'}
        }else{$script:standaloneKey=$actualKey}
        $headers=@{Authorization="Bearer $actualKey"}
        if(-not (Invoke-RestMethod "$url/api/v1/admin/deployment/remote" -Headers $headers -TimeoutSec 5).ready){throw 'Standalone remote deployment payload not ready'}
        $catalog=$null
        for($i=0;$i -lt 120;$i++){
            $catalog=Invoke-RestMethod "$url/api/v1/admin/releases" -Headers $headers -TimeoutSec 5
            if($catalog.versions -contains $version -and $catalog.automaticStatus -like 'Пакет проверен*'){break}
            Start-Sleep -Seconds 1
        }
        if($catalog.automaticStatus -notlike 'Пакет проверен*'){throw "Bundled signed release unavailable: $($catalog.automaticStatus)"}
        $marker=Join-Path $logs 'standalone-station-id.txt'
        if($Restored){
            $id=(Get-Content -LiteralPath $marker -Raw).Trim()
            $club=Invoke-RestMethod "$url/api/v1/admin/server-club" -Headers $headers -TimeoutSec 5
            if($club.name -ne 'INSTALLER-LAB'){throw 'Club lost after reinstall'}
            $stations=@(Invoke-RestMethod "$url/api/v1/admin/agents" -Headers $headers -TimeoutSec 5)
            if(@($stations | Where-Object { $_.id -eq $id -and $_.name -eq 'Installer fixture' }).Count -ne 1){throw 'Registration lost after reinstall'}
        }else{
            $null=Invoke-RestMethod "$url/api/v1/admin/server-club" -Method Post -Headers $headers -ContentType 'application/json' -Body '{"name":"INSTALLER-LAB","confirm":true}' -TimeoutSec 5
            $station=Invoke-RestMethod "$url/api/v1/admin/agents" -Method Post -Headers $headers -ContentType 'application/json' -Body '{"name":"Installer fixture","club":"INSTALLER-LAB"}' -TimeoutSec 5
            if($station.id -notmatch '^[a-fA-F0-9]{32}$'){throw 'Fixture registration failed'}
            $serviceHeaders=@{Authorization="Bearer $($station.serviceToken)"}
            $endpoint="$url/api/v1/service/$($station.id)"
            $heartbeat=@{version='1.1.6';compatibility=@{observedAt=[DateTimeOffset]::UtcNow.ToString('o');serviceScanComplete=$true;products=@();uwfCurrent=$null;uwfNext=$null}} | ConvertTo-Json -Depth 5 -Compress
            $null=Invoke-RestMethod "$endpoint/heartbeat" -Method Post -Headers $serviceHeaders -ContentType 'application/json' -Body $heartbeat
            if((Invoke-WebRequest "$endpoint/release" -Headers $serviceHeaders).StatusCode -ne 204){throw 'Unknown disk permitted release'}
            if((Invoke-WebRequest "$endpoint/updater-release" -Headers $serviceHeaders).StatusCode -ne 204){throw 'Unknown disk permitted self update'}
            $null=Invoke-RestMethod "$url/api/v1/admin/station-compatibility/$($station.id)/policy" -Method Post -Headers $headers -ContentType 'application/json' -Body '{"revision":0,"mode":"ordinary","confirm":true}'
            $protected=@{version='1.1.6';compatibility=@{observedAt=[DateTimeOffset]::UtcNow.ToString('o');serviceScanComplete=$true;products=@(@{product='langame';running=$true});uwfCurrent=$null;uwfNext=$null}} | ConvertTo-Json -Depth 6 -Compress
            $null=Invoke-RestMethod "$endpoint/heartbeat" -Method Post -Headers $serviceHeaders -ContentType 'application/json' -Body $protected
            if((Invoke-WebRequest "$endpoint/release" -Headers $serviceHeaders).StatusCode -ne 204){throw 'LANGAME bypassed ordinary declaration'}
            if((Invoke-WebRequest "$endpoint/release/$version/manifest.json" -Headers $serviceHeaders -SkipHttpErrorCheck).StatusCode -ne 409){throw 'Protected station obtained Agent/Service release'}
            if((Invoke-WebRequest "$endpoint/updater-release/$version/transition.json" -Headers $serviceHeaders -SkipHttpErrorCheck).StatusCode -ne 404){throw 'Protected station obtained Updater package'}
            $heartbeat=@{version='1.1.6';compatibility=@{observedAt=[DateTimeOffset]::UtcNow.ToString('o');serviceScanComplete=$true;products=@();uwfCurrent=$null;uwfNext=$null}} | ConvertTo-Json -Depth 5 -Compress
            $null=Invoke-RestMethod "$endpoint/heartbeat" -Method Post -Headers $serviceHeaders -ContentType 'application/json' -Body $heartbeat
            $assignment=Invoke-RestMethod "$endpoint/release" -Headers $serviceHeaders
            if($assignment.version -ne $version -or $assignment.state -ne 'queued'){throw 'Automatic upgrade not assigned'}
            $manifest=Invoke-RestMethod "$endpoint/release/$version/manifest.json" -Headers $serviceHeaders
            if($manifest.version -ne $version -or $manifest.sha256 -ne (Get-FileHash (Join-Path $serverDir 'station-bundle.zip')).Hash){throw 'Installer payload mismatch'}
            # No SSH credentials are configured. Both signed channels must still work.
            $updater=Invoke-RestMethod "$endpoint/updater-release" -Headers $serviceHeaders
            if($updater.version -ne $version -or $updater.protocol -ne 1 -or $updater.busy){throw 'Bundled Updater release not assigned'}
            $transition=Invoke-RestMethod "$endpoint/updater-release/$version/transition.json" -Headers $serviceHeaders
            $archive=Join-Path $data "updater-self-releases/$version/transition.zip"
            if($transition.version -ne $version -or $transition.purpose -ne 'f5-updater-transition' -or
                $transition.sha256 -ne (Get-FileHash -LiteralPath $archive).Hash){throw 'Bundled Updater payload mismatch'}
            $null=Invoke-RestMethod "$url/api/v1/admin/releases/targets/$($station.id)" -Headers $headers -Method Delete
            if((Invoke-WebRequest "$endpoint/release" -Headers $serviceHeaders).StatusCode -ne 204){throw 'Cancelled automatic upgrade reassigned'}
            [IO.File]::WriteAllText($marker,$station.id)
        }
    }finally{
        if($null -ne $p){if(-not $p.HasExited){Stop-Process -Id $p.Id -Force;$p.WaitForExit()};$p.Dispose()}
        foreach($name in $names){[Environment]::SetEnvironmentVariable($name,$saved[$name],'Process')}
    }
}
try {
    if (@(Get-ChildItem -LiteralPath $dist -Force).Count -ne 2) { throw 'Expected Server and SHA256SUMS.txt only' }
    $hash=(Get-FileHash -LiteralPath $serverExe -Algorithm SHA256).Hash.ToLowerInvariant()
    $line="$hash  $([IO.Path]::GetFileName($serverExe))"
    $checksums=@(Get-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt'))
    if ($checksums.Count -ne 1 -or $checksums[0] -cne $line) { throw 'Invalid Server checksum manifest' }
    if ($IncludeTestKit) {
        $p = Start-Process -FilePath $exe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=`"$logs\install.log`"") -PassThru -Wait
        if ($p.ExitCode -ne 0) { throw "Test installer exit $($p.ExitCode)" }
        Assert-LicenseFiles $kit -Web
        if ((Get-FileHash (Join-Path $root 'installer/START-WINDOWS.txt')).Hash -cne (Get-FileHash (Join-Path $kit 'START-WINDOWS.txt')).Hash) { throw 'Missing test kit instructions' }
        foreach ($part in @('server','agent','service','updater')) { Assert-ExactPayload (Join-Path $root ('out/'+$part)) (Join-Path $kit $part) }
    }
    if (Get-Service -Name 'F5DeviceOpsService','F5DeviceOpsServer' -ErrorAction SilentlyContinue) { throw 'Unexpected service registration' }
    if (Test-Path $bootstrapDir) { throw 'Bootstrap test requires clean directory' }
    $b = Start-Process -FilePath $bootstrap -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-') -PassThru -Wait
    if ($b.ExitCode -ne 0) { throw "Bootstrap installer exit $($b.ExitCode)" }
    foreach ($part in @('agent','service','updater')) {
        foreach ($f in Get-ChildItem -LiteralPath (Join-Path $root "out/$part") -File -Recurse) {
            $relative = [IO.Path]::GetRelativePath((Join-Path $root 'out'),$f.FullName)
            $other = Join-Path $bootstrapDir $relative
            if (-not (Test-Path $other -PathType Leaf) -or (Get-FileHash -LiteralPath $other).Hash -ne (Get-FileHash -LiteralPath $f.FullName).Hash) { throw "Bootstrap differs: $relative" }
        }
    }
    Assert-LicenseFiles $bootstrapDir
    foreach ($part in @('agent','service','updater')) { Assert-ExactPayload (Join-Path $root ('out/'+$part)) (Join-Path $bootstrapDir $part) }
    if (Get-Service -Name 'F5DeviceOpsService' -ErrorAction SilentlyContinue) { throw 'Silent bootstrap unexpectedly registered service' }
    if(Test-Path (Join-Path $bootstrapDir 'server')){throw 'Client bootstrap contains server'}
    $installLog=Join-Path $bootstrapDir 'install.log'
    if(Test-Path -LiteralPath $installLog){throw 'Silent bootstrap unexpectedly started station installation'}
    # Exercise the actual shipped Updater. Expired tickets must fail before network or service setup.
    $sampleDir=Join-Path $logs 'expired bootstrap'
    $null=New-Item -ItemType Directory -Force -Path $sampleDir
    $sample=Join-Path $sampleDir 'F5-enrollment.json'
    $sentinel=[Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    try {
        $document=@{server='https://f5.example:5275';ticket=$sentinel;expiresAt='2000-01-01T00:00:00Z';version=$version} | ConvertTo-Json -Compress
        [IO.File]::WriteAllText($sample,$document)
        $trial=Start-Process -FilePath (Join-Path $bootstrapDir 'updater\F5.Updater.exe') -ArgumentList @('--bootstrap-bundle',('"'+$sample+'"')) -PassThru -Wait -WindowStyle Hidden
        if($trial.ExitCode -ne 2){throw "Unexpected exit for expired ticket: $($trial.ExitCode)"}
        $diagnostic=[IO.File]::ReadAllText($installLog)
        if($diagnostic.Contains($sentinel) -or $diagnostic -notmatch 'Проверка комплекта клуба' -or $diagnostic -notmatch 'Код 2\..*устарел'){
            throw 'Bootstrap log exposed a ticket or failed to explain an expired ticket'
        }
        if(Get-Service -Name 'F5DeviceOpsService' -ErrorAction SilentlyContinue){throw 'Expired ticket registered service'}
    } finally { Remove-Item -LiteralPath $sample -Force -ErrorAction SilentlyContinue }
    $s=Start-Process -FilePath $serverExe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=`"$logs\server-install.log`"") -PassThru -Wait
    if($s.ExitCode -ne 0){throw "Standalone server installer exit $($s.ExitCode)"}
    $embedded=Join-Path $serverDir ("station-installer/F5-DeviceOps-$version-win-x64-Updater.exe")
    if((Get-FileHash $embedded).Hash -cne (Get-FileHash $bootstrap).Hash){throw 'Embedded Updater differs from the tested payload'}
    $source=Join-Path $root 'out/server'
    foreach ($f in Get-ChildItem -LiteralPath $source -File -Recurse) {
        $other=Join-Path $serverDir ([IO.Path]::GetRelativePath($source,$f.FullName))
        if (-not (Test-Path $other -PathType Leaf) -or (Get-FileHash -LiteralPath $other).Hash -ne (Get-FileHash -LiteralPath $f.FullName).Hash) { throw "Standalone component differs: $($f.Name)" }
    }
    foreach($name in @('agent','service','updater','F5.Agent.exe','F5.Service.exe','F5.Updater.exe')){if(Test-Path (Join-Path $serverDir $name)){throw "Unexpected client component in standalone server: $name"}}
    if(Get-Service -Name 'F5DeviceOpsService','F5DeviceOpsServer' -ErrorAction SilentlyContinue){throw 'Unexpected service registration'}
    foreach($part in @('agent','service','updater')) {
        $component=Join-Path $serverDir ('deployment-kit/'+$part+'/F5.'+$part+'.exe')
        if(-not (Test-Path $component -PathType Leaf)){throw "Missing deployment payload: $part"}
    }
    Assert-LicenseFiles $serverDir -Web -Standalone
    foreach ($part in @('agent','service','updater')) { Assert-ExactPayload (Join-Path $root ('out/'+$part)) (Join-Path $serverDir ('deployment-kit/'+$part)) }
    Test-StandaloneServer
    $upgrade=Start-Process -FilePath $serverExe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-') -Wait -PassThru
    if($upgrade.ExitCode -ne 0){throw 'In-place server upgrade failed'}
    Assert-LicenseFiles $serverDir -Web -Standalone
    Test-StandaloneServer -Restored
    # Explicit reinstall with the same isolated data directory. Never use a real club profile.
    $uninstall=Start-Process -FilePath (Join-Path $serverDir 'unins000.exe') -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -Wait -PassThru
    if($uninstall.ExitCode -ne 0 -or (Test-Path (Join-Path $serverDir 'F5.Server.exe'))){throw 'Standalone uninstall before reinstall failed'}
    if(-not (Test-Path (Join-Path $logs 'server-data/deviceops.sqlite3') -PathType Leaf)){throw 'Server database removed'}
    $reinstall=Start-Process -FilePath $serverExe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-') -Wait -PassThru
    if($reinstall.ExitCode -ne 0){throw 'Standalone reinstall failed'}
    Assert-LicenseFiles $serverDir -Web -Standalone
    Test-StandaloneServer -Restored
    Write-Host 'PASS: standalone Server and embedded Updater, deployment kit, signed channels, data preservation and SHA-256 verified'
} finally {
    $serverUninstaller=Join-Path $serverDir 'unins000.exe'
    if(Test-Path $serverUninstaller -PathType Leaf){
        $u=Start-Process -FilePath $serverUninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logs\server-uninstall.log`"") -Wait -PassThru
        if($u.ExitCode -ne 0 -or (Test-Path (Join-Path $serverDir 'F5.Server.exe'))){throw 'Standalone server uninstall failed'}
        if((Test-Path (Join-Path $logs 'server-data')) -eq $false -and (Test-Path (Join-Path $logs 'standalone-server.log'))){throw 'Standalone data removed by uninstaller'}
    }
    if (Test-Path $bootstrapDir) { Remove-Item -LiteralPath $bootstrapDir -Recurse -Force }
    $uninstaller = Join-Path $kit 'unins000.exe'
    if ($IncludeTestKit -and (Test-Path $uninstaller -PathType Leaf)) {
        $u = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logs\uninstall.log`"") -PassThru -Wait
        if ($u.ExitCode -ne 0 -or (Test-Path (Join-Path $kit 'agent/F5.Agent.exe'))) { throw 'Kit uninstall failed' }
    }
}
