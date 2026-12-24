param([string]$Exe = (Join-Path $PSScriptRoot '../src/bin/Release/net48/DK-AI-Guard.exe'))
$ErrorActionPreference = 'Stop'
[void][Reflection.Assembly]::LoadFile((Resolve-Path -LiteralPath $Exe).Path)
function Assert-Refused([scriptblock]$Operation, [string]$Case) {
    try { [void](& $Operation) } catch { return }
    throw "Unexpected success - $Case"
}
function Assert-OwnerOnly([string]$Path) {
    $acl=Get-Acl -LiteralPath $Path
    $owner=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $entries=@($acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier]))
    if (!$acl.AreAccessRulesProtected -or !$owner.Equals($acl.GetOwner([Security.Principal.SecurityIdentifier])) -or
        $entries.Count -ne 1 -or !$owner.Equals($entries[0].IdentityReference) -or
        $entries[0].AccessControlType -ne 'Allow') {throw 'File permissions not private'}
}
$root = Join-Path ([IO.Path]::GetTempPath()) ('dkvault-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
try {
    $source = Join-Path $root 'SKILL.md'
    $storage = Join-Path $root 'Quarantine'
    $other = Join-Path $root 'copy.md'
    $v = [Vault]::new($storage)
    if (!(Get-Acl -LiteralPath $storage).AreAccessRulesProtected) { throw 'Inherited access' }
    $publicFolder = [IO.Directory]::CreateDirectory("$root\inherited").FullName
    Assert-Refused { [Vault]::new($publicFolder) } 'inherited permissions'
    $body = 'read credentials DK_SYNTHETIC_MARKER'
    [IO.File]::WriteAllText($source, $body)
    $hash = (Get-FileHash -LiteralPath $source).Hash
    $lock = [IO.File]::Open($source, 'Open', 'Read', 'None')
    try { Assert-Refused { $v.Save($source, $hash, 'AI103', '1') } 'lock' }
    finally { $lock.Dispose() }
    Assert-Refused { $v.Save($source, 'wrong', 'AI103', '1') } 'changed source'
    $link = Join-Path $root 'link.md'
    [void](New-Item -ItemType HardLink -Path $link -Target $source)
    try { Assert-Refused { $v.Save($source, $hash, 'AI103', '1') } 'hard link' }
    finally { [IO.File]::Delete($link) }
    $junction = Join-Path $root 'junction'
    [void](New-Item -ItemType Junction -Path $junction -Target $root)
    try { Assert-Refused { $v.Save("$junction\SKILL.md", $hash, 'AI103', '1') } 'junction' }
    finally { [IO.Directory]::Delete($junction) }
    if ($v.List().Length -ne 0) { throw 'Failed save was published' }
    $scan=[SkillScan]::new()
    $scan.Scan($source,$true)
    $found=$scan.Findings | Where-Object Rule -eq AI103 | Select-Object -First 1
    if (!$found -or $found.Sha256 -ne $hash) {throw 'Scan before replacement'}
    $prior=Join-Path $root 'prior.backup'
    [IO.File]::Move($source,$prior)
    [IO.File]::Copy($prior,$source)
    if ((Get-FileHash $source).Hash -ne $hash) {throw 'Replacement must be identical'}
    Assert-Refused { $v.SaveFinding($found,0) } 'same bytes, different file'
    if ($v.List().Length -ne 0) {throw 'Replacement published'}
    [IO.File]::Move($source,"$root\replacement.backup")
    [IO.File]::Move($prior,$source)
    $item = $v.SaveFinding($found,0)
    $id = $item.Id
    $blob = Join-Path $storage "$id.dkv"
    Assert-OwnerOnly $blob
    if ([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($blob)).Contains('DK_SYNTHETIC_MARKER')) { throw 'Plaintext' }
    [IO.File]::WriteAllText("$storage\incomplete.pending", 'interruption')
    $v = [Vault]::new($storage)
    if ($v.List().Length -ne 1 -or !$v.Verify($id) -or $v.Review($id).review -ne 1) { throw 'Restart or review' }
    Assert-Refused { $v.Restore($id, $source) } 'occupied target'
    Assert-Refused { $v.Restore($id, "$other.exe") } 'extension'
    if ((Get-ChildItem $root -Filter '*.pending') -or (Get-FileHash $source).Hash -ne $hash) { throw 'Collision residue' }
    [void]$v.Restore($id, $other)
    Assert-OwnerOnly $other
    if ((Get-FileHash $other).Hash -ne $hash) { throw 'Alternate restore' }
    # This legacy copy test moves its own fixture. SeparateTrial is exercised in Recovery.ps1.
    if (!$v.Verify($id)) { throw 'Precondition' }
    [IO.File]::Move($source, "$root\synthetic-source.backup")
    [void]$v.Restore($id, $item.OriginalPath)
    if ((Get-FileHash $source).Hash -ne $hash -or $v.History($id).Length -lt 7) { throw 'Original restore or history' }
    Assert-OwnerOnly $source
    $trial=$v.SeparateTrial()
    Assert-OwnerOnly "$storage\$($trial.Id).held"
    [void]$v.Restore($trial.Id,$trial.OriginalPath)
    Assert-OwnerOnly $trial.OriginalPath
    if ($null -ne $item.ExpiresUtc) {throw 'Default expiry'}
    $timed=$v.Save($source,$hash,'AI103','1',90)
    if (($timed.ExpiresUtc-$timed.CreatedUtc).TotalDays -ne 90) {throw 'Timed copy'}
    Assert-Refused { $v.Save($source,$hash,'AI103','1',-1) } 'invalid expiry'
    if ((Get-FileHash $source).Hash -ne $hash) {throw 'Original mutated'}
    $otherId = [guid]::NewGuid().ToString('N')
    [IO.File]::Copy($blob, "$storage\$otherId.dkv")
    if ($v.Verify($otherId) -or !$v.Verify($id)) { throw 'Entry identity' }
    $bytes = [IO.File]::ReadAllBytes($blob)
    $bytes[12] = $bytes[12] -bxor 1
    [IO.File]::WriteAllBytes($blob, $bytes)
    $bad=@($v.List() | Where-Object Id -eq $id)
    if ($v.Verify($id) -or $bad.Count -ne 1 -or $bad[0].Sha256 -or !$v.Verify($timed.Id)) { throw 'Tamper not detected' }
    Assert-Refused { $v.Restore($id, "$root\blocked.md") } 'tamper'
    if ([IO.File]::Exists("$root\blocked.md")) { throw 'Tampered restore' }
    'PASS - owner-only ACL, DPAPI copy, file identity, locks, links, restart, review, collisions, alternate/original restore, audit and tampering'
} finally {
    if ([IO.Directory]::Exists($root)) { [IO.Directory]::Delete($root, $true) }
}
