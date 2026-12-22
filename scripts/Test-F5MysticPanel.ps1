# Windows PowerShell, MSI Center > Mystic Light > MB. With -Apply sets blue #00A0FF.
param([switch]$Apply,[switch]$Dram)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root=[Windows.Automation.AutomationElement]::RootElement
$any=[Windows.Automation.Condition]::TrueCondition
$windows=@($root.FindAll([Windows.Automation.TreeScope]::Children,$any) | Where-Object {
    $_.Current.Name -eq 'MSI Center' -and (Get-Process -Id $_.Current.ProcessId).ProcessName -eq 'DCv2'
})
if ($windows.Count -ne 1) {throw 'Expected one visible DCv2 window. Open MSI Center > Mystic Light > MB.'}
$w=$windows[0]
$ownerId=$w.Current.ProcessId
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
if ($state -eq 'Off' -and $Apply) {
    $mb[0].GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Milliseconds 500
    $state=$mb[0].GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState
}
if ($state -ne 'On') {throw 'Select the target tab first'}
if ($Dram) {
    foreach ($node in $w.FindAll([Windows.Automation.TreeScope]::Descendants,$any)) {
        $c=$node.Current
        if (!$c.IsOffscreen -and !$c.IsPassword -and $c.ProcessId -eq $ownerId -and $c.ControlType.ProgrammaticName -match 'ComboBox|Edit|CheckBox|RadioButton|Button') {
            "$($c.ControlType.ProgrammaticName) $($c.AutomationId) $($c.Name)"
        }
    }
}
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
Start-Sleep -Milliseconds 800
foreach ($c in 'R','G','B') {"After $c = $((Get-MsiChannel $c).Current.Value)"}
'Apply requested. Check physical colour.'
