param(
    [string]$OutputDirectory,
    [switch]$SelfContained,
    [switch]$PortableZip,
    [switch]$NoRestore
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src/MusicDownloader.App/MusicDownloader.App.csproj'
$hostProject = Join-Path $repo 'src/TrackHarbor.BrowserHost/TrackHarbor.BrowserHost.csproj'
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($version -notmatch '^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$') { throw 'Invalid project version.' }
if (-not $OutputDirectory) {
    $OutputDirectory = if ($PortableZip) { Join-Path $repo "dist/TrackHarbor-v$version-win-x64" } else { Join-Path $repo 'dist/TrackHarbor' }
}
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ($PortableZip -and (Test-Path -LiteralPath $output) -and @(Get-ChildItem -LiteralPath $output -Force).Count) {
    throw 'Choose a new, empty package directory. Existing builds are preserved.'
}
if ($PortableZip -and -not $SelfContained) { throw 'Portable release requires -SelfContained.' }
if ($PortableZip -and $NoRestore) { throw 'A release ZIP requires an online dependency audit; do not use -NoRestore.' }
$args = @('-c', 'Release')
if ($SelfContained) { $args += @('-r', 'win-x64', '--self-contained', 'true') }
if ($NoRestore) { $args += '--no-restore' }
if ($PortableZip) {
    $zip = Join-Path (Split-Path -Parent $output) "TrackHarbor-v$version-win-x64.zip"
    if ((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath "$zip.sha256")) { throw 'Release archive already exists.' }
    $audit = @('-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:NuGetAuditLevel=low', '-p:TreatWarningsAsErrors=true')
    # Force fresh dependency resolution and advisory retrieval; an up-to-date
    # assets file or cached advisory response is not a new security audit.
    foreach ($releaseProject in @($project, $hostProject)) {
        dotnet restore $releaseProject -r win-x64 --force --force-evaluate --no-http-cache -p:SelfContained=true @audit
        if ($LASTEXITCODE -ne 0) { throw 'Release dependency restore/audit failed. No package was produced.' }
    }
    $args += @('--no-restore', '-p:DebugType=None', '-p:DebugSymbols=false') + $audit
}
dotnet publish $project @args -o $output
if ($LASTEXITCODE -ne 0) { throw 'TrackHarbor app publish failed.' }
dotnet publish $hostProject @args -o (Join-Path $output 'browser-host')
if ($LASTEXITCODE -ne 0) { throw 'TrackHarbor browser host publish failed.' }

$extension = Join-Path $output 'extension/chrome'
New-Item -ItemType Directory -Path $extension -Force | Out-Null
foreach ($file in @('manifest.json', 'worker.js')) {
    Copy-Item -LiteralPath (Join-Path $repo "extension/chrome/$file") -Destination $extension -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Register-ChromeHost.ps1') -Destination $output -Force
foreach ($file in @('README.md','LICENSE','THIRD_PARTY_NOTICES.md')) {
    Copy-Item -LiteralPath (Join-Path $repo $file) -Destination $output -Force
}
New-Item -ItemType Directory -Path (Join-Path $output 'docs') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $repo 'docs/tool-sources.md') -Destination (Join-Path $output 'docs')
Copy-Item -LiteralPath (Join-Path $repo 'docs/trackharbor.png') -Destination (Join-Path $output 'docs')

$licenseDirectory = Join-Path $output 'licenses'
New-Item -ItemType Directory -Path $licenseDirectory -Force | Out-Null
Copy-Item -Path (Join-Path $repo 'licenses/*') -Destination $licenseDirectory -Force
# Windows product distributions have separate Microsoft terms and third-party notices.
$dotnetRoot = Split-Path -Parent (Get-Command dotnet -CommandType Application | Select-Object -First 1).Source
foreach ($name in @('LICENSE.txt','ThirdPartyNotices.txt')) {
    $source = Join-Path $dotnetRoot $name
    if (Test-Path -LiteralPath $source) {
        Copy-Item -LiteralPath $source -Destination (Join-Path $licenseDirectory ("dotnet-" + $name)) -Force
    } elseif ($PortableZip) { throw "Required .NET distribution notice missing: $name" }
}
if ($PortableZip) {
    $zip = Join-Path (Split-Path -Parent $output) "TrackHarbor-v$version-win-x64.zip"
    if ((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath "$zip.sha256")) { throw 'Release archive already exists.' }
    $validator = Join-Path $PSScriptRoot 'Test-TrackHarborPackage.ps1'
    & $validator -Directory $output -Version $version
    # Keep unverified archives separate from release filenames until both
    # the archive checksum and every member have been checked against the build.
    $stage = Join-Path (Split-Path -Parent $output) ('.release-stage-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    $stagedZip = Join-Path $stage ([IO.Path]::GetFileName($zip))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($output, $stagedZip)
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $stagedZip).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath "$stagedZip.sha256" -Encoding ascii
    & $validator -Directory $output -Version $version -ArchivePath $stagedZip
    Move-Item -LiteralPath $stagedZip -Destination $zip
    Move-Item -LiteralPath "$stagedZip.sha256" -Destination "$zip.sha256"
    Remove-Item -LiteralPath $stage
    Write-Host "Release ZIP: $zip"
    Write-Host "SHA256: $hash"
}
