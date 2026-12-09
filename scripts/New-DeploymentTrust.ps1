#Requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidateSet('Ssh','Release')][string]$Kind,
    [Parameter(Mandatory)][string]$Directory
)
$ErrorActionPreference='Stop'
if (-not $IsWindows) { throw 'Запустите на доверенной машине Windows.' }
if (-not [IO.Path]::IsPathFullyQualified($Directory) -or $Directory.StartsWith('\\')) { throw 'Укажите абсолютный локальный путь.' }
$Directory=[IO.Path]::GetFullPath($Directory)
if(Test-Path -LiteralPath $Directory){throw 'Каталог уже существует. Ротация или перезапись ключей запрещена.'}
$parent=Split-Path -Parent $Directory
if(-not (Test-Path -LiteralPath $parent -PathType Container)){throw 'Родительский каталог должен существовать.'}
for($p=$parent;$p;$p=Split-Path -Parent $p){
    if((Get-Item -LiteralPath $p).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Ссылки в пути запрещены.'}
    if($p -eq (Split-Path -Parent $p)){break}
}
$repo=[IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$data=[IO.Path]::GetFullPath($(if($env:F5_DATA_DIR){$env:F5_DATA_DIR}else{Join-Path $env:LOCALAPPDATA 'F5-DeviceOps/server'}))
foreach($blocked in @($repo,$data)){
    if($Directory.Equals($blocked,[StringComparison]::OrdinalIgnoreCase) -or $Directory.StartsWith($blocked.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Закрытый ключ нельзя размещать в Git или каталоге данных/резервных копий F5.'}
}
# Create the directory with a protected ACL before writing any private key.
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
$acl=[Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true,$false)
$acl.SetOwner($sid)
foreach($who in @($sid,[Security.Principal.SecurityIdentifier]::new('S-1-5-18'))){
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($who,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
}
[IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($Directory),$acl)
if($Kind -eq 'Release'){
    $rsa=[Security.Cryptography.RSA]::Create(3072)
    try{
        [IO.File]::WriteAllText((Join-Path $Directory 'release.key'),$rsa.ToXmlString($true))
        [IO.File]::WriteAllText((Join-Path $Directory 'release.key.pub.xml'),$rsa.ToXmlString($false))
    }finally{$rsa.Dispose()}
    Write-Host 'Ключ выпуска создан. Закрытый release.key оставьте на отдельной доверенной машине подписания.'
    Write-Host ('На сервер передайте только: '+(Join-Path $Directory 'release.key.pub.xml'))
}else{
    $exe=Join-Path $env:SystemRoot 'System32/OpenSSH/ssh-keygen.exe'
    if(-not (Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Установите штатный OpenSSH Client.'}
    $identity=Join-Path $Directory 'id_ed25519'
    $start=[Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute=$false
    foreach($arg in @('-q','-t','ed25519','-N','','-C','F5-DeviceOps','-f',$identity)){$start.ArgumentList.Add($arg)}
    $process=[Diagnostics.Process]::Start($start)
    try{$process.WaitForExit();if($process.ExitCode -ne 0){throw 'Генерация SSH не подтверждена.'}}finally{$process.Dispose()}
    Write-Host ('F5_SSH_IDENTITY_FILE='+$identity)
    Write-Host 'Публичный id_ed25519.pub подставляется в политику. known_hosts заполняйте только проверенными ключами ПК.'
}
Write-Host 'Ничего не изменено в окружении, политике клуба или существующих доверенных ключах.'
