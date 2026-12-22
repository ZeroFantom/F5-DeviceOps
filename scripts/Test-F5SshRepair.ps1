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

function Test-F5Plan([string]$Folder,[bool]$Conflict,[bool]$Firewall,[bool]$EmptyFix) {
    if ($Conflict) { return 'STOP: other SSH installation, marker, rule or listener' }
    if ($Folder -ne 'missing' -and -not ($Folder -eq 'empty' -and $EmptyFix)) { return "STOP: conflict ($Folder)" }
    if (-not $Firewall) { return 'STOP: firewall' }
    return 'PASS: ready for Windows capability check only'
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
        if ((Test-F5Plan 'server-data' $false $true $true) -notlike 'STOP*') { throw 'data guard' }
        if ((Test-F5Plan 'empty' $false $false $true) -ne 'STOP: firewall') { throw 'firewall guard' }
        if ((Test-F5Plan 'empty' $false $true $true) -notlike 'PASS*') { throw 'empty fix' }
        if ((Test-F5Plan 'empty' $true $true $true) -notlike 'STOP*') { throw 'conflict guard' }
        if ((Test-F5Plan 'empty' $false $true $false) -notlike 'STOP*') { throw 'old behavior' }
        'Sandbox: PASS (empty folder, rollback, protected data, conflict, firewall)'
    } finally {
        if ([IO.File]::Exists($dummy)) { [IO.File]::Delete($dummy) }
        foreach ($path in @($dir,$backup,$base)) {
            if ([IO.Directory]::Exists($path)) { [IO.Directory]::Delete($path,$false) }
        }
    }
}

function Get-F5Diagnostics {
    'F5 SSH | 1.1.25 | simulation only'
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
    $marker = Test-Path -LiteralPath (Join-Path $root 'managed-ssh.json')
    $exe = (Test-Path -LiteralPath "$env:windir\System32\OpenSSH\sshd.exe") -or (Test-Path -LiteralPath "$env:ProgramFiles\OpenSSH\sshd.exe")
    $names = @('F5DeviceOps-OpenSSH-Management','F5DeviceOps-OpenSSH-InstallGuard','OpenSSH-Server-In-TCP','sshd')
    $rules = @(Get-NetFirewallRule | Where-Object { $_.Name -in $names })
    $busy = @(Get-NetTCPConnection -State Listen | Where-Object LocalPort -eq 22).Count -gt 0
    "sshd: $service | marker: $marker | binary: $exe | rules: $($rules.Count) | port22: $busy"
    $profiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore)
    foreach ($profile in $profiles) { "Firewall $($profile.Name): $($profile.Enabled)" }
    foreach ($store in 'PersistentStore','RSOP') {
        try {
            $source = @(Get-NetFirewallProfile -PolicyStore $store -ErrorAction Stop)
            if (!$source.Count) { "Firewall ${store}: no entries" }
            foreach ($profile in $source) { "Firewall $store $($profile.Name): $($profile.Enabled)" }
        } catch { "Firewall ${store}: unavailable" }
    }
    $firewall = $profiles.Count -eq 3 -and @($profiles | Where-Object { $_.Enabled -ne 'True' }).Count -eq 0
    $conflict = $service -or $marker -or $exe -or $rules.Count -gt 0
    "Current checks: $(Test-F5Plan $folder $conflict $firewall $false)"
    "Empty folder fix: $(Test-F5Plan $folder ($conflict -or $busy) $firewall $true)"
    "If all profiles enabled: $(Test-F5Plan $folder ($conflict -or $busy) $true $true)"
    $cap = Get-WindowsCapability -Online -Name 'OpenSSH.Server~~~~0.0.1.0'
    "OpenSSH capability: $($cap.State)"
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
