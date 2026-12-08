param([string]$Repo = 'F5-DeviceOps')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'Install GitHub CLI: winget install --id GitHub.cli -e' }
if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'Install Git: winget install --id Git.Git -e' }
& gh auth status --hostname github.com
if ($LASTEXITCODE -ne 0) { & gh auth login --hostname github.com --web; if ($LASTEXITCODE -ne 0) { throw 'GitHub authorization failed' } }
$owner = (& gh api user --jq '.login').Trim()
if ($LASTEXITCODE -ne 0 -or -not $owner) { throw 'Cannot determine GitHub account' }
Write-Host "Target: $owner/$Repo (PRIVATE)"
if ((Read-Host 'Type YES to create a private repo and push source') -cne 'YES') { return }
Push-Location $root
try {
    if (-not (Test-Path '.git')) { & git init -b main; if ($LASTEXITCODE -ne 0) { throw 'git init failed' } }
    $remotes = & git remote
    if ($remotes) { throw 'A Git remote already exists. Refusing to overwrite it.' }
    & git add -- .
    if ($LASTEXITCODE -ne 0) { throw 'git add failed' }
    & git diff --cached --quiet
    if ($LASTEXITCODE -eq 1) {
        & git commit -m 'Initial F5 DeviceOps laboratory release'
        if ($LASTEXITCODE -ne 0) { throw 'Commit failed. Check git user.name and user.email.' }
    } elseif ($LASTEXITCODE -ne 0) { throw 'git diff failed' }
    & gh repo create "$owner/$Repo" --private --source . --remote origin --push
    if ($LASTEXITCODE -ne 0) { throw 'Repository creation or push failed. Check GitHub access and whether repo already exists.' }
    & gh repo view "$owner/$Repo" --json url,visibility
} finally { Pop-Location }
