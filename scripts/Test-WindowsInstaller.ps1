# CI-only isolated test; copies/removes the kit, never starts F5 services.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$kit = Join-Path $env:ProgramFiles "F5 DeviceOps\$version"
$dist = Join-Path $root 'dist'
$exe = Join-Path $dist "F5-DeviceOps-$version-win-x64-Setup.exe"
$zip = Join-Path $dist "F5-DeviceOps-$version-win-x64-portable.zip"
$bootstrap = Join-Path $dist "F5-DeviceOps-$version-win-x64-Updater.exe"
$bootstrapDir = Join-Path $env:ProgramFiles "F5 DeviceOps Bootstrap\$version"
$serverExe = Join-Path $dist "F5-DeviceOps-$version-win-x64-Server.exe"
$build=(Get-Content -LiteralPath (Join-Path $root 'out/server/build-id.txt') -Raw).Trim()
if($build -notmatch '^[a-f0-9]{16}$'){throw 'Invalid server build ID'}
$serverDir = Join-Path $env:ProgramFiles "F5 DeviceOps Server\$version-$build"
$logs = Join-Path $env:RUNNER_TEMP "f5-kit-$version"
if ((Test-Path $kit) -or (Test-Path $serverDir) -or (Test-Path $bootstrapDir)) { throw 'Test requires a clean runner; never replace an existing kit' }
if (Get-Service -Name 'F5DeviceOpsService','F5DeviceOpsServer' -ErrorAction SilentlyContinue) { throw 'Test requires a clean runner without F5 services' }
$null = New-Item -ItemType Directory -Force -Path $logs
function Check-Tree([string]$actual) {
    $source = Join-Path $root 'out'
    foreach ($f in Get-ChildItem -LiteralPath $source -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath($source,$f.FullName)
        $other = Join-Path $actual $relative
        if (-not (Test-Path $other -PathType Leaf) -or (Get-FileHash -LiteralPath $other).Hash -ne (Get-FileHash -LiteralPath $f.FullName).Hash) { throw "Missing or different $relative" }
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
        if(-not $script:standaloneKey){$script:standaloneKey=[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N')}
        $env:F5_ADMIN_KEY=$script:standaloneKey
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
        if($page.StatusCode -ne 200 -or $page.Content -notmatch 'F5 DeviceOps'){throw 'Standalone web root unavailable'}
        $schema=Invoke-RestMethod "$url/openapi.json" -TimeoutSec 5
        if($schema.info.version -ne $version){throw 'Standalone API schema version mismatch'}
        if(-not (Test-Path $data -PathType Container)){throw 'Standalone server data directory missing'}
        $headers=@{Authorization="Bearer $env:F5_ADMIN_KEY"}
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
            [IO.File]::WriteAllText($marker,$station.id)
        }
    }finally{
        if($null -ne $p){if(-not $p.HasExited){Stop-Process -Id $p.Id -Force;$p.WaitForExit()};$p.Dispose()}
        foreach($name in $names){[Environment]::SetEnvironmentVariable($name,$saved[$name],'Process')}
    }
}
try {
    if(Test-Path -LiteralPath $zip){throw 'Portable archive must not be published'}
    $p = Start-Process -FilePath $exe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=`"$logs\install.log`"") -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Installer exit $($p.ExitCode)" }
    Check-Tree $kit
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
    if (Get-Service -Name 'F5DeviceOpsService' -ErrorAction SilentlyContinue) { throw 'Silent bootstrap unexpectedly registered service' }
    if(Test-Path (Join-Path $bootstrapDir 'server')){throw 'Client bootstrap contains server'}
    $s=Start-Process -FilePath $serverExe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=`"$logs\server-install.log`"") -PassThru -Wait
    if($s.ExitCode -ne 0){throw "Standalone server installer exit $($s.ExitCode)"}
    $source=Join-Path $root 'out/server'
    foreach ($f in Get-ChildItem -LiteralPath $source -File -Recurse) {
        $other=Join-Path $serverDir ([IO.Path]::GetRelativePath($source,$f.FullName))
        if (-not (Test-Path $other -PathType Leaf) -or (Get-FileHash -LiteralPath $other).Hash -ne (Get-FileHash -LiteralPath $f.FullName).Hash) { throw "Standalone component differs: $($f.Name)" }
    }
    foreach($name in @('agent','service','updater','F5.Agent.exe','F5.Service.exe','F5.Updater.exe')){if(Test-Path (Join-Path $serverDir $name)){throw "Unexpected client component in standalone server: $name"}}
    if(Get-Service -Name 'F5DeviceOpsService','F5DeviceOpsServer' -ErrorAction SilentlyContinue){throw 'Unexpected service registration'}
    Test-StandaloneServer
    # Explicit reinstall with the same isolated data directory. Never use a real club profile.
    $uninstall=Start-Process -FilePath (Join-Path $serverDir 'unins000.exe') -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -Wait -PassThru
    if($uninstall.ExitCode -ne 0 -or (Test-Path (Join-Path $serverDir 'F5.Server.exe'))){throw 'Standalone uninstall before reinstall failed'}
    if(-not (Test-Path (Join-Path $logs 'server-data/deviceops.sqlite3') -PathType Leaf)){throw 'Server database removed'}
    $reinstall=Start-Process -FilePath $serverExe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-') -Wait -PassThru
    if($reinstall.ExitCode -ne 0){throw 'Standalone reinstall failed'}
    Test-StandaloneServer -Restored
    foreach($file in @($exe,$bootstrap,$serverExe)){
        $hash=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        $line="$hash  $([IO.Path]::GetFileName($file))"
        if($line -notin @(Get-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt'))){throw "Missing checksum: $file"}
    }
    Write-Host 'PASS: three installers, independent server startup, uninstall/reinstall data preservation and SHA-256 verified'
} finally {
    $serverUninstaller=Join-Path $serverDir 'unins000.exe'
    if(Test-Path $serverUninstaller -PathType Leaf){
        $u=Start-Process -FilePath $serverUninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logs\server-uninstall.log`"") -Wait -PassThru
        if($u.ExitCode -ne 0 -or (Test-Path (Join-Path $serverDir 'F5.Server.exe'))){throw 'Standalone server uninstall failed'}
        if((Test-Path (Join-Path $logs 'server-data')) -eq $false -and (Test-Path (Join-Path $logs 'standalone-server.log'))){throw 'Standalone data removed by uninstaller'}
    }
    if (Test-Path $bootstrapDir) { Remove-Item -LiteralPath $bootstrapDir -Recurse -Force }
    $uninstaller = Join-Path $kit 'unins000.exe'
    if (Test-Path $uninstaller -PathType Leaf) {
        $u = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logs\uninstall.log`"") -PassThru -Wait
        if ($u.ExitCode -ne 0 -or (Test-Path (Join-Path $kit 'agent/F5.Agent.exe'))) { throw 'Kit uninstall failed' }
    }
}
){throw 'Fixture registration failed'}
            [IO.File]::WriteAllText($marker,$station.id)
        }
    }finally{
        if($null -ne $p){if(-not $p.HasExited){Stop-Process -Id $p.Id -Force;$p.WaitForExit()};$p.Dispose()}
        foreach($name in $names){[Environment]::SetEnvironmentVariable($name,$saved[$name],'Process')}
    }
}
try {
    if(Test-Path -LiteralPath $zip){throw 'Portable archive must not be published'}
    $p = Start-Process -FilePath $exe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=`"$logs\install.log`"") -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Installer exit $($p.ExitCode)" }
    Check-Tree $kit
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
    if (Get-Service -Name 'F5DeviceOpsService' -ErrorAction SilentlyContinue) { throw 'Silent bootstrap unexpectedly registered service' }
    if(Test-Path (Join-Path $bootstrapDir 'server')){throw 'Client bootstrap contains server'}
    $s=Start-Process -FilePath $serverExe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=`"$logs\server-install.log`"") -PassThru -Wait
    if($s.ExitCode -ne 0){throw "Standalone server installer exit $($s.ExitCode)"}
    $source=Join-Path $root 'out/server'
    foreach ($f in Get-ChildItem -LiteralPath $source -File -Recurse) {
        $other=Join-Path $serverDir ([IO.Path]::GetRelativePath($source,$f.FullName))
        if (-not (Test-Path $other -PathType Leaf) -or (Get-FileHash -LiteralPath $other).Hash -ne (Get-FileHash -LiteralPath $f.FullName).Hash) { throw "Standalone component differs: $($f.Name)" }
    }
    foreach($name in @('agent','service','updater','F5.Agent.exe','F5.Service.exe','F5.Updater.exe')){if(Test-Path (Join-Path $serverDir $name)){throw "Unexpected client component in standalone server: $name"}}
    if(Get-Service -Name 'F5DeviceOpsService','F5DeviceOpsServer' -ErrorAction SilentlyContinue){throw 'Unexpected service registration'}
    Test-StandaloneServer
    foreach($file in @($exe,$bootstrap,$serverExe)){
        $hash=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        $line="$hash  $([IO.Path]::GetFileName($file))"
        if($line -notin @(Get-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt'))){throw "Missing checksum: $file"}
    }
    Write-Host 'PASS: full kit, client bootstrap and standalone server; independent web startup and SHA-256 verified'
} finally {
    $serverUninstaller=Join-Path $serverDir 'unins000.exe'
    if(Test-Path $serverUninstaller -PathType Leaf){
        $u=Start-Process -FilePath $serverUninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logs\server-uninstall.log`"") -Wait -PassThru
        if($u.ExitCode -ne 0 -or (Test-Path (Join-Path $serverDir 'F5.Server.exe'))){throw 'Standalone server uninstall failed'}
        if((Test-Path (Join-Path $logs 'server-data')) -eq $false -and (Test-Path (Join-Path $logs 'standalone-server.log'))){throw 'Standalone data removed by uninstaller'}
    }
    if (Test-Path $bootstrapDir) { Remove-Item -LiteralPath $bootstrapDir -Recurse -Force }
    $uninstaller = Join-Path $kit 'unins000.exe'
    if (Test-Path $uninstaller -PathType Leaf) {
        $u = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logs\uninstall.log`"") -PassThru -Wait
        if ($u.ExitCode -ne 0 -or (Test-Path (Join-Path $kit 'agent/F5.Agent.exe'))) { throw 'Kit uninstall failed' }
    }
}
