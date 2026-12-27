@echo off
if not exist "%~dp0dist\TrackHarbor\TrackHarbor.exe" (
  echo Build first: powershell -NoProfile -File scripts\Publish-TrackHarbor.ps1
  pause
  exit /b 1
)
start "" "%~dp0dist\TrackHarbor\TrackHarbor.exe"
