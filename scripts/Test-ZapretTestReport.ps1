$ErrorActionPreference='Stop'
$root=Join-Path ([IO.Path]::GetTempPath()) ('f5-report-test-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try{
    $file=Join-Path $root 'report.txt'
    $fixture=@'
=== ZAPRET TEST REPORT ===
Zapret     : 2.0.0
Started    : 2026-12-08 02:00:00 +03:00
Test type  : standard
IPSet      : loaded
Configs    : 2 of 2 tested
Targets    : 2 per config
Windows    : fixture
PowerShell : fixture
curl       : fixture

=== ANALYTICS ===
general (ALT9).bat  : HTTP OK:   1, ERR:   1, UNSUP:   0, Ping OK:   2, Fail:   0
general (ALT11).bat : HTTP OK:   2, ERR:   0, UNSUP:   0, Ping OK:   1, Fail:   1
Best strategy: general (ALT9).bat
'@
    Set-Content -LiteralPath $file -Value $fixture -Encoding UTF8
    $result=& "$PSScriptRoot/Read-ZapretTestReport.ps1" -Report $file -Club LAB -Provider TEST | ConvertFrom-Json
    if($result.approved -or $result.gameValidated -or $result.candidates.Count -ne 2 -or $result.candidates[0].strategy -ne 'general (ALT11).bat'){throw 'Invalid strategy rank or approval'}
    foreach($bad in @($fixture.Replace('IPSet      : loaded','IPSet      : any'),$fixture.Replace('general (ALT9).bat  :','..\bad.bat  :'),$fixture.Replace('2 of 2 tested','3 of 3 tested'))){
        Set-Content -LiteralPath $file -Value $bad -Encoding UTF8
        $rejected=$false
        try { & "$PSScriptRoot/Read-ZapretTestReport.ps1" -Report $file -Club LAB -Provider TEST | Out-Null } catch { $rejected=$true }
        if(-not $rejected){throw 'Invalid report accepted'}
    }
    Write-Host 'PASS: report format, independent candidate rank, no approval, invalid report rejection'
}finally{Remove-Item -LiteralPath $root -Recurse -Force}
