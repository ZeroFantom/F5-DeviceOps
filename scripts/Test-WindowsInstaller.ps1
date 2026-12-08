# CI-only isolated test; copies/removes the kit, never starts F5 services.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
$kit = Join-Path $env:ProgramFiles "F5 DeviceOps\$version"
$dist = Join-Path $root 'dist'
$exe = Join-Path $dist "F5-DeviceOps-$version-win-x64-Setup.exe"
$zip = Join-Path $dist "F5-DeviceOps-$version-win-x64-portable.zip"
$logs = Join-Path $env:RUNNER_TEMP "f5-kit-$version"
if (Test-Path $kit) { throw 'Test requires a clean runner; never replace an existing kit' }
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
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,(Join-Path $logs 'portable'))
    Check-Tree (Join-Path $logs 'portable')
    $p = Start-Process -FilePath $exe -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/LOG=`"$logs\install.log`"") -PassThru -Wait
    if ($p.ExitCode -ne 0) { throw "Installer exit $($p.ExitCode)" }
    Check-Tree $kit
    if (Get-Service -Name 'F5DeviceOpsService','F5DeviceOpsServer' -ErrorAction SilentlyContinue) { throw 'Unexpected service registration' }
    Write-Host 'PASS: installer and portable ZIP contain matching files; no service registration'
} finally {
    $uninstaller = Join-Path $kit 'unins000.exe'
    if (Test-Path $uninstaller -PathType Leaf) {
        $u = Start-Process -FilePath $uninstaller -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$logs\uninstall.log`"") -PassThru -Wait
        if ($u.ExitCode -ne 0 -or (Test-Path (Join-Path $kit 'agent/F5.Agent.exe'))) { throw 'Kit uninstall failed' }
    }
}
