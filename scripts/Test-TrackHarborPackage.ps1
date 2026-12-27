param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Version,
    [switch]$FrameworkDependent,
    [string]$ArchivePath
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$') { throw 'Invalid expected version.' }
$root = Get-Item -LiteralPath $Directory
if (-not $root.PSIsContainer -or ($root.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Package must be an ordinary directory.'
}
$files = [Collections.Generic.Dictionary[string,IO.FileInfo]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($item in Get-ChildItem -LiteralPath $root.FullName -Recurse -Force) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Package contains a reparse point.' }
    $relative = [IO.Path]::GetRelativePath($root.FullName, $item.FullName).Replace('\','/')
    if ($relative -match '(?i)(^|/)(\.git|\.ssh|\.aws|\.trackharbor-partials)(/|$)') { throw 'Package contains a private data directory.' }
    if ($item.PSIsContainer) { continue }
    if ($files.ContainsKey($relative)) { throw 'Package contains case-colliding paths.' }
    if ($relative -match '(?i)(^|/)(\.git|\.env(?:\..*)?|cookies?\.txt|settings\.json|queue\.json|history\.json|archive\.txt|yt-dlp\.exe|ffmpeg\.exe|ffprobe\.exe|ffplay\.exe|deno\.exe|node\.exe)$' -or
        $relative -match '(?i)\.(db|sqlite|sqlite3|mp3|wav|flac|m4a|mp4|zip|7z|log|pem|pfx|key)$') {
        throw 'Package contains unexpected tool, private data, media or archive files.'
    }
    if (-not $FrameworkDependent -and $relative.EndsWith('.pdb', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Portable release contains debugging symbols.'
    }
    $files.Add($relative, $item)
}

$required = @(
    'TrackHarbor.exe', 'TrackHarbor.dll', 'TrackHarbor.deps.json', 'TrackHarbor.runtimeconfig.json',
    'MusicDownloader.Core.dll', 'Microsoft.Data.Sqlite.dll',
    'browser-host/TrackHarbor.BrowserHost.exe', 'browser-host/TrackHarbor.BrowserHost.dll',
    'browser-host/TrackHarbor.BrowserHost.deps.json', 'browser-host/TrackHarbor.BrowserHost.runtimeconfig.json',
    'browser-host/MusicDownloader.Core.dll', 'browser-host/Microsoft.Data.Sqlite.dll',
    'extension/chrome/manifest.json', 'extension/chrome/worker.js', 'Register-ChromeHost.ps1',
    'README.md', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'docs/tool-sources.md',
    'licenses/Apache-2.0.txt', 'licenses/Microsoft.Data.Sqlite-MIT.txt'
)
if (-not $FrameworkDependent) {
    $required += @('coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'System.Private.CoreLib.dll', 'PresentationFramework.dll',
        'browser-host/coreclr.dll', 'browser-host/hostfxr.dll', 'browser-host/hostpolicy.dll', 'browser-host/System.Private.CoreLib.dll',
        'licenses/dotnet-LICENSE.txt', 'licenses/dotnet-ThirdPartyNotices.txt')
}
foreach ($name in $required) {
    if (-not $files.ContainsKey($name) -or $files[$name].Length -eq 0) { throw "Required package file missing or empty: $name" }
}
function Assert-Amd64([IO.FileInfo]$File) {
    $reader = [IO.BinaryReader]::new($File.OpenRead())
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw 'Invalid Windows executable header.' }
        $reader.BaseStream.Position = 0x3C
        $offset = $reader.ReadUInt32()
        if ($offset -gt $reader.BaseStream.Length - 6) { throw 'Invalid Windows executable header.' }
        $reader.BaseStream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) { throw 'Release contains a non-x64 executable or native runtime.' }
    } finally { $reader.Dispose() }
}
foreach ($prefix in @('', 'browser-host/')) {
    $sqlite = @("${prefix}e_sqlite3.dll", "${prefix}runtimes/win-x64/native/e_sqlite3.dll") | Where-Object { $files.ContainsKey($_) } | Select-Object -First 1
    if (-not $sqlite) { throw 'Required Windows x64 SQLite native library missing.' }
    Assert-Amd64 $files[$sqlite]
}
foreach ($name in @('TrackHarbor.exe', 'browser-host/TrackHarbor.BrowserHost.exe')) {
    if ($files[$name].VersionInfo.ProductVersion -cne $Version) { throw "Product version mismatch: $name" }
}
if (-not $FrameworkDependent) {
    foreach ($name in @('TrackHarbor.exe', 'browser-host/TrackHarbor.BrowserHost.exe', 'coreclr.dll', 'browser-host/coreclr.dll')) {
        Assert-Amd64 $files[$name]
    }
    foreach ($name in @('TrackHarbor.deps.json', 'browser-host/TrackHarbor.BrowserHost.deps.json')) {
        $deps = Get-Content -LiteralPath $files[$name].FullName -Raw | ConvertFrom-Json
        if ($deps.runtimeTarget.name -notlike '*/win-x64') { throw "Release dependency target is not win-x64: $name" }
    }
}
$core = (Get-FileHash -LiteralPath $files['MusicDownloader.Core.dll'].FullName -Algorithm SHA256).Hash
$hostCore = (Get-FileHash -LiteralPath $files['browser-host/MusicDownloader.Core.dll'].FullName -Algorithm SHA256).Hash
if ($core -ne $hostCore) { throw 'App and browser host Core DLL hashes differ.' }

if ($ArchivePath) {
    $zip = Get-Item -LiteralPath $ArchivePath
    if ($zip.PSIsContainer -or ($zip.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Archive must be an ordinary file.' }
    if (-not $FrameworkDependent -and $zip.Name -cne "TrackHarbor-v$Version-win-x64.zip") { throw 'Release ZIP filename/version mismatch.' }
    $line = (Get-Content -LiteralPath ($zip.FullName + '.sha256') -Raw).TrimEnd()
    $match = [regex]::Match($line, '\A([a-fA-F0-9]{64})  ([^\r\n]+)\z')
    if (-not $match.Success -or $match.Groups[2].Value -cne $zip.Name) { throw 'Invalid SHA-256 sidecar.' }
    if ((Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash -ine $match.Groups[1].Value) { throw 'Archive SHA-256 mismatch.' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $archive = [IO.Compression.ZipFile]::OpenRead($zip.FullName)
    try {
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.Replace('\','/')
            if ($name.StartsWith('/') -or $name.Contains(':') -or ($name.TrimEnd('/') -split '/' | Where-Object { $_ -in @('', '.', '..') })) {
                throw 'Unsafe archive member path.'
            }
            if ((($entry.ExternalAttributes -shr 16) -band 0xF000) -eq 0xA000) { throw 'Archive contains a symbolic link.' }
            if ($name.EndsWith('/')) {
                if (-not (Test-Path -LiteralPath (Join-Path $root.FullName $name) -PathType Container)) { throw 'Unexpected archive directory.' }
                continue
            }
            if (-not $seen.Add($name) -or -not $files.ContainsKey($name)) { throw 'Unexpected or duplicate archive member.' }
            if ($entry.Length -ne $files[$name].Length) { throw 'Archive member length differs from the package.' }
            $stream = $entry.Open()
            try { $entryHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($entryHash -ine (Get-FileHash -LiteralPath $files[$name].FullName -Algorithm SHA256).Hash) {
                throw 'Archive member hash differs from the package.'
            }
        }
        if ($seen.Count -ne $files.Count) { throw 'Archive does not contain every package file.' }
    } finally { $archive.Dispose() }
    Write-Host 'Archive checksum and every archive member verified against the package.'
}
if ($FrameworkDependent) { Write-Host "Framework-dependent local candidate $Version verified (not a self-contained public release)." }
else { Write-Host "Self-contained package $Version structure and file integrity verified (not clean-machine or online-audit evidence)." }
