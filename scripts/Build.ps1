param([switch]$SelfContained=$true,[ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$declared = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (-not $Version) { $Version = $declared }
if ($Version -ne $declared) { throw 'Version must match Directory.Build.props and embedded web assets' }
$contained = $SelfContained.IsPresent.ToString().ToLowerInvariant()
foreach ($part in @('Server','Agent','Service','Updater')) {
    $project = Join-Path $root "src\F5.$part\F5.$part.csproj"
    $output = Join-Path $root ('out\' + $part.ToLowerInvariant())
    if(Test-Path $output){Remove-Item -LiteralPath $output -Recurse -Force}
    & dotnet publish $project -c Release -r win-x64 --self-contained $contained -o $output -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $part" }
}
Write-Host 'Build complete: out\server, out\agent, out\service, out\updater' -ForegroundColor Green
