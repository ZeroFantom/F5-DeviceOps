# Offline release engineering. Never copy the private key to the distribution server.
param([Parameter(Mandatory)][string]$PrivateKeyFile,[Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression
$root=Split-Path $PSScriptRoot -Parent
$version=([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
function NoLink([string]$path){
    $p=[IO.Path]::GetFullPath($path)
    while($p){if((Get-Item -LiteralPath $p -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked input/output path'};$p=[IO.Path]::GetDirectoryName($p)}
}
$key=[IO.Path]::GetFullPath($PrivateKeyFile);$destRoot=[IO.Path]::GetFullPath($OutputDirectory)
NoLink $key;NoLink $destRoot
if($key.StartsWith(([IO.Path]::GetFullPath($root)+[IO.Path]::DirectorySeparatorChar),[StringComparison]::OrdinalIgnoreCase)){throw 'Keep signing key outside repository'}
if((Get-Item -LiteralPath $key).Length -gt 16384){throw 'Invalid key size'}
$dest=Join-Path $destRoot $version
if(Test-Path -LiteralPath $dest){throw 'Transition directory already exists'}
$stage=Join-Path $destRoot ('.transition-'+[guid]::NewGuid().ToString('N'))
$rsa=[Security.Cryptography.RSA]::Create()
$tree=[Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
try{
    $rsa.FromXmlString([IO.File]::ReadAllText($key))
    if($rsa.KeySize -lt 3072 -or $rsa.KeySize -gt 4096){throw 'RSA key must be 3072-4096 bits'}
    $null=New-Item -ItemType Directory -Path $stage
    $archive=Join-Path $stage 'transition.zip'
    $f=[IO.File]::Open($archive,'CreateNew','ReadWrite','None')
    try{
        $zip=[IO.Compression.ZipArchive]::new($f,[IO.Compression.ZipArchiveMode]::Create,$true)
        try{
            [long]$total=0;[int]$count=0
            foreach($part in @('agent','updater')){
                $base=Join-Path $root "out/$part";NoLink $base
                $name=if($part -eq 'agent'){'F5.Agent'}else{'F5.Updater'}
                foreach($dll in @("$name.dll",'F5.Shared.dll')){
                    $path=Join-Path $base $dll;NoLink $path
                    if([Reflection.AssemblyName]::GetAssemblyName($path).Version.ToString(3) -cne $version){throw 'Assembly version mismatch'}
                }
                $files=[Collections.Generic.List[string]]::new()
                $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($base)
                while($pending.Count){$dir=$pending.Pop();foreach($item in Get-ChildItem -LiteralPath $dir -Force){
                    if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Linked component file'}
                    if($item.PSIsContainer){$pending.Push($item.FullName)}else{$files.Add($item.FullName)}
                }}
                $files.Sort([StringComparer]::Ordinal)
                foreach($path in $files){
                    $relative=[IO.Path]::GetRelativePath($base,$path).Replace('\','/')
                    $stream=[IO.File]::Open($path,'Open','Read','Read')
                    try{
                        $total+=$stream.Length;$count++
                        if($total -gt 2147483648 -or $count -gt 30000){throw 'Transition kit too large'}
                        $entry=$zip.CreateEntry("$part/$relative",[IO.Compression.CompressionLevel]::Fastest);$entry.ExternalAttributes=0
                        $output=$entry.Open()
                        try{$stream.CopyTo($output)}finally{$output.Dispose()}
                        if($part -eq 'updater'){
                            $tree.AppendData([Text.Encoding]::UTF8.GetBytes($relative+[char]0))
                            $stream.Position=0;$tree.AppendData([Security.Cryptography.SHA256]::HashData($stream))
                        }
                    }finally{$stream.Dispose()}
                }
            }
        }finally{$zip.Dispose()}
    }finally{$f.Dispose()}
    $size=(Get-Item -LiteralPath $archive).Length
    if($size -lt 1 -or $size -gt 1073741824){throw 'Transition archive too large'}
    $manifest=[ordered]@{schema=1;purpose='f5-updater-transition';version=$version;architecture='win-x64';size=$size;sha256=(Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash;updaterHash=[Convert]::ToHexString($tree.GetHashAndReset())}
    $bytes=[Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $manifest -Compress))
    $sig=$rsa.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    if(-not $rsa.VerifyData($bytes,$sig,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){throw 'Signature readback failed'}
    [IO.File]::WriteAllBytes((Join-Path $stage 'transition.json'),$bytes)
    [IO.File]::WriteAllBytes((Join-Path $stage 'transition.sig'),$sig)
    [IO.Directory]::Move($stage,$dest)
    Write-Host "Signed transition kit: $dest"
}finally{
    $tree.Dispose();$rsa.Dispose()
    if(Test-Path -LiteralPath $stage){Remove-Item -LiteralPath $stage -Recurse -Force}
}
