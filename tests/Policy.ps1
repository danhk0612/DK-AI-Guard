param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path $Exe).Path)
$start=[datetime]::UtcNow.AddDays(-30)
$due=$start.AddDays(30)
function Test-Expiry($Expected,$Now,$Last,$Days=30,$Consent=$true,$Apply=$true,$Cancel=$false) {
    $actual=[Policy]::Expiry($start,$due,$Now,$Last,$Days,$Consent,$Apply,$Cancel)
    if ($actual -ne $Expected) {throw "$actual != $Expected"}
}
Test-Expiry 'RETAIN' $due.AddTicks(-1) $due.AddMinutes(-1)
Test-Expiry 'EXPIRED_PREVIEW_ONLY' $due $due
Test-Expiry 'EXPIRED_PREVIEW_ONLY' $due.AddTicks(1) $due
Test-Expiry 'CLOCK_REVIEW' $due $due.AddMinutes(1)
Test-Expiry 'CLOCK_REVIEW' $due $start
Test-Expiry 'INVALID_PERIOD' $due $due 3651
Test-Expiry 'RETAIN' $due $due 3650
Test-Expiry 'SHORTENING_REVIEW' $due $due 20
Test-Expiry 'NO_CONSENT' $due $due 30 $false
Test-Expiry 'NO_CONSENT' $due $due 30 $true $false
Test-Expiry 'CANCELLED' $due $due 30 $true $true $true
if ([Policy]::Preview('C:\AI\SKILL.md',$true,$true,$true,$false,$false) -ne 'NO_CONFIRMED_RULE') {throw 'Rule gate'}
if ([Policy]::Preview('C:\AI\SKILL.md',$true,$true,$true,$true,$false) -ne 'RESTORED') {throw 'Restore loop'}
foreach ($p in '\\test\share','C:\Windows','C:\backup','Z:\sync','C:\link','C:\shared') {
    if ([Policy]::Preview($p,$true,$true,$false,$false,$false) -ne 'EXCLUDED') {throw 'Unknown source'}
}
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-policy-'+[guid]::NewGuid())
try {
    $s=[SkillScan]::new()
    $f=[Finding]::new()
    $f.Path='PRIVATE_MARKER'
    $f.Sha256='synthetic'
    $s.Findings.Add($f)
    foreach ($cancelled in $true,$false) { [void][Policy]::Audit($root,$s.Findings,$cancelled) }
    $logs=@(Get-ChildItem $root -Filter '*.audit')
    if ($logs.Count -ne 2 -or ($logs | Select-String PRIVATE_MARKER)) {throw 'Audit'}
    if (!($logs | Select-String 'CANCELLED') -or !($logs | Select-String 'NO_CONSENT')) {throw 'Audit reasons'}
    'PASS - eligibility, restored item, cancellation, clocks, deadline, shortening, audit'
} finally {if ([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}}
