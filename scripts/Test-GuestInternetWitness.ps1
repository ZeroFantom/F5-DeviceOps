# CI-only: inert service, no network/operation endpoint, no real F5 installation.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Requires a disposable GitHub-hosted Windows runner'}
$root=Split-Path $PSScriptRoot -Parent
$svc='F5GuestInternetWitnessCI'
if(Get-Service -Name $svc -ErrorAction SilentlyContinue){throw 'Existing service: refusing witness test'}
$work=Join-Path $env:RUNNER_TEMP ('f5-guest-internet-witness-'+[guid]::NewGuid().ToString('N'))
$created=$false
function Require($condition,[string]$message){if(-not $condition){throw $message}}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class F5GuestInternetWitnessScmFixture {
    [StructLayout(LayoutKind.Sequential)]
    struct Status { public uint Type, State, Accepted, Win32Exit, ServiceExit, Checkpoint, Hint; }
    [DllImport("advapi32.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool QueryServiceStatus(IntPtr handle,out Status value);
    public static bool AcceptsSessionEvents(IntPtr handle) {
        return QueryServiceStatus(handle,out var status) && status.State==4 && (status.Accepted&0x80)!=0;
    }
}
'@
try{
    & dotnet run --project (Join-Path $root 'tests/GuestInternetPolicy/GuestInternetPolicy.csproj') -c Release
    Require ($LASTEXITCODE -eq 0) 'Default-off guest Internet policy failed'
    & dotnet run --project (Join-Path $root 'tests/GuestInternetWitness/GuestInternetWitness.csproj') -c Release
    Require ($LASTEXITCODE -eq 0) 'Synthetic session generation failed'
    & dotnet publish (Join-Path $root 'tests/GuestInternetWitness.Windows/GuestInternetWitness.Windows.csproj') -c Release -r win-x64 --self-contained false -o $work
    Require ($LASTEXITCODE -eq 0) 'Witness test host build failed'
    $bin=Join-Path $work 'GuestInternetWitness.Windows.exe'
    Require (Test-Path -LiteralPath $bin) 'Missing inert witness test host'
    $null=New-Service -Name $svc -BinaryPathName ('"'+$bin+'"') -StartupType Manual; $created=$true
    foreach($cycle in 1,2){
        Start-Service -Name $svc
        $controller=Get-Service -Name $svc
        try{
            $controller.WaitForStatus([System.ServiceProcess.ServiceControllerStatus]::Running,[TimeSpan]::FromSeconds(15))
            $handle=$controller.ServiceHandle
            try{Require ([F5GuestInternetWitnessScmFixture]::AcceptsSessionEvents($handle.DangerousGetHandle())) 'SCM did not register session-change acceptance'}
            finally{$handle.Dispose()}
            Stop-Service -Name $svc
            $controller.WaitForStatus([System.ServiceProcess.ServiceControllerStatus]::Stopped,[TimeSpan]::FromSeconds(15))
        }finally{$controller.Dispose()}
    }
    Write-Host 'PASS: inert Windows SCM test host registered session-change acceptance, started/stopped twice. Physical lock/unlock acceptance NOT TESTED.'
}finally{
    if($created){
        Stop-Service -Name $svc -ErrorAction SilentlyContinue
        & sc.exe delete $svc | Out-Null
        Require ($LASTEXITCODE -eq 0) 'Witness test service removal failed'
    }
    if(Test-Path -LiteralPath $work){Remove-Item -LiteralPath $work -Recurse -Force}
}
