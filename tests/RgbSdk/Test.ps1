$ErrorActionPreference='Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or -not $IsWindows) { throw 'Requires a disposable GitHub-hosted Windows runner.' }
$fixture=Join-Path $env:ProgramFiles ("F5-SdkTest-"+[Guid]::NewGuid().ToString('N'))
try {
    $native=New-Item -ItemType Directory -Path (Join-Path $fixture 'x64')
    $vs=& "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if(-not $vs){throw 'MSVC not found'}
    $developer=Join-Path $vs 'Common7\Tools\VsDevCmd.bat'
    Push-Location $native.FullName
    try {
        $build='call "'+$developer+'" -arch=x64 -no_logo && cl /nologo /LD /EHsc "'+(Join-Path $PSScriptRoot 'vendor-fixture.cpp')+'" oleaut32.lib /link /out:MysticLight_SDK_x64.dll'
        & cmd.exe /d /c $build
        if($LASTEXITCODE){throw 'Native SDK fixture compilation failed'}
        Copy-Item MysticLight_SDK_x64.dll LogitechLedEnginesWrapper.dll
    } finally {Pop-Location}
    & dotnet build (Join-Path $PSScriptRoot 'RgbSdk.csproj') -c Release -o $fixture
    if($LASTEXITCODE){throw 'Managed SDK fixture build failed'}
    & dotnet (Join-Path $fixture 'RgbSdk.dll')
    if($LASTEXITCODE){throw 'Native SDK integration failed'}
} finally {
    if(Test-Path -LiteralPath $fixture){Remove-Item -LiteralPath $fixture -Recurse -Force}
}
