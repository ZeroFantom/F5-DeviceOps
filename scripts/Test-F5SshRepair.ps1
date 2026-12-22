#requires -Version 5.1
[CmdletBinding()]
param([switch]$SelfTest)
$ErrorActionPreference = 'Stop'

function Get-FolderState([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return 'missing' }
    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { return 'unsafe' }
    $children = @(Get-ChildItem -LiteralPath $Path -Force)
    if ($children.Count -eq 0) { return 'empty' }
    if ($children.Name -match '^(ssh_host_|sshd_config|administrators_authorized_keys|authorized_keys)') { return 'server-data' }
    return 'other-data'
}

function Test-F5Plan([string]$Folder,[bool]$Conflict,[bool]$EmptyFix) {
    if ($Conflict) { return 'STOP: other SSH installation, marker or listener' }
    if ($Folder -ne 'missing' -and -not ($Folder -eq 'empty' -and $EmptyFix)) { return "STOP: conflict ($Folder)" }
    return 'PASS: ready for capability check. F5 leaves firewall policy unchanged.'
}

function Test-EmptyFolderRecovery {
    $base = Join-Path ([IO.Path]::GetTempPath()) ('f5-ssh-test-' + [guid]::NewGuid().ToString('N'))
    $dir = Join-Path $base 'ssh'
    $backup = Join-Path $base 'ssh.saved'
    $dummy = Join-Path $dir 'sshd_config'
    try {
        $null = [IO.Directory]::CreateDirectory($dir)
        if ((Get-FolderState $dir) -ne 'empty') { throw 'empty check' }
        [IO.Directory]::Move($dir,$backup)
        if ((Get-FolderState $dir) -ne 'missing') { throw 'staging' }
        [IO.Directory]::Move($backup,$dir)
        if ((Get-FolderState $dir) -ne 'empty') { throw 'rollback' }
        [IO.File]::WriteAllText($dummy,'test')
        if ((Get-FolderState $dir) -ne 'server-data') { throw 'server-data check' }
        if ((Test-F5Plan 'server-data' $false $true) -notlike 'STOP*') { throw 'data guard' }
        if ((Test-F5Plan 'empty' $false $true) -notlike 'PASS*') { throw 'empty fix' }
        if ((Test-F5Plan 'empty' $true $true) -notlike 'STOP*') { throw 'conflict guard' }
        if ((Test-F5Plan 'empty' $false $false) -notlike 'STOP*') { throw 'old behavior' }
        'Sandbox: PASS (empty folder, rollback, protected data, conflict)'
    } finally {
        if ([IO.File]::Exists($dummy)) { [IO.File]::Delete($dummy) }
        foreach ($path in @($dir,$backup,$base)) {
            if ([IO.Directory]::Exists($path)) { [IO.Directory]::Delete($path,$false) }
        }
    }
}

function Get-F5Diagnostics {
    'F5 SSH | 1.1.28 | simulation only'
    Test-EmptyFolderRecovery
    if ($SelfTest) { return }
    if ($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitProcess) { throw 'Use Windows PowerShell x64' }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Open Windows PowerShell as administrator'
    }
    $root = Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
    $first = Join-Path $root 'first-preparation.json'
    if (Test-Path -LiteralPath $first) {
        $r = Get-Content -LiteralPath $first -Raw -Encoding UTF8 | ConvertFrom-Json
        "First setup: $($r.sshPolicy) / $($r.sshSetupIssue) / $($r.sshService)"
    }
    $folder = Get-FolderState (Join-Path $env:ProgramData 'ssh')
    "ProgramData\ssh: $folder"
    $service = @(Get-Service | Where-Object Name -eq 'sshd').Count -gt 0
    $installed = Get-CimInstance Win32_Service -Filter "Name='sshd'"
    if ($installed) {
        $path = [Environment]::ExpandEnvironmentVariables([string]$installed.PathName).Trim('"')
        if (([IO.Path]::GetFileName($path) -eq 'sshd.exe') -and (Test-Path -LiteralPath $path -PathType Leaf)) {
            "Service version: $([Diagnostics.FileVersionInfo]::GetVersionInfo($path).FileVersion) | $($installed.State) | $($installed.StartMode)"
        }
    }
    $marker = Test-Path -LiteralPath (Join-Path $root 'managed-ssh.json')
    $exe = (Test-Path -LiteralPath "$env:windir\System32\OpenSSH\sshd.exe") -or (Test-Path -LiteralPath "$env:ProgramFiles\OpenSSH\sshd.exe")
    $busy = @(Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq 22).Count -gt 0
    "sshd: $service | marker: $marker | binary: $exe | port22: $busy"
    $conflict = $service -or $marker -or $exe
    if ($service) { 'Existing service: check signature, version, configuration and host keys before upgrade.' }
    else { "Current checks: $(Test-F5Plan $folder ($conflict -or $busy) $true)" }
    $cap = try { Get-WindowsCapability -Online -Name 'OpenSSH.Server~~~~0.0.1.0' -ErrorAction Stop } catch { $null }
    if ($cap) { "OpenSSH capability: $($cap.State)" } else { 'OpenSSH capability: unavailable or not listed' }
    "DISM.exe: $(Test-Path -LiteralPath "$env:windir\System32\dism.exe")"
    'No installation or network changes. Admin account, downloads and SSH login not tested.'
}

$report = @(try { Get-F5Diagnostics } catch { "ERROR at line $($_.InvocationInfo.ScriptLineNumber): $($_.Exception.Message)" })
$report
if (-not $SelfTest) {
    $file = Join-Path $env:TEMP ('F5-SSH-' + [guid]::NewGuid().ToString('N') + '.txt')
    $report | Set-Content -LiteralPath $file -Encoding UTF8
    "Report: $file"
}
if ($report -like 'ERROR*') { throw 'Diagnostic incomplete' }
