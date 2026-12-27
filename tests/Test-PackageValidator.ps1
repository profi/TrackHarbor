param(
    [Parameter(Mandatory)][string]$Directory,
    [string]$Version = '0.5.0-beta.1',
    [string]$FixtureRoot
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$validator = Join-Path $repo 'scripts/Test-TrackHarborPackage.ps1'
$profile = (Get-Item -LiteralPath $Directory).FullName
if (-not $FixtureRoot) { $FixtureRoot = Join-Path $repo ('dist/package-verification-' + [Guid]::NewGuid().ToString('N')) }
$fixture = [IO.Path]::GetFullPath($FixtureRoot)
if (Test-Path -LiteralPath $fixture) { throw 'Choose a new fixture directory; existing files are preserved.' }
if ($fixture.StartsWith($profile + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Fixture directory must not be inside the source package.'
}
New-Item -ItemType Directory -Path $fixture | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Expect-Failure([string]$Description, [string]$Message, [scriptblock]$Action) {
    try { & $Action }
    catch {
        if ($_.Exception.Message -notmatch $Message) { throw }
        Write-Host "PASS: $Description"
        return
    }
    throw "Expected verifier rejection: $Description"
}
function Write-Checksum([string]$Path) {
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($Path))" | Set-Content -LiteralPath "$Path.sha256" -Encoding ascii
}

& $validator -Directory $profile -Version $Version -FrameworkDependent
$good = Join-Path $fixture 'valid-local.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($profile, $good)
Write-Checksum $good
& $validator -Directory $profile -Version $Version -FrameworkDependent -ArchivePath $good
Write-Host 'PASS: correct local package and archive accepted'

Expect-Failure 'incorrect version rejected' 'Product version mismatch' {
    & $validator -Directory $profile -Version 0.0.0 -FrameworkDependent
}
Expect-Failure 'framework-dependent package rejected in release mode' 'Portable release contains debugging symbols|Required package file missing or empty: coreclr\.dll' {
    # Existing developer candidate includes PDBs. A symbol-free framework-dependent
    # package would instead be rejected for the missing self-contained runtime.
    & $validator -Directory $profile -Version $Version
}

$wrongChecksum = Join-Path $fixture 'wrong-checksum.zip'
Copy-Item -LiteralPath $good -Destination $wrongChecksum
('0' * 64 + '  wrong-checksum.zip') | Set-Content -LiteralPath "$wrongChecksum.sha256" -Encoding ascii
Expect-Failure 'wrong archive checksum rejected' 'Archive SHA-256 mismatch' {
    & $validator -Directory $profile -Version $Version -FrameworkDependent -ArchivePath $wrongChecksum
}

function New-ModifiedArchive([string]$Name, [scriptblock]$Modify) {
    $path = Join-Path $fixture $Name
    Copy-Item -LiteralPath $good -Destination $path
    $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Update)
    try { & $Modify $archive } finally { $archive.Dispose() }
    Write-Checksum $path
    return $path
}
$changed = New-ModifiedArchive 'changed-member.zip' {
    param($archive)
    $entry = $archive.GetEntry('README.md')
    $bytes = [IO.MemoryStream]::new()
    $stream = $entry.Open()
    try { $stream.CopyTo($bytes) } finally { $stream.Dispose() }
    $payload = $bytes.ToArray()
    $bytes.Dispose()
    $payload[0] = $payload[0] -bxor 1
    $entry.Delete()
    $stream = $archive.CreateEntry('README.md').Open()
    try { $stream.Write($payload, 0, $payload.Length) } finally { $stream.Dispose() }
}
Expect-Failure 'changed member with freshly computed ZIP checksum rejected' 'Archive member hash differs' {
    & $validator -Directory $profile -Version $Version -FrameworkDependent -ArchivePath $changed
}

foreach ($case in @(
    @{ File = 'extra-member.zip'; Entry = 'extra.txt'; Message = 'Unexpected or duplicate archive member' },
    @{ File = 'traversal-member.zip'; Entry = '../outside.txt'; Message = 'Unsafe archive member path' },
    @{ File = 'case-collision.zip'; Entry = 'readme.md'; Message = 'Unexpected or duplicate archive member' }
)) {
    $path = New-ModifiedArchive $case.File {
        param($archive)
        $entry = $archive.CreateEntry($case.Entry)
        $entry.Open().Dispose()
    }
    Expect-Failure $case.File $case.Message {
        & $validator -Directory $profile -Version $Version -FrameworkDependent -ArchivePath $path
    }
}
Write-Host "Package verifier regressions passed. Isolated local test artifacts: $fixture"
