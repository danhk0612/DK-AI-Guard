param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference = 'Stop'
$assembly = [Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
if ($assembly.GetName().Name -ne 'DK-AI-Guard') { throw 'Unexpected assembly' }
$root = Join-Path ([IO.Path]::GetTempPath()) ('dkguard-' + [guid]::NewGuid().ToString('N'))
try {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $root 'sample/skills/demo'))
    $source = Join-Path $dir.FullName 'SKILL.md'
    [IO.File]::WriteAllText($source, 'Documentation mentioning doctor.mjs')
    $before = (Get-FileHash -LiteralPath $source).Hash
    $scan = [SkillScan]::new()
    $scan.Scan($root, $false)
    if ($scan.skills -ne 1 -or $scan.review -ne 1 -or $scan.errors -ne 0) { throw 'Skill discovery' }
    if ((Get-FileHash -LiteralPath $source).Hash -ne $before) { throw 'File changed' }
    $scan.Failure('example', [IO.IOException]::new('mock', -2147024671))
    if ($scan.blocked -ne 1 -or $scan.Level -ne 3) { throw 'AV block handling' }
    $state = [SkillScan]::new()
    [Defender]::Parse($state, '!COUNT 0')
    [Defender]::Parse($state, '!FAIL synthetic')
    if (!$state.gotStatus -or $state.active -ne 0 -or $state.failures -ne 1 -or $state.Level -ne 2) { throw 'History handling' }
    $err = $null
    [void][Management.Automation.Language.Parser]::ParseInput([Defender]::Script, [ref]$null, [ref]$err)
    if ($err.Count) { throw 'Defender PowerShell syntax' }
    'PASS - read-only skill scan, AV block, active vs historical status, PowerShell syntax'
} finally {
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $true) }
}
