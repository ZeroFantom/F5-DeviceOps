# Locally approve an already installed, registered and tested tunnel-mode WARP client.
# Does not change network mode, connect, install or accept service terms.
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess=$true,ConfirmImpact='High')]
param()
$ErrorActionPreference='Stop'
$exe=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Cloudflare\Cloudflare WARP\warp-cli.exe'
if(-not (Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Install and test Cloudflare WARP first.'}
for($p=$exe;$p;$p=[IO.Path]::GetDirectoryName($p)){
    if((Get-Item -LiteralPath $p).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Reparse path rejected'}
}
$settings=@(& $exe settings 2>$null)
if($LASTEXITCODE -ne 0 -or ($settings -join [Environment]::NewLine).Length -gt 65536){throw 'WARP settings could not be verified.'}
# Count every Mode field before checking its value, including unrecognized modes.
$modes=@($settings | Where-Object {$_ -match '^[ \t]*(?:\([^\r\n)]*\)[ \t]*)?Mode[ \t]*:'})
if($modes.Count -eq 0){throw 'WARP did not report a Mode field.'}
if($modes.Count -ne 1){throw 'WARP reported multiple Mode fields. Approval stopped.'}
if($modes[0] -notmatch '^[ \t]*(?:\([^\r\n)]{1,80}\)[ \t]*)?Mode:[ \t]*(Warp|WarpWithDnsOverHttps|TunnelOnly)[ \t]*$'){
    throw 'Tunnel mode could not be verified. Check the Cloudflare WARP client.'
}
$hash=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
if($PSCmdlet.ShouldProcess('Local HKLM / Apex WARP fallback','Approve current executable after testing Apex, club network and accepting terms manually')){
    $h=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
    try{
        $key=$h.CreateSubKey('SOFTWARE\F5\DeviceOps\NetworkProfiles\Apex')
        try{$key.SetValue('WarpFallbackSha256',$hash,[Microsoft.Win32.RegistryValueKind]::String)}finally{$key.Dispose()}
    }finally{$h.Dispose()}
    Write-Output 'Approved WARP fallback. A client update requires renewed approval.'
}
