# Run once for a reviewed product on the reference Windows PC.
# Destination is the server operator's network-profiles directory. No station tokens are needed.
[CmdletBinding(SupportsShouldProcess=$true)]
param(
    [Parameter(Mandatory)][ValidateSet('zapret','warp')][string]$Product,
    [Parameter(Mandatory)][string]$Msi,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference='Stop'
$Product=$Product.ToLowerInvariant()
if([IO.Path]::GetExtension($Msi) -ine '.msi'){throw 'Expected a self-contained MSI'}
$machine=[Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine','Registry64')
try{
    $key=$machine.OpenSubKey('SOFTWARE\F5\DeviceOps\NetworkProfiles\Apex')
    if(-not $key){throw 'Approve the reference profile first'}
    try{
        if($Product -eq 'warp'){
            $name='Cloudflare WARP'
            $runtime=$key.GetValue('WarpFallbackSha256')
        }else{
            $name=$key.GetValue('Name')
            $runtime=$key.GetValue('ServiceImageSha256')
        }
    }finally{$key.Dispose()}
}finally{$machine.Dispose()}
if(-not $name -or $runtime -notmatch '^[0-9A-Fa-f]{64}$'){throw 'Missing reference approval'}
if(-not $PSCmdlet.ShouldProcess($Destination,"Publish $Product to the club")){return}
$null=New-Item -ItemType Directory -Force -Path $Destination
$temp=Join-Path $Destination ([Guid]::NewGuid().ToString('N')+'.msi')
try{
    Copy-Item -LiteralPath $Msi -Destination $temp
    $bytes=(Get-Item -LiteralPath $temp).Length
    if($bytes -le 0 -or $bytes -gt 512MB){throw 'Package size rejected'}
    $sha=(Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash
    if($sha -ine $ExpectedSha256){throw 'SHA-256 mismatch'}
    $sig=Get-AuthenticodeSignature -LiteralPath $temp
    if($sig.Status -ne 'Valid' -or -not $sig.SignerCertificate){throw 'Invalid installer signature'}
    $publisher=$sig.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
    if($Product -eq 'warp' -and $publisher -notin @('Cloudflare, Inc.','Cloudflare Inc.','Cloudflare, Inc')){throw 'Wrong WARP signer'}
    $hash=[Security.Cryptography.SHA256]::Create()
    try{$signer=[BitConverter]::ToString($hash.ComputeHash($sig.SignerCertificate.RawData)).Replace('-','')}finally{$hash.Dispose()}
    $record=@{Product=$Product;Name=$name;Sha256=$sha;RuntimeSha256=$runtime;Signer=$signer;Bytes=$bytes}
    [IO.File]::WriteAllText($temp+'.json',($record|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $temp -Destination (Join-Path $Destination ($Product+'.msi')) -Force
    Move-Item -LiteralPath ($temp+'.json') -Destination (Join-Path $Destination ($Product+'.json')) -Force
}finally{
    foreach($path in @($temp,($temp+'.json'))){if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path -Force}}
}
