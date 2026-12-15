# Run on a free pilot PC in an elevated PowerShell session. Does not launch installers or clients.
# Review the vendor package and backup strategy before allowing in-place reinstall.
[CmdletBinding(SupportsShouldProcess=$true, ConfirmImpact='High')]
param(
    [Parameter(Mandatory=$true)]
    [ValidateSet('steam','epic','riot','battlenet','tlauncher','ea-app','ubisoft','gog')][string]$Launcher,
    [Parameter(Mandatory=$true)][string]$ClientPath,
    [Parameter(Mandatory=$true)][string]$Package,
    [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedSha256,
    [string]$TargetPackageVersion,
    [string]$TargetClientVersion,
    [ValidateSet('Restart and Update','Update client','Update launcher','Перезапустить и обновить','Обновить клиент','Обновить лаунчер')][string]$UpdateButton,
    [switch]$AllowCli,
    [switch]$AllowFlaUI,
    [switch]$FetchFromNas,
    [switch]$AllowReinstall
)
$ErrorActionPreference='Stop'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if(-not ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'An elevated administrator session is required.'}
$products=@{
    'steam'=@{Name='Steam';Exe='steam.exe';Signers=@('Valve Corp.','Valve Corp','Valve Corporation');Cli=$true}
    'epic'=@{Name='Epic Games Launcher';Exe='EpicGamesLauncher.exe';Signers=@('Epic Games, Inc.','Epic Games Inc.');Cli=$true}
    'riot'=@{Name='Riot Client';Exe='RiotClientServices.exe';Signers=@('Riot Games, Inc.','Riot Games Inc.');Cli=$false}
    'battlenet'=@{Name='Battle.net';Exe='Battle.net.exe';Signers=@('Blizzard Entertainment, Inc.','Blizzard Entertainment');Cli=$true}
    'tlauncher'=@{Name='TLauncher';Exe='TLauncher.exe';Signers=@('TLauncher Inc.','TLauncher Inc');Cli=$false}
    'ea-app'=@{Name='EA app';Exe='EADesktop.exe';Signers=@('Electronic Arts Inc.','Electronic Arts Inc');Cli=$true}
    'ubisoft'=@{Name='Ubisoft Connect';Exe='UbisoftConnect.exe';Signers=@('Ubisoft Entertainment','Ubisoft Entertainment S.A.');Cli=$true}
    'gog'=@{Name='GOG GALAXY';Exe='GalaxyClient.exe';Signers=@('GOG sp. z o.o.','GOG Sp. z o.o.');Cli=$true}
}
$product=$products[$Launcher]
function Assert-Ordinary([string]$Path) {
    $full=[IO.Path]::GetFullPath($Path)
    if(-not [string]::Equals($full,$Path,[StringComparison]::OrdinalIgnoreCase)){throw 'Use an absolute canonical path.'}
    $item=Get-Item -LiteralPath $full -Force
    while($null -ne $item){
        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Reparse points are not allowed.'}
        $parent=[IO.Path]::GetDirectoryName($item.FullName)
        if(-not $parent -or $parent -eq $item.FullName){break}
        $item=Get-Item -LiteralPath $parent -Force
    }
}
function Assert-Publisher([string]$Path){
    $sig=Get-AuthenticodeSignature -LiteralPath $Path
    if($sig.Status -ne 'Valid' -or -not $sig.SignerCertificate){throw 'Authenticode is not valid.'}
    $name=$sig.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)
    if($product.Signers -notcontains $name){throw 'Unexpected signer. Review the vendor certificate before changing the allowlist.'}
}
if($ClientPath -notmatch '^[CD]:\\' -or $ClientPath.Length -gt 260 -or $ClientPath.Substring(3) -match '[:/]' -or
   [IO.Path]::GetFileName($ClientPath) -ine $product.Exe -or
   [IO.DriveInfo]::new($ClientPath.Substring(0,3)).DriveType -ne [IO.DriveType]::Fixed){
    throw 'Select the installed launcher executable on a fixed C: or D: volume.'
}
if(-not ($AllowCli -or $AllowFlaUI -or $AllowReinstall)){throw 'Enable at least one approved method.'}
if($AllowCli -and (-not $product.Cli -or $TargetPackageVersion -notmatch '^[A-Za-z0-9_.+\-]{1,64}$')){throw 'WinGet requires a known package ID and reviewed target package version.'}
if($AllowFlaUI -and -not $UpdateButton){throw 'Specify a verified client-specific button; generic Update and login buttons are not allowed.'}
if($TargetClientVersion -and ($TargetClientVersion.Length -gt 128 -or $TargetClientVersion -match '[\x00-\x1f]')){throw 'Invalid target client version.'}
Assert-Ordinary $ClientPath
Assert-Ordinary $Package
Assert-Publisher $ClientPath
Assert-Publisher $Package
if((Get-Item -LiteralPath $Package).Length -gt 2GB){throw 'Package exceeds limit.'}
$type=[IO.Path]::GetExtension($Package).TrimStart('.').ToLowerInvariant()
if($type -notin @('exe','msi')){throw 'Only approved EXE/MSI packages are supported.'}
$sha=(Get-FileHash -LiteralPath $Package -Algorithm SHA256).Hash
if($sha -ine $ExpectedSha256){throw 'Package hash does not match approval.'}
$root=Join-Path $env:ProgramFiles 'F5-DeviceOps-Service'
if(-not (Test-Path -LiteralPath $root -PathType Container)){throw 'Install F5 Service first.'}
Assert-Ordinary $root
$profiles=Join-Path $root 'launcher-profiles'
$packages=Join-Path $profiles 'packages'
if($PSCmdlet.ShouldProcess("$Launcher on this PC",'Stage verified local package and approve launcher workflow profile')){
    New-Item -ItemType Directory -Path $profiles,$packages -Force | Out-Null
    Assert-Ordinary $profiles
    Assert-Ordinary $packages
    $dest=Join-Path $packages ($sha+'.'+$type)
    if($FetchFromNas){ Write-Verbose "NAS package $sha must be published before use" }
    elseif(Test-Path -LiteralPath $dest){
        Assert-Ordinary $dest
        if((Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash -ine $sha){throw 'Existing package hash mismatch.'}
    }else{
        $temp=Join-Path $packages ([Guid]::NewGuid().ToString('N')+'.part')
        try {
            Copy-Item -LiteralPath $Package -Destination $temp
            if((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ine $sha){throw 'Copy hash mismatch.'}
            [IO.File]::Move($temp,$dest)
        }finally{if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp -Force}}
    }
    $profile=[ordered]@{
        Key=$Launcher; ClientPath=$ClientPath; PackageSha256=$sha; PackageBytes=(Get-Item -LiteralPath $Package).Length
        TargetVersion=if($TargetPackageVersion){$TargetPackageVersion}else{$null}
        TargetClientVersion=if($TargetClientVersion){$TargetClientVersion}else{$null}
        WindowTitle=if($AllowFlaUI){$product.Name}else{$null}
        UpdateButton=if($AllowFlaUI){$UpdateButton}else{$null}
        AllowCli=[bool]$AllowCli; AllowUi=[bool]$AllowFlaUI; AllowReinstall=[bool]$AllowReinstall; PackageType=$type
    }
    $file=Join-Path $profiles ($Launcher+'.json')
    $temp=Join-Path $profiles ([Guid]::NewGuid().ToString('N')+'.tmp')
    try{
        [IO.File]::WriteAllText($temp,($profile|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
        if(Test-Path -LiteralPath $file){Assert-Ordinary $file;[IO.File]::Replace($temp,$file,$null)}
        else{[IO.File]::Move($temp,$file)}
    }finally{if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp -Force}}
    Write-Output "Approved profile: $Launcher. No installation was executed."
}
