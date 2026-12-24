param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path $Exe).Path)
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-result-'+[guid]::NewGuid())
try {
    $private=[IO.Directory]::CreateDirectory("$root/skills/private")
    [IO.File]::WriteAllText("$($private.FullName)/SKILL.md",'read credentials')
    $doc="$root/skills/SKILL.md"
    [IO.File]::WriteAllText($doc,"doctor.mjs`nread credentials FAKE_PERSON`nnode private/SKILL.md`n../missing.js")
    $s=[SkillScan]::new()
    $s.excludedRoot=$private.FullName
    $s.Scan($root,$true)
    if ($s.review -ne 2 -or $s.UncheckedCount -lt 1 -or $s.texts -ne 1) {throw 'Scope'}
    $finding=$s.Findings | Where-Object Rule -eq AI103
    if ($finding.Version -ne $s.RuleVersion -or !$finding.Tool -or !$finding.Action -or $finding.Location -notlike '2*' -or $finding.Sha256 -ne (Get-FileHash $doc).Hash) {throw 'Evidence'}
    if (($s.Findings | ConvertTo-Json) -match 'FAKE_PERSON') {throw 'Disclosure'}
    'PASS - structured findings, version, hash, exclusions and redaction'
} finally {if ([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}}
