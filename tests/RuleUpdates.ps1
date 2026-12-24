param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$root = Join-Path ([IO.Path]::GetTempPath()) ('dk-rule-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$source = Join-Path $root 'fixture.bundle'
$active = Join-Path $root 'active.bundle'
$rsa = [Security.Cryptography.RSACng]::new(2048)
$public = $rsa.ExportParameters($false)
$now = [DateTime]::UtcNow
$issued = $now.AddDays(-1).ToString('yyyy-MM-ddTHH:mm:ssZ')
$expires = $now.AddDays(7).ToString('yyyy-MM-ddTHH:mm:ssZ')
function Write-SyntheticBundle([int]$Version, [string]$Rules = 'TEST001|DKTEST_FIRST',
    [string]$Compatibility = '1.0', [string]$Until = $expires, [string]$Since = $issued) {
    $body = [Text.Encoding]::UTF8.GetBytes("DKAI-TEST|1|$Compatibility|$Version|$Since|$Until`n$Rules")
    $sig = $rsa.SignData($body,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllBytes($source,[byte[]]($sig + $body))
}
function Assert-Refused {
    if ($store.Check() -or $store.Current.Version -ne '1.0+2' -or (Get-FileHash $active).Hash -ne $baseline) {
        throw "Rejected candidate changed the store: $($store.Status)"
    }
}
try {
    if ([RuleUpdates]::Available -or [RuleUpdates]::Check() -or [RuleUpdates]::CheckIfDue()) { throw 'Production feed enabled' }
    $store = [LocalRuleStore]::new($root,$source,$public)
    Write-SyntheticBundle 1
    if (!$store.CheckIfDue() -or $store.Current.Version -ne '1.0+1') { throw $store.Status }
    $snapshot = $store.Current
    Write-SyntheticBundle 2 'TEST002|DKTEST_SECOND'
    if ($store.CheckIfDue() -or !$store.Check() -or !$store.LastSuccessUtc) { throw $store.Status }
    $found = [Collections.Generic.List[string]]::new()
    $callback = [Action[string,int]]{ param($id,$row) $found.Add("$id/$row") }
    $doc = "example`nDKTEST_FIRST`nDKTEST_SECOND`nDKTEST_FIRST"
    $snapshot.Analyze($doc, $callback)
    $store.Current.Analyze($doc, $callback)
    if (($found -join ',') -ne 'TEST001/2,TEST002/3') { throw 'Scan snapshot was not preserved' }
    $baseline = (Get-FileHash $active).Hash
    Write-SyntheticBundle 1
    Assert-Refused
    Write-SyntheticBundle 2
    Assert-Refused
    Write-SyntheticBundle 3 -Compatibility '2.0'
    Assert-Refused
    Write-SyntheticBundle 3 -Until $issued
    Assert-Refused
    Write-SyntheticBundle 3 -Since $expires
    Assert-Refused
    Write-SyntheticBundle 3 'TEST003|invalid'
    Assert-Refused
    Write-SyntheticBundle 3 "TEST003|DKTEST_ONE`nTEST003|DKTEST_TWO"
    Assert-Refused
    Write-SyntheticBundle 3
    $data = [IO.File]::ReadAllBytes($source)
    $data[0] = $data[0] -bxor 1
    [IO.File]::WriteAllBytes($source,$data)
    Assert-Refused
    [IO.File]::WriteAllBytes($source,[byte[]]::new(65537))
    Assert-Refused
    [IO.File]::WriteAllBytes($source,[byte[]]::new(8))
    Assert-Refused
    [IO.File]::Delete($source)
    Assert-Refused
    Write-SyntheticBundle 3
    $lock = [IO.File]::Open($active,'Open','Read','Read')
    try { Assert-Refused } finally { $lock.Dispose() }
    if (!$store.Check()) { throw $store.Status }
    $store = [LocalRuleStore]::new($root,$source,$public)
    if ($store.Current.Version -ne '1.0+3') { throw 'Reload failed' }
    [IO.File]::WriteAllBytes($active,[byte[]]::new(10))
    $store = [LocalRuleStore]::new($root,$source,$public)
    if ($store.Current.Version -ne '1.0+2' -or !$store.Check()) { throw 'Backup recovery failed' }
    Write-SyntheticBundle 4 -Since ($now.AddDays(-2).ToString('yyyy-MM-ddTHH:mm:ssZ')) -Until $issued
    [IO.File]::Copy($source,$active,$true)
    $store = [LocalRuleStore]::new($root,$source,$public)
    Write-SyntheticBundle 3
    if ($store.Current.Version -ne '1.0' -or $store.Check()) { throw 'Expired on restart or rollback' }
    Write-SyntheticBundle 5
    if (!$store.Check() -or $store.Current.Version -ne '1.0+5') { throw 'Refresh after expiry' }
    if ([RuleUpdates]::Current.Version -ne '1.0') { throw 'Production trust changed' }
    'PASS - local synthetic signatures, snapshot, schedule, rejection, locked replacement and recovery'
} finally {
    $rsa.Dispose()
    [IO.Directory]::Delete($root,$true)
}
