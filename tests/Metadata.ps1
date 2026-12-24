param([string]$Exe=(Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-meta-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $root)
$created=[datetime]::UtcNow.AddYears(-3).AddTicks(-27)
$modified=$created.AddDays(2).AddTicks(367)
$access=$modified.AddHours(6)
function Assert-Metadata($path,$expected){
    $info=Get-Item -Force -LiteralPath $path
    if($info.CreationTimeUtc -ne $created -or $info.LastWriteTimeUtc -ne $modified){throw "Time mismatch $expected"}
    if(($info.Attributes -band 0x2021) -ne $expected){throw "Attributes $($info.Attributes) expected $expected"}
    if((Get-FileHash $path).Hash -ne $hash){throw 'Hash mismatch'}
    if(!(Get-Acl -LiteralPath $path).AreAccessRulesProtected){throw 'Permissions inherited'}
}
try{
    $vault="$root\vault"
    $v=[Vault]::new($vault)
    foreach($mode in 0,32,8192,33){
        $file="$root\source$mode.md"
        [IO.File]::WriteAllText($file,"synthetic-$mode")
        $hash=(Get-FileHash $file).Hash
        [IO.File]::SetCreationTimeUtc($file,$created)
        [IO.File]::SetLastWriteTimeUtc($file,$modified)
        [IO.File]::SetLastAccessTimeUtc($file,$access)
        [IO.File]::SetAttributes($file,$(if($mode){$mode}else{128}))
        $days=if($mode){7}else{0}
        $copy=$v.Save($file,$hash,'test','1',$days)
        $v=[Vault]::new($vault)
        $i=$v.List() | Where-Object Id -eq $copy.Id
        if($i.OriginalCreatedUtc -ne $created -or $i.OriginalModifiedUtc -ne $modified -or $i.OriginalAccessUtc -ne $access){throw 'Saved dates'}
        if($i.CreatedUtc -le $modified -or [bool]$i.ExpiresUtc -ne [bool]$days -or ($days -and $i.ExpiresUtc -ne $i.CreatedUtc.AddDays(7))){throw 'Retention'}
        $target="$root\alternate$mode.md"
        [void]$v.Restore($i.Id,$target)
        Assert-Metadata $target $mode
        [IO.File]::Move($file,"$root\kept$mode.md")
        [void]$v.Restore($i.Id,$file)
        Assert-Metadata $file $mode
    }
    $test="$root\receipt.md"
    $cb=[Action[string]]{param($point)if($point -eq 'published'){throw 'simulation'}}
    $v.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($v,$cb)
    try{[void]$v.Restore($i.Id,$test);throw 'Missing interruption'}catch [VaultReceiptException]{}
    $v=[Vault]::new($vault)
    [IO.File]::SetAttributes($test,'Archive')
    $blocked=$false
    try{[void]$v.Recover($i.Id)}catch{$blocked=$true}
    if(!$blocked){throw 'Attribute change accepted'}
    [IO.File]::SetLastWriteTimeUtc($test,$modified.AddSeconds(1))
    [IO.File]::SetAttributes($test,33)
    $blocked=$false
    try{[void]$v.Recover($i.Id)}catch{$blocked=$true}
    if(!$blocked){throw 'Timestamp change accepted'}
    [IO.File]::SetAttributes($test,'Archive')
    [IO.File]::SetLastWriteTimeUtc($test,$modified)
    [IO.File]::SetAttributes($test,33)
    [void]$v.Recover($i.Id)
    if(($v.List()|Where-Object Id -eq $i.Id).NeedsRecovery){throw 'Receipt still pending'}
    $ads="$root\streams.md"
    [IO.File]::WriteAllText($ads,'fixture')
    Set-Content -LiteralPath $ads -Stream 'GuardFixture' -Value 'fixture stream'
    $copy=$v.Save($ads,(Get-FileHash $ads).Hash,'test','1')
    if($copy.StreamCount -ne 1 -or (Get-Content -LiteralPath $ads -Stream 'GuardFixture') -ne 'fixture stream' -or $v.List().Length -ne 5){throw 'Stream safety'}
    [void]$v.Restore($copy.Id,"$root\stream-copy.md")
    if((Get-Content -LiteralPath "$root\stream-copy.md" -Stream 'GuardFixture') -ne 'fixture stream'){throw 'Missing stream'}
    'PASS - protected metadata, UTC precision, original and alternate paths, retention, receipt changes, streams'
}finally{
    foreach($f in Get-ChildItem -LiteralPath $root -File -Force){if($f.IsReadOnly){$f.IsReadOnly=$false}}
    [IO.Directory]::Delete($root,$true)
}
