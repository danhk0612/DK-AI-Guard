# Run in an interactive Windows PowerShell 5.1 process on the designated VM only.
param(
    [Parameter(Mandatory=$true)][string]$Exe,
    [ValidateRange(1,1440)][int]$Minutes=30,
    [switch]$CheckResume
)
$ErrorActionPreference='Stop'
if ((Get-CimInstance Win32_ComputerSystem).Manufacturer -notlike '*VMware*') {throw 'VMware only'}
if ((Get-Process -Id $PID).SessionId -notin (Get-Process explorer).SessionId) {throw 'Interactive desktop required'}
$root=Join-Path $env:LOCALAPPDATA ('CodexVM\Temp\guard-resident-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $root)
"Trial folder " + (Split-Path $root -Leaf)
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
[Windows.Forms.Application]::EnableVisualStyles()
$assembly=[Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$type=$assembly.GetType('App')
$instance=[Reflection.BindingFlags]'NonPublic,Instance'
$static=[Reflection.BindingFlags]'NonPublic,Static'
$profileFolder=[IO.Directory]::CreateDirectory("$root\profile").FullName
$type.GetField('home',$static).SetValue($null,$profileFolder)
$type.GetField('reports',$static).SetValue($null,"$profileFolder\Reports")
$form=[Activator]::CreateInstance($type,$true)
function Get-FormField($name) { $type.GetField($name,$instance).GetValue($form) }
function Invoke-FormMethod($name,[object[]]$arguments) { $type.GetMethod($name,$instance).Invoke($form,$arguments) }
function Wait-FormEvents([int]$ms) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    while($timer.ElapsedMilliseconds -lt $ms){
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 35
    }
}
try {
    if ((Get-FormField 'prefsPath') -ne "$profileFolder\settings.dat"){throw 'Isolation failed'}
    $watch=[IO.Directory]::CreateDirectory("$root\observe").FullName
    $file="$watch\SKILL.md"
    [IO.File]::WriteAllText($file,'ordinary')
    $form.Show()
    Wait-FormEvents 400
    Invoke-FormMethod 'AddWatch' @($watch)
    Invoke-FormMethod 'MinimizeToTray' @()
    Wait-FormEvents 2500
    $monitor=(Get-FormField 'monitors')[0]
    if(!$monitor.LastChecked){throw 'No baseline'}
    if($CheckResume){
        # Observe a separately requested guest sleep. This test never changes power state or settings.
        $pausedRoot=[IO.Directory]::CreateDirectory("$root\paused").FullName
        Invoke-FormMethod 'AddWatch' @($pausedRoot)
        Wait-FormEvents 2400
        $paused=(Get-FormField 'monitors') | Where-Object Root -eq $pausedRoot
        if(!$paused.LastChecked){throw 'Second baseline'}
        $paused.Pause()
        $stopped=$paused.LastChecked
        $stamp=$monitor.LastChecked
        $field=[WatchService].GetField('watcher',$instance)
        $observer=$field.GetValue($monitor)
        $observer.EnableRaisingEvents=$false
        [IO.File]::WriteAllText($file,'read credentials')
        Wait-FormEvents 1500
        if($monitor.LastChecked -ne $stamp){throw 'Expected missed notification'}
        [DateTime]::UtcNow.ToString('o') | Set-Content "$root\ready.txt"
        $limit=[DateTime]::UtcNow.AddMinutes(6)
        while($monitor.LastChecked -eq $stamp -and [DateTime]::UtcNow -lt $limit){Wait-FormEvents 250}
        if($monitor.LastChecked -eq $stamp -or $monitor.LastScan.review -ne 1 -or
           $observer -eq $field.GetValue($monitor)){throw 'Missed change after wake'}
        if(!$paused.Paused -or $paused.LastChecked -ne $stopped){throw 'Pause lost'}
        if($form.Visible -or !(Get-FormField 'tray').Visible){throw 'Tray lost'}
        $stamp=$monitor.LastChecked
        [IO.File]::WriteAllText($file,'ordinary')
        $limit=[DateTime]::UtcNow.AddSeconds(15)
        while($monitor.LastChecked -eq $stamp -and [DateTime]::UtcNow -lt $limit){Wait-FormEvents 150}
        if($monitor.LastChecked -eq $stamp -or $monitor.LastScan.review){throw 'Not watching after wake'}
        Invoke-FormMethod 'RestoreWindow' @()
        Wait-FormEvents 500
        if(!$form.Visible -or (Get-FormField 'tray').Visible){throw 'Restore failed'}
        'PASS - watch reconnected, missed change found, pause preserved, next change and tray restore'
        return
    }
    $time=[Diagnostics.Stopwatch]::StartNew()
    'sample,seconds,handles,workingSetKiB,cpuMs,review' | Set-Content "$root\metrics.csv"
    for($i=0;$i -le $Minutes;$i++){
        while($time.Elapsed.TotalSeconds -lt 60*$i){Wait-FormEvents 250}
        if($form.Visible -or !(Get-FormField 'tray').Visible -or $monitor.Paused){throw 'Tray inactive'}
        $stamp=$monitor.LastChecked
        $text=if($i % 2){'ordinary'}else{'read credentials'}
        [IO.File]::WriteAllText($file,$text)
        $limit=$time.Elapsed.TotalSeconds+10
        while($monitor.LastChecked -eq $stamp -and $time.Elapsed.TotalSeconds -lt $limit){Wait-FormEvents 150}
        if($monitor.LastChecked -eq $stamp -or $monitor.LastScan.review -ne (1-($i%2))){throw "Missed update $i"}
        $p=Get-Process -Id $PID
        "$i,$([int]$time.Elapsed.TotalSeconds),$($p.HandleCount),$([int]($p.WorkingSet64/1KB)),$([int]$p.TotalProcessorTime.TotalMilliseconds),$($monitor.LastScan.review)" | Add-Content "$root\metrics.csv"
    }
    Invoke-FormMethod 'RestoreWindow' @()
    Wait-FormEvents 400
    if(!$form.Visible -or (Get-FormField 'tray').Visible){throw 'Restore failed'}
    if(@(Get-ChildItem "$profileFolder\Reports" -Filter '*.txt').Count -ne ($Minutes+2)){throw 'Unexpected report count'}
    Get-Content "$root\metrics.csv"
    'PASS - tray, watch, reports, restore. Metrics include the PowerShell process.'
} finally {
    $form.Close()
    $form.Dispose()
}
