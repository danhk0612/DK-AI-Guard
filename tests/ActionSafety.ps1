param([string]$Exe=(Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-action-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $root)
function Inspect-Source($path){
    $scan=[SkillScan]::new()
    $scan.Scan($path,$true)
    $found=$scan.Findings|Where-Object Rule -eq AI103|Select-Object -First 1
    if(!$found){throw 'Missing evidence'}
    return $found
}
function Expect-Decision($value,$finding,$folder,$consent=$true,$restored=$false,$cancelled=$false){
    $result=[Policy]::PreviewFinding($finding,$folder,$consent,$restored,$cancelled)
    if($result -ne $value){throw "Expected $value, got $result"}
}
function Set-FixtureOwner($fixture){
    $entry=Get-Item -LiteralPath $fixture
    $acl=$entry.GetAccessControl()
    if(!$owner.Equals($acl.GetOwner([Security.Principal.SecurityIdentifier]))){
        $acl.SetOwner($owner)
        $entry.SetAccessControl($acl)
    }
}
try{
    # The host temp directory may grant read access to other principals.
    $owner=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $private=[Security.AccessControl.DirectorySecurity]::new()
    $private.SetOwner($owner)
    $private.SetAccessRuleProtection($true,$false)
    $private.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $owner,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
    [IO.Directory]::SetAccessControl($root,$private)
    $area=[IO.Directory]::CreateDirectory("$root\skills").FullName
    $other=[IO.Directory]::CreateDirectory("$root\skills-backup").FullName
    $path="$area\SKILL.md"
    [IO.File]::WriteAllText($path,'read credentials')
    foreach($fixture in $area,$path,$other){Set-FixtureOwner $fixture}
    $f=Inspect-Source $path
    $hash=(Get-FileHash $path).Hash
    $v=[Vault]::new("$root\vault")
    Expect-Decision NO_CONSENT $f $area $false
    Expect-Decision NO_CONSENT $f ''
    Expect-Decision RESTORED $f $area $true $true
    Expect-Decision CANCELLED $f $area $true $false $true
    Expect-Decision NO_CONFIRMED_RULE $f $area
    Expect-Decision EXCLUDED $f ([IO.Path]::GetPathRoot($area))
    # A redirected root need not have a provider's name. Do not touch real sync settings.
    $paths=[Vault].Assembly.GetType('ActionPaths')
    $flags=[Reflection.BindingFlags]'NonPublic,Static'
    $under=$paths.GetMethod('UnderRoot',$flags)
    if(!$under.Invoke($null,@($path,($area.ToUpperInvariant()+'\'))) -or
        $under.Invoke($null,@("$other\SKILL.md",$area)) -or
        !$under.Invoke($null,@($path,'relative'))){throw 'Managed root boundary'}
    # Redirect only this test process and restore the original environment in finally.
    $previousRoot=[Environment]::GetEnvironmentVariable('OneDriveCommercial','Process')
    try{
        [Environment]::SetEnvironmentVariable('OneDriveCommercial',$area,'Process')
        Expect-Decision EXCLUDED $f $area
        [Environment]::SetEnvironmentVariable('OneDriveCommercial',$other,'Process')
        Expect-Decision NO_CONFIRMED_RULE $f $area
    }finally{[Environment]::SetEnvironmentVariable('OneDriveCommercial',$previousRoot,'Process')}
    $streamDir=[IO.Directory]::CreateDirectory("$root\fixture-stream").FullName
    $streamFile="$streamDir\SKILL.md"
    [IO.File]::Copy($path,$streamFile)
    foreach($fixture in $streamDir,$streamFile){Set-FixtureOwner $fixture}
    $streamFinding=Inspect-Source $streamFile
    Expect-Decision NO_CONFIRMED_RULE $streamFinding $streamDir
    Set-Content -LiteralPath $streamFile -Stream GuardFixture -Value 'alternate test'
    Expect-Decision EXCLUDED $streamFinding $streamDir
    if((Get-FileHash $streamFile).Hash -ne $hash){throw 'Alternate stream test changed primary bytes'}
    $managed=$paths.GetMethod('ManagedAttributes',$flags)
    foreach($bits in 0x40000,0x80000,0x100000,0x400000,0x1000,0x400){
        if(!$managed.Invoke($null,@([Enum]::ToObject([IO.FileAttributes],$bits)))){throw 'Cloud attribute'}
    }
    if($managed.Invoke($null,@([IO.FileAttributes]::Archive))){throw 'Ordinary archive bit'}
    foreach($name in 'OneDrive - Fixture','DrOpBoX','FileHistory','WindowsImageBackup','Backup','Shared','Sync','BackupNotes'){
        $base=[IO.Directory]::CreateDirectory("$root\$name\private").FullName
        $sample="$base\SKILL.md"
        [IO.File]::WriteAllText($sample,'read credentials')
        foreach($fixture in $base,$sample){Set-FixtureOwner $fixture}
        $decision=if($name -eq 'BackupNotes'){'NO_CONFIRMED_RULE'}else{'EXCLUDED'}
        Expect-Decision $decision (Inspect-Source $sample) $base
        if((Get-FileHash $sample).Hash -ne $hash){throw 'Changed managed source'}
    }
    # The managed root has no provider name and is outside the approved subtree.
    $anonymous=[IO.Directory]::CreateDirectory("$root\fixture-721").FullName
    $nested=[IO.Directory]::CreateDirectory("$anonymous\work\skills").FullName
    $candidatePath="$nested\SKILL.md"
    [IO.File]::Copy($path,$candidatePath)
    foreach($fixture in $nested,$candidatePath){Set-FixtureOwner $fixture}
    $candidateFinding=Inspect-Source $candidatePath
    [IO.File]::WriteAllText("$anonymous\.stfolder.txt",'ordinary')
    Expect-Decision NO_CONFIRMED_RULE $candidateFinding $nested
    foreach($marker in '.STFOLDER','.stignore','.stversions','.dropbox','.dropbox.cache','.sync','.syncignore','.duplicacy','kopia.repository'){
        $entryPath=Join-Path $anonymous $marker
        if($marker -in '.STFOLDER','.stversions','.dropbox.cache','.sync','.duplicacy'){
            [void][IO.Directory]::CreateDirectory($entryPath)
            Expect-Decision EXCLUDED $candidateFinding $nested
            [IO.Directory]::Move($entryPath,"$entryPath.old")
        }else{
            $handle=[IO.File]::Open($entryPath,'CreateNew','Write','None')
            try{Expect-Decision EXCLUDED $candidateFinding $nested}finally{$handle.Dispose()}
            [IO.File]::Move($entryPath,"$entryPath.old")
        }
        Expect-Decision NO_CONFIRMED_RULE $candidateFinding $nested
    }
    [IO.File]::WriteAllText("$anonymous\config",'ordinary')
    foreach($name in 'index','data'){[void][IO.Directory]::CreateDirectory("$anonymous\$name")}
    Expect-Decision NO_CONFIRMED_RULE $candidateFinding $nested
    [void][IO.Directory]::CreateDirectory("$anonymous\snapshots")
    Expect-Decision EXCLUDED $candidateFinding $nested
    Expect-Decision NO_CONFIRMED_RULE $f $area
    if((Get-FileHash $candidatePath).Hash -ne $hash){throw 'Changed managed subtree'}
    [IO.File]::Copy($path,"$other\SKILL.md")
    Expect-Decision EXCLUDED (Inspect-Source "$other\SKILL.md") $area
    foreach($candidate in $path,$area){
        $entry=Get-Item -LiteralPath $candidate
        $changed=$entry.GetAccessControl()
        $rule=[Security.AccessControl.FileSystemAccessRule]::new(
            [Security.Principal.SecurityIdentifier]::new('S-1-5-19'),'Read','Allow')
        $changed.AddAccessRule($rule)
        $entry.SetAccessControl($changed)
        try{Expect-Decision EXCLUDED $f $area}finally{
            $changed.RemoveAccessRuleSpecific($rule)
            $entry.SetAccessControl($changed)
        }
    }
    $lock=[IO.File]::Open($path,'Open','Read','None')
    try{Expect-Decision EXCLUDED $f $area}finally{$lock.Dispose()}
    $attrs=[IO.File]::GetAttributes($path)
    [IO.File]::SetAttributes($path,($attrs -bor [IO.FileAttributes]::ReadOnly))
    try{Expect-Decision EXCLUDED $f $area}finally{[IO.File]::SetAttributes($path,$attrs)}
    $link="$root\second.md"
    [void](New-Item -ItemType HardLink -Path $link -Target $path)
    try{Expect-Decision EXCLUDED $f $area}finally{[IO.File]::Delete($link)}
    $junction="$area\linked"
    [void](New-Item -ItemType Junction -Path $junction -Target $area)
    try{
        $f.Path="$junction\SKILL.md"
        Expect-Decision EXCLUDED $f $area
    }finally{[IO.Directory]::Delete($junction)}
    foreach($p in '\\invalid\share\SKILL.md',"$area\..\skills\SKILL.md",($path+':stream')){
        $f.Path=$p
        Expect-Decision EXCLUDED $f $area
    }
    $f.Path=$path
    if($v.List().Length -or (Get-FileHash $path).Hash -ne $hash){throw 'Preview changed source'}
    Expect-Decision NO_CONFIRMED_RULE $f $area
    [IO.File]::Move($path,"$root\old.md")
    [IO.File]::Copy("$root\old.md",$path)
    Expect-Decision EXCLUDED $f $area
    $new=Inspect-Source $path
    [IO.File]::WriteAllText($path,'changed')
    Expect-Decision EXCLUDED $new $area
    if($v.List().Length -or [IO.File]::ReadAllText($path) -ne 'changed' -or (Get-FileHash "$root\old.md").Hash -ne $hash){throw 'Mutation'}
    # A verified restore is scoped to the same full path and digest only.
    $copy=$v.Save("$root\old.md",$hash,'test','1')
    $target="$other\SKILL.md"
    [IO.File]::Move($target,"$root\old-copy.md")
    [void]$v.Restore($copy.Id,$target)
    $restored=Inspect-Source $target
    if($v.PreviewAction($restored,$other,$true,$false) -ne 'RESTORED'){throw 'Restore history'}
    if($v.PreviewAction($restored,$other,$false,$false) -ne 'NO_CONSENT'){throw 'Consent precedence'}
    if($v.PreviewAction($restored,$other,$true,$true) -ne 'CANCELLED'){throw 'Cancel precedence'}
    [IO.File]::WriteAllText($target,'read credentials again')
    if($v.PreviewAction((Inspect-Source $target),$other,$true,$false) -ne 'NO_CONFIRMED_RULE'){throw 'Digest scope'}
    [IO.File]::Move($path,"$root\changed.md")
    [IO.File]::Move("$root\old.md",$path)
    $fresh=Inspect-Source $path
    if($v.PreviewAction($fresh,$area,$true,$false) -ne 'NO_CONFIRMED_RULE'){throw 'Path scope'}
    $receipt=(Get-ChildItem "$root\vault" -Filter '*.intent.result').FullName
    $intent=[IO.Path]::ChangeExtension($receipt,$null)
    [IO.File]::Move($intent,"$root\journal.tmp")
    if($v.PreviewAction($fresh,$area,$true,$false) -ne 'EXCLUDED'){throw 'Orphan receipt'}
    [IO.File]::Move("$root\journal.tmp",$intent)
    [IO.File]::Move($receipt,"$root\receipt.tmp")
    if($v.PreviewAction($fresh,$area,$true,$false) -ne 'EXCLUDED'){throw 'Pending operation'}
    [IO.File]::WriteAllText($receipt,'damaged')
    if($v.PreviewAction($fresh,$area,$true,$false) -ne 'EXCLUDED'){throw 'Damaged history'}
    if((Get-FileHash $path).Hash -ne $hash){throw 'Changed by preview'}
    'PASS - no-consent, restored, cancelled, scope, ancestor markers, links, lock, attributes, replacement, content change and no mutation'
}finally{
    if([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}
}
