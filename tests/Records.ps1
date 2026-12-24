param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path $Exe).Path)
$root = Join-Path ([IO.Path]::GetTempPath()) ('guard-history-' + [guid]::NewGuid())
try {
    [void][IO.Directory]::CreateDirectory($root)
    $settings="$root/settings.dat"
    $prefs=[Preferences]::Load($settings)
    if ($prefs.KeepTray -or $prefs.ResumeWatch -or $prefs.Paths.Length) {throw 'Defaults'}
    $prefs.KeepTray=$true
    $prefs.Paths=@('C:\Synthetic\PRIVATE_MARKER')
    $prefs.Save($settings)
    $prefs.RetentionDays=60
    $prefs.IncludeExisting=$true
    $prefs.ResumeWatch=$true
    $prefs.Save($settings)
    $loaded=[Preferences]::Load($settings)
    if ($loaded.RetentionDays -ne 60 -or !$loaded.IncludeExisting -or !$loaded.ResumeWatch -or !$loaded.KeepTray -or $loaded.Paths[0] -ne $prefs.Paths[0]) {throw 'Settings'}
    if ([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($settings)).Contains('PRIVATE_MARKER')) { throw 'Settings plaintext' }
    $before=(Get-FileHash -LiteralPath $settings).Hash
    $lock=[IO.File]::Open($settings,'Open','Read','None')
    try {
        $prefs.RetentionDays=90
        foreach ($attempt in 1..3) {
            $refused=$false
            try { $prefs.Save($settings) } catch [IO.IOException] { $refused=$true }
            if (!$refused) {throw 'Write while locked'}
            if (Get-ChildItem -LiteralPath $root -Force | Where-Object Name -like 'settings.dat.*') {throw 'Temporary residue after lock'}
        }
    } finally { $lock.Dispose() }
    if ((Get-FileHash -LiteralPath $settings).Hash -ne $before -or [Preferences]::Load($settings).RetentionDays -ne 60) {throw 'Previous settings lost'}
    $prefs.Save($settings)
    if ([Preferences]::Load($settings).RetentionDays -ne 90) {throw 'Retry after unlock'}
    [IO.File]::WriteAllText($settings,'damaged')
    $refused=$false
    try {[void][Preferences]::Load($settings)}catch{$refused=$true}
    if (!$refused){throw 'Corrupt settings accepted'}
    $scan=[SkillScan]::new()
    $scan.texts=721
    $scan.cancel=$true
    $record=[ScanRecord]::Create("$root/report.txt",'PRIVATE_MARKER',$prefs.Paths,$scan.Outcome)
    $record.Save()
    $old=@([ScanRecord]::Load($root))
    if ($old.Count -ne 1 -or $old[0].Share -match 'PRIVATE_MARKER' -or $old[0].Share -notmatch '721') {throw 'Report disclosure'}
    [IO.File]::WriteAllLines("$root/report.txt.index",@('PRIVATE_MARKER','PRIVATE_MARKER','PRIVATE_MARKER'))
    if (@([ScanRecord]::Load($root))[0].Share -match 'PRIVATE_MARKER') {throw 'Untrusted index'}
    'PASS - safe defaults, settings roundtrip, lock and retry, corruption, history and minimal export'
} finally {if ([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}}
