param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path $Exe).Path)
$dir=Join-Path ([IO.Path]::GetTempPath()) ('dk-recovery-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($dir)
function Assert-Blocked([scriptblock]$action) {
    try { [void](& $action) } catch {return}
    throw 'Expected refusal'
}
function Test-ChangedAccess($path,[scriptblock]$check) {
    $changed=[IO.File]::GetAccessControl($path)
    $rule=[Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new('S-1-5-19'),'Read','Allow')
    $changed.AddAccessRule($rule)
    [IO.File]::SetAccessControl($path,$changed)
    try { & $check } finally {
        $changed.RemoveAccessRuleSpecific($rule)
        [IO.File]::SetAccessControl($path,$changed)
    }
}
function Interrupt($vault,$point) {
    $callback=[Action[string]]{param($phase) if($phase -eq $point){throw "interrupted $point"}}.GetNewClosure()
    $vault.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($vault,$callback)
}
try {
    $root=Join-Path $dir 'vault'
    $v=[Vault]::new($root)
    $item=$v.SeparateTrial()
    $id=$item.Id
    $src=$item.OriginalPath
    $held="$root\$id.held"
    if (!$item.IsSeparated -or (Test-Path $src) -or (Get-FileHash $held).Hash -eq $item.Sha256 -or !$v.Verify($id)){throw 'Separation'}
    $encrypted=[IO.File]::ReadAllBytes($held)
    if([Text.Encoding]::UTF8.GetString($encrypted).Contains('DK AI Guard synthetic isolation only')){throw 'Held plaintext'}
    $plain=[Security.Cryptography.ProtectedData]::Unprotect($encrypted,[Text.Encoding]::UTF8.GetBytes("DK AI Guard/vault/1/$id.held"),[Security.Cryptography.DataProtectionScope]::CurrentUser)
    if([Text.Encoding]::UTF8.GetString($plain) -ne ("DK AI Guard synthetic isolation only"+[char]10+[IO.Path]::GetFileName($src)+[char]10)){throw 'Sealed data'}
    [IO.File]::WriteAllText($held,'damaged')
    if($v.Verify($id)){throw 'Damaged envelope accepted'}
    Assert-Blocked {$v.Restore($id,$src)}
    [IO.File]::WriteAllBytes($held,$encrypted)
    Test-ChangedAccess $held {
        if($v.Verify($id) -or $v.List()[0].Sha256){throw 'Shared held file accepted'}
        Assert-Blocked {$v.Restore($id,"$dir\unsafe.md")}
    }
    [IO.File]::WriteAllText($src,'occupied')
    Assert-Blocked {$v.Restore($id,$src)}
    if ([IO.File]::ReadAllText($src) -ne 'occupied'){throw 'Overwrite'}
    [IO.File]::Move($src,"$dir\occupied.txt")
    [IO.File]::Move($held,"$dir\original.bin")
    [IO.File]::Copy("$dir\original.bin",$held)
    Assert-Blocked {$v.Restore($id,$src)}
    [IO.File]::Move($held,"$dir\replacement.bin")
    [IO.File]::Move("$dir\original.bin",$held)
    [void]$v.Restore($id,$src)
    if ((Get-FileHash $src).Hash -ne $item.Sha256 -or !$v.Verify($id) -or (Get-FileHash $held).Hash -eq $item.Sha256 -or $v.List()[0].IsSeparated){throw 'Return'}
    foreach($point in 'verified','prepared','sealed','published'){
        $store="$dir\$point"
        $v=[Vault]::new($store)
        Interrupt $v $point
        Assert-Blocked {$v.SeparateTrial()}
        $v=[Vault]::new($store)
        $item=$v.List()[0];$id=$item.Id
        if(!$v.Verify($id) -or $item.NeedsRecovery -ne ($point -ne 'verified')){throw "Unrecognized $point"}
        if ($point -eq 'published'){
            $held="$store\$id.held"
            $lock=[IO.File]::Open($held,'Open','Read','None')
            try { Assert-Blocked {$v.Recover($id)} } finally { $lock.Dispose() }
            Assert-Blocked {$v.Restore($id,$item.OriginalPath)}
        }
        if($point -eq 'sealed' -and (!(Test-Path "$store\$id.held") -or !(Test-Path $item.OriginalPath))){throw 'Unverified discard'}
        [void]$v.Recover($id)
        $count=$v.History($id).Length
        [void]$v.Recover($id)
        if ($v.History($id).Length -ne $count -or $v.List()[0].NeedsRecovery){throw 'Repeat recovery'}
        if ($point -eq 'published'){
            if(!$v.List()[0].IsSeparated){throw 'Separation receipt'}
            Interrupt $v 'published'
            Assert-Blocked {$v.Restore($id,$item.OriginalPath)}
            $v=[Vault]::new($store)
            if(!$v.List()[0].NeedsRecovery){throw 'Return receipt'}
            [void]$v.Recover($id)
        }
        if ((Get-FileHash $item.OriginalPath).Hash -ne $item.Sha256 -or $v.List()[0].IsSeparated){throw "Original missing $point"}
    }
    # Change the encrypted backup between verification and the attempted separation.
    $raceStore="$dir\race"
    $race=[Vault]::new($raceStore)
    $callback=[Action[string]]{
        param($phase)
        if($phase -eq 'verified'){
            $backup=Get-ChildItem $raceStore -Filter '*.dkv'
            [IO.File]::WriteAllText($backup.FullName,'damaged')
        }
    }.GetNewClosure()
    $race.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($race,$callback)
    $before=@(Get-ChildItem $dir -File -Filter 'DK-Trial-*.md' | Select-Object -ExpandProperty Name)
    Assert-Blocked {$race.SeparateTrial()}
    $kept=@(Get-ChildItem $dir -File -Filter 'DK-Trial-*.md' | Where-Object Name -notin $before)
    if ($kept.Count -ne 1 -or (Get-ChildItem $raceStore -Filter '*.held') -or $race.List()[0].Sha256){throw 'Backup changed before move'}

    # Simulate a competing create at the publish boundary. Never replace its bytes.
    $collision="$dir\collision.md"
    $contest=[Vault]::new($store)
    $compete=[Action[string]]{
        param($phase)
        if($phase -eq 'prepared'){
            [IO.File]::WriteAllText($collision,'concurrent writer')
        }
    }.GetNewClosure()
    $contest.GetType().GetProperty('Checkpoint',[Reflection.BindingFlags]'NonPublic,Instance').SetValue($contest,$compete)
    Assert-Blocked {$contest.Restore($id,$collision)}
    if ([IO.File]::ReadAllText($collision) -ne 'concurrent writer' -or $v.List()[0].NeedsRecovery -or
        (Get-ChildItem $dir -File -Filter '*.pending')) {throw 'Publish collision'}

    # A receipt write failure must be distinguishable from failure to publish.
    $missing=[Vault]::new("$dir\missing")
    $sample=$missing.SeparateTrial()
    [IO.File]::Move("$dir\missing\$($sample.Id).held","$dir\kept.held")
    if(!$missing.List()[0].HeldMissing -or !$missing.Verify($sample.Id)){throw 'Verified backup inaccessible'}
    Assert-Blocked {$missing.Restore($sample.Id,$sample.OriginalPath)}
    [void]$missing.Restore($sample.Id,"$dir\rescued.md")
    if((Test-Path $sample.OriginalPath) -or (Get-FileHash "$dir\rescued.md").Hash -ne $sample.Sha256){throw 'Rescue failed'}
    $dest="$dir\alternate.md"
    Interrupt $v 'published'
    $published=$false
    try { [void]$v.Restore($id,$dest) } catch [VaultReceiptException] { $published=$true }
    if (!$published) {throw 'Missing receipt exception'}
    $v=[Vault]::new($store)
    if(!$v.List()[0].NeedsRecovery -or (Get-FileHash $dest).Hash -ne $item.Sha256){throw 'Published copy'}
    Test-ChangedAccess $dest {
        $before=@(Get-ChildItem $store -Filter '*.result').Count
        Assert-Blocked {$v.Recover($id)}
        if(!$v.List()[0].NeedsRecovery -or @(Get-ChildItem $store -Filter '*.result').Count -ne $before){throw 'Unsafe receipt'}
    }
    [IO.File]::Move($dest,"$dir\real.md")
    [IO.File]::Copy("$dir\real.md",$dest)
    Assert-Blocked {$v.Recover($id)}
    [IO.File]::Move($dest,"$dir\other.md")
    [IO.File]::Move("$dir\real.md",$dest)
    [void]$v.Recover($id)
    if($v.List()[0].NeedsRecovery){throw 'Alternate receipt'}
    $intent=Get-ChildItem $store -Filter '*.intent' | Select-Object -First 1
    [IO.File]::WriteAllText($intent.FullName,'damaged')
    Assert-Blocked {$v.Recover($id)}
    if($v.List()[0].Sha256){throw 'Malformed journal'}
    'PASS - synthetic separation, identity, collision, checkpoints, replay, locks, return, alternate recovery and tamper'
} finally {
    if ([IO.Directory]::Exists($dir)){[IO.Directory]::Delete($dir,$true)}
}
