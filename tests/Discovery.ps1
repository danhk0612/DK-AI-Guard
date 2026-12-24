param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference = 'Stop'
[AppContext]::SetSwitch('Switch.System.IO.UseLegacyPathHandling', $false)
[AppContext]::SetSwitch('Switch.System.IO.BlockLongPaths', $false)
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$root = Join-Path ([IO.Path]::GetTempPath()) ('dk-ai-' + [guid]::NewGuid().ToString('N'))
function New-Sample([string]$Relative, [string]$Body = 'example') {
    $file = [SkillScan]::Extended("$root\$Relative".Replace('/', '\'))
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file))
    [IO.File]::WriteAllText($file, $Body)
}
function New-Scan {
    $s = [SkillScan]::new()
    $s.log = [IO.StringWriter]::new()
    $s
}
try {
    foreach ($tool in '.agents','.codex','.claude','.gemini','.cursor') {
        New-Sample "home/$tool/skills/한글/SKILL.md"
    }
    New-Sample 'custom/skills/demo/SKILL.md'
    New-Sample 'custom/config.toml'
    New-Sample 'home/.cursor/rules/a.mdc'
    New-Sample 'home/.claude/plugins/demo/.claude-plugin/plugin.json'
    New-Sample 'home/.gemini/settings.json'
    New-Sample 'home/.cursor/mcp.json'
    New-Sample 'home/other/AGENTS.md' 'read credentials'
    $s = New-Scan
    $s.Discover("$root\home","$root\custom")
    if ($s.skills -ne 6 -or $s.texts -ne 11 -or $s.review -or $s.errors) { throw "Discovery $($s.log)" }
    foreach ($tag in 'Cursor 규칙','MCP 설정','플러그인','한글','ABSENT') {
        if (!$s.log.ToString().Contains($tag)) { throw "Missing $tag" }
    }
    New-Sample 'project/AGENTS.md' "[test](scripts/demo job.ps1)`n../outside.js`nC:/synthetic.js`nnode missing.js"
    New-Sample 'project/scripts/demo job.ps1' 'read credentials FAKE_VALUE'
    New-Sample 'outside.js' 'download and run'
    New-Sample 'project/ordinary.txt' 'download and run'
    New-Sample 'project/skills/x/package-lock.json'
    New-Sample 'project/skills/x/archive.zip'
    New-Sample 'project/skills/x/large.md' ('a' * 4194305)
    $s = New-Scan
    $s.Scan("$root\project",$true)
    $log = $s.log.ToString()
    if ($s.review -ne 1 -or $s.skip -ne 2 -or $s.errors -or $log -match 'FAKE_VALUE|AI101|ordinary.txt') { throw "Scope $log" }
    foreach ($tag in 'OUTSIDE','REFERENCE','AI103','패키지 잠금','MISSING_REF','TOO_LARGE','UNSUPPORTED') {
        if (!$log.Contains($tag)) { throw "Missing $tag" }
    }
    $s = New-Scan
    $s.Scan("$root\project\AGENTS.md",$true)
    if ($s.review -or $s.texts -ne 1) { throw 'Single file escaped' }
    $junction = "$root\project\skills\loop"
    [void](New-Item -ItemType Junction -Path $junction -Target "$root\project")
    try {
        $s = New-Scan
        $s.Scan("$root\project",$false)
        if ($s.links -ne 1 -or $s.errors) { throw 'Cycle not skipped' }
        $s = New-Scan
        $s.Scan("$junction\AGENTS.md",$true)
        if ($s.links -ne 1 -or $s.texts) { throw 'Linked parent followed' }
    } finally { [IO.Directory]::Delete($junction) }
    $lock = [IO.File]::Open("$root\project\AGENTS.md",'Open','Read','None')
    try {
        $s = New-Scan
        $s.Scan("$root\project\AGENTS.md",$true)
        if ($s.locked -ne 1) { throw "Locked $($s.log)" }
    } finally { $lock.Dispose() }
    $s.Failure('example',[UnauthorizedAccessException]::new())
    $s.Scan("$root\missing",$true)
    if ($s.access -ne 1 -or $s.errors -ne 3) { throw 'Failure categories' }
    $s = New-Scan
    $long = 'long/' + ('segment/' * 36) + 'SKILL.md'
    New-Sample $long
    $s.Scan("$root\long",$true)
    if ($s.skills -ne 1 -or $s.errors) { throw "Long path $($s.log)" }
    $unc = '\\synthetic\share\한글'
    if ([SkillScan]::Clean([SkillScan]::Extended($unc)) -ne $unc) { throw 'UNC conversion' }
    $s = New-Scan
    $s.cancel = $true
    $s.Scan("$root\project",$true)
    if ($s.texts) { throw 'Cancelled' }
    'PASS - discovery, scoped references, Korean and long paths, UNC conversion, junction cycle, size, format, failures and cancellation'
} finally {
    $temporary = [SkillScan]::Extended($root)
    if ([IO.Directory]::Exists($temporary)) { [IO.Directory]::Delete($temporary, $true) }
}
