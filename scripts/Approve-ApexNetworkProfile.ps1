# Run locally as administrator AFTER validating the installed Zapret service on this PC.
# Does not install, edit or start the service; records the exact service configuration approved.
# The administrator must protect the entire installed Zapret directory and all referenced files from guest writes.
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess=$true,ConfirmImpact='High')]
param([Parameter(Mandatory=$true)][ValidateLength(1,100)][string]$Name)
$ErrorActionPreference='Stop'
if ($Name -match '[\x00-\x1f\x7f]') { throw 'Invalid profile name' }
$h=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
try {
    $s=$h.OpenSubKey('SYSTEM\CurrentControlSet\Services\zapret')
    if ($null -eq $s) { throw 'Install and test the official Zapret service first.' }
    try { $image=$s.GetValue('ImagePath',$null,[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) } finally { $s.Dispose() }
    if ([string]::IsNullOrWhiteSpace($image)) { throw 'Missing service configuration.' }
    $sha=[System.Security.Cryptography.SHA256]::Create()
    try { $digest=[BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($image))).Replace('-','') } finally { $sha.Dispose() }
    if ($PSCmdlet.ShouldProcess('Local HKLM / Apex approved profile','Approve current Zapret configuration after testing lobby and match')) {
        $p=$h.CreateSubKey('SOFTWARE\F5\DeviceOps\NetworkProfiles\Apex')
        try {
            $p.DeleteValue('ServiceImageSha256',$false)
            $p.SetValue('Name',$Name,[Microsoft.Win32.RegistryValueKind]::String)
            $p.SetValue('ServiceImageSha256',$digest,[Microsoft.Win32.RegistryValueKind]::String)
        } finally { $p.Dispose() }
        Write-Output "Approved: $Name"
    }
} finally { $h.Dispose() }
