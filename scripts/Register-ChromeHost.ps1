param(
    [string]$PackageDirectory = $PSScriptRoot,
    [switch]$Unregister
)

$ErrorActionPreference = 'Stop'
$hostPath = Join-Path $PackageDirectory 'browser-host/TrackHarbor.BrowserHost.exe'
if (-not (Test-Path -LiteralPath $hostPath -PathType Leaf)) {
    throw 'Run the registration script from the published TrackHarbor package, or supply -PackageDirectory.'
}

$command = if ($Unregister) { '--unregister' } else { '--register' }
& $hostPath $command
if ($LASTEXITCODE -ne 0) { throw 'Chrome host registration failed.' }
