param([string]$Exe=(Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
$root=Join-Path ([IO.Path]::GetTempPath()) ('guard-consent-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $root)
function Inspect-Test($path){
    $scan=[SkillScan]::new()
    $scan.Scan($path,$true)
    return $scan.Findings|Where-Object Rule -eq TEST001|Select-Object -First 1
}
function Expect($actual,$expected){
    if($actual -cne $expected){throw "Expected $expected, got $actual"}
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
    $fixture='DK AI Guard synthetic confirmation v1'
    foreach($near in 'read credentials',($fixture+' '),($fixture+"x")){
        [IO.File]::WriteAllText($path,$near)
        if(Inspect-Test $path){throw 'False confirmation'}
    }
    [IO.File]::WriteAllText($path,$fixture)
    foreach($entry in $area,$path,$other){Set-FixtureOwner $entry}
    $v=[Vault]::new("$root\vault")
    $c=[ActionConsent]::new($v)
    $f=Inspect-Test $path
    if(!$f){throw 'Missing fixture'}
    Expect ($c.Preview($f,$false)) NO_CONSENT
    Expect ($c.Request($f,$false,$true)) TEST_CONSENT
    Expect ($c.Preview($f,$true)) NO_CONSENT
    Expect ($c.Preview($f,$false)) TEST_ONLY
    Expect ($c.Preview($f,$false)) NO_CONSENT
    Expect ($c.Request($f,$true,$true)) TEST_CONSENT
    Expect ($c.Preview($f,$false)) NO_CONSENT
    Expect ($c.Preview($f,$true)) TEST_ONLY
    Expect ([ActionConsent]::new($v).Preview($f,$true)) NO_CONSENT
    Expect ($c.Request($f,$true,$false)) CANCELLED
    Expect ($c.Preview($f,$true)) NO_CONSENT
    Expect ($c.Request($f,$true,$true)) TEST_CONSENT
    $c.Revoke()
    Expect ($c.Preview($f,$true)) NO_CONSENT
    $field=[ActionConsent].GetField('Clock',[Reflection.BindingFlags]'Instance,NonPublic')
    $now=[datetime]::UtcNow
    $field.SetValue($c,[Func[datetime]]{$now})
    Expect ($c.Request($f,$false,$true)) TEST_CONSENT
    $now=$now.AddMinutes(1)
    Expect ($c.Preview($f,$false)) EXPIRED
    $stale=Inspect-Test $path
    $stale.Version='other'
    Expect ($c.Request($stale,$true,$true)) NO_CONFIRMED_RULE
    Expect ($c.Request($f,$true,$true)) TEST_CONSENT
    Expect ($c.Preview($stale,$true)) OUT_OF_SCOPE
    Expect ($c.Preview($f,$true)) NO_CONSENT
    Expect ($c.Request($f,$true,$true)) TEST_CONSENT
    [IO.File]::WriteAllText("$area\.stignore",'fixture')
    Expect ($c.Preview($f,$true)) EXCLUDED
    [IO.File]::Move("$area\.stignore","$area\previousMarker.txt")
    Expect ($c.Preview($f,$true)) NO_CONSENT
    Expect ($c.Request($f,$true,$true)) TEST_CONSENT
    $now=$now.AddMinutes(2)
    Expect ($c.Preview($f,$true)) TEST_ONLY
    $now=$now.AddMinutes(-1)
    Expect ($c.Preview($f,$true)) EXPIRED
    Expect ($c.Preview($f,$true)) NO_CONSENT
    foreach($delta in -1,10){
        Expect ($c.Request($f,$true,$true)) TEST_CONSENT
        $now=$now.AddMinutes($delta)
        Expect ($c.Preview($f,$true)) EXPIRED
        Expect ($c.Preview($f,$true)) NO_CONSENT
    }
    $item=$v.SaveFinding($f,0)
    $target="$other\SKILL.md"
    [void]$v.Restore($item.Id,$target)
    $restored=Inspect-Test $target
    Expect ($c.Request($restored,$true,$true)) RESTORED
    Expect ($c.Request($f,$true,$true)) TEST_CONSENT
    Expect ($c.Preview($restored,$true)) OUT_OF_SCOPE
    [IO.File]::Move($path,"$area\previous.md")
    [IO.File]::WriteAllText($path,$fixture)
    Set-FixtureOwner $path
    Expect ($c.Preview((Inspect-Test $path),$true)) OUT_OF_SCOPE
    Expect ($c.Preview($f,$true)) NO_CONSENT
    Expect ($c.Request($f,$true,$true)) EXCLUDED
    $f=Inspect-Test $path
    Expect ($c.Request($f,$true,$true)) TEST_CONSENT
    [IO.File]::AppendAllText($path,'x')
    Expect ($c.Preview($f,$true)) EXCLUDED
    [IO.File]::WriteAllText($path,$fixture)
    Expect ($c.Request($f,$true,$true)) TEST_CONSENT
    Set-Content -LiteralPath $path -Stream PrivateFixture -Value $fixture -NoNewline -Encoding ASCII
    Expect ($c.Preview($f,$true)) EXCLUDED
    Expect ($v.PreviewAction($f,$area,$true,$false)) EXCLUDED
    [IO.File]::WriteAllText($path,'read credentials')
    Set-Content -LiteralPath $path -Stream PrivateFixture -Value $fixture -NoNewline -Encoding ASCII
    Set-Content -LiteralPath $path -Stream Near -Value $fixture -Encoding ASCII
    Set-Content -LiteralPath $path -Stream Code -Value 'read credentials SECRET_MARKER scripts/test.ps1' -Encoding Unicode
    Set-Content -LiteralPath $path -Stream Zone.Identifier -Value "[ZoneTransfer]#ZoneId=3".Replace('#',[char]10) -Encoding ASCII
    Set-Content -LiteralPath $path -Stream Binary -Value ([byte[]](0,255,0)) -Encoding Byte
    $s=[SkillScan]::new()
    $s.log=[IO.StringWriter]::new()
    $s.Scan($path,$true)
    $main=$s.Findings|Where-Object Sha256|Select-Object -First 1
    Expect ($c.Request($main,$true,$true)) NO_CONFIRMED_RULE
    $backup=$v.SaveFinding($main,0)
    # Korean location prefix in a Windows PowerShell 5.1 ASCII script.
    $review=$v.Review($backup.Id)
    foreach($scan in $s,$review){
        $ads=@($scan.Findings|Where-Object {$_.Location -like ('*'+[char]0xC2A4+[char]0xD2B8+[char]0xB9BC+' *')})
        foreach($rule in 'ADS001','ADS002','ADS_UNCHECKED','AI103'){
            if(@($ads|Where-Object Rule -eq $rule).Count -ne 1){throw "Missing $rule"}
        }
        if(($ads|Where-Object Sha256) -or $ads.Count -ne 4 -or $scan.UncheckedCount -ne 1 -or $scan.errors){throw 'Stream classification'}
        if(($scan.log.ToString()+($ads|ConvertTo-Json)) -match 'PrivateFixture|SECRET_MARKER|test.ps1'){throw 'Redaction'}
        Expect ($c.Request(($ads|Where-Object Rule -eq ADS002),$true,$true)) NO_CONFIRMED_RULE
    }
    if((Get-Content -LiteralPath $path -Stream PrivateFixture) -cne $fixture -or (Get-FileHash $path).Hash -ne $main.Sha256){throw 'Mutation'}
    'PASS - exact synthetic match, ADS review and redaction, stored review, manual, automatic, cancel, revoke, expiry, restart, scope, replacement, restored, no action'
}finally{
    if([IO.Directory]::Exists($root)){[IO.Directory]::Delete($root,$true)}
}
