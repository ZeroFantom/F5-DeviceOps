#requires -Version 5.1
# Read-only. No package download, changes to sshd, key reads or network connections.
$ErrorActionPreference='Stop'
function Get-F5ServiceReport {
    if($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitProcess){throw 'Windows x64 required'}
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    if(-not ([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
        'Open Windows PowerShell x64 as administrator and run this file again.'
        return
    }
    'F5 | installed sshd | read-only'
    $root=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
    $ssh=Join-Path $env:ProgramData 'ssh'
    $first=Join-Path $root 'first-preparation.json'
    if(Test-Path -LiteralPath $first -PathType Leaf){
        try{
            $report=Get-Content -Raw -LiteralPath $first -Encoding UTF8 | ConvertFrom-Json
            $issue=[string]$report.sshSetupIssue
            if($issue -cnotmatch '^[a-z-]{1,24}$'){$issue='none'}
            "First setup: failed=$($report.sshPolicy -eq 'failed') issue=$issue"
        }catch{'First setup: unreadable'}
    }
    $service=Get-CimInstance Win32_Service -Filter "Name='sshd'"
    if($service){
        "sshd: $($service.State) / $($service.StartMode) LocalSystem=$($service.StartName -eq 'LocalSystem') exit=$($service.ExitCode) specific=$($service.ServiceSpecificExitCode)"
        $image=[Environment]::ExpandEnvironmentVariables([string]$service.PathName)
        $path=$image.Trim('"')
        $pattern='^'+[regex]::Escape($env:ProgramFiles)+'\\F5-OpenSSH-10\.4\.0\.0-[0-9a-f]{32}\\sshd\.exe$'
        $f5=$path -match $pattern
        "Service path: F5-10.4=$f5 quoted=$($image -eq ('"'+$path+'"'))"
        if($f5){
            $present=Test-Path -LiteralPath $path -PathType Leaf
            $match=$present -and (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -eq '00d61610a0965b42cc9a9cd401dae8983fe77d5394697f074d776bb68ce6ff0a'
            "Installed sshd.exe: present=$present packageHashOK=$match"
        }
        $priv=(Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\sshd').RequiredPrivileges
        $expected='SeAssignPrimaryTokenPrivilege','SeTcbPrivilege','SeBackupPrivilege','SeRestorePrivilege','SeImpersonatePrivilege'
        $missing=@($expected | Where-Object {$_ -notin $priv}).Count
        "Required privileges: missing=$missing of 5"
    }else{'sshd: not registered'}
    foreach($name in 'managed-ssh.json','ssh-install-pending.json'){
        "$name present=$(Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)"
    }
    foreach($name in 'sshd_config','administrators_authorized_keys','ssh_host_ed25519_key','ssh_host_ed25519_key.pub'){
        "$name present=$(Test-Path -LiteralPath (Join-Path $ssh $name) -PathType Leaf)"
    }
    "Port 22 listening=$([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains 22)"
    $filter=@{LogName='System';ProviderName='Service Control Manager';Id=7000,7009,7011,7023,7024,7031,7034,7036,7040,7045;StartTime=(Get-Date).AddDays(-2)}
    $events=@(Get-WinEvent -FilterHashtable $filter -MaxEvents 3000 -ErrorAction SilentlyContinue | Where-Object {
        @($_.Properties | Where-Object {[string]$_.Value -in @('sshd','OpenSSH SSH Server')}).Count -gt 0
    } | Select-Object -First 8)
    "SCM recent events: $($events.Count)"
    foreach($e in $events){
        $code=if($e.Id -in 7000,7023,7024 -and [string]$e.Properties[1].Value -match '^(?:%%)?(\d+)$'){$Matches[1]}else{'-'}
        "$($e.TimeCreated.ToString('yyyy-MM-dd HH:mm:ss')) SCM id=$($e.Id) code=$code"
    }
}
try{Get-F5ServiceReport}catch{"Diagnostic incomplete at line $($_.InvocationInfo.ScriptLineNumber) ($($_.Exception.GetType().Name))"}
