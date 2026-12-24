param([string]$Exe=(Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-run-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$fixture='DK AI Guard synthetic confirmation v1'
$none=[Threading.CancellationToken]::None
function Refused([scriptblock]$op){
    try{[void](& $op)}catch{return}
    throw 'Expected refusal'
}
function Hook($vault,[scriptblock]$cb){
    $vault.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($vault,[Action[string]]$cb)
}
try{
    $outside="$root\SKILL.md"
    [IO.File]::WriteAllText($outside,$fixture)
    $hash=(Get-FileHash $outside).Hash
    $store="$root\vault"
    $v=[Vault]::new($store)
    foreach($mode in $false,$true){
        Refused {$v.RunActionTrial($mode,$false,$none)}
        Refused {$v.RunActionTrial($mode,$true,[Threading.CancellationToken]::new($true))}
    }
    if(@(Get-ChildItem $root -Filter 'DK-Action-*').Count -or $v.List().Length){throw 'Created without permission'}
    foreach($mode in $false,$true){
        $item=$v.RunActionTrial($mode,$true,$none)
        $id=$item.Id
        $path=$item.OriginalPath
        if(!$item.IsTrial -or !$item.IsSeparated -or $item.NeedsRecovery -or !$v.Verify($id) -or
            $item.Sha256 -ne $hash -or (Test-Path $path) -or $path -eq $outside){throw 'Not isolated'}
        foreach($ext in 'held','dkv'){
            if([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes("$store\$id.$ext")).Contains($fixture)){throw 'Plaintext'}
        }
        $v=[Vault]::new($store)
        [void]$v.Restore($id,$path)
        Refused {$v.Restore($id,$path)}
        if((Get-FileHash $path).Hash -ne $hash){throw 'Restore hash'}
        $s=[SkillScan]::new()
        $s.Scan($path,$true)
        if($v.PreviewAction($s.Findings[0],(Split-Path $path),$true,$false) -ne 'RESTORED'){throw 'Restore loop'}
        "PASS automatic=$mode, separation, encrypted copies, restore and suppression"
    }
    foreach($case in 'replace','stream','marker','cancel','late','space','locked','changed','history'){
        $base=[IO.Directory]::CreateDirectory("$root\$case").FullName
        $v=[Vault]::new("$base\vault")
        $stop=[Threading.CancellationTokenSource]::new()
        $state=@{hit=$false}
        Hook $v {
            param($phase)
            $point=@{locked='detected';changed='verified';history='verified';replace='detected';stream='verified';marker='sealed';cancel='detected';late='sealed';space='.held.partial'}[$case]
            if($phase -ne $point){return}
            $src=(Get-ChildItem $base -Recurse -Filter SKILL.md)[0].FullName
            switch($case){
                replace {[IO.File]::Move($src,"$base\old.md");[IO.File]::WriteAllText($src,$fixture)}
                locked {$state.handle=[IO.File]::Open($src,'Open','Read','None')}
                changed {[IO.File]::AppendAllText($src,' edited')}
                history {[IO.File]::WriteAllText("$base\vault\missing.intent.result",'orphan')}
                stream {Set-Content -LiteralPath $src -Stream NewData -Value 'extra'}
                marker {[IO.File]::WriteAllText((Join-Path (Split-Path $src) '.stignore'),'trial')}
                space {$state.hit=$true;throw [IO.IOException]::new('synthetic space',-2147024784)}
                default {$stop.Cancel()}
            }
            $state.hit=$true
        }
        try {Refused {$v.RunActionTrial(($case -in 'late','replace','history'),$true,$stop.Token)}}
        finally {if($state.handle){$state.handle.Dispose()}}
        $stop.Dispose()
        if(!$state.hit){throw "Did not reach $case"}
        $src=(Get-ChildItem $base -Recurse -Filter SKILL.md)[0].FullName
        $v=[Vault]::new("$base\vault")
        foreach($it in $v.List()){if($it.NeedsRecovery){[void]$v.Recover($it.Id)}}
        $expected=if($case -eq 'changed'){$fixture+' edited'}else{$fixture}
        if($case -eq 'stream' -and (Get-Content -LiteralPath $src -Stream NewData) -ne 'extra'){throw 'Stream lost'}
        if([IO.File]::ReadAllText($src) -cne $expected -or ($v.List()|Where-Object {$_.NeedsRecovery -or $_.IsSeparated})){throw "Source or history $case"}
        "PASS $case, original retained"
    }
    if((Get-FileHash $outside).Hash -ne $hash){throw 'Existing fixture touched'}
    'PASS - action scope and original preservation'
}finally{
    if([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}
}
