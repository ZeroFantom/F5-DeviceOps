# Windows PowerShell, MSI Center > Mystic Light > MB. With -Apply sets blue #00A0FF.
param([switch]$InspectSettings,[switch]$Settings,[switch]$Apply,[switch]$Dram,[switch]$Board)
if (($Settings -or $InspectSettings) -and ($Apply -or $Dram -or $Board) -or ($Settings -and $InspectSettings)) {throw 'Use one mode at a time.'}
if ($Dram -and $Board) {throw 'Use no target switch for both.'}
$ErrorActionPreference='Stop'
'F5 MSI v6 | verified click | 50 s'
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
if ($master.Current.ToggleState -eq 'Off' -and ($Apply -or $Settings)) {$master.Toggle();Start-Sleep -Seconds 2}
if ($master.Current.ToggleState -ne 'On') {throw 'Mystic Light disabled'}
if ($InspectSettings -or $Settings) {
    Invoke-MsiTab @(Get-MsiControls|Where-Object {$_.Id -eq '4' -and $_.Type -eq 'RadioButton' -and $_.Name -in 'Tab Mystic Light Setting','Настройка Mystic Light','Mystic Light Settings'}) 'Mystic Light Settings'
    $labels=@('Стороннее RGB','Third party RGB','Third-party RGB','Функция Mystic light выполняет перезапись стороннего ПО RGB после перезапуска системы','Mystic Light will overwrite third party RGB software after system restart')
    for ($i=0;$i -lt 22;$i++) {
        $rows=@(Get-MsiControls)
        $targets=@($rows|Where-Object {
            $_.Type -eq 'CheckBox' -and $_.Node.Current.IsEnabled -and
            ($labels -contains ($_.Name -replace '\s+',' ').Trim().TrimEnd('.') -or
             ($_.Node.Current.LabeledBy -and $labels -contains ($_.Node.Current.LabeledBy.Current.Name -replace '\s+',' ').Trim().TrimEnd('.')))
        })
        if ($targets.Count) {break}
        Start-Sleep -Milliseconds 500
    }
    foreach ($row in $rows) {
        if ($row.Type -eq 'CheckBox') {
            $pattern=$null
            $state=if ($row.Node.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)) {$pattern.Current.ToggleState} else {'-'}
            "CheckBox | $($row.Id) | $($row.Name) | enabled=$($row.Node.Current.IsEnabled) | $state"
        } elseif ($row.Type -eq 'Text') {"Text | $($row.Id) | $($row.Name)"}
    }
    if ($InspectSettings) {return}
    if ($targets.Count -ne 1) {throw 'Third-party RGB setting not identified uniquely. No overwrite toggle.'}
    $toggle=$targets[0].Node.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($toggle.Current.ToggleState -eq 'On') {$toggle.Toggle();Start-Sleep -Seconds 2}
    if ($toggle.Current.ToggleState -ne 'Off') {throw 'Third-party RGB overwrite not confirmed.'}
    'Mystic Light on, third-party RGB overwrite off.'
    return
}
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
Add-Type -AssemblyName WindowsBase
if (!('F5MsiClickV6' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class F5MsiClickV6 {
    [StructLayout(LayoutKind.Sequential)] public struct Point {public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] struct Input {
        public uint type;
        public MouseInput mouse;
    }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput {
        public int x,y;
        public uint data,flags,time;
        public UIntPtr extra;
    }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetPhysicalCursorPos(out Point p);
    [DllImport("user32.dll")] public static extern bool SetPhysicalCursorPos(int x,int y);
    [DllImport("user32.dll",SetLastError=true)] static extern uint SendInput(uint count,Input[] input,int size);
    public static int Size() {return Marshal.SizeOf(typeof(Input));}
    public static string Click(IntPtr handle,int x,int y) {
        Point p;
        if(Size()!=(IntPtr.Size==8?40:28))return "Unexpected INPUT size: "+Size();
        if(!GetPhysicalCursorPos(out p))return "Cannot read cursor";
        if(p.X!=x||p.Y!=y)return "Cursor moved: expected "+x+","+y+" actual "+p.X+","+p.Y;
        if(GetForegroundWindow()!=handle)return "MSI Center lost focus";
        uint sent=SendInput(2,new[]{new Input{mouse=new MouseInput{flags=2}},new Input{mouse=new MouseInput{flags=4}}},Size());
        int error=Marshal.GetLastWin32Error();
        return sent==2?"OK":"SendInput sent="+sent+" size="+Size()+" Win32="+error;
    }
}
'@
}
function Invoke-MsiSelector($element,[string]$name) {
    $handle=[IntPtr]$w.Current.NativeWindowHandle
    if ([F5MsiClickV6]::GetForegroundWindow() -ne $handle) {
        [void][F5MsiClickV6]::SetForegroundWindow($handle)
        for ($i=0;$i -lt 20 -and [F5MsiClickV6]::GetForegroundWindow() -ne $handle;$i++) {Start-Sleep -Milliseconds 250}
    }
    if ([F5MsiClickV6]::GetForegroundWindow() -ne $handle) {throw 'Bring MSI Center to foreground and retry.'}
    $r=$element.Current.BoundingRectangle
    if ($r.IsEmpty -or $r.Width -lt 6 -or $r.Height -lt 6 -or !$element.Current.IsEnabled) {throw 'Selector not clickable'}
    $x=[int]($r.Left+$r.Width/2)
    $y=[int]($r.Top+$r.Height/2)
    $old=New-Object 'F5MsiClickV6+Point'
    if (![F5MsiClickV6]::GetPhysicalCursorPos([ref]$old)) {throw 'No cursor'}
    if (![F5MsiClickV6]::SetPhysicalCursorPos($x,$y)) {throw 'Cannot move cursor'}
    try {
        Start-Sleep -Milliseconds 220
        $hit=[Windows.Automation.AutomationElement]::FromPoint([Windows.Point]::new($x,$y))
        $walker=[Windows.Automation.TreeWalker]::RawViewWalker
        for ($d=0;$d -lt 6 -and $hit;$d++) {
            if ($hit.Current.ProcessId -ne $ownerId) {throw 'Another app covers the selector'}
            if ([Windows.Automation.Automation]::Compare($hit,$element)) {break}
            $hit=$walker.GetParent($hit)
        }
        if (!$hit -or $d -ge 6 -or $hit.Current.Name -ne $name -or !$hit.Current.IsEnabled) {throw 'Pointer is outside the verified MSI selector'}
        Write-Host "Click: $name"
        $status=[F5MsiClickV6]::Click($handle,$x,$y)
        if ($status -ne 'OK') {throw $status}
        Write-Host "Click sent, INPUT=$([F5MsiClickV6]::Size())"
    } finally {
        $pos=New-Object 'F5MsiClickV6+Point'
        if ([F5MsiClickV6]::GetPhysicalCursorPos([ref]$pos) -and $pos.X -eq $x -and $pos.Y -eq $y) {[void][F5MsiClickV6]::SetPhysicalCursorPos($old.X,$old.Y)}
    }
}
function Test-MsiPage([bool]$memory) {
    $rows=@(Get-MsiControls)
    $hasStyle=$rows.Id -contains 'ComboBox_Style'
    $hasDevice=$rows.Id -contains 'ComboBox_Device'
    return ($hasStyle -and ($hasDevice -ne $memory) -and ($rows.Id -contains 'Text_ColorR'))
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
if ($state -ne 'On' -or !(Test-MsiPage $Dram)) {
    Invoke-MsiSelector $mb[0] $target
    Start-Sleep -Seconds 2
}
for ($n=0;$n -lt 24;$n++) {
    $buttons=@(Get-MsiControls|Where-Object {$_.Type -eq 'Button' -and $_.Name -eq $target})
    if ($buttons.Count -eq 1) {
        $state=$buttons[0].Node.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState
        if ($state -eq 'On' -and (Test-MsiPage $Dram)) {break}
    }
    Start-Sleep -Milliseconds 500
}
if ($n -eq 24) {Show-MsiControls;throw "Device page not confirmed: $target, state=$state"}
"Verified: $target"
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
