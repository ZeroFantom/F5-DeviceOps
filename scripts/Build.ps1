param([switch]$SelfContained=$true,[ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')][string]$Version)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$declared = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if (-not $Version) { $Version = $declared }
if ($Version -ne $declared) { throw 'Version must match Directory.Build.props and embedded web assets' }
$contained = $SelfContained.IsPresent.ToString().ToLowerInvariant()
$web = Join-Path $root 'src/F5.Web'
foreach ($entry in @('src/F5.Web/index.html','src/F5.Server/wwwroot/index.html')) {
    if (-not (Select-String -LiteralPath (Join-Path $root $entry) -SimpleMatch "data-release=`"$Version`"" -Quiet)) { throw "Web source release mismatch: $entry" }
}
if ((Get-Content (Join-Path $root 'src/F5.Server/wwwroot/openapi.json') -Raw | ConvertFrom-Json).info.version -ne $Version) { throw 'OpenAPI source version mismatch' }
Push-Location $web
try {
    & npm.cmd ci --no-audit --ignore-scripts
    if ($LASTEXITCODE -ne 0) { throw 'React dependency restore failed' }
    & npm.cmd run typecheck
    if ($LASTEXITCODE -ne 0) { throw 'React TypeScript check failed' }
    & npm.cmd run build
    if ($LASTEXITCODE -ne 0) { throw 'React build failed' }
} finally { Pop-Location }
if (-not (Test-Path (Join-Path $web 'dist/index.html') -PathType Leaf)) { throw 'React entry point is missing' }
if (-not (Select-String -LiteralPath (Join-Path $web 'dist/index.html') -SimpleMatch "data-release=`"$Version`"" -Quiet)) { throw 'Built React release mismatch' }
foreach ($part in @('Server','Agent','Service','Updater')) {
    $project = Join-Path $root "src\F5.$part\F5.$part.csproj"
    $output = Join-Path $root ('out\' + $part.ToLowerInvariant())
    if(Test-Path $output){Remove-Item -LiteralPath $output -Recurse -Force}
    & dotnet publish $project -c Release -r win-x64 --self-contained $contained -o $output -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $part" }
}
$reactOut = Join-Path $root 'out/server/wwwroot/react'
if (Test-Path $reactOut) { Remove-Item -LiteralPath $reactOut -Recurse -Force }
New-Item -ItemType Directory -Path $reactOut -Force | Out-Null
Copy-Item -Path (Join-Path $web 'dist/*') -Destination $reactOut -Recurse -Force
# Ship the React admin interface and independent staff portal. Native Telegram Widget is delivered by Bot API.
# Retired Mini App sources are excluded by the Server project; refuse a contaminated output.
if (Test-Path -LiteralPath (Join-Path $root 'out/server/wwwroot/telegram')) { throw 'Retired Telegram Web App assets in publish output' }
$www = Join-Path $root 'out/server/wwwroot'
Copy-Item -LiteralPath (Join-Path $reactOut 'index.html') -Destination (Join-Path $www 'index.html') -Force
# Publish may have precompressed the retired entry point before the React copy.
foreach ($name in @('index.html.br','index.html.gz')) {
    $old = Join-Path $www $name
    if (Test-Path -LiteralPath $old -PathType Leaf) { Remove-Item -LiteralPath $old -Force }
}
foreach ($asset in @('app.js','telegram-admin.js','guest-support.js','guest-scenarios.js','scenario-studio.js','scenario-graph.js','scenario-studio.css','visuals.js','realtime.js')) {
    foreach ($suffix in @('','.br','.gz')) {
        $old = Join-Path $www ($asset + $suffix)
        if (Test-Path -LiteralPath $old -PathType Leaf) { Remove-Item -LiteralPath $old -Force }
    }
}
Write-Host 'Build complete: out\server, out\agent, out\service, out\updater' -ForegroundColor Green
