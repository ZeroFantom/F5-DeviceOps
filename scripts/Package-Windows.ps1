# Engineering/CI only. Operators receive the graphical EXE installers.
param([switch]$VerifyOnly,[string]$ReleasePrivateKeyFile,[string]$UpdaterReferenceOutputDirectory)
$ErrorActionPreference = 'Stop'
if([bool]$ReleasePrivateKeyFile -ne [bool]$UpdaterReferenceOutputDirectory){throw 'Provide both signing key path and reference output directory, or neither'}
if($VerifyOnly -and $ReleasePrivateKeyFile){throw 'VerifyOnly never signs'}
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d{1,5}\.\d{1,5}\.\d{1,5}$') { throw 'Invalid version' }
$out = Join-Path $root 'out'
$dist = Join-Path $root 'dist'
$parts = @('Server','Agent','Service','Updater')
function Assert-PE64([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Not a PE executable: $path" }
        $stream.Position = 0x3c
        $offset = $reader.ReadInt32()
        if ($offset -lt 64 -or $offset -gt ($stream.Length - 6)) { throw "Invalid PE header: $path" }
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) { throw "Not a Windows x64 executable: $path" }
    } finally { $stream.Dispose() }
}
# Validate the complete publish inventory before opening binaries or copying files.
function Assert-PublishInventory([string]$publishRoot) {
    $rootItem = Get-Item -LiteralPath $publishRoot -Force
    if (-not $rootItem.PSIsContainer -or ($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Invalid or linked publish root'
    }
    $expected = @('server','agent','service','updater')
    foreach ($item in Get-ChildItem -LiteralPath $publishRoot -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link in publish root' }
        if ($item.PSIsContainer) {
            if ($item.Name -cnotin $expected) { throw "Unexpected output directory: $($item.Name)" }
        } elseif ($item.Name -cne 'START-WINDOWS.txt') {
            throw "Unexpected output file: $($item.Name)"
        }
    }
    foreach ($name in $expected) {
        $component = Join-Path $publishRoot $name
        if (-not (Test-Path -LiteralPath $component -PathType Container)) { throw "Missing component: $name" }
        $unsafe = @(Get-ChildItem -LiteralPath $component -Recurse -Force | Where-Object {
            ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $_.Name -match '\A(admin\.key|agents\.json|settings\.json|release-private.*|(?:.*[.-])?enrollment\.json|.*\.sqlite3(?:-wal|-shm|-journal)?|.*\.pfx|.*\.key|\.env(?:\..*)?)\z'
        })
        if ($unsafe.Count) { throw "Unexpected runtime data or link in $name output" }
    }
}
function Test-PublishInventory {
    $fixture = Join-Path ([IO.Path]::GetTempPath()) ('f5-package-inventory-'+[Guid]::NewGuid().ToString('N'))
    try {
        foreach ($name in @('server','agent','service','updater')) {
            $null = New-Item -ItemType Directory -Path (Join-Path $fixture $name) -Force
        }
        [IO.File]::WriteAllText((Join-Path $fixture 'START-WINDOWS.txt'),'fixture')
        Assert-PublishInventory $fixture
        foreach ($bad in @('unexpected.txt','agent/F5-enrollment.json','service/deviceops.sqlite3-journal','updater/.env.local','server/settings.json')) {
            $file = Join-Path $fixture $bad
            [IO.File]::WriteAllText($file,'fixture')
            $rejected = $false
            try { Assert-PublishInventory $fixture } catch { $rejected = $true }
            if (-not $rejected) { throw "Unsafe publish fixture accepted: $bad" }
            Remove-Item -LiteralPath $file -Force
        }
        Assert-PublishInventory $fixture
    } finally { Remove-Item -LiteralPath $fixture -Recurse -Force }
    Write-Host 'PASS: publish inventory rejects unexpected root files and runtime data'
}
Test-PublishInventory
Assert-PublishInventory $out
foreach ($part in $parts) {
    $dir = Join-Path $out $part.ToLowerInvariant()
    $name = "F5.$part"
    foreach ($file in @("$name.exe","$name.dll","$name.deps.json","$name.runtimeconfig.json",'F5.Shared.dll','coreclr.dll','hostfxr.dll','hostpolicy.dll')) {
        if (-not (Test-Path (Join-Path $dir $file) -PathType Leaf)) { throw "Missing $part/$file (build self-contained)" }
    }
    Assert-PE64 (Join-Path $dir "$name.exe")
    foreach ($dll in @("$name.dll",'F5.Shared.dll')) {
        $actual = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $dir $dll)).Version.ToString(3)
        if ($actual -ne $version) { throw "Wrong version $part/$dll : $actual != $version" }
    }
}
foreach ($file in @('index.html','favicon.ico','f5-theme.css','style.css','openapi.json','staff/index.html')) {
    if (-not (Test-Path (Join-Path $out "server/wwwroot/$file") -PathType Leaf)) { throw "Missing web asset: $file" }
}
# The Web build emits upstream license texts from the installed, lock-matched runtime packages.
$webNotice = Join-Path $out 'server/wwwroot/react/THIRD-PARTY-NOTICES.txt'
if (-not (Test-Path -LiteralPath $webNotice -PathType Leaf) -or (Get-Item -LiteralPath $webNotice).Length -le 0) { throw 'Missing Web runtime third-party notices' }
if (Test-Path (Join-Path $out 'server/wwwroot/telegram')) { throw 'Retired Telegram Mini App directory shipped' }
if (-not (Test-Path (Join-Path $out 'server/wwwroot/react/index.html') -PathType Leaf)) { throw 'Missing React entry point' }
foreach ($old in @('app.js','telegram-admin.js','guest-support.js','guest-scenarios.js','scenario-studio.js','scenario-graph.js','scenario-studio.css','visuals.js','realtime.js')) { if (Test-Path (Join-Path $out "server/wwwroot/$old")) { throw "Retired admin asset shipped: $old" } }
$reactAssets = Join-Path $out 'server/wwwroot/react/assets'
if (@(Get-ChildItem $reactAssets -Filter '*.js' -File).Count -lt 1 -or @(Get-ChildItem $reactAssets -Filter '*.css' -File).Count -lt 1) { throw 'Missing React JS/CSS assets' }
if ((Get-Content (Join-Path $out 'server/wwwroot/openapi.json') -Raw | ConvertFrom-Json).info.version -ne $version) { throw 'OpenAPI version mismatch' }
if (-not (Select-String -LiteralPath (Join-Path $out 'server/wwwroot/index.html') -SimpleMatch "data-release=`"$version`"" -Quiet)) { throw 'Web release mismatch' }
Write-Host "Validated four x64 self-contained components, version $version"
if ($VerifyOnly) { return }
$null = New-Item -ItemType Directory -Force -Path $dist
Copy-Item -LiteralPath (Join-Path $root 'installer/START-WINDOWS.txt') -Destination (Join-Path $out 'START-WINDOWS.txt') -Force
$base = "F5-DeviceOps-$version-win-x64"
$zip = Join-Path $dist "$base-portable.zip"
$exe = Join-Path $dist "$base-Setup.exe"
$bootstrap = Join-Path $dist "$base-Updater.exe"
$server = Join-Path $dist "$base-Server.exe"
foreach ($path in @($zip,$exe,$bootstrap,$server,(Join-Path $dist 'SHA256SUMS.txt'))) { if (Test-Path $path) { Remove-Item -LiteralPath $path -Force } }
$command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($command) { $iscc = $command.Source } else { $iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe' }
if (-not (Test-Path $iscc -PathType Leaf)) { throw 'Inno Setup 6 compiler not found' }
# Distinguish builds even when the numeric RC version is identical.
$serverRoot=Join-Path $out 'server'
$marker=Join-Path $serverRoot 'build-id.txt'
$lines=@(Get-ChildItem -LiteralPath $serverRoot -File -Recurse | Where-Object FullName -ne $marker | Sort-Object FullName | ForEach-Object { ([IO.Path]::GetRelativePath($serverRoot,$_.FullName))+' '+(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash })
$build=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))).Substring(0,16).ToLowerInvariant()
[IO.File]::WriteAllText($marker,$build)
& $iscc "/DReleaseVersion=$version" (Join-Path $root 'installer/F5.DeviceOps.iss')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exe -PathType Leaf)) { throw 'Inno Setup compilation failed' }
& $iscc "/DReleaseVersion=$version" (Join-Path $root 'installer/F5.Bootstrap.iss')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $bootstrap -PathType Leaf)) { throw 'Bootstrap compilation failed' }
& $iscc "/DReleaseVersion=$version" "/DServerBuild=$build" (Join-Path $root 'installer/F5.Server.iss')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $server -PathType Leaf)) { throw 'Standalone server compilation failed' }
foreach ($path in @($exe,$bootstrap,$server)) {
    if ((Get-Item -LiteralPath $path).Length -le 0) { throw "Empty installer: $path" }
}
@($exe,$bootstrap,$server) | ForEach-Object { $hash = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant(); "$hash  $([IO.Path]::GetFileName($_))" } | Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
if($ReleasePrivateKeyFile){
    & (Join-Path $PSScriptRoot 'New-UpdaterReference.ps1') -PrivateKeyFile $ReleasePrivateKeyFile -OutputDirectory $UpdaterReferenceOutputDirectory -Version $version
}
Write-Host "Release artifacts ready in $dist (unsigned EXE, verify provenance)."

        })
        if ($unsafe.Count) { throw "Unexpected runtime data or link in $name output" }
    }
}
# Exercise the exact inventory gate with isolated fixtures, not the live publication tree.
function Test-PublishInventory {
    $fixture = Join-Path ([IO.Path]::GetTempPath()) ('f5-package-inventory-'+[Guid]::NewGuid().ToString('N'))
    try {
        foreach ($name in @('server','agent','service','updater')) {
            $null = New-Item -ItemType Directory -Path (Join-Path $fixture $name) -Force
        }
        [IO.File]::WriteAllText((Join-Path $fixture 'START-WINDOWS.txt'),'fixture')
        Assert-PublishInventory $fixture
        foreach ($bad in @('unexpected.txt','agent/F5-enrollment.json','service/deviceops.sqlite3-journal','updater/.env.local','server/settings.json')) {
            $file = Join-Path $fixture $bad
            [IO.File]::WriteAllText($file,'fixture')
            $rejected = $false
            try { Assert-PublishInventory $fixture } catch { $rejected = $true }
            if (-not $rejected) { throw "Unsafe publish fixture accepted: $bad" }
            Remove-Item -LiteralPath $file -Force
        }
        Assert-PublishInventory $fixture
    } finally { Remove-Item -LiteralPath $fixture -Recurse -Force }
    Write-Host 'PASS: publish inventory rejects unexpected root files and runtime data'
}
Test-PublishInventory
Assert-PublishInventory $out
foreach ($part in $parts) {
    $dir = Join-Path $out $part.ToLowerInvariant()
    $name = "F5.$part"
    foreach ($file in @("$name.exe","$name.dll","$name.deps.json","$name.runtimeconfig.json",'F5.Shared.dll','coreclr.dll','hostfxr.dll','hostpolicy.dll')) {
        if (-not (Test-Path (Join-Path $dir $file) -PathType Leaf)) { throw "Missing $part/$file (build self-contained)" }
    }
    Assert-PE64 (Join-Path $dir "$name.exe")
    foreach ($dll in @("$name.dll",'F5.Shared.dll')) {
        $actual = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $dir $dll)).Version.ToString(3)
        if ($actual -ne $version) { throw "Wrong version $part/$dll : $actual != $version" }
    }
}
foreach ($file in @('index.html','favicon.ico','f5-theme.css','style.css','openapi.json','staff/index.html')) {
    if (-not (Test-Path (Join-Path $out "server/wwwroot/$file") -PathType Leaf)) { throw "Missing web asset: $file" }
}
if (Test-Path (Join-Path $out 'server/wwwroot/telegram')) { throw 'Retired Telegram Mini App directory shipped' }
if (-not (Test-Path (Join-Path $out 'server/wwwroot/react/index.html') -PathType Leaf)) { throw 'Missing React entry point' }
foreach ($old in @('app.js','telegram-admin.js','guest-support.js','guest-scenarios.js','scenario-studio.js','scenario-graph.js','scenario-studio.css','visuals.js','realtime.js')) { if (Test-Path (Join-Path $out "server/wwwroot/$old")) { throw "Retired admin asset shipped: $old" } }
$reactAssets = Join-Path $out 'server/wwwroot/react/assets'
if (@(Get-ChildItem $reactAssets -Filter '*.js' -File).Count -lt 1 -or @(Get-ChildItem $reactAssets -Filter '*.css' -File).Count -lt 1) { throw 'Missing React JS/CSS assets' }
if ((Get-Content (Join-Path $out 'server/wwwroot/openapi.json') -Raw | ConvertFrom-Json).info.version -ne $version) { throw 'OpenAPI version mismatch' }
if (-not (Select-String -LiteralPath (Join-Path $out 'server/wwwroot/index.html') -SimpleMatch "data-release=`"$version`"" -Quiet)) { throw 'Web release mismatch' }
Write-Host "Validated four x64 self-contained components, version $version"
if ($VerifyOnly) { return }
$null = New-Item -ItemType Directory -Force -Path $dist
Copy-Item -LiteralPath (Join-Path $root 'installer/START-WINDOWS.txt') -Destination (Join-Path $out 'START-WINDOWS.txt') -Force
$base = "F5-DeviceOps-$version-win-x64"
$zip = Join-Path $dist "$base-portable.zip"
$exe = Join-Path $dist "$base-Setup.exe"
$bootstrap = Join-Path $dist "$base-Updater.exe"
$server = Join-Path $dist "$base-Server.exe"
foreach ($path in @($zip,$exe,$bootstrap,$server,(Join-Path $dist 'SHA256SUMS.txt'))) { if (Test-Path $path) { Remove-Item -LiteralPath $path -Force } }
$command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($command) { $iscc = $command.Source } else { $iscc = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe' }
if (-not (Test-Path $iscc -PathType Leaf)) { throw 'Inno Setup 6 compiler not found' }
# Distinguish builds even when the numeric RC version is identical.
$serverRoot=Join-Path $out 'server'
$marker=Join-Path $serverRoot 'build-id.txt'
$lines=@(Get-ChildItem -LiteralPath $serverRoot -File -Recurse | Where-Object FullName -ne $marker | Sort-Object FullName | ForEach-Object { ([IO.Path]::GetRelativePath($serverRoot,$_.FullName))+' '+(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash })
$build=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))).Substring(0,16).ToLowerInvariant()
[IO.File]::WriteAllText($marker,$build)
& $iscc "/DReleaseVersion=$version" (Join-Path $root 'installer/F5.DeviceOps.iss')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exe -PathType Leaf)) { throw 'Inno Setup compilation failed' }
& $iscc "/DReleaseVersion=$version" (Join-Path $root 'installer/F5.Bootstrap.iss')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $bootstrap -PathType Leaf)) { throw 'Bootstrap compilation failed' }
& $iscc "/DReleaseVersion=$version" "/DServerBuild=$build" (Join-Path $root 'installer/F5.Server.iss')
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $server -PathType Leaf)) { throw 'Standalone server compilation failed' }
foreach ($path in @($exe,$bootstrap,$server)) {
    if ((Get-Item -LiteralPath $path).Length -le 0) { throw "Empty installer: $path" }
}
@($exe,$bootstrap,$server) | ForEach-Object { $hash = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant(); "$hash  $([IO.Path]::GetFileName($_))" } | Set-Content -LiteralPath (Join-Path $dist 'SHA256SUMS.txt') -Encoding ascii
if($ReleasePrivateKeyFile){
    & (Join-Path $PSScriptRoot 'New-UpdaterReference.ps1') -PrivateKeyFile $ReleasePrivateKeyFile -OutputDirectory $UpdaterReferenceOutputDirectory -Version $version
}
Write-Host "Release artifacts ready in $dist (unsigned EXE, verify provenance)."
