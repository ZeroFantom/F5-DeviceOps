# Release engineering only. Keep the existing club RSA private key offline.
param(
    [Parameter(Mandatory)][string]$PrivateKeyFile,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}$')][string]$Version
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$root=Split-Path $PSScriptRoot -Parent
function Assert-NoLink([string]$path){
    $current=[IO.Path]::GetFullPath($path)
    while($current){
        $item=Get-Item -LiteralPath $current -Force
        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked input/output path'}
        $current=[IO.Path]::GetDirectoryName($current)
    }
}
$keyPath=[IO.Path]::GetFullPath($PrivateKeyFile)
if($keyPath.StartsWith(([IO.Path]::GetFullPath($root)+[IO.Path]::DirectorySeparatorChar),[StringComparison]::OrdinalIgnoreCase)){throw 'Keep private signing keys outside the repository'}
$destRoot=[IO.Path]::GetFullPath($OutputDirectory)
Assert-NoLink $destRoot
if(-not (Test-Path -LiteralPath $destRoot -PathType Container)){throw 'Output directory must already exist'}
$dest=Join-Path $destRoot $Version
if(Test-Path -LiteralPath $dest){throw 'Reference directory already exists; refusing overwrite'}
Assert-NoLink $keyPath
if((Get-Item -LiteralPath $keyPath).Length -gt 16384){throw 'Invalid key size'}
$exe=Join-Path $root 'out/updater/F5.Updater.exe'
$dll=Join-Path $root 'out/updater/F5.Updater.dll'
foreach($path in @($exe,$dll)){Assert-NoLink $path;if(-not (Test-Path -LiteralPath $path -PathType Leaf)){throw 'Missing build output'}}
$assembly=[Reflection.AssemblyName]::GetAssemblyName($dll)
if($assembly.Name -cne 'F5.Updater' -or $assembly.Version.ToString(3) -cne $Version){throw 'Updater version mismatch'}
$rsa=[Security.Cryptography.RSA]::Create()
$stage=Join-Path $destRoot ('.updater-reference-'+[guid]::NewGuid().ToString('N'))
try{
    $rsa.FromXmlString([IO.File]::ReadAllText($keyPath))
    if($rsa.KeySize -lt 3072 -or $rsa.KeySize -gt 4096){throw 'RSA key must be 3072-4096 bits'}
    $stream=[IO.File]::Open($exe,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    try{
        if($stream.Length -lt 64 -or $stream.Length -gt 268435456){throw 'Invalid executable size'}
        $reader=[IO.BinaryReader]::new($stream)
        if($reader.ReadUInt16() -ne 0x5a4d){throw 'Not a PE executable'}
        $stream.Position=0x3c
        $offset=$reader.ReadInt32()
        if($offset -lt 64 -or $offset -gt ($stream.Length-6)){throw 'Invalid PE offset'}
        $stream.Position=$offset
        if($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664){throw 'Not a Windows x64 executable'}
        $stream.Position=0
        $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
    }finally{$stream.Dispose()}
    $manifest=[ordered]@{schema=1;purpose='f5-updater-exe-reference';version=$Version;architecture='win-x64';sha256=$hash}
    $bytes=[Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $manifest -Compress))
    $sig=$rsa.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    if(-not $rsa.VerifyData($bytes,$sig,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){throw 'Signature readback failed'}
    $null=New-Item -ItemType Directory -Path $stage
    [IO.File]::WriteAllBytes((Join-Path $stage 'updater-reference.json'),$bytes)
    [IO.File]::WriteAllBytes((Join-Path $stage 'updater-reference.sig'),$sig)
    [IO.Directory]::Move($stage,$dest)
    Write-Host "Signed Updater reference ready: $dest"
}finally{
    $rsa.Dispose()
    if(Test-Path -LiteralPath $stage){Remove-Item -LiteralPath $stage -Recurse -Force}
}
