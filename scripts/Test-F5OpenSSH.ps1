# Standalone Windows 11 x64 compatibility test. No installation or network listener.
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$folder=Join-Path ([IO.Path]::GetTempPath()) ('f5-openssh-test-'+[guid]::NewGuid().ToString('N'))
$stage='Windows'
try{
    if($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitProcess -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64'){
        throw 'Use Windows PowerShell x64 on Windows x64.'
    }
    "Windows build: $([Environment]::OSVersion.Version) | PowerShell $($PSVersionTable.PSVersion)"
    foreach($cmd in 'Get-CimInstance','Invoke-CimMethod','New-Service','Set-Service','Get-AuthenticodeSignature','Get-FileHash'){
        if(-not (Get-Command $cmd -ErrorAction SilentlyContinue)){throw "Missing command: $cmd"}
    }
    $current=Get-CimInstance Win32_Service -Filter "Name='sshd'"
    if($current){"Existing sshd: $($current.State), $($current.StartMode)"}else{'Existing sshd: not installed'}
    $stage='GitHub download'
    $null=New-Item -ItemType Directory -Path $folder
    $archive=Join-Path $folder 'OpenSSH-Win64.zip'
    [Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/PowerShell/Win32-OpenSSH/releases/download/10.4.0.0p1-Preview/OpenSSH-Win64.zip' -OutFile $archive -TimeoutSec 120
    $stage='SHA-256'
    if((Get-Item -LiteralPath $archive).Length -ne 6021393 -or
       (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ine 'b67ff8becd203502190ec42ac7787c24c2cd3325ed7700485fe7a1c83d2a7957'){throw 'Unexpected OpenSSH ZIP'}
    'PASS: Microsoft Win32-OpenSSH 10.4 ZIP digest'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip=[IO.Compression.ZipFile]::OpenRead($archive)
    try{
        foreach($file in 'sshd.exe','sshd-auth.exe','sshd-session.exe','ssh-shellhost.exe','ssh-keygen.exe','ssh.exe','scp.exe','sftp.exe','sftp-server.exe','libcrypto.dll'){
            $stage="Microsoft signature ($file)"
            $out=Join-Path $folder $file
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('OpenSSH-Win64/'+$file),$out,$false)
            $sig=Get-AuthenticodeSignature -LiteralPath $out
            if($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)'){throw "Signature not confirmed: $($sig.Status)"}
        }
    }finally{$zip.Dispose()}
    'PASS: Microsoft signatures'
    foreach($file in 'ssh.exe','sshd.exe'){
        $stage="Launch $file -V"
        $path=Join-Path $folder $file
        $v=[Diagnostics.FileVersionInfo]::GetVersionInfo($path)
        if([version]::new($v.FileMajorPart,$v.FileMinorPart,$v.FileBuildPart,$v.FilePrivatePart) -ne [version]'10.4.0.0'){throw 'Unexpected version'}
        $info=[Diagnostics.ProcessStartInfo]::new($path,'-V')
        $info.WorkingDirectory=$folder
        $info.UseShellExecute=$false
        $info.RedirectStandardOutput=$true
        $info.RedirectStandardError=$true
        $proc=[Diagnostics.Process]::Start($info)
        try{
            if(-not $proc.WaitForExit(10000)){$proc.Kill();throw 'Version check timed out'}
            $msg=($proc.StandardOutput.ReadToEnd()+$proc.StandardError.ReadToEnd()).Trim()
            if($proc.ExitCode -ne 0 -or $msg -notmatch 'OpenSSH[_a-zA-Z]*10\.4'){throw "Could not confirm version. Exit code $($proc.ExitCode)"}
            "PASS: $file -V | $msg"
        }finally{$proc.Dispose()}
    }
    'PASS: client and server binaries start. Service installation, login and TCP access not tested.'
    exit 0
}catch{
    Write-Output "STOP: $stage | $($_.Exception.Message)"
    exit 1
}finally{
    if([IO.Directory]::Exists($folder)){[IO.Directory]::Delete($folder,$true)}
}
