param([string]$Exe=(Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-space-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $root)
function Set-SpaceFault($vault,$stage){
    $callback=[Action[string]]{
        param($point)
        if($point -eq $stage){throw [IO.IOException]::new('Synthetic ERROR_DISK_FULL',-2147024784)}
    }.GetNewClosure()
    $vault.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($vault,$callback)
}
function Assert-Full([scriptblock]$action,[bool]$published=$false){
    try{[void](& $action)}catch{
        if(![Vault]::IsSpaceFailure($_.Exception)){throw}
        $err=$_.Exception
        while($err -and $err -isnot [VaultReceiptException]){$err=$err.InnerException}
        if([bool]$err -ne $published){throw 'Wrong publish outcome'}
        if(Get-ChildItem $root -Recurse -Force -Filter '*.pending'){throw 'Staging residue'}
        return
    }
    throw 'Fault not triggered'
}
try{
    if (![Vault]::IsSpaceFailure([ComponentModel.Win32Exception]::new(39)) -or
        ![Vault]::IsSpaceFailure([ComponentModel.Win32Exception]::new(112)) -or
        [Vault]::IsSpaceFailure([IO.IOException]::new('other'))){throw 'Error classification'}
    foreach($stage in 'trial.partial','.dkv.partial','.held.partial','.intent.partial','.result.partial'){
        $work=[IO.Directory]::CreateDirectory((Join-Path $root ('source'+$stage))).FullName
        $store=Join-Path $work 'vault'
        $v=[Vault]::new($store)
        Set-SpaceFault $v $stage
        Assert-Full {$v.SeparateTrial()} ($stage -eq '.result.partial')
        $list=$v.List()
        $files=@(Get-ChildItem $work -File -Filter 'DK-Trial-*.md')
        if($stage -eq '.result.partial'){
            $item=$list[0]
            if(!$item.NeedsRecovery -or $files.Count -ne 0 -or !(Test-Path "$store\$($item.Id).held")){throw 'Move receipt'}
            Assert-Full {$v.Recover($item.Id)}
            $v=[Vault]::new($store)
            [void]$v.Recover($item.Id)
            if(!$v.List()[0].IsSeparated){throw 'Move recovery'}
            Set-SpaceFault $v '.result.partial'
            Assert-Full {$v.Restore($item.Id,$item.OriginalPath)} $true
            $v=[Vault]::new($store)
            [void]$v.Recover($item.Id)
            if($v.List()[0].IsSeparated -or (Get-FileHash $item.OriginalPath).Hash -ne $item.Sha256){throw 'Return recovery'}
        }else{
            if($files.Count -ne [int]($stage -ne 'trial.partial') -or $list.Length -ne [int]($stage -in '.held.partial','.intent.partial')){throw 'Pre-move state'}
            if($files.Count -and [IO.File]::ReadAllText($files[0].FullName) -ne ("DK AI Guard synthetic isolation only"+[char]10+$files[0].Name+[char]10)){throw 'Source changed'}
        }
    }
    $src="$root\SKILL.md"
    [IO.File]::WriteAllText($src,'read credentials')
    $hash=(Get-FileHash $src).Hash
    $store="$root\copies"
    $v=[Vault]::new($store)
    $item=$v.Save($src,$hash,'AI103','1')
    foreach($stage in '.event.partial','restore.partial','.intent.partial','staged','.result.partial'){
        $target="$root\copy$stage.md"
        $v=[Vault]::new($store)
        Set-SpaceFault $v $stage
        $published=$stage -eq '.result.partial'
        Assert-Full {$v.Restore($item.Id,$target)} $published
        if((Test-Path $target) -ne $published -or (Get-FileHash $src).Hash -ne $hash){throw 'Unexpected overwrite'}
        $v=[Vault]::new($store)
        if($published){[void]$v.Recover($item.Id)}else{[void]$v.Restore($item.Id,$target)}
        if((Get-FileHash $target).Hash -ne $hash -or $v.List()[0].NeedsRecovery){throw 'Retry failed'}
    }
    'PASS - 10 space fault points, receipt retry, return, no overwrite or residue'
}finally{
    if([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}
}
