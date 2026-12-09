<#
.SYNOPSIS
Diagnoses F5 LAN connectivity with Fixnet/VPN enabled; optionally adds a temporary, explicit IPv4 host route.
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
    [System.Net.IPAddress]$RouteNextHop
)
$ErrorActionPreference='Stop'
if ($RouteInterfaceAlias -or $RouteNextHop) {
    if (!$VerifiedAddress -or !$RouteInterfaceAlias -or !$RouteNextHop) {
        throw 'Specify VerifiedAddress, RouteInterfaceAlias and RouteNextHop together.'
    }
    if ($VerifiedAddress.AddressFamily -ne 'InterNetwork' -or $RouteNextHop.AddressFamily -ne 'InterNetwork') {
        throw 'Temporary host routing supports IPv4 only.'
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
    if ($existing.Count -gt 0) {
        Write-Warning 'An explicit host route already exists. No route was changed.'
        $existing | Format-Table DestinationPrefix,InterfaceAlias,NextHop,RouteMetric
    } elseif ($PSCmdlet.ShouldProcess("$prefix via $RouteInterfaceAlias ($RouteNextHop)",'Add temporary host route until reboot')) {
        New-NetRoute -DestinationPrefix $prefix -InterfaceIndex $nic.InterfaceIndex -NextHop $RouteNextHop -RouteMetric 1 -PolicyStore ActiveStore | Out-Null
        Write-Host "Temporary route added. To remove it: Remove-NetRoute -DestinationPrefix '$prefix' -InterfaceIndex $($nic.InterfaceIndex) -NextHop '$RouteNextHop' -PolicyStore ActiveStore"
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
    if (!$byName.RemoteAddress -and $byIp.TcpTestSucceeded) {
        Write-Warning 'Hostname resolution failed, but the verified IP is reachable. Configure trusted local DNS or an approved NAS UNC IP. Keep the HTTPS hostname matching its certificate.'
    } elseif (!$byIp.TcpTestSucceeded) {
        Write-Warning 'The verified IP is not reachable on this port. Check Fixnet LAN exclusions, routing and the destination firewall. Do not expose SMB to the internet.'
    }
}
if (!$byName.TcpTestSucceeded) { exit 1 }
