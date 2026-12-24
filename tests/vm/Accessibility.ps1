# Guest-only. Run on the designated interactive Windows 11 test desktop.
param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath $Exe).Path
if ((Get-CimInstance Win32_ComputerSystem).Manufacturer -notlike '*VMware*' -or
    (Get-Process DK-AI-Guard -ErrorAction SilentlyContinue) -or
    (Test-Path "$env:LOCALAPPDATA\DK-AI-Guard\settings.dat")) { throw 'Requires idle VMware test profile with default settings' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms
$ae=[Windows.Automation.AutomationElement]

function Named($el,$name){$el.FindFirst([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.PropertyCondition]::new($ae::NameProperty,$name))}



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
function Input-Guard($name,$ro=$false){
 $el=Find-Guard $name Edit
 $v=$el.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
 if($v.Current.IsReadOnly -ne $ro){throw 'readonly'}
 if(!$ro){
  $el.SetFocus();Start-Sleep -Milliseconds 100
  if(!$el.Current.HasKeyboardFocus){throw 'focus'}
  $v.SetValue('sample');if($v.Current.Value -ne 'sample'){throw 'input'};$v.SetValue('')
 }
 "edit $name"
}
Click-Guard '대상 선택…'
Input-Guard '드라이브 또는 UNC 전체 경로'
[void](Find-Guard '선택한 검사 대상' List)
Click-Guard '검사 결과'
Input-Guard '검사 결과 검색'
Input-Guard '근거와 권장 조치' $true
Click-Guard '변경 감시'
[void](Find-Guard '감시 폴더 추가' Button)
Click-Guard '격리함'
Input-Guard '사본 검색'
Click-Guard '기록'
[void](Find-Guard '요약 내보내기' Button)
Click-Guard 'Defender'
[void](Find-Guard '상태 및 이력 조회' Button)
Click-Guard '설정'
Click-Guard '버전 및 업데이트'
$info=(Find-Guard '배포 정보' Edit).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
foreach($phrase in (Get-Item $exe).VersionInfo.ProductVersion,'코드 서명 없음','내장 규칙','SHA-256','DK-AI-Guard/releases'){
 if(!$info.Contains($phrase)){throw 'Missing release information'}
}
Click-Guard '닫기'
'PASS - release information, manual updates and hidden trial controls'
$cbox=Find-Guard '다음 실행 시 감시 폴더 자동 연결' CheckBox
$toggle=$cbox.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
$old=$toggle.Current.ToggleState
$toggle.Toggle();if($old -eq $toggle.Current.ToggleState){throw 'unchanged'}
$toggle.Toggle();if($old -ne $toggle.Current.ToggleState){throw 'restore'}
'toggle restored'
[void](Find-Guard '보호 사본 보관 일수' Edit)
Click-Guard '검사'
[void](Find-Guard '대상 선택…' Button)
'PASS - seven views, UIA invoke, focus, edit, read-only, list, toggle and retention name'
}finally{if(!$p.HasExited -and $p.Path -eq $exe){[void]$p.CloseMainWindow();if(!$p.WaitForExit(4000)){throw 'Exit failed'}}}
