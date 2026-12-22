#requires -Version 5.1
[CmdletBinding()]
param([switch]$AiOnly,[switch]$SelfTest)
$ErrorActionPreference = 'Stop'
function Test-Model($item) {
    if ($item -is [string]) { return $item -ceq 'f5-guest-support' }
    if ($item -is [array]) { foreach ($value in $item) { if (Test-Model $value) { return $true } } }
    if ($item -is [pscustomobject]) { foreach ($property in $item.PSObject.Properties) { if (Test-Model $property.Value) { return $true } } }
    return $false
}
if ($SelfTest) {
    if (!(Test-Model (ConvertFrom-Json '[{"identifier":"f5-guest-support"}]')) -or (Test-Model 'f5-guest-support-old')) { throw 'JSON' }
    'PASS: model detection'
    return
}
if ($env:OS -ne 'Windows_NT') { throw 'Windows only' }
function Read-Model {
    $cli = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.lmstudio\bin\lms.exe'
    if (!(Test-Path -LiteralPath $cli -PathType Leaf)) { 'AI: cli-missing'; return }
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = $cli
    $start.Arguments = 'ps --json'
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $output = $proc.StandardOutput.ReadToEndAsync()
        $errors = $proc.StandardError.ReadToEndAsync()
        if (!$proc.WaitForExit(15000)) { 'AI: timeout >15s'; return }
        "AI: lms ps exit=$($proc.ExitCode), ms=$($timer.ElapsedMilliseconds), agent limit=5000"
        if ($proc.ExitCode -ne 0) { return }
        if (!$output.Wait(1000)) { 'AI: output timeout'; return }
        try {
            if ($output.Result -notmatch '^\s*[\[\{]') { throw 'JSON' }
            $data = ConvertFrom-Json -InputObject $output.Result
            "AI: f5-guest-support loaded=$(Test-Model $data)"
        } catch { 'AI: invalid-response' }
    } finally { $proc.Dispose() }
}
function Read-Controls {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $root = [Windows.Automation.AutomationElement]::RootElement
    $any = [Windows.Automation.Condition]::TrueCondition
    $windows = $root.FindAll([Windows.Automation.TreeScope]::Children,$any)
    $found = 0
    foreach ($window in $windows) {
        $title = $window.Current.Name
        if ($title -notmatch '^(MSI Center|(?:Logitech )?G HUB)$') { continue }
        $owner = Get-Process -Id $window.Current.ProcessId -ErrorAction SilentlyContinue
        if ($owner.ProcessName -notin 'lghub','MSI Center','MSICenter','DCv2','ApplicationFrameHost') { continue }
        "UI: $title ($($owner.ProcessName))"
        $found++
        $nodes = $window.FindAll([Windows.Automation.TreeScope]::Descendants,$any)
        foreach ($node in $nodes) {
            try {
                $c = $node.Current
                if ($c.IsPassword -or $c.IsOffscreen) { continue }
                $pattern = $null
                $toggle = $node.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)
                $label = $c.Name
                if (!$label -and $c.LabeledBy) { $label = $c.LabeledBy.Current.Name }
                if ($label -notmatch 'Mystic Light|Game Sync|G HUB settings|Settings|General|Features|RGB|lighting|illumination|Persistent profile|настройк|общие|подсветк|постоянный профиль|синхронизация игр|функции|свернуть MSI|system tray|^((последнее обновление доступно для загрузки!|доступна новая версия G HUB\.|загрузить|позже|установить\s+(сейчас|позже)|download|later|install\s+(now|later)))$') {
                    if (!$toggle) { continue }
                    $label = '<unrecognized>'
                }
                $id = $c.AutomationId
                if ($id -notmatch '^[a-zA-Z0-9_.-]{1,60}$') { $id = '-' }
                $state = if ($toggle) { $pattern.Current.ToggleState } else { '-' }
                $label = ($label -replace '\s+',' ').Trim()
                if ($label.Length -gt 140) { $label = $label.Substring(0,140) }
                "$($c.ControlType.ProgrammaticName) | id=$id | toggle=$state | $label"
            } catch { continue }
        }
    }
    if (!$found) { 'UI: no matching visible windows' }
}
& {
    'F5 Desktop | read-only'
    $session = (Get-Process -Id $PID).SessionId
    Get-Process -Name 'F5.Agent','F5-DeviceOps-Agent','lghub','lghub_agent','MSI Center','MSICenter','DCv2','MSI.CentralServer','Mystic_Light_Service','LM Studio' -ErrorAction SilentlyContinue |
        Group-Object ProcessName | ForEach-Object { "Process: $($_.Name) sameSession=$($_.Group.SessionId -contains $session)" }
    try { Read-Model } catch { "AI: probe failed ($($_.Exception.GetType().Name))" }
    if (!$AiOnly) {
        try { Get-StartApps | Where-Object Name -eq 'MSI Center' | ForEach-Object { if ($_.AppID -match '^9426MICRO-STARINTERNATION\.MSICenter_') { "MSI: $($_.AppID)" } } } catch { 'MSI: StartApps unavailable' }
        try { Read-Controls } catch { "UI: unavailable ($($_.Exception.GetType().Name))" }
    }
} | Tee-Object -FilePath (Join-Path $env:TEMP ('F5-Desktop-'+[guid]::NewGuid().ToString('N')+'.txt'))
