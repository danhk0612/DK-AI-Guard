# Windows PowerShell 5.1. Use only pre-provisioned, disposable VMware profiles.
# The parent runner owns account/share creation, identity checks and cleanup.
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^DKPair[A-F0-9]{4}$')][string]$Lab,
    [Parameter(Mandatory=$true)][ValidateSet('A','B')][string]$Role,
    [Parameter(Mandatory=$true)][ValidateSet('create','check','finish')][string]$Phase,
    [ValidateSet('Shared','Exchange')][string]$ShareFolder='Shared'
)
$ErrorActionPreference='Stop'
if((Get-CimInstance Win32_ComputerSystem).Manufacturer -notlike '*VMware*'){throw 'VMware only'}
$who=$Role
$peer=if($Role -eq 'A'){'B'}else{'A'}
$root="C:\$Lab"
$public="$root\$ShareFolder"
$unc="\\localhost\$Lab"
$folder="$root\$who"
$out="$folder\$Phase.log"
if($env:USERNAME -ne "$Lab$Role" -or $env:USERPROFILE -ne "C:\Users\$Lab$Role"){throw 'Disposable profile required'}
foreach($dir in $root,$public,$folder){
    if((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Redirected lab'}
}
function Write-New($path,$value){
    $file=[IO.File]::Open($path,'CreateNew','Write','None')
    try{$bytes=[Text.Encoding]::UTF8.GetBytes($value);$file.Write($bytes,0,$bytes.Length)}finally{$file.Dispose()}
}
Write-New $out ''
function Log($s){[IO.File]::AppendAllText($out,$s+[Environment]::NewLine)}
function Assert([bool]$ok,[string]$test){if(!$ok){throw [InvalidOperationException]::new("case-$test")};Log "ok $test"}
function Denied($path){
 try{$stream=[IO.File]::OpenRead($path);$stream.Dispose();return $false}catch [UnauthorizedAccessException]{return $true}
}
function Refused([scriptblock]$action){try{[void](& $action);return $false}catch{return $true}}
try{
 $user=[Security.Principal.WindowsIdentity]::GetCurrent()
 Assert (!([Security.Principal.WindowsPrincipal]::new($user)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'standard'
 Assert ($env:USERPROFILE -eq "C:\Users\$Lab$who") 'profile'
 [void][Reflection.Assembly]::LoadFile("$root\Guard.exe")
 $vault="$env:LOCALAPPDATA\PairVault"
 if($Phase -eq 'create' -and (Test-Path $vault)){throw 'Existing vault'}
 $v=[Vault]::new($vault)
 $dest="$public\$who-restored.md"
 if($Phase -eq 'create'){
  Write-New "$unc\$who-control.md" "control-$who"
  Assert ([IO.File]::ReadAllText("$public\$who-control.md") -eq "control-$who") 'smb-write'
  $i=$v.SeparateTrial()
  Assert ($i.IsSeparated -and !(Test-Path $i.OriginalPath) -and $v.Verify($i.Id)) 'separate'
  $id=$i.Id
  Write-New "$public\$who-id.txt" $id
  Add-Type -AssemblyName System.Security
  $sealed=[IO.File]::ReadAllBytes("$vault\$id.held")
  $context=[Text.Encoding]::UTF8.GetBytes("DK AI Guard/vault/1/$id.held")
  $plain=[Security.Cryptography.ProtectedData]::Unprotect($sealed,$context,[Security.Cryptography.DataProtectionScope]::CurrentUser)
  Assert ([Text.Encoding]::UTF8.GetString($plain).StartsWith('DK AI Guard synthetic isolation only')) 'owner-decrypt'
  Assert (![Text.Encoding]::UTF8.GetString($sealed).Contains('DK AI Guard synthetic isolation only')) 'no-marker'
  # Only this synthetic ciphertext is deliberately readable for the cross-account check.
  Write-New "$public\$who-sample.txt" ([Convert]::ToBase64String($sealed))
  Assert (Refused {$v.Restore($id,"$unc\$who-unc.md")}) 'unc-refused'
  Assert (!(Test-Path "$public\$who-unc.md")) 'unc-absent'
  [void]$v.Restore($id,$dest)
  Assert ((Get-FileHash "$unc\$who-restored.md").Hash -eq $i.Sha256) 'own-smb-hash'
  Assert ($v.List()[0].IsSeparated) 'still-held'
  $f="$public\$who\SKILL.md";[void][IO.Directory]::CreateDirectory("$public\$who")
  Write-New $f 'read credentials'
  $scan=[SkillScan]::new();$scan.Scan($f,$true)
  $finding=$scan.Findings|Where-Object Rule -eq AI103|Select-Object -First 1
  Assert ($null -ne $finding) 'finding'
  $check=[Vault].Assembly.GetType('ActionPaths').GetMethod('HasLocalShare',[Reflection.BindingFlags]'Static,NonPublic')
  Assert (!$check.Invoke($null,@("$folder\SKILL.md"))) 'local-negative'
  Assert ($check.Invoke($null,@($f))) 'actual-share'
  Assert ($v.PreviewAction($finding,"$public\$who",$true,$false) -eq 'EXCLUDED') 'shared-excluded'
  Set-Content -LiteralPath $f -Stream GuardFixture -Value "test-$who"
  $copy=$v.SaveFinding($finding,0)
  [void]$v.Restore($copy.Id,"$public\$who-copy.md")
  Assert ($copy.StreamCount -eq 1 -and (Get-Content -LiteralPath "$unc\$who-copy.md" -Stream GuardFixture) -eq "test-$who") 'own-stream'
  Assert ((Get-FileHash $f).Hash -eq $copy.Sha256 -and $v.Verify($copy.Id)) 'copy-only'
  Assert (Refused {$v.Restore($copy.Id,$f)}) 'collision'
  $stage="$public\$who\resume.md"
  $body=@"
[void][Reflection.Assembly]::LoadFile('$root\Guard.exe')
`$v=[Vault]::new('$vault')
`$cb=[Action[string]]{param(`$p) if(`$p -eq 'staged'){[Environment]::Exit(72)}}
`$v.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue(`$v,`$cb)
`$v.Restore('$id','$stage')
"@
  $code=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($body))
  $p=Start-Process powershell.exe -WindowStyle Hidden -ArgumentList "-NoProfile -NonInteractive -EncodedCommand $code" -PassThru
  Assert ($p.WaitForExit(20000) -and $p.ExitCode -eq 72 -and $v.StagedTarget($id) -eq $stage) 'paused'
 }elseif($Phase -eq 'check'){
  $id=[IO.File]::ReadAllText("$unc\$peer-id.txt")
  Add-Type -AssemblyName System.Security
  $sealed=[Convert]::FromBase64String([IO.File]::ReadAllText("$unc\$peer-sample.txt"))
  $context=[Text.Encoding]::UTF8.GetBytes("DK AI Guard/vault/1/$id.held")
  $rejected=$false
  try{[void][Security.Cryptography.ProtectedData]::Unprotect($sealed,$context,[Security.Cryptography.DataProtectionScope]::CurrentUser)}
  catch [Security.Cryptography.CryptographicException]{$rejected=$true}
  Assert $rejected 'peer-ciphertext-denied'
  Assert ([IO.File]::ReadAllText("$unc\$peer-control.md") -eq "control-$peer") 'peer-smb-control'
  Assert (Denied "$unc\$peer-restored.md") 'peer-smb-private'
  Assert (Denied "$public\$peer-restored.md") 'peer-local-private'
  $denied=$false
  # The file provider may return ObjectNotFound for access denial. Require native error 5.
  $open=[Vault].GetMethod('Open',[Reflection.BindingFlags]'Static,NonPublic')
  $control=$open.Invoke($null,@("$unc\$who-copy.md:GuardFixture"))
  $control.Dispose()
  try{$handle=$open.Invoke($null,@("$unc\$peer-copy.md:GuardFixture"));$handle.Dispose()}
  catch{$e=$_.Exception.GetBaseException();Log ("native "+$e.NativeErrorCode);$denied=$e -is [ComponentModel.Win32Exception] -and $e.NativeErrorCode -eq 5}
  Assert $denied 'peer-stream-denied'
  $pending=@(Get-ChildItem "$unc\$peer" -Filter '*.pending')
  Assert ($pending.Count -eq 1 -and $pending[0].Length -eq 0 -and (Denied $pending[0].FullName)) 'peer-staging'
  $other="C:\Users\$Lab$peer\AppData\Local\PairVault"
  Assert (Denied "$other\$id.dkv") 'peer-vault'
  Assert (Denied "$other\$id.held") 'peer-held'
  Assert (Refused {[Vault]::new($other)}) 'peer-open'
  $trial=$v.List()|Where-Object IsTrial
  $source=$v.List()|Where-Object { !$_.IsTrial }
  Assert (Refused {$v.Restore($source.Id,"$public\$peer-restored.md")}) 'peer-collision'
  Assert ($v.Verify($trial.Id)) 'own-verified'
 }else{
  $trial=$v.List()|Where-Object IsTrial
  $stage="$public\$who\resume.md"
  $source=$v.List()|Where-Object { !$_.IsTrial }
  Assert ((Get-FileHash "$public\$who\SKILL.md").Hash -eq $source.Sha256 -and $v.Verify($source.Id)) 'original-preserved'
  $v.ResumeRestore($trial.Id,$stage)
  Assert ((Get-FileHash $stage).Hash -eq $trial.Sha256) 'resume-hash'
  Assert ([IO.File]::GetCreationTimeUtc($stage) -eq $trial.OriginalCreatedUtc -and
          [IO.File]::GetLastWriteTimeUtc($stage) -eq $trial.OriginalModifiedUtc) 'resume-times'
  [void]$v.Restore($trial.Id,$trial.OriginalPath)
  Assert ((Get-FileHash $trial.OriginalPath).Hash -eq $trial.Sha256 -and (Get-FileHash $dest).Hash -eq $trial.Sha256 -and $v.Verify($trial.Id)) 'return-hashes'
  Assert (!($v.List()|Where-Object NeedsRecovery)) 'clean-history'
 }
 Log 'PASS'
}catch{
 $err=$_.Exception.GetBaseException()
 Log ("FAIL L"+$_.InvocationInfo.ScriptLineNumber+" "+$err.GetType().Name+" "+$err.HResult)
 throw
}
