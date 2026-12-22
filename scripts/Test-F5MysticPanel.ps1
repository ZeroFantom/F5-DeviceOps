# Windows PowerShell, MSI Center > Mystic Light > MB. With -Apply sets blue #00A0FF.
param([switch]$Apply,[switch]$Dram,[switch]$Board)
if ($Dram -and $Board) {throw 'Use no target switch for both.'}
$ErrorActionPreference='Stop'
'F5 MSI v3 | window refresh | 50 s'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root=[Windows.Automation.AutomationElement]::RootElement
$any=[Windows.Automation.Condition]::TrueCondition
function Find-MsiWindow {
    $rows=@($root.FindAll([Windows.Automation.TreeScope]::Children,$any) | Where-Object {
        $_.Current.Name -eq 'MSI Center' -and !$_.Current.IsOffscreen -and (Get-Process -Id $_.Current.ProcessId).ProcessName -eq 'DCv2'
    })
    if ($rows.Count -gt 1) {return}
    if ($rows.Count) {return $rows[0]}
}
$session=(Get-Process -Id $PID).SessionId
$running=@(Get-Process -Name DCv2,MSICenter,'MSI Center' -ErrorAction SilentlyContinue|Where-Object SessionId -eq $session)
$w=Find-MsiWindow
"MSI Center running=$([bool]$running.Count) visible=$([bool]$w)"
if (!$w) {
    $app=@(Get-StartApps | Where-Object AppID -eq '9426MICRO-STARINTERNATION.MSICenter_kzh8wxbdkxb8p!App')
    if ($app.Count -ne 1) {throw 'MSI Center Store app not found in Start menu'}
    'Activating registered MSI Center app'
    Start-Process explorer.exe -ArgumentList ("shell:AppsFolder\"+$app[0].AppID)
    for ($i=0;$i -lt 90 -and !$w;$i++) {Start-Sleep -Milliseconds 500;$w=Find-MsiWindow}
}
if (!$w) {throw 'No visible MSI Center window after activation'}
$ownerId=$w.Current.ProcessId
function Get-MsiControls {
    foreach ($e in $w.FindAll([Windows.Automation.TreeScope]::Descendants,$any)) {
        $c=$e.Current
        if ($c.IsOffscreen -or $c.ProcessId -ne $ownerId) {continue}
        if ($c.IsPassword) {throw 'Close the login screen and retry'}
        $type=$c.ControlType.ProgrammaticName.Replace('ControlType.','')
        if ($type -in 'Image','ScrollBar','Thumb','Slider') {continue}
        [pscustomobject]@{Node=$e;Name=$c.Name;Id=$c.AutomationId;Type=$type}
    }
}
function Show-MsiControls {
    Get-MsiControls|Where-Object {$_.Type -ne 'Edit' -and ($_.Id -or $_.Name)}|Select-Object -First 65|ForEach-Object {Write-Host "$($_.Type) | $($_.Id) | $($_.Name)"}
}
function Invoke-MsiTab($rows,[string]$step) {
    $candidates=@()
    foreach ($row in $rows) {
        $p=$null
        if ($row.Node.Current.IsEnabled -and ($row.Node.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$p) -or $row.Node.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$p))) {
            $candidates+=$p
        }
    }
    if ($candidates.Count -ne 1) {Show-MsiControls;throw "Not found or ambiguous: $step"}
    Write-Host "Navigate: $step"
    if ($candidates[0] -is [Windows.Automation.SelectionItemPattern]) {$candidates[0].Select()} else {$candidates[0].Invoke()}
    Start-Sleep -Seconds 2
}
function Wait-MsiControl([string]$id,[int]$count) {
    for ($j=0;$j -lt $count;$j++) {
        $list=@(Get-MsiControls)
        if ($list.Id -contains $id) {return $true}
        Start-Sleep -Milliseconds 350
    }
    return $false
}
# The DCv2 splash can be replaced by a new HWND with the same title.
$until=[datetime]::UtcNow.AddSeconds(50)
$ready=$false
$lastHandle=0
do {
    Start-Sleep -Milliseconds 600
    try {
        $w=Find-MsiWindow
        if (!$w) {continue}
        $ownerId=$w.Current.ProcessId
        $controls=@(Get-MsiControls)
        if ($lastHandle -ne $w.Current.NativeWindowHandle) {
            $lastHandle=$w.Current.NativeWindowHandle
            "DCv2 PID=$ownerId HWND=$lastHandle controls=$($controls.Count)"
        }
        if ($controls.Id -contains 'cb_MysticLight_OnOff' -or $controls.Id -contains 'RadioButton_Features') {
            Start-Sleep -Seconds 2
            $w=Find-MsiWindow
            if (!$w -or $w.Current.NativeWindowHandle -ne $lastHandle) {continue}
            $controls=@(Get-MsiControls)
            if ($controls.Id -contains 'cb_MysticLight_OnOff' -or $controls.Id -contains 'RadioButton_Features') {$ready=$true;break}
        }
    } catch [Windows.Automation.ElementNotAvailableException] {continue}
} while ([datetime]::UtcNow -lt $until)
if (!$ready) {
    if ($w) {
        "Raw nodes: $($w.FindAll([Windows.Automation.TreeScope]::Descendants,$any).Count)"
        Show-MsiControls
    }
    throw 'MSI home not ready after 50 s'}
if ($controls.Id -notcontains 'cb_MysticLight_OnOff') {
    Invoke-MsiTab @(Get-MsiControls|Where-Object Id -eq 'RadioButton_Features') 'Features'
    for ($i=0;$i -lt 24;$i++) {
        $controls=@(Get-MsiControls)
        if ($controls.Id -contains 'cb_MysticLight_OnOff' -or $controls.Name -contains 'Mystic Light') {break}
        Start-Sleep -Milliseconds 500
    }
    if ($controls.Id -notcontains 'cb_MysticLight_OnOff') {
        Invoke-MsiTab @(Get-MsiControls|Where-Object Name -eq 'Mystic Light') 'Mystic Light'
    }
}
if (!(Wait-MsiControl 'cb_MysticLight_OnOff' 40)) {Show-MsiControls;throw 'Mystic Light not ready'}
$master=(Get-MsiControls|Where-Object Id -eq 'cb_MysticLight_OnOff').Node.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
if ($master.Current.ToggleState -eq 'Off' -and $Apply) {$master.Toggle();Start-Sleep -Seconds 2}
if ($master.Current.ToggleState -ne 'On') {throw 'Mystic Light disabled'}
if (!$Apply) {
    'Mystic Light ready. Use -Apply [-Board or -Dram] to set #00A0FF.'
    Show-MsiControls
    return
}
if (!(@(Get-MsiControls).Name -contains 'Switch motherboard setting')) {
    Invoke-MsiTab @(Get-MsiControls|Where-Object {$_.Name -in 'Профиль 1','Profile 1' -and $_.Type -eq 'RadioButton'}) 'Profile 1'
}
function Get-MsiElement([string]$id) {
    $filter=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,$id)
    $found=@($w.FindAll([Windows.Automation.TreeScope]::Descendants,$filter) | Where-Object {
        !$_.Current.IsOffscreen -and !$_.Current.IsPassword -and $_.Current.ProcessId -eq $ownerId
    })
    if ($found.Count -ne 1) {throw "Missing or ambiguous $id. Open the motherboard tab."}
    return $found[0]
}
function Test-MsiOption([string]$id,[string[]]$names) {
    $box=Get-MsiElement $id
    $selection=$box.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
    $current=@($selection.Current.GetSelection())
    if ($current.Count -ne 1) {throw "No unique selection for $id"}
    $name=$current[0].Current.Name
    Write-Host "$id selected: $name"
    if ($names -contains $name) {return $true}
    if (!$Apply) {return $false}
    $popup=$box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $popup.Expand()
    try {
        Start-Sleep -Milliseconds 350
        $options=@($box.FindAll([Windows.Automation.TreeScope]::Descendants,$any) | Where-Object {
            $_.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem -and $_.Current.ProcessId -eq $ownerId
        })
        Write-Host "Options: $(($options | ForEach-Object {$_.Current.Name}) -join ' | ')"
        $match=@($options | Where-Object {$names -contains $_.Current.Name -and $_.Current.IsEnabled})
        if ($match.Count -ne 1) {return $false}
        $match[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Milliseconds 350
    } finally {if ($popup.Current.ExpandCollapseState -eq 'Expanded') {$popup.Collapse()}}
    return ($names -contains $selection.Current.GetSelection()[0].Current.Name)
}
function Get-MsiChannel([string]$channel) {
    $edit=Get-MsiElement "Text_Color$channel"
    if (!$edit.Current.IsEnabled) {throw "Disabled: $channel"}
    $pattern=$edit.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    if ($pattern.Current.IsReadOnly) {throw "Read-only: $channel"}
    return $pattern
}
function Set-MsiColor([bool]$Dram) {
$target='Switch motherboard setting'
if ($Dram) {
    if (Get-Process -Name 'FURY CTRL','Kingston FURY CTRL','FURYCTRL','KingstonFURYCTRL' -ErrorAction SilentlyContinue) {throw 'FURY CTRL running. Skipping DRAM.'}
    $target='Switch DRAM setting'
}
Write-Host "Target: $target"
$buttons=@($w.FindAll([Windows.Automation.TreeScope]::Descendants,$any) | Where-Object {
    !$_.Current.IsOffscreen -and $_.Current.ProcessId -eq $ownerId -and $_.Current.ControlType -eq [Windows.Automation.ControlType]::Button
})
"Visible buttons: $(($buttons | ForEach-Object {$_.Current.Name}) -join ' | ')"
$mb=@($buttons | Where-Object {$_.Current.Name.Trim() -eq $target})
if ($mb.Count -ne 1) {throw "Found $($mb.Count) selectors for $target. Open Mystic Light > Profile 1."}
$state=$mb[0].GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState
"$target = $state"
if ($state -eq 'Off') {
    $mb[0].GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Seconds 2
    for ($n=0;$n -lt 22;$n++) {
        $tab=@(Get-MsiControls)
        if ($tab.Id -contains 'ComboBox_Style' -and ($tab.Id -contains 'ComboBox_Device') -eq (!$Dram)) {break}
        Start-Sleep -Milliseconds 500
    }
    if ($n -eq 22) {throw 'Device page did not load'}
    $state=$mb[0].GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState
}
if ($state -ne 'On') {throw 'Select the target tab first'}
$all=@('SELECT ALL','Выбрать все','Все')
$steady=@('Постоянное свечение','Steady','Static','No animation','NoAnimation','Steady On')
$device=$Dram -or (Test-MsiOption 'ComboBox_Device' $all)
$style=Test-MsiOption 'ComboBox_Style' $steady
if (!$device -or !$style) {throw 'Select LED > SELECT ALL and style > steady manually, then retry.'}
$values=@{R='0';G='160';B='255'}
foreach ($c in 'R','G','B') {"Before $c = $((Get-MsiChannel $c).Current.Value)"}
if (!$Apply) {return}
foreach ($c in 'R','G','B') {(Get-MsiChannel $c).SetValue($values[$c]);Start-Sleep -Milliseconds 150}
foreach ($c in 'R','G','B') {if ((Get-MsiChannel $c).Current.Value -ne $values[$c]) {throw "Field $c rejected value. Not applied."}}
$button=Get-MsiElement 'Button_Apply'
if (!$button.Current.IsEnabled) {throw 'Apply disabled'}
$button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
Start-Sleep -Seconds 2
foreach ($c in 'R','G','B') {"After $c = $((Get-MsiChannel $c).Current.Value)"}
'Apply requested. Check physical colour.'
}
if (!$Dram) {Set-MsiColor $false}
if (!$Board) {Set-MsiColor $true}
