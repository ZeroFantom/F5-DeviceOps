<#
.SYNOPSIS
Diagnoses F5 LAN connectivity with Fixnet/VPN enabled; optionally pins a verified private IPv4 destination to a physical LAN interface.
.DESCRIPTION
Run on the F5 server with the NAS hostname and port 445, or on an agent with the F5 HTTPS hostname and port.
No credentials, DNS settings, default routes or firewall rules are changed.
#>
[CmdletBinding(SupportsShouldProcess=$true)]
param(
    [Parameter(Mandatory=$true)][string]$TargetHost,
    [ValidateRange(1,65535)][int]$Port=445,
    [System.Net.IPAddress]$VerifiedAddress,
    [string]$RouteInterfaceAlias,
    [System.Net.IPAddress]$RouteNextHop,
    [switch]$ApplyLanRoute,
    [switch]$PersistRoute
)
$ErrorActionPreference='Stop'
function Test-SameSubnet([System.Net.IPAddress]$a,[System.Net.IPAddress]$b,[int]$length) {
    $aa=$a.GetAddressBytes(); $bb=$b.GetAddressBytes()
    if ($aa.Length -ne 4 -or $bb.Length -ne 4 -or $length -lt 1 -or $length -gt 32) { return $false }
    for ($i=0; $i -lt 4; $i++) {
        $bits=[Math]::Min(8,[Math]::Max(0,$length-8*$i))
        if ($bits -gt 0 -and (($aa[$i] -shr (8-$bits)) -ne ($bb[$i] -shr (8-$bits)))) { return $false }
    }
    return $true
}
if ($PersistRoute -and !$ApplyLanRoute) { throw 'PersistRoute requires ApplyLanRoute.' }
if ($ApplyLanRoute) {
    if (!$VerifiedAddress -or $VerifiedAddress.AddressFamily -ne 'InterNetwork') { throw 'Specify a verified private IPv4 destination.' }
    $physical=@(Get-NetAdapter -Physical | Where-Object Status -eq 'Up')
    if (!$RouteInterfaceAlias -and !$RouteNextHop) {
        $candidates=@(foreach ($adapter in $physical) {
            $addresses=@(Get-NetIPAddress -InterfaceIndex $adapter.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object AddressState -eq 'Preferred')
            if (@($addresses | Where-Object { Test-SameSubnet ([System.Net.IPAddress]$_.IPAddress) $VerifiedAddress $_.PrefixLength }).Count -gt 0) { $adapter }
        })
        if ($candidates.Count -ne 1) { throw 'Cannot identify a unique on-link physical LAN adapter. Specify the verified physical adapter and next hop explicitly.' }
        $RouteInterfaceAlias=$candidates[0].Name
        $RouteNextHop=[System.Net.IPAddress]'0.0.0.0'
    }
    if (@($physical | Where-Object Name -eq $RouteInterfaceAlias).Count -ne 1) { throw 'Choose a connected physical LAN adapter, not a tunnel.' }
} elseif ($RouteInterfaceAlias -or $RouteNextHop) { throw 'Route options require ApplyLanRoute.' }
if ($ApplyLanRoute) {
    if (!$VerifiedAddress -or !$RouteInterfaceAlias -or !$RouteNextHop) {
        throw 'Specify VerifiedAddress, RouteInterfaceAlias and RouteNextHop together.'
    }
    if ($VerifiedAddress.AddressFamily -ne 'InterNetwork' -or $RouteNextHop.AddressFamily -ne 'InterNetwork') {
        throw 'LAN host routing supports IPv4 only.'
    }
    $bytes=$VerifiedAddress.GetAddressBytes()
    if (!($bytes[0] -eq 10 -or ($bytes[0] -eq 172 -and $bytes[1] -ge 16 -and $bytes[1] -le 31) -or ($bytes[0] -eq 192 -and $bytes[1] -eq 168))) {
        throw 'Route changes are restricted to explicitly verified private IPv4 addresses.'
    }
    $nic=Get-NetIPInterface -AddressFamily IPv4 -InterfaceAlias $RouteInterfaceAlias
    if (@($nic).Count -ne 1 -or $nic.ConnectionState -ne 'Connected') {
        throw 'Select exactly one connected IPv4 interface.'
    }
    $prefix="$VerifiedAddress/32"
    $existing=@(Get-NetRoute -AddressFamily IPv4 -DestinationPrefix $prefix -PolicyStore ActiveStore -ErrorAction SilentlyContinue)
    $persistent=@(Get-NetRoute -AddressFamily IPv4 -DestinationPrefix $prefix -PolicyStore PersistentStore -ErrorAction SilentlyContinue)
    $conflicts=@(($existing+$persistent) | Where-Object { $_.InterfaceIndex -ne $nic.InterfaceIndex -or $_.NextHop -ne $RouteNextHop.IPAddressToString })
    if ($conflicts.Count -gt 0) { $conflicts | Format-Table DestinationPrefix,InterfaceAlias,NextHop; throw 'Conflicting host route exists; review it manually. No route was changed.' }
    if ($existing.Count -gt 0) {
        if ($PersistRoute -and $persistent.Count -eq 0) { throw 'An active-only LAN route already exists. Remove that exact route before creating a persistent route.' }
        Write-Host 'The matching LAN host route already exists. No route was changed.'
        $existing | Format-Table DestinationPrefix,InterfaceAlias,NextHop,RouteMetric
     } elseif ($persistent.Count -gt 0) {
        throw 'A persistent route exists but is not active. Review the adapter configuration.'
    } elseif ($PSCmdlet.ShouldProcess("$prefix via $RouteInterfaceAlias ($RouteNextHop)",'Add LAN host route')) {
        $routeArgs=@{DestinationPrefix=$prefix;InterfaceIndex=$nic.InterfaceIndex;NextHop=$RouteNextHop.IPAddressToString;RouteMetric=1}
        if (!$PersistRoute) { $routeArgs.PolicyStore='ActiveStore' }
        New-NetRoute @routeArgs | Out-Null
        Write-Host "LAN route added. Persistent: $PersistRoute. To remove it: Remove-NetRoute -DestinationPrefix '$prefix' -InterfaceIndex $($nic.InterfaceIndex) -NextHop '$RouteNextHop'"
    }
}
Get-NetIPInterface -AddressFamily IPv4 | Sort-Object InterfaceMetric | Format-Table InterfaceAlias,InterfaceIndex,ConnectionState,InterfaceMetric
Get-DnsClientServerAddress -AddressFamily IPv4 | Format-Table InterfaceAlias,ServerAddresses
Write-Host "Checking configured hostname: $TargetHost port $Port"
$byName=Test-NetConnection -ComputerName $TargetHost -Port $Port -WarningAction SilentlyContinue
$byName | Format-List ComputerName,RemoteAddress,RemotePort,InterfaceAlias,SourceAddress,TcpTestSucceeded
if ($VerifiedAddress) {
    Write-Host "Checking explicitly verified IP: $VerifiedAddress"
    $byIp=Test-NetConnection -ComputerName $VerifiedAddress.IPAddressToString -Port $Port -WarningAction SilentlyContinue
    $byIp | Format-List ComputerName,RemoteAddress,RemotePort,InterfaceAlias,SourceAddress,TcpTestSucceeded
    Find-NetRoute -RemoteIPAddress $VerifiedAddress.IPAddressToString | Format-List
    if ($ApplyLanRoute -and !$WhatIfPreference -and (!$byIp.TcpTestSucceeded -or $byIp.InterfaceAlias -ne $RouteInterfaceAlias)) { throw 'The verified destination is not reachable over the selected physical LAN interface. Check VPN LAN policy or firewall.' }
    if (!$byName.RemoteAddress -and $byIp.TcpTestSucceeded) {
        Write-Warning 'Hostname resolution failed, but the verified IP is reachable. Configure trusted local DNS or an approved NAS UNC IP. Keep the HTTPS hostname matching its certificate.'
    } elseif (!$byIp.TcpTestSucceeded) {
        Write-Warning 'The verified IP is not reachable on this port. Check Fixnet LAN exclusions, routing and the destination firewall. Do not expose SMB to the internet.'
    }
}
if (!$byName.TcpTestSucceeded -and !($Port -eq 445 -and $VerifiedAddress -and $byIp.TcpTestSucceeded)) { exit 1 }
