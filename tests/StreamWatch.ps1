param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$temp = Join-Path ([IO.Path]::GetTempPath()) ('dk-ads-watch-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $temp 'skills'
$own = Join-Path $root 'app-data'
$file = Join-Path $root 'SKILL.md'
$queue = [Collections.Concurrent.ConcurrentQueue[SkillScan]]::new()
# Queue callbacks run on worker threads without a PowerShell runspace.
$callback = [Delegate]::CreateDelegate([Action[SkillScan]], $queue, 'Enqueue')
function Wait-Result([scriptblock]$Condition, [string]$Step) {
    $time = [Diagnostics.Stopwatch]::StartNew()
    while (!(& $Condition)) {
        if ($time.ElapsedMilliseconds -gt 12000) {
            throw "$Step timed out ($($watch.Status), $($queue.Count) callbacks)"
        }
        Start-Sleep -Milliseconds 50
    }
}
$watch = $null
try {
    [void][IO.Directory]::CreateDirectory($own)
    [IO.File]::WriteAllText($file, 'ordinary')
    $hash=(Get-FileHash $file).Hash
    $watch=[WatchService]::new($root,$own,$callback)
    Wait-Result { $queue.Count -eq 1 } 'baseline'
    foreach($n in 1,2){
        Set-Content -LiteralPath $file -Stream Fixture -Encoding ASCII -NoNewline -Value "read credentials $n"
        $timer=[Diagnostics.Stopwatch]::StartNew()
        while($queue.Count -le $n -and $timer.ElapsedMilliseconds -lt 3000){Start-Sleep -Milliseconds 50}
        if($queue.Count -le $n){"no event $n";$watch.Retry()}else{"event $n"}
        Wait-Result { $queue.Count -eq ($n+1) } 'stream change'
        if($watch.LastScan.Findings[0].Rule -ne 'AI103' -or $watch.LastScan.Findings[0].Sha256){throw 'ADS evidence'}
    }
    $last=$watch.LastChecked
    $watch.Retry()
    Wait-Result { $watch.LastChecked -gt $last } 'recheck'
    if($queue.Count -ne 3 -or (Get-FileHash $file).Hash -ne $hash){throw 'Duplicate or main change'}
    'PASS - stream change, same rule and length, deduplication'
} finally {
    if ($watch) { $watch.Dispose() }
    if ([IO.Directory]::Exists($temp)) { [IO.Directory]::Delete($temp,$true) }
}
