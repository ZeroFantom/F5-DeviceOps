# В обычном Windows PowerShell, G HUB может быть закрыт. Без параметров запуск и чтение интерфейса.
[CmdletBinding()]
param([switch]$InspectSettings,[switch]$Settings,[switch]$Update,[switch]$CheckUpdates)
$ErrorActionPreference='Stop'
'F5 G HUB v3 | settings navigation'
if ($InspectSettings -and ($Settings -or $CheckUpdates -or $Update)) {throw 'Use one mode at a time.'}
if ($Settings -and ($Update -or $CheckUpdates) -or $CheckUpdates -and $Update) {throw 'Проверяйте настройки и обновление отдельно.'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$root=[Windows.Automation.AutomationElement]::RootElement
$any=[Windows.Automation.Condition]::TrueCondition
$path=Join-Path $env:ProgramFiles 'LGHUB\lghub.exe'
function Get-GHubBuild {
    if (Test-Path -LiteralPath $path) {return (Get-Item -LiteralPath $path).VersionInfo.FileVersionRaw}
}
function Get-GHubWindow {
    $rows=@($root.FindAll([Windows.Automation.TreeScope]::Children,$any)|Where-Object {
        !$_.Current.IsOffscreen -and ($_.Current.Name -replace '\s+',' ').Trim() -in 'G HUB','Logitech G HUB' -and
        (Get-Process -Id $_.Current.ProcessId).Path -eq $path
    })
    if (!$rows.Count) {return $null}
    if ($rows.Count -ne 1) {throw 'Откройте одно окно G HUB и не сворачивайте его.'}
    return $rows[0]
}
function Get-Controls {
    $current=Get-GHubWindow
    if ($current.Current.ProcessId -ne $ownerId) {throw 'G HUB перезапущен. Повторных нажатий не будет.'}
    foreach ($node in $current.FindAll([Windows.Automation.TreeScope]::Descendants,$any)){
        $c=$node.Current
        if ($c.IsOffscreen) {continue}
        if ($c.IsPassword -or $c.ControlType -eq [Windows.Automation.ControlType]::Window) {throw 'Закройте диалоговые окна G HUB.'}
        if ($c.ProcessId -ne $ownerId) {continue}
        $label=($c.Name -replace '\s+',' ').Trim()
        if (!$label -and $c.LabeledBy) {$label=$c.LabeledBy.Current.Name}
        $type=$c.ControlType.ProgrammaticName.Replace('ControlType.','')
        if ($type -notin 'CheckBox','Button','ComboBox','Text','TabItem','ListItem','RadioButton','Header','Hyperlink','Group','List','Custom') {continue}
        $p=$null
        $state=if ($node.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$p)) {$p.Current.ToggleState.ToString()} else {'-'}
        [pscustomobject]@{Type=$type;Name=$label;Id=$c.AutomationId;State=$state;Class=$c.ClassName;Node=$node}
    }
}
function Show-Controls($items) {
    $items | Where-Object {$_.Type -in 'CheckBox','ComboBox' -or $_.State -ne '-' -or $_.Name -match 'управл|подсвет|профил|настрой|обновл|загру|установ|позже|доступна новая|lighting|illumination|profile|settings|update|download|install|later|^Нет$|^None$'} |
        ForEach-Object {"$($_.Type) | $($_.Name) | $($_.Id) | toggle=$($_.State)"}
}
function Confirm-GHub([switch]$BeforeStart) {
    $sig=Get-AuthenticodeSignature -LiteralPath $path
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.GetNameInfo('SimpleName',$false) -notin 'Logitech Inc','Logitech Inc.','Logitech, Inc.','Logitech Europe S.A.') {throw 'Подпись Logitech не подтверждена.'}
    if (!$BeforeStart -and (Get-GHubWindow).Current.ProcessId -ne $ownerId) {throw 'Окно изменилось.'}
}
function Invoke-GHubNav([string[]]$names) {
    $controls=@(Get-Controls)
    $found=@($controls|Where-Object {$_.Type -in 'Button','TabItem','RadioButton','ListItem','Hyperlink' -and $_.Name -in $names -and $_.State -eq '-' -and $_.Node.Current.IsEnabled})
    if ($names -contains 'Настройки') {
        $gear=@($controls|Where-Object {$_.Id -eq 'settings' -and $_.Type -eq 'ListItem' -and $_.Name -in 'Общие настройки','General settings'})
        if ($gear.Count) {$found=$gear}
    }
    if ($found.Count -ne 1) {
        $controls | Where-Object {$_.Type -ne 'Text' -or $_.Name -match 'Настройки|Settings|Обновления|Общие'} | Select-Object -First 45 | ForEach-Object {Write-Host "$($_.Type) | $($_.Name) | $($_.Id)"}
        throw "Нет однозначной кнопки: $($names[0])"
    }
    Confirm-GHub
    $node=$found[0].Node
    $pattern=$null
    Write-Host "Navigate: $($found[0].Name)"
    if ($node.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)) {$pattern.Select()}
    elseif ($node.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) {$pattern.Invoke()}
    else {throw 'Нет Invoke или SelectionItem'}
    Start-Sleep -Seconds 2
}
function Test-GHubPage($rows,[bool]$updates) {
    if ($updates) {return [bool]($rows.Name -match '^(Текущая версия программного обеспечения|Current software version|Последнее обновление доступно для загрузки!|Доступна новая версия G HUB\.)')}
    return [bool]($rows|Where-Object {$_.Id -ne 'settings' -and $_.Name -match '^(Общие настройки|General settings|Управление игровой подсветкой|Game lighting control)'})
}
$session=(Get-Process -Id $PID).SessionId
$running=@(Get-Process -Name lghub -ErrorAction SilentlyContinue|Where-Object {$_.SessionId -eq $session -and $_.Path -eq $path})
$window=Get-GHubWindow
"G HUB running=$([bool]$running.Count) visible=$([bool]$window)"
if (!$window) {
    Confirm-GHub -BeforeStart
    Start-Process -FilePath $path -WorkingDirectory (Split-Path $path)
    for ($i=0;$i -lt 50 -and !$window;$i++) {Start-Sleep -Milliseconds 500;$window=Get-GHubWindow}
}
if (!$window) {throw 'Окно G HUB не появилось после запуска.'}
$ownerId=$window.Current.ProcessId
$before=Get-GHubBuild
"Version: $before"
function Wait-GHubPage([string]$stage) {
    $limit=[datetime]::UtcNow.AddSeconds($(if ($stage -eq 'startup'){45}else{15}))
    $stable=0
    $previous=''
    Write-Host "Waiting: $stage"
    do {
        Start-Sleep -Milliseconds 500
        if ($stage -eq 'startup') {
            $active=Get-GHubWindow
            if (!$active) {continue}
            $script:ownerId=$active.Current.ProcessId
        }
        try {$rows=@(Get-Controls)} catch [Windows.Automation.ElementNotAvailableException] {continue}
        $labels=@($rows|Where-Object Name|ForEach-Object {$_.Name})
        $loading=$labels -match '^(Загрузка локализаций|Загрузка[.… ]*$|Loading|Initializing|Инициализация)'
        $ready=switch ($stage) {
            'startup' {[bool]($labels -match '^(Настройки|Устройства|Игры|Сообщество|Профили|Devices|Games|Community|Profiles|Settings|G HUB Settings|Общие|General|Обновления|Updates|Управление игровой подсветкой|Последнее обновление|Доступна новая версия)' -or $labels.Count -ge 6)}
            'settings' {[bool]($labels -match '^(Общие|General|Обновления|Updates)$' -or (Test-GHubPage $rows $updates))}
            'general' {[bool]($rows|Where-Object {$_.State -ne '-' -and $_.Name -match 'подсвет|illumination|lighting'})}
            'updates' {Test-GHubPage $rows $true}
        }
        $key=$labels -join '|'
        if (!$loading -and $ready) {
            if ($previous -eq $key) {$stable++} else {$stable=1}
            if ($stable -ge 3) {return $rows}
        } else {$stable=0}
        $previous=$key
    } while ([datetime]::UtcNow -lt $limit)
    Write-Host "Timeout: $stage, controls=$($rows.Count)"
    $rows|Select-Object -First 45|ForEach-Object {Write-Host "$($_.Type) | $($_.Name) | $($_.Id)"}
    throw 'Интерфейс G HUB не подтвердил готовность. Дальнейших нажатий не будет.'
}
Start-Sleep -Seconds 2
$items=@(Wait-GHubPage 'startup')
if ($InspectSettings -or $Settings -or $Update -or $CheckUpdates) {
    $updates=($Update -or $CheckUpdates)
    if (!(Test-GHubPage $items $updates) -and !($items.Name -match '^(Общие|General|Обновления|Updates)$')) {
        Invoke-GHubNav @('Настройки','Настройки G HUB','Настройки приложения','Settings','G HUB Settings','App settings','Application settings')
        $items=@(Wait-GHubPage settings)
    }
    if (!(Test-GHubPage $items $updates) -and ($updates -or $items.Name -match '^(Общие|General)$')) {
        if ($updates) {Invoke-GHubNav @('Обновления','Updates','Обновления G HUB','G HUB updates')}
        else {Invoke-GHubNav @('Общие','General')}
        $items=if ($updates) {@(Wait-GHubPage updates)} else {@(Wait-GHubPage general)}
    }
}
if ($InspectSettings -or $CheckUpdates) {
    Start-Sleep -Seconds 4
    $items=@(Get-Controls)
    "Page controls: $($items.Count)"
    $items | Where-Object {$_.Id -or $_.Name -or $_.State -ne '-' -or $_.Class -match 'toggle|switch|select'} | Select-Object -First 65 | ForEach-Object {
        $patterns=($_.Node.GetSupportedPatterns()|ForEach-Object {$_.ProgrammaticName.Replace('PatternIdentifiers.Pattern','')}) -join ','
        "$($_.Type) | $($_.Name) | $($_.Id) | $($_.Class) | $patterns | $($_.State)"
    }
    return
}
"Visible controls: $($items.Count)"
Show-Controls $items
if (!$Settings -and !$Update -and !$CheckUpdates) {
    $items|Where-Object Type -in 'Button','TabItem','RadioButton','Hyperlink' |Select-Object -First 40|ForEach-Object {"$($_.Type) | $($_.Name) | $($_.Id)"}
}
if ($Settings) {
    $items=@(Wait-GHubPage general)
    Confirm-GHub
    $light=@($items|Where-Object {$_.State -ne '-' -and $_.Name -in 'Управление игровой подсветкой','Разрешить играм и приложениям управлять подсветкой','Управление игровой подсветкой Разрешить играм и приложениям управлять подсветкой','Game lighting control','Allow games & applications to control illumination','Allow games and applications to control illumination'})
    if ($light.Count -ne 1) {throw 'Не найден однозначный переключатель игровой подсветки. Откройте общие настройки.'}
    $toggle=$light[0].Node.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($toggle.Current.ToggleState -eq 'Off') {$toggle.Toggle();Start-Sleep -Seconds 2
        $items=@(Wait-GHubPage general)}
    "Lighting: $($toggle.Current.ToggleState)"
    if ($toggle.Current.ToggleState -ne 'On') {throw 'Изменение не подтверждено.'}
    $profile=@($items|Where-Object {$_.Type -eq 'ComboBox' -and $_.Name -in 'Постоянный профиль','Persistent profile'})
    if ($profile.Count -ne 1) {'Постоянный профиль не распознан. Проверьте, что выбран «Нет».';return}
    $box=$profile[0].Node
    $selection=$box.GetCurrentPattern([Windows.Automation.SelectionPattern]::Pattern)
    if ($selection.Current.GetSelection()[0].Current.Name -notin 'Нет','None','Отсутствует') {
        $popup=$box.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
        $popup.Expand()
        try {
            Start-Sleep -Seconds 2
            $none=@($box.FindAll([Windows.Automation.TreeScope]::Descendants,$any)|Where-Object {$_.Current.ControlType -eq [Windows.Automation.ControlType]::ListItem -and $_.Current.Name -in 'Нет','None','Отсутствует' -and $_.Current.ProcessId -eq $ownerId})
            if ($none.Count -ne 1) {throw 'Не найден вариант «Нет».'}
            $none[0].GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
            Start-Sleep -Seconds 2
        } finally {if ($popup.Current.ExpandCollapseState -eq 'Expanded') {$popup.Collapse()}}
    }
    "Profile: $($selection.Current.GetSelection()[0].Current.Name)"
}
if (!$Update) {return}
$sent=''
$limit=[datetime]::UtcNow.AddMinutes(5)
while ([datetime]::UtcNow -lt $limit) {
    $version=Get-GHubBuild
    if ($version -and $before -and $version -gt $before) {"Version changed: $before -> $version";return}
    if ($sent -eq 'install' -or !(Get-Process -Id $ownerId -ErrorAction SilentlyContinue)) {Start-Sleep -Seconds 2;continue}
    $items=@(Get-Controls)
    $buttons=@($items|Where-Object {$_.Type -eq 'Button' -and $_.State -eq '-' -and $_.Node.Current.IsEnabled})
    $labels=@($items|Where-Object {$_.Type -in 'Text','Header'}|ForEach-Object {$_.Name})
    $actions=@()
    if ($labels -contains 'Последнее обновление доступно для загрузки!' -and $buttons.Name -contains 'Позже') {
        $actions+=@($buttons|Where-Object Name -eq 'Загрузить')
    }
    if ($labels -contains 'Доступна новая версия G HUB.' -and $buttons.Name -contains 'Установить позже') {
        $actions+=@($buttons|Where-Object Name -eq 'Установить сейчас')
    }
    if ($labels -match '^(Текущая версия программного обеспечения|Current software version)') {
        $actions+=@($buttons|Where-Object {$_.Name -in 'Загрузить обновление','Установить обновление','Download update','Install update'})
    }
    if ($actions.Count -gt 1) {throw 'Несколько возможных действий. Нажатий не будет.'}
    if (!$actions.Count -and !$sent -and [datetime]::UtcNow -gt $limit.AddMinutes(-5).AddSeconds(15)) {throw 'Откройте баннер обновления G HUB или «Настройки → Обновления».'}
    if ($actions.Count -eq 1) {
        $action=$actions[0]
        $next=if ($action.Name -match '^(Установить|Install)') {'install'} else {'download'}
        if ($next -ne $sent) {
            Confirm-GHub
            if (($action.Node.Current.Name -replace '\s+',' ').Trim() -ne $action.Name) {throw 'Кнопка изменилась.'}
            $sent=$next
            "Invoke: $($action.Name)"
            $action.Node.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        }
    }
    Start-Sleep -Seconds 2
}
'Смена версии не подтверждена. Проверьте G HUB.'
