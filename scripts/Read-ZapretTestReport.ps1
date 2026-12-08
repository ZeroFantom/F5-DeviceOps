# Converts the official Zapret 2.0.0 Standard report into an unapproved candidate list.
# Does not execute a strategy, edit lists or change the Windows network.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Report,
    [Parameter(Mandatory=$true)][ValidateLength(1,100)][string]$Club,
    [Parameter(Mandatory=$true)][ValidateLength(1,100)][string]$Provider
)
$ErrorActionPreference='Stop'
if ($Club -match '[\x00-\x1f\x7f]' -or $Provider -match '[\x00-\x1f\x7f]') { throw 'Invalid club/provider label' }
$item=Get-Item -LiteralPath $Report
if ($item.PSIsContainer -or $item.Length -gt 2MB -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid report file' }
$lines=@(Get-Content -LiteralPath $item.FullName -Encoding UTF8)
if ($lines.Count -lt 10 -or $lines[0] -ne '=== ZAPRET TEST REPORT ===') { throw 'Invalid report header' }
function Read-Header([string]$Name) {
    $pattern='^'+[regex]::Escape($Name)+'\s*:\s*(.+)$'
    $found=@($lines | Select-Object -First 12 | Select-String -Pattern $pattern)
    if ($found.Count -ne 1) { throw "Missing or duplicate header: $Name" }
    return $found[0].Matches[0].Groups[1].Value.Trim()
}
$version=Read-Header 'Zapret'
if ($version -ne '2.0.0') { throw 'Unsupported report version; update parser before using a new release' }
if ((Read-Header 'Test type') -ne 'standard') { throw 'Standard report required; DPI reports are not game candidates' }
$ipset=Read-Header 'IPSet'
if ($ipset -notin @('loaded','none')) { throw 'Only loaded/none IPSet tests are accepted for candidates' }
$started=[DateTimeOffset]::ParseExact((Read-Header 'Started'),'yyyy-MM-dd HH:mm:ss zzz',[Globalization.CultureInfo]::InvariantCulture)
$configs=Read-Header 'Configs'
if ($configs -notmatch '^(\d{1,2}) of (\d{1,2}) tested$') { throw 'Invalid configuration count' }
$tested=[int]$Matches[1];$selected=[int]$Matches[2]
if ($tested -lt 1 -or $selected -lt $tested -or $selected -gt 50) { throw 'Invalid configuration count' }
$targetHeader=Read-Header 'Targets'
if ($targetHeader -notmatch '^(\d{1,4}) per config$') { throw 'Invalid target count' }
$targets=[int]$Matches[1];if ($targets -lt 1 -or $targets -gt 1000) { throw 'Invalid target count' }
$analytics=@(0..($lines.Count-1) | Where-Object { $lines[$_] -eq '=== ANALYTICS ===' })
if ($analytics.Count -ne 1) { throw 'Missing or duplicate analytics section' }
$seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$rows=@()
for ($i=$analytics[0]+1;$i -lt $lines.Count;$i++) {
    $line=$lines[$i].Trim()
    if ($line -match '^Best strategy:') { break }
    if (-not $line) { continue }
    if ($line -notmatch '^(general(?: \([A-Z0-9 ]{1,48}\))?\.bat)\s*:\s*HTTP OK:\s*(\d{1,4}),\s*ERR:\s*(\d{1,4}),\s*UNSUP:\s*(\d{1,4}),\s*Ping OK:\s*(\d{1,4}),\s*Fail:\s*(\d{1,4})$') { throw 'Unrecognized strategy analytics row' }
    $name=$Matches[1];$ok=[int]$Matches[2];$errorCount=[int]$Matches[3];$unsupported=[int]$Matches[4];$pingOk=[int]$Matches[5];$pingFail=[int]$Matches[6]
    if (-not $seen.Add($name)) { throw 'Duplicate strategy analytics' }
    if ($pingOk+$pingFail -ne $targets) { throw 'Incomplete target results' }
    $denom=$ok+$errorCount+$unsupported
    if ($denom -gt $targets*10) { throw 'Invalid HTTP result count' }
    $rows += [pscustomobject]@{ strategy=$name; httpOk=$ok; httpErrors=$errorCount; unsupported=$unsupported; pingOk=$pingOk; pingFail=$pingFail; httpRatio=if($denom -gt 0){[math]::Round($ok/$denom,6)}else{0} }
}
if ($rows.Count -ne $tested) { throw 'Analytics count does not match report header' }
$ranked=@($rows | Where-Object httpOk -gt 0 | Sort-Object -Property @{Expression='httpRatio';Descending=$true},@{Expression='httpOk';Descending=$true},@{Expression='pingOk';Descending=$true},@{Expression='strategy';Descending=$false})
[pscustomobject]@{
    schema=1
    club=$Club
    provider=$Provider
    release=$version
    testedAt=$started.ToString('o')
    ipset=$ipset
    reportSha256=(Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
    approved=$false
    gameValidated=$false
    note='HTTP and ping candidate ranking only. Verify Apex lobby and a real match before approving the installed profile.'
    candidates=$ranked
} | ConvertTo-Json -Depth 6
