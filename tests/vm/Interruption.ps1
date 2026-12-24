# Windows PowerShell 5.1 on the designated VMware test guest only.
param([Parameter(Mandatory=$true)][string]$Exe)
$ErrorActionPreference='Stop'
if ((Get-CimInstance Win32_ComputerSystem).Manufacturer -notlike '*VMware*') {throw 'VMware only'}
$exe=(Resolve-Path -LiteralPath $Exe).Path
$r=Join-Path $env:LOCALAPPDATA ('CodexVM\Temp\guard-interrupt-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $r)
if ($exe.Contains("'") -or $r.Contains("'") -or $r.Contains('"')) {throw 'Unsupported quoted path'}
[void][Reflection.Assembly]::LoadFile($exe)
function Interrupt-Child($stage,$task){
$body=@"
[void][Reflection.Assembly]::LoadFile('$exe')
`$ErrorActionPreference='Stop'
`$v=[Vault]::new('$store')
`$cb=[Action[string]]{param(`$phase) if(`$phase -eq '$stage'){[Environment]::Exit(72)}}
`$v.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue(`$v,`$cb)
$task
"@
$code=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($body))
$p=Start-Process powershell.exe -WindowStyle Hidden -ArgumentList "-NoProfile -NonInteractive -EncodedCommand $code" -PassThru
if(!$p.WaitForExit(18000) -or $p.ExitCode -ne 72){throw "exit $($p.ExitCode) $stage $point"}
}
foreach($point in 'verified','prepared','sealed','published'){
$store="$r\trial-$point"
Interrupt-Child $point '$v.SeparateTrial()'
$v=[Vault]::new($store)
$item=$v.List()[0]
if(!$item.Sha256 -or $item.NeedsRecovery -ne ($point -ne 'verified')){throw 'status'}
$id=$item.Id
$v.Recover($id)
if($point -eq 'published'){
 if(!$v.List()[0].IsSeparated -or (Test-Path $item.OriginalPath)){throw 'separation'}
 Interrupt-Child 'published' ('$v.Restore("'+$id+'","'+$item.OriginalPath+'")')
 $v=[Vault]::new($store)
 if(!$v.List()[0].NeedsRecovery){throw 'restore pending'}
 $v.Recover($id)
}
if((Get-FileHash $item.OriginalPath).Hash -ne $item.Sha256 -or $v.List()[0].NeedsRecovery -or $v.List()[0].IsSeparated){throw 'return'}
"PASS $point origin confirmed"
}
foreach($point in 'prepared','staged','restore.partial','published'){
$alt="$r\trial-$point.md"
Interrupt-Child $point ('$v.Restore("'+$id+'","'+$alt+'")')
$v=[Vault]::new($store)
if(!$v.List()[0].NeedsRecovery){throw 'alternate pending'}
if($point -eq 'staged'){
    if ($v.StagedTarget($id) -ne $alt -or (Test-Path $alt)){throw 'missing staged file'}
    $pending=(Get-ChildItem $r -File -Filter '*.pending').FullName
    if((Get-Item $pending).Length -ne 0){throw 'Plaintext reservation'}
    $acl=Get-Acl -LiteralPath $pending
    $owner=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $entries=@($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
    if (!$acl.AreAccessRulesProtected -or $entries.Count -ne 1 -or !$owner.Equals($entries[0].IdentityReference)) {throw 'staging ACL'}
    $shared=[IO.File]::GetAccessControl($pending)
    $rule=[Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new('S-1-5-19'),'Read','Allow')
    $shared.AddAccessRule($rule)
    [IO.File]::SetAccessControl($pending,$shared)
    try{
        foreach($action in { $v.StagedTarget($id) },{ $v.ResumeRestore($id,$alt) }){
            $blocked=$false
            try{[void](& $action)}catch{$blocked=$true}
            if(!$blocked -or (Test-Path $alt) -or !$v.List()[0].NeedsRecovery){throw 'Changed staging permissions'}
        }
    }finally{
        $shared.RemoveAccessRuleSpecific($rule)
        [IO.File]::SetAccessControl($pending,$shared)
    }
    $refused=$false
    try{[void]$v.Recover($id)}catch{$refused=$true}
    if(!$refused -or !$v.List()[0].NeedsRecovery){throw 'silent finish'}
    [IO.File]::Move($pending,"$r\original.tmp")
    [IO.File]::Copy("$r\original.tmp",$pending)
    $refused=$false
    try{$v.ResumeRestore($id,$alt)}catch{$refused=$true}
    if(!$refused -or (Test-Path $alt)){throw 'replacement accepted'}
    [IO.File]::Move($pending,"$r\replacement.tmp")
    [IO.File]::Move("$r\original.tmp",$pending)
    [IO.File]::WriteAllText($alt,'occupied')
    $refused=$false
    try{$v.ResumeRestore($id,$alt)}catch{$refused=$true}
    if(!$refused -or [IO.File]::ReadAllText($alt) -ne 'occupied'){throw 'overwritten'}
    [IO.File]::Move($alt,"$r\occupied.tmp")
    $v.ResumeRestore($id,$alt)
    if((Get-FileHash $alt).Hash -ne $item.Sha256){throw 'invalid resume'}
}else{[void]$v.Recover($id)}
if($point -in 'prepared','restore.partial' -and (Test-Path $alt)){throw 'early'}
if($point -eq 'published' -and (Get-FileHash $alt).Hash -ne $item.Sha256){throw 'alternate'}
if($v.List()[0].NeedsRecovery){throw 'pending'}
"PASS alternate $point"
}
foreach($point in 'detected','verified','sealed','published'){
    $store="$r\action-$point"
    $prior=@(Get-ChildItem $r -Directory -Filter 'DK-Action-*'|Select-Object -ExpandProperty Name)
    Interrupt-Child $point '$v.RunActionTrial($true,$true,[Threading.CancellationToken]::None)'
    $created=@(Get-ChildItem $r -Directory -Filter 'DK-Action-*'|Where-Object {$_.Name -notin $prior})
    if($created.Count -ne 1){throw 'trial scope'}
    $path=Join-Path $created[0].FullName 'SKILL.md'
    $v=[Vault]::new($store)
    if($point -eq 'detected'){
        if($v.List().Length){throw 'premature copy'}
    }else{
        $item=$v.List()[0]
        if($item.OriginalPath -ne $path -or $item.NeedsRecovery -ne ($point -ne 'verified')){throw 'trial record'}
        if($item.NeedsRecovery){[void]$v.Recover($item.Id)}
        $item=$v.List()[0]
        if($item.NeedsRecovery -or $item.IsSeparated -ne ($point -eq 'published')){throw 'trial reconcile'}
        if($item.IsSeparated){
            if(Test-Path $path){throw 'unexpected source'}
            [void]$v.Restore($item.Id,$path)
        }
    }
    if([IO.File]::ReadAllText($path) -cne 'DK AI Guard synthetic confirmation v1'){throw 'trial bytes'}
    "PASS auto $point"
}
$store="$r\streams"
$v=[Vault]::new($store)
$source="$r\sample.md"
[IO.File]::WriteAllText($source,'synthetic only')
Set-Content -LiteralPath $source -Stream GuardFixture -Value 'fixture'
$i=$v.Save($source,(Get-FileHash $source).Hash,'test','1')
$id=$i.Id
foreach($point in 'restore.stream','staged','published'){
    $alt="$r\stream-$point.md"
    Interrupt-Child $point ('$v.Restore("'+$id+'","'+$alt+'")')
    $v=[Vault]::new($store)
    if(!$v.List()[0].NeedsRecovery){throw 'Missing stream operation'}
    if($point -eq 'staged'){
        $pending=(Get-ChildItem $r -File -Filter '*.pending').FullName
        if(@(Get-Item -LiteralPath $pending -Stream '*').Count -ne 1){throw 'Staged data'}
        Set-Content -LiteralPath $pending -Stream GuardAdded -Value 'unexpected'
        foreach($task in {$v.StagedTarget($id)},{$v.ResumeRestore($id,$alt)},{$v.Recover($id)}){
            $blocked=$false
            try{[void](& $task)}catch{$blocked=$true}
            if(!$blocked -or (Test-Path $alt)){throw 'Changed reservation accepted'}
        }
        Remove-Item -LiteralPath $pending -Stream GuardAdded
        $v.ResumeRestore($id,$alt)
    }else{[void]$v.Recover($id)}
    if($point -eq 'restore.stream'){
        if(Test-Path $alt){throw 'Partial stream residue'}
    }elseif((Get-FileHash $alt).Hash -ne $i.Sha256 -or (Get-Content -LiteralPath $alt -Stream GuardFixture) -ne 'fixture'){
        throw 'Stream mismatch'
    }
    if($v.List()[0].NeedsRecovery -or !$v.Verify($id)){throw 'Unsettled stream operation'}
    "PASS stream $point"
}
if(Get-ChildItem $r -File -Filter '*.pending'){throw 'residue'}

"PASS - generated cases retained for inspection in " + (Split-Path $r -Leaf)
