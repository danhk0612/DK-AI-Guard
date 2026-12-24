# Dedicated VMware guest only. Retains trial records for inspection.
param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference='Stop'
if((Get-CimInstance Win32_ComputerSystem).Manufacturer -notlike '*VMware*' -or
    (Get-Process DK-AI-Guard -ErrorAction SilentlyContinue)){throw 'Requires idle VMware test profile'}
$exe=(Resolve-Path -LiteralPath $Exe).Path
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms
$ae=[Windows.Automation.AutomationElement]
function Named($el,$name){$el.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new($ae::NameProperty,$name))}

$homeDir="$env:LOCALAPPDATA\DK-AI-Guard"
$vault="$homeDir\Quarantine"
if((Test-Path $homeDir) -and ((Get-ChildItem $homeDir -Filter 'DK-Action-*') -or (Test-Path $vault) -or (Test-Path "$homeDir\settings.dat") -or (Get-ChildItem $homeDir -Filter 'DK-Trial-*.md') -or ((Get-Item $homeDir).Attributes -band [IO.FileAttributes]::ReparsePoint))){throw 'existing'}
[void][Reflection.Assembly]::LoadFile($exe)
$p=Start-Process $exe -PassThru
try{
[void]$p.WaitForInputIdle(8000);Start-Sleep -Seconds 1;$p=Get-Process -Id $p.Id
if($p.Path -ne $exe -or $p.MainWindowTitle -ne 'DK AI Guard'){throw 'wrong window'}
$w=$ae::FromHandle($p.MainWindowHandle)
function Find-Guard($name,$role){
for($j=0;$j -lt 15;$j++){
 $el=Named $w $name
 if($el -and $el.Current.ProcessId -eq $p.Id -and $el.Current.ControlType.ProgrammaticName -eq "ControlType.$role"){return $el}
 Start-Sleep -Milliseconds 100
}
throw "missing $role"
}
function Click-Guard($name){
 $btn=Find-Guard $name Button
 $btn.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
 Start-Sleep -Milliseconds 300
 "invoke $name"
}


function Confirm-Guard($phrase,$action){
 $reader=Find-Guard '작업 내용' Edit
 if(!$reader.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value.Contains($phrase)){throw 'message'}
 $cancel=Find-Guard '취소' Button
 if(!$cancel.Current.HasKeyboardFocus){throw 'default'}
 Click-Guard $action
 Start-Sleep -Milliseconds 700
}
function Approve-Trial($mode){
 $reader=Find-Guard '작업 내용' Edit
 $message=$reader.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
 $target=($message.Trim() -split '\r?\n')[-1]
 if(!$message.Contains('TEST001') -or !$message.Contains('60초') -or
    (Split-Path (Split-Path $target)) -ne $homeDir -or
    $target -notmatch '\\DK-Action-[a-f0-9]{32}\\SKILL\.md$' -or (Test-Path $target)){throw 'scope'}
 $script:approvedPath=$target
 $button=Find-Guard "$mode 시험 시작" Button
 $box=Find-Guard "$mode 격리 시험 1회에 동의합니다" CheckBox
 $toggle=$box.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
 if($button.Current.IsEnabled -or $toggle.Current.ToggleState -ne 'Off'){throw 'default opt-in'}
 foreach($expected in $true,$false,$true){
  $toggle.Toggle()
  Start-Sleep -Milliseconds 150
  if($button.Current.IsEnabled -ne $expected){throw 'consent toggle'}
 }
 Click-Guard "$mode 시험 시작"
}
Click-Guard '설정'
$show=Find-Guard '합성 시험 도구 표시' CheckBox
$showToggle=$show.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
if($showToggle.Current.ToggleState -ne 'Off'){throw 'Trial tools default'}
$showToggle.Toggle()
Click-Guard '격리함'
Click-Guard '자동 격리 시험'
Confirm-Guard '추가 확인 없이' '취소'
if((Test-Path $vault) -or (Get-ChildItem $homeDir -Filter 'DK-Action-*')){throw 'cancel'}
"PASS default cancel no writes"
Click-Guard '자동 격리 시험'
Approve-Trial '자동'
Click-Guard '시험 중지'
Start-Sleep -Seconds 2
$v=[Vault]::new($vault)
if($v.List().Length){throw 'stop'}
"PASS stopped before isolation"
foreach($mode in '수동','자동'){
 Click-Guard "$mode 격리 시험"
 Approve-Trial $mode
 Start-Sleep -Seconds 3
 $items=@($v.List()|Where-Object IsSeparated)
 if($items.Count -ne 1){throw 'separation'}
 $item=$items[0]
 if($item.OriginalPath -cne $approvedPath -or $item.Reason -notlike "$mode*" -or !$item.IsTrial -or !$v.Verify($item.Id) -or (Test-Path $item.OriginalPath)){throw 'unexpected'}
 Click-Guard '원래 위치 복원'
 Confirm-Guard 'TEST001' '복원 진행'
 Start-Sleep 1
 if(($v.List()|Where-Object IsSeparated) -or (Get-FileHash $item.OriginalPath).Hash -ne $item.Sha256 -or [IO.File]::ReadAllText($item.OriginalPath) -cne 'DK AI Guard synthetic confirmation v1'){throw 'restore'}
 "PASS $mode separated and restored"
}
Click-Guard '설정'
Click-Guard '오탐 의심 · 시험 보류'
Click-Guard '격리함'
$count=@(Get-ChildItem $homeDir -Filter 'DK-Action-*').Count
foreach($name in '수동 격리 시험','자동 격리 시험','합성 격리 시험'){
 Click-Guard $name
 if((Named $w '작업 내용') -or $v.List().Length -ne 2 -or @(Get-ChildItem $homeDir -Filter 'DK-Action-*').Count -ne $count){throw 'hold'}
}
'PASS opt-in reset, exact target, session hold'
}finally{
    if(!$p.HasExited -and $p.Path -eq $exe){
        if($w){
            $cancel=Named $w '취소'
            if($cancel){
                $cancel.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                Start-Sleep -Milliseconds 400
            }
        }
        $p.Refresh()
        [void]$p.CloseMainWindow()
        if(!$p.WaitForExit(4000)){throw 'Guest window did not close'}
    }
}
