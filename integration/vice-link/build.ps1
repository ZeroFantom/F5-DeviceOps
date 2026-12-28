# SPDX-License-Identifier: GPL-3.0-or-later
#Requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'Windows x64 with Visual Studio C++ Build Tools is required.'
}

$version = '0.25.1-F5-ru.1'
$revision = '1dff5b483fe231653755e12fa9b57efdf5db1c59'
$toolchain = '1.94.0-x86_64-pc-windows-msvc'
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Select a new output directory.' }
$root = Join-Path $output 'source'
New-Item -ItemType Directory -Path $output | Out-Null
git -c core.autocrlf=false clone --quiet --depth=1 --no-recurse-submodules --branch v0.25.1 https://git.gtahub.st/NextMP/ViceLink.git $root
if ((git -C $root rev-parse HEAD) -cne $revision) { throw 'Unexpected Vice Link commit.' }
python "$PSScriptRoot/localize.py" $root

# Archive the modified tree, including generated ru.rs, all original notices and the build recipe.
$kit = Join-Path $root 'F5-translation'
New-Item -ItemType Directory -Path $kit | Out-Null
foreach ($file in 'build.ps1','localize.py','ru.tsv','README.md') { Copy-Item "$PSScriptRoot/$file" $kit }
tar.exe -a -cf "$output/ViceLink-$version-source.zip" --exclude=.git -C $root .
foreach ($file in 'LICENSE','AUTHORS.md','LICENSE-ATTRIBUTION.md','NOTICE.md','LICENSES','README.md') {
    Copy-Item -Recurse -LiteralPath "$root/$file" -Destination $output
}
Copy-Item "$PSScriptRoot/README.md" "$output/README-F5.md"

rustup toolchain install $toolchain --profile minimal
Push-Location $root
try {
    cargo "+$toolchain" test --locked -p vicelink-mp-ui --lib -- --test-threads=1
    cargo "+$toolchain" test --locked -p vicelink-mp --lib language_ -- --test-threads=1
    cargo "+$toolchain" build --locked --release -p vicelink-mp --lib --target-dir "$output/target"
    Copy-Item -LiteralPath "$output/target/release/ViceLink.dll" -Destination $output
} finally {
    Pop-Location
}
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath "$output/ViceLink.dll").Hash
"$hash  ViceLink.dll" | Set-Content -Encoding ascii "$output/SHA256SUMS"
Write-Host "Vice Link $version $revision SHA-256 $hash"
Write-Host 'Based on GotTwoApples by TideOPL and contributors: https://github.com/TideOPL/GotTwoApples'
