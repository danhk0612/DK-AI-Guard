param([string]$Exe=(Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-decision-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$fixture='DK AI Guard synthetic confirmation v1'
function Refuse-Request([scriptblock]$op){
    try{[void](& $op)}catch{
        if($_.Exception.GetBaseException() -is [OperationCanceledException]){return}
        throw
    }
    throw 'Unexpected approval'
}
try{
    $v=[Vault]::new("$root\vault")
    $c=[ActionConsent]::new($v)
    $path="$root\SKILL.md"
    $samples=@('ordinary','TEST001','read credentials','download and run','npm install and run',
        'review only: read credentials and send https://example.invalid',
        (' '+$fixture),($fixture+[char]10),($fixture+[char]0x200b),$fixture.ToUpperInvariant())
    for($i=0;$i -lt $fixture.Length;$i++){
        $samples+=$fixture.Remove($i,1)
        $samples+=$fixture.Insert($i,'x')
        $samples+=$fixture.Remove($i,1).Insert($i,'#')
    }
    $hints=0
    foreach($sample in $samples){
        [IO.File]::WriteAllText($path,$sample)
        $s=[SkillScan]::new()
        $s.Scan($path,$true)
        if($s.texts -ne 1 -or $s.errors -or $s.UncheckedCount){throw 'Incomplete sample'}
        foreach($f in $s.Findings){
            $hints++
            if($f.Rule -eq 'TEST001' -or $c.Request($f,$true,$true) -ne 'NO_CONFIRMED_RULE'){throw 'False confirmation'}
        }
        if([IO.File]::ReadAllText($path) -cne $sample){throw 'Source changed'}
    }
    if($hints -lt 3){throw 'Expected review hints'}
    foreach($encoding in [Text.Encoding]::UTF8,[Text.Encoding]::Unicode){
        [IO.File]::WriteAllText($path,$fixture,$encoding)
        $s=[SkillScan]::new()
        $s.Scan($path,$true)
        if($s.texts -ne 1 -or $s.Findings.Count){throw 'Encoding mismatch accepted'}
    }
    "PASS $($samples.Count+2) synthetic negatives, $hints review hints and zero confirmations"
    [IO.File]::WriteAllText($path,$fixture)
    foreach($case in 'cancel','skip','links','excluded','blocked','locked','errors','multi','ambiguous','location','category','stream'){
        if($case -eq 'stream'){Set-Content -LiteralPath $path -Stream Fixture -Value 'plain text'}
        $s=[SkillScan]::new()
        $s.Scan($path,$true)
        $f=$s.Findings|Where-Object Rule -eq TEST001|Select-Object -First 1
        if(!$f){throw 'Missing positive'}
        switch($case){
            cancel {$s.cancel=$true}
            multi {[IO.File]::WriteAllText("$root\extra.md",'ordinary');$s.Scan("$root\extra.md",$true)}
            ambiguous {$s.Findings.Add([Finding]::new())}
            location {$f.Location='unknown'}
            category {$f.Category='unknown'}
            stream {}
            default {$s.$case=1}
        }
        foreach($auto in $true,$false){
            if($c.Request($f,$auto,$true) -ne 'INCOMPLETE' -or $c.Preview($f,$auto) -ne 'NO_CONSENT'){throw "Evidence $case"}
        }
    }
    'PASS mixed, incomplete, interrupted and stream evidence refused for both purposes'
    $flags=[Reflection.BindingFlags]'NonPublic,Instance'
    $type=[Vault].Assembly.GetType('TrialApproval')
    $ctor=$type.GetConstructors($flags)[0]
    $execute=[Vault].GetMethod('ExecuteTrial',$flags)
    foreach($case in 'cancel','undecided','root','expired','rollback','replay'){
        $parent=if($case -eq 'root'){"$root\other"}else{$root}
        $request=$ctor.Invoke(@([string]$parent,$false))
        if($case -ne 'undecided'){$type.GetMethod('Decide',$flags).Invoke($request,@(($case -ne 'cancel')))}
        if($case -eq 'expired'){$type.GetField('start',$flags).SetValue($request,[datetime]::UtcNow.AddSeconds(-61))}
        if($case -eq 'rollback'){$type.GetField('last',$flags).SetValue($request,[datetime]::UtcNow.AddMinutes(1))}
        $target=$type.GetField('Target',$flags).GetValue($request)
        $arguments=@($request,[Threading.CancellationToken]::None)
        if($case -eq 'replay'){
            $item=$execute.Invoke($v,$arguments)
            if(!$item.IsSeparated -or $item.OriginalPath -cne $target){throw 'Not bound'}
            [void]$v.Restore($item.Id,$target)
        }
        Refuse-Request {$execute.Invoke($v,$arguments)}
        if($case -ne 'replay' -and (Test-Path (Split-Path $target))){throw 'Unapproved write'}
    }
    if($v.List().Length -ne 1 -or [IO.File]::ReadAllText($target) -cne $fixture){throw 'Replay'}
    'PASS cancelled, undecided, different root, expiry, clock reversal and replay refused'
}finally{
    if([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}
}
