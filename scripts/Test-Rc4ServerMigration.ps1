# CI-only: pinned published RC4 Server installer, isolated data and loopback HTTP.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') { throw 'Requires an isolated GitHub-hosted CI runner' }
if (Get-Process -Name 'F5.Server' -ErrorAction SilentlyContinue) { throw 'F5 Server already running' }
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $env:RUNNER_TEMP ('f5-rc4-migration-' + [guid]::NewGuid().ToString('N'))
$kit = Join-Path $work 'rc4'
$asset = Join-Path $work 'rc4-server.exe'
$null = New-Item -ItemType Directory -Path $work
$expected = '73e8ecfc784076c8d7c5be4412837760dada9794e4aaa3ed1f9988f5f73314e5'
$url = 'https://github.com/ZeroFantom/F5-DeviceOps/releases/download/v1.0.0-rc.4/F5-DeviceOps-1.0.0-win-x64-Server.exe'
try {
    Invoke-WebRequest -Uri $url -OutFile $asset -TimeoutSec 120
    if ((Get-FileHash -LiteralPath $asset -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expected) { throw 'Published RC4 installer checksum mismatch' }
    $p = Start-Process -FilePath $asset -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/DIR=""$kit""","/LOG=""$work\rc4-install.log""") -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "RC4 installer exit $($p.ExitCode)" }
    $legacy = Join-Path $kit 'F5.Server.exe'
    if (-not (Test-Path -LiteralPath $legacy -PathType Leaf)) { throw 'RC4 Server missing' }
    if ([Reflection.AssemblyName]::GetAssemblyName((Join-Path $kit 'F5.Server.dll')).Version.ToString(3) -ne '1.0.0') { throw 'Unexpected RC4 version' }
    & node (Join-Path $root 'tests/rc4_server_migration.mjs') $legacy (Join-Path $root 'out/server/F5.Server.exe')
    if ($LASTEXITCODE -ne 0) { throw 'RC4 migration test failed' }
} finally {
    $uninstaller = Join-Path $kit 'unins000.exe'
    if (Test-Path -LiteralPath $uninstaller -PathType Leaf) {
        $p = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=""$work\rc4-uninstall.log""") -PassThru -Wait
        if ($p.ExitCode -ne 0) { throw 'RC4 uninstall failed' }
    }
    # Keep installer logs only; data used by the Node test is removed in its finally block.
    if (Test-Path -LiteralPath $asset) { Remove-Item -LiteralPath $asset -Force }
}
