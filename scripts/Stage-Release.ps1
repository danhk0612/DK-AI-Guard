# Local staging only. Never builds, signs, uploads or replaces an existing package.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$VerifiedHash,
    [Parameter(Mandatory=$true)][ValidatePattern('^\d+\.\d+\.\d+(-rc\.\d+)?$')][string]$Version,
    [Parameter(Mandatory=$true)][string]$Destination
)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
$source=Get-Item -LiteralPath (Join-Path $repo 'src\bin\Release\net48\DK-AI-Guard.exe')
$dest=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if($dest.StartsWith($repo+'\',[StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $dest)){
    throw 'Choose a new local staging directory outside the checkout'
}
$parent=Get-Item -LiteralPath (Split-Path $dest)
if(!$parent.PSIsContainer -or [IO.DriveInfo]::new($parent.Root.FullName).DriveType -ne 'Fixed'){throw 'Local folder required'}
for($dir=$parent;$dir;$dir=$dir.Parent){
    if($dir.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Redirected directory'}
}
if($source.VersionInfo.ProductVersion -cne $Version -or $source.VersionInfo.ProductName -cne 'DK AI Guard'){
    throw 'Unexpected release version'
}
if((Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash -ne $VerifiedHash){throw 'VM verification hash mismatch'}
$bytes=[IO.File]::ReadAllBytes($source.FullName)
foreach($encoding in [Text.Encoding]::UTF8,[Text.Encoding]::Unicode){
    $text=$encoding.GetString($bytes)
    if($text.Contains('.pdb') -or $text.Contains($repo) -or $text.Contains($env:USERPROFILE)){
        throw 'Local build metadata found'
    }
}
if((Get-AuthenticodeSignature -LiteralPath $source.FullName).Status -ne 'NotSigned'){throw 'Review signing status and release notes'}
[void](New-Item -ItemType Directory -Path $dest)
$target=Join-Path $dest 'DK-AI-Guard.exe'
[IO.File]::Copy($source.FullName,$target,$false)
$actual=(Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
if($actual -ne $VerifiedHash){throw 'Unverified copy'}
$checksum=Join-Path $dest 'SHA256.txt'
$writer=[IO.File]::Open($checksum,'CreateNew','Write','None')
try{
    $bytes=[Text.Encoding]::ASCII.GetBytes($actual+'  DK-AI-Guard.exe'+[Environment]::NewLine)
    $writer.Write($bytes,0,$bytes.Length)
}finally{$writer.Dispose()}
"Staged v$Version $actual"
