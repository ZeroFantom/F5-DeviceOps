# Contract test of the embedded PowerShell with simulated NetAdapter/NetQos cmdlets.
$ErrorActionPreference='Stop'
$source=Get-Content (Join-Path $PSScriptRoot '../src/F5.Service/Networking/StationNetworkControl.cs') -Raw
$body=[regex]::Match($source,'(?s)const string Script="""(.*?)"""').Groups[1].Value
if (!$body) { throw 'Embedded script missing' }
$operation=[scriptblock]::Create($body)
$script:nic=[pscustomobject]@{Name='Ethernet';InterfaceDescription='LAN';InterfaceGuid=[guid]::NewGuid();HardwareInterface=$true;ifType=6;Status='Up'}
$script:tun=[pscustomobject]@{Name='fixnet-tun';InterfaceDescription='Tunnel';InterfaceGuid=[guid]::NewGuid();HardwareInterface=$false;ifType=6;Status='Up'}
$script:property=[pscustomobject]@{RegistryKeyword='*SpeedDuplex';RegistryValue=@('0');ValidRegistryValues=@('0','1','2','3','4','6')}
$script:rule=$null
$script:effective=$true
$script:adapterUnavailableReads=0
$script:badNic=[pscustomobject]@{Name='Bad driver';InterfaceGuid='invalid';Status='Up'}
function Get-NetAdapter { $script:nic; $script:badNic; $script:tun }
function Get-NetAdapterAdvancedProperty($Name,$RegistryKeyword,[switch]$AllProperties) {
    if($Name -ne 'Ethernet') {throw 'Wrong target'}
    if($script:adapterUnavailableReads -gt 0){$script:adapterUnavailableReads--;throw 'Adapter restarting'}
    $script:property
}
function Set-NetAdapterAdvancedProperty($Name,$RegistryKeyword,$RegistryValue,[switch]$Confirm) {
    if($Name -ne 'Ethernet' -or $RegistryKeyword -ne '*SpeedDuplex') {throw 'Wrong target'}
    $script:property.RegistryValue=@($RegistryValue)
    $script:adapterUnavailableReads=2
}
function Start-Sleep($Seconds) {}
function Disable-NetAdapter([switch]$Confirm) { process { $_.Status='Disabled' } }
function Enable-NetAdapter([switch]$Confirm) { process { $_.Status='Up' } }
function Restart-NetAdapter([switch]$Confirm) { process { $_.Status='Up' } }
function Get-NetQosPolicy($PolicyStore) { if($PolicyStore -ne 'ActiveStore' -or $script:effective){ $script:rule } }
function New-NetQosPolicy($Name,$PolicyStore,[switch]$Default,$ThrottleRateActionBitsPerSecond){
    $script:rule=[pscustomobject]@{Name=$Name;ThrottleRateAction=$ThrottleRateActionBitsPerSecond}
}
function Set-NetQosPolicy($Name,$PolicyStore,$ThrottleRateActionBitsPerSecond,[switch]$Confirm){$script:rule.ThrottleRateAction=$ThrottleRateActionBitsPerSecond}
function Remove-NetQosPolicy($Name,$PolicyStore,[switch]$Confirm){$script:rule=$null}
function Run-TestAction($Action,$Rate=0) {
    $env:F5_ACTION=$Action
    $env:F5_MBPS=$Rate
    & $operation
}
$env:F5_ADAPTER=$nic.InterfaceGuid
$env:F5_PREVIOUS=$null
$inventory=(Run-TestAction read | ConvertFrom-Json).adapters
if($inventory.Count -ne 2 -or $inventory[0].linkMbps -ne 0 -or ($inventory[0].linkOptions -join ',') -ne '0,10,100,1000' -or $inventory[1].linkOptions) { throw 'Unexpected inventory' }
# Windows PowerShell on I226-V reports InterfaceType and no ifType alias.
$nic.PSObject.Properties.Remove('ifType')
Add-Member -InputObject $nic -MemberType NoteProperty -Name InterfaceType -Value 6
$property.ValidRegistryValues += '2500'
$inventory=(Run-TestAction read | ConvertFrom-Json).adapters
if(($inventory[0].linkOptions -join ',') -ne '0,10,100,1000') {throw 'Missing Ethernet modes on Windows'}
$nic.InterfaceType=71
if((Run-TestAction read | ConvertFrom-Json).adapters[0].linkOptions){throw 'Wi-Fi offered Ethernet modes'}
$nic.InterfaceType=6
Run-TestAction link 100
if($property.RegistryValue[0] -ne '4'){throw 'Wrong link speed'}
try {Run-TestAction link 400;throw 'Accepted invalid rate'} catch {if($_.Exception.Message -ne 'Unsupported link mode'){throw}}
Run-TestAction link 0
Run-TestAction disable
if($nic.Status -ne 'Disabled' -or $tun.Status -ne 'Up'){throw 'Wrong state'}
Run-TestAction enable
Run-TestAction restart
Run-TestAction limit 40
Run-TestAction limit 80
if($rule.ThrottleRateAction -ne 80000000){throw 'Wrong rate'}
Run-TestAction limit 0
if($rule){throw 'Rule not removed'}
# The persisted rule may not be effective (e.g. policy conflict). A saved rule is not success.
$script:effective=$false
$failed=$false
try { Run-TestAction limit 100 } catch { $failed=$true }
if(!$failed){throw 'Persisted but inactive QoS reported success'}
if($rule.ThrottleRateAction -ne 100000000){throw 'Test did not simulate persisted rule'}
$script:effective=$true
Run-TestAction limit 100
Run-TestAction limit 0
'PASS: simulated Ethernet, adapter control and effective QoS verification'
