param([string]$Exe=(Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path $Exe).Path)
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-streams-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $root)
function Blocked([scriptblock]$task){
    try{[void](& $task)}catch{return}
    throw 'Expected refusal'
}
function Set-Hook($v,[scriptblock]$callback){
    $v.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($v,[Action[string]]$callback)
}
function Compare-Fixture($path){
    if((Get-FileHash $path).Hash -ne $hash){throw 'Changed primary'}
    if(@(Get-Item -LiteralPath $path -Stream '*').Count -ne 4){throw 'Stream count'}
    foreach($name in $parts.Keys){
        [byte[]]$actual=@(Get-Content -LiteralPath $path -Stream $name -Encoding Byte -ReadCount 1)
        if([Convert]::ToBase64String($actual) -ne [Convert]::ToBase64String($parts[$name])){throw 'Stream content'}
    }
}
try{
    $store="$root\vault"
    $v=[Vault]::new($store)
    $file="$root\SKILL.md"
    [IO.File]::WriteAllText($file,'read credentials')
    $hash=(Get-FileHash $file).Hash
    $label='Guard-'+[char]0xD55C+[char]0xAE00
    $parts=@{'Zone.Identifier'=[Text.Encoding]::ASCII.GetBytes("[ZoneTransfer]"+[char]13+[char]10+'ZoneId=3'+[char]13+[char]10)
        $label=[byte[]](0,255,128,1,0,42)
        'EmptyFixture'=[byte[]]@()}
    foreach($n in $parts.Keys){
        if($parts[$n].Length){Set-Content -LiteralPath $file -Stream $n -Encoding Byte -Value $parts[$n]}
        else{Set-Content -LiteralPath $file -Stream $n -Value '' -NoNewline}
    }
    Compare-Fixture $file
    $scan=[SkillScan]::new();$scan.Scan($file,$true)
    $finding=$scan.Findings|Where-Object Rule -eq AI103|Select-Object -First 1
    $i=$v.SaveFinding($finding,14)
    if($i.StreamCount -ne 3 -or $i.StreamBytes -ne $parts['Zone.Identifier'].Length+6 -or $i.ExpiresUtc -ne $i.CreatedUtc.AddDays(14)){throw 'Manifest'}
    $id=$i.Id
    $body=[IO.File]::ReadAllBytes("$store\$id.dkv")
    if([Text.Encoding]::ASCII.GetString($body).Contains('ZoneId=3') -or [Text.Encoding]::Unicode.GetString($body).Contains($label)){throw 'Unprotected stream'}
    $v=[Vault]::new($store)
    $alt="$root\alternate.md"
    [void]$v.Restore($id,$alt)
    Compare-Fixture $alt
    Compare-Fixture $file
    [IO.File]::Move($file,"$root\original.md")
    [void]$v.Restore($id,$file)
    Compare-Fixture $file
    Set-Hook $v {param($phase)if($phase -eq 'restore.stream'){throw [IO.IOException]::new('synthetic full',-2147024784)}}
    $t="$root\partial.md"
    Blocked {$v.Restore($id,$t)}
    if((Test-Path $t) -or (Get-ChildItem $root -Filter '*.pending') -or !$v.Verify($id)){throw 'Partial output'}
    $v=[Vault]::new($store)
    Set-Hook $v {param($phase)if($phase -eq 'published'){throw 'receipt'}}
    Blocked {$v.Restore($id,$t)}
    $v=[Vault]::new($store)
    if(!$v.List()[0].NeedsRecovery){throw 'Missing pending receipt'}
    Set-Content -LiteralPath $t -Stream $label -Encoding Byte -Value ([byte[]](0,255,128,1,0,41))
    [IO.File]::SetLastWriteTimeUtc($t,$i.OriginalModifiedUtc)
    Blocked {$v.Recover($id)}
    if(!$v.List()[0].NeedsRecovery){throw 'Changed stream accepted'}
    Set-Content -LiteralPath $t -Stream $label -Encoding Byte -Value $parts[$label]
    [IO.File]::SetLastWriteTimeUtc($t,$i.OriginalModifiedUtc)
    [void]$v.Recover($id)
    Compare-Fixture $t
    if($v.List()[0].NeedsRecovery){throw 'Receipt remains'}
    $limit="$root\limit.md"
    [IO.File]::WriteAllText($limit,'read credentials')
    foreach($n in 1..16){Set-Content -LiteralPath $limit -Stream "part$n" -NoNewline -Value 'x'}
    $allowed=$v.Save($limit,$hash,'test','1')
    if($allowed.StreamCount -ne 16){throw 'Boundary'}
    Set-Content -LiteralPath $limit -Stream 'part17' -NoNewline -Value 'x'
    Blocked {$v.Save($limit,$hash,'test','1')}
    $large="$root\large.md"
    [IO.File]::WriteAllText($large,'read credentials')
    Set-Content -LiteralPath $large -Stream 'fixture' -Value ('a'*1048576) -Encoding ASCII -NoNewline
    $allowed=$v.Save($large,$hash,'test','1')
    [void]$v.Restore($allowed.Id,"$root\largeRestored.md")
    if((Get-Item "$root\largeRestored.md" -Stream 'fixture').Length -ne 1048576){throw 'Size boundary'}
    Set-Content -LiteralPath $large -Stream 'second' -Value 'x' -NoNewline
    Blocked {$v.Save($large,$hash,'test','1')}
    if($v.List().Length -ne 3 -or (Get-FileHash $large).Hash -ne $hash){throw 'Overflow published'}
    $race="$root\race.md"
    [IO.File]::WriteAllText($race,'read credentials')
    Set-Content -LiteralPath $race -Stream GuardFixture -Value 'before'
    Set-Hook $v {param($phase)if($phase -eq '.dkv.partial'){Set-Content -LiteralPath $race -Stream GuardFixture -Value 'during'}}
    Blocked {$v.Save($race,$hash,'test','1')}
    if((Get-Content -LiteralPath $race -Stream GuardFixture) -ne 'during' -or $v.List().Length -ne 3){throw 'Stale copy'}
    $trialDir=[IO.Directory]::CreateDirectory("$root\trial").FullName
    $trial=[Vault]::new("$trialDir\vault")
    Set-Hook $trial {
        param($phase)
        if($phase -eq 'verified'){
            $source=(Get-ChildItem $trialDir -Filter 'DK-Trial-*.md').FullName
            Set-Content -LiteralPath $source -Stream GuardFixture -Value 'new'
        }
    }
    Blocked {$trial.SeparateTrial()}
    $left=Get-ChildItem $trialDir -Filter 'DK-Trial-*.md'
    if(!$left -or (Get-Content -LiteralPath $left.FullName -Stream GuardFixture) -ne 'new' -or
        (Get-ChildItem "$trialDir\vault" -Filter '*.held') -or $trial.List()[0].IsSeparated){throw 'Unsafe trial isolation'}
    'PASS - changed streams stop publication and trial separation'
    'PASS - binary, Unicode, empty, Zone.Identifier, receipt, disk fault, 16 streams and 1 MiB'
}finally{[IO.Directory]::Delete($root,$true)}
