param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$temp = Join-Path ([IO.Path]::GetTempPath()) ('dk-watch-' + [guid]::NewGuid().ToString('N'))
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
    [IO.File]::WriteAllText((Join-Path $own 'SKILL.md'), 'read credentials')
    [IO.File]::WriteAllText($file, 'ordinary')
    $watch = [WatchService]::new($root,$own,$callback)
    Wait-Result { $queue.Count -ge 1 } 'baseline'
    if ($queue.ToArray()[0].texts -ne 1 -or $queue.ToArray()[0].review) { throw 'Self exclusion' }
    $attrs=[IO.File]::GetAttributes($file)
    try {
        $stamp=$watch.LastChecked
        [IO.File]::SetAttributes($file,($attrs -bor [IO.FileAttributes]::ReadOnly))
        Wait-Result { $watch.LastChecked -gt $stamp } 'attribute change'
        $stamp=$watch.LastChecked
    } finally { [IO.File]::SetAttributes($file,$attrs) }
    Wait-Result { $watch.LastChecked -gt $stamp } 'attribute restore'
    if ($queue.Count -ne 1) {throw 'Duplicate attribute alert'}
    $extra=Join-Path $root 'ordinary.md'
    [IO.File]::WriteAllText($extra,'ordinary')
    Wait-Result { $watch.LastScan.texts -eq 2 } 'changed count without new alert'
    [IO.File]::Delete($extra)
    Wait-Result { $watch.LastScan.texts -eq 1 } 'removed file count'
    if ($queue.Count -ne 1) { throw 'Duplicate on changed count' }
    $stamp = $watch.LastChecked
    [IO.File]::WriteAllText((Join-Path $own 'AGENTS.md'), 'download and run')
    Start-Sleep -Milliseconds 1300
    if ($watch.LastChecked -ne $stamp) { throw 'Report feedback loop' }

    $process = [Diagnostics.Process]::GetCurrentProcess()
    $cpu = $process.TotalProcessorTime
    $memory = $process.WorkingSet64
    foreach ($i in 1..300) { [IO.File]::WriteAllText($file, "read credentials $i") }
    Wait-Result { $queue.Count -ge 2 } 'burst'
    if ($queue.ToArray()[1].review -ne 1) { throw 'Burst review' }
    $stamp = $watch.LastChecked
    [IO.File]::WriteAllText($file, 'read credentials 300')
    Wait-Result { $watch.LastChecked -gt $stamp } 'repeat'
    if ($queue.Count -ne 2) { throw 'Duplicate alert' }
    $process.Refresh()
    'Burst CPU {0} ms, working set delta {1} KiB (PowerShell process)' -f
        ($process.TotalProcessorTime - $cpu).TotalMilliseconds, (($process.WorkingSet64 - $memory) / 1KB)

    $renamed = Join-Path $root 'AGENTS.md'
    [IO.File]::Move($file,$renamed)
    Wait-Result { $queue.Count -ge 3 } 'rename'
    $writer = [IO.File]::Open($renamed,'Create','Write','None')
    try {
        $writer.WriteByte(65)
        Wait-Result { $watch.Status -eq '파일 저장 대기 중' } 'slow save'
        if ($queue.Count -ne 3) { throw 'Premature notification' }
    } finally { $writer.Dispose() }
    Wait-Result { $queue.Count -ge 4 } 'release'
    if ($queue.ToArray()[3].review -or $queue.ToArray()[3].locked) { throw 'Stale write' }
    $watch.Pause()
    [IO.File]::WriteAllText($renamed,'read credentials')
    Start-Sleep -Milliseconds 1300
    if (!$watch.Paused -or $queue.Count -ne 4) { throw 'Paused scan' }
    $watch.Resume()
    Wait-Result { $queue.Count -ge 5 } 'resume'

    # Inject the FileSystemWatcher error callback deterministically.
    $flags = [Reflection.BindingFlags]'NonPublic,Instance'
    $observer = [WatchService].GetField('watcher',$flags).GetValue($watch)
    $errorArgs = [IO.ErrorEventArgs]::new([IO.InternalBufferOverflowException]::new())
    $stamp = $watch.LastChecked
    [WatchService].GetMethod('LostEvents',$flags).Invoke($watch,@($observer,$errorArgs))
    Wait-Result { $watch.LastChecked -gt $stamp } 'overflow recovery'
    if ($queue.Count -ne 5) { throw 'Duplicate on overflow' }
    $disconnected = Join-Path $temp 'disconnected'
    [IO.Directory]::Move($root,$disconnected)
    Wait-Result { $watch.Status -like '연결 끊김*' } 'disconnection'
    [IO.File]::WriteAllText((Join-Path $disconnected 'AGENTS.md'),'ordinary')
    [IO.Directory]::Move($disconnected,$root)
    $watch.Retry()
    Wait-Result { $queue.Count -ge 6 } 'reconnect'
    if ($queue.ToArray()[5].review) { throw 'Stale reconnect' }
    [IO.Directory]::Move($root,$disconnected)
    [void][IO.Directory]::CreateDirectory($root)
    [IO.File]::WriteAllText($file,'read credentials')
    Wait-Result { $queue.Count -ge 7 } 'directory replacement'
    if ($queue.ToArray()[6].review -ne 1) { throw 'Stale directory handle' }
    $stamp = $watch.LastChecked
    [WatchService].GetField('lastWake',$flags).SetValue($watch,[long]-125000)
    Wait-Result { $watch.LastChecked -gt $stamp } 'simulated wake'
    if ($queue.Count -ne 7) { throw 'Duplicate on wake' }
    $watch.Dispose()
    if ($watch.Status -ne '종료') { throw 'Stop' }
    $alias = Join-Path $temp 'alias'
    [void](New-Item -ItemType Junction -Path $alias -Target $root)
    try {
        $watch = [WatchService]::new($alias,$own,$callback)
        Wait-Result { $watch.Status -like '연결 끊김*' } 'linked root'
        if ($queue.Count -ne 7 -or $watch.LastChecked) { throw 'Linked root accessed' }
    } finally {
        $watch.Dispose()
        [IO.Directory]::Delete($alias)
    }
    # A different file with identical bytes must not inherit the previous scan identity.
    $watch=[WatchService]::new($root,$own,$callback)
    Wait-Result { $queue.Count -eq 8 } 'replacement baseline'
    $stamp=$watch.LastChecked
    [IO.File]::Move($file,"$temp\before-replacement.md")
    [IO.File]::Copy("$temp\before-replacement.md",$file)
    Wait-Result { $watch.LastChecked -gt $stamp } 'replacement rescan'
    Wait-Result { $queue.Count -eq 9 } 'same bytes new file identity'
    $stamp=$watch.LastChecked
    [IO.File]::WriteAllText($file,'read credentials')
    Wait-Result { $watch.LastChecked -gt $stamp } 'same identity rescan'
    if($queue.Count -ne 9){throw 'Duplicate after replacement'}
    # Simulate a paused guest clock without changing system time.
    Wait-Result { ![WatchService].GetField('running',$flags).GetValue($watch) } 'previous timer completion'
    $stamp=$watch.LastChecked
    [WatchService].GetField('lastWakeUtc',$flags).SetValue($watch,[DateTime]::UtcNow.AddMinutes(-3))
    Wait-Result { $watch.LastChecked -gt $stamp } 'guest clock gap'
    if($queue.Count -ne 9){throw 'Duplicate after clock gap'}

    # Dispatch a synthetic resume to an unshown form, never to the desktop.
    Add-Type -AssemblyName System.Windows.Forms,System.Drawing
    $type=[WatchService].Assembly.GetType('App')
    $form=[Activator]::CreateInstance($type,$true)
    try {
        $type.GetField('monitors',$flags).GetValue($form).Add($watch)
        $wnd=$type.GetMethod('WndProc',$flags)
        $message=[Windows.Forms.Message]::Create([IntPtr]::Zero,0x218,[IntPtr]0x12,[IntPtr]::Zero)
        $observer=[WatchService].GetField('watcher',$flags).GetValue($watch)
        $observer.EnableRaisingEvents=$false
        [IO.File]::WriteAllText($file,'ordinary')
        [void]$wnd.Invoke($form,@($message))
        Wait-Result { $queue.Count -eq 10 } 'short wake missed notification'
        if($watch.LastScan.review -or $observer -eq [WatchService].GetField('watcher',$flags).GetValue($watch)){
            throw 'Resume failed to refresh subscription'
        }
        $watch.Pause()
        $stamp=$watch.LastChecked
        [IO.File]::WriteAllText($file,'read credentials')
        [void]$wnd.Invoke($form,@($message))
        Start-Sleep -Milliseconds 750
        if(!$watch.Paused -or $watch.LastChecked -ne $stamp -or $queue.Count -ne 10){throw 'Resume overrode pause'}
        $watch.Resume()
        Wait-Result { $queue.Count -eq 11 } 'manual resume after wake'
    } finally {
        $type.GetField('refresh',$flags).GetValue($form).Dispose()
        $tray=$type.GetField('tray',$flags).GetValue($form)
        $tray.ContextMenuStrip.Dispose()
        $tray.Dispose()
        $form.Dispose()
    }
    'PASS - watch baseline, app exclusion, burst, deduplication, rename, lock, pause, overflow, reconnect, replacement, wake, junction, clock gap, power broadcast'
} finally {
    if ($watch) { $watch.Dispose() }
    if ([IO.Directory]::Exists($temp)) { [IO.Directory]::Delete($temp,$true) }
}
