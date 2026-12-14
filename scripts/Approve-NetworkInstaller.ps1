# Stage a reviewed, self-contained MSI. Deploy the tested runtime approvals
# from the reference PC separately. This script does not execute the installer.
[CmdletBinding(SupportsShouldProcess=$true,ConfirmImpact='High')]
param(
    [Parameter(Mandatory)][ValidateSet('Zapret','Warp')][string]$Product,
    [Parameter(Mandatory)][string]$Msi,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference='Stop'
if([IO.Path]::GetExtension($Msi) -ine '.msi'){throw 'Expected MSI'}
$root=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'F5-DeviceOps-Service'
if(-not (Test-Path -LiteralPath $root -PathType Container)){throw 'Install F5 Service first'}
$dir=Join-Path $root 'network-profiles'
if($PSCmdlet.ShouldProcess($Product,'Approve signed station installer')){
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    foreach($path in @($root,$dir)){
        if((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Reparse path rejected'}
    }
    $temp=Join-Path $dir ([Guid]::NewGuid().ToString('N')+'.msi')
    try{
        Copy-Item -LiteralPath $Msi -Destination $temp
        if((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ine $ExpectedSha256){throw 'SHA-256 mismatch'}
        $sig=Get-AuthenticodeSignature -LiteralPath $temp
        if($sig.Status -ne 'Valid' -or -not $sig.SignerCertificate){throw 'Missing or invalid signature'}
        $name=$sig.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
        if($Product -eq 'Warp' -and $name -notin @('Cloudflare, Inc.','Cloudflare Inc.','Cloudflare, Inc')){throw 'Unexpected WARP publisher'}
        Move-Item -LiteralPath $temp -Destination (Join-Path $dir ($Product.ToLowerInvariant()+'.msi')) -Force
        $machine=[Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine','Registry64')
        try{
            $key=$machine.CreateSubKey('SOFTWARE\F5\DeviceOps\NetworkProfiles\Apex')
            try{$key.SetValue(($Product+'MsiSha256'),$ExpectedSha256.ToUpperInvariant())}finally{$key.Dispose()}
        }finally{$machine.Dispose()}
    }finally{if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp -Force}}
}
