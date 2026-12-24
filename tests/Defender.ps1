param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)

# Use only synthetic objects. No Defender module or child process is needed.
function Get-SyntheticStatus {
    [pscustomobject]@{ AntivirusEnabled = $true; RealTimeProtectionEnabled = $true }
}
function Get-SyntheticThreat {
    [pscustomobject]@{ ThreatID = 1; IsActive = $false; ThreatName = 'Example' }
}
function Get-SyntheticHistory {
    foreach ($i in 0..56) {
        $status = if ($i -lt 42) { 3 } elseif ($i -lt 52) { 2 } else { 102 }
        $paths = foreach ($j in 0..3) {
            'file:_C:\Synthetic\' + (($i * 4 + $j) % 19) + '->example'
        }
        [pscustomobject]@{
            ThreatID = 1
            InitialDetectionTime = Get-Date
            ThreatStatusID = $status
            ActionSuccess = $status -lt 100
            Resources = $paths
        }
    }
}

$scriptText = [Defender]::Script.Replace('$env:SKILLCHECK_OPERATION', "'Status'").
    Replace('Get-MpComputerStatus', 'Get-SyntheticStatus').
    Replace('Get-MpThreatDetection', 'Get-SyntheticHistory').
    Replace('Get-MpThreat', 'Get-SyntheticThreat').
    Replace('Start-MpScan', 'DisabledScan').
    Replace('Update-MpSignature', 'DisabledUpdate').
    Replace('[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)', '').
    Replace('exit 1', 'throw')
if ($scriptText -match '\w+-Mp\w+') { throw 'Unmocked command' }
$lines = @(& ([scriptblock]::Create($scriptText)))
foreach ($expected in '최근 7일 탐지 57건','격리 42건','치료 10건','격리 실패 5건','실패 관련 원본 경로 19개') {
    if (!($lines -match $expected)) { throw "Missing aggregate $expected" }
}

function Read-SyntheticResult([string[]]$Lines, [bool]$Success, [string]$Operation = 'Status') {
    $state = [SkillScan]::new()
    $method = [Defender].GetMethod('ReadResult', [Reflection.BindingFlags]'NonPublic,Static')
    $reader = [IO.StringReader]::new(($Lines -join "`n"))
    $method.Invoke($null, @($state, $Operation, $reader, [Func[bool]]{ $Success }))
    $state
}
$result = Read-SyntheticResult $lines $true
if (!$result.gotStatus -or $result.active -ne 0 -or $result.failures -ne 5 -or $result.errors) { throw 'History' }
if ((Read-SyntheticResult '!COUNT 2' $true).active -ne 2) { throw 'Active count' }
foreach ($line in '', '!COUNT -1', '!COUNT broken', "!COUNT 0`npartial") {
    $partial = Read-SyntheticResult $line $true
    if ($partial.gotStatus -or !$partial.errors) { throw 'Partial stream' }
}
$failed = Read-SyntheticResult '!COUNT 0' $false
if ($failed.gotStatus -or !$failed.errors) { throw 'Exit failure' }
$pending = Read-SyntheticResult '!PENDING example' $true 'CustomScan'
if ($pending.gotStatus -or $pending.errors -or $pending.uncheckedScan -ne 1) { throw 'Custom scan' }
'PASS - 57 synthetic records, 19 distinct failed paths, partial and failed queries, pending scan'
