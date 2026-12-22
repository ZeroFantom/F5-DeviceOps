# Read-only. Run from Windows PowerShell with MSI Center on Mystic Light > MB.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root=[Windows.Automation.AutomationElement]::RootElement
$any=[Windows.Automation.Condition]::TrueCondition
$hit=$false
foreach($window in $root.FindAll([Windows.Automation.TreeScope]::Children,$any)){
    if ($window.Current.Name -ne 'MSI Center') {continue}
    $owner=Get-Process -Id $window.Current.ProcessId -ErrorAction SilentlyContinue
    "Window: $($owner.ProcessName)"
    if ($owner.ProcessName -notin 'MSI Center','MSICenter','DCv2','ApplicationFrameHost') {continue}
    $hit=$true
    $seen=0
    foreach($e in $window.FindAll([Windows.Automation.TreeScope]::Descendants,$any)){
        try {
            $c=$e.Current
            if ($c.IsOffscreen -or $c.IsPassword) {continue}
            $type=$c.ControlType.ProgrammaticName.Replace('ControlType.','')
            $label=($c.Name -replace '\s+',' ').Trim()
            if ($type -in 'Pane','Group','Custom','Image' -and !$label) {continue}
            if ($type -eq 'Edit' -and $label -notmatch '^(R|G|B|Red|Green|Blue|[0-9]{1,3})$') {$label='-'}
            if ($label.Length -gt 55) {$label='...'}
            $id=$c.AutomationId
            if ($id -notmatch '^[a-zA-Z0-9_.-]{1,72}$') {$id='-'}
            $patterns=($e.GetSupportedPatterns()|ForEach-Object {$_.ProgrammaticName.Replace('PatternIdentifiers.Pattern','')}) -join ','
            $r=$c.BoundingRectangle
            $proc=(Get-Process -Id $c.ProcessId -ErrorAction SilentlyContinue).ProcessName
            "$proc $type | $label | $id | $patterns | $([int]$r.X),$([int]$r.Y)"
            if ((++$seen) -ge 120) {break}
        } catch {continue}
    }
    "Visible controls: $seen"
}
if (!$hit) {'MSI Center not detected or host name unsupported.'}
