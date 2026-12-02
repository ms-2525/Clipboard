# Copies the golden stress database + config into the isolated probe's data folder (%APPDATA%\ClipProbe).
# The probe is built with: dotnet build Clip.csproj -c Debug -p:AssemblyName=ClipProbe -o bin/Probe
# Only ClipProbe.exe is stopped; the owner's Clip.exe and %APPDATA%\Clip are never touched.
$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '..\..\testdata\stress'
$target = Join-Path $env:APPDATA 'ClipProbe'
if (-not (Test-Path (Join-Path $source 'clip.db'))) { throw "No golden DB at $source. Run: dotnet run --project tools/StressDb -c Release" }

Get-Process -Name 'ClipProbe' -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500 # let the process release clip.db

New-Item -ItemType Directory -Force $target | Out-Null
# A stale WAL/SHM from an earlier probe run would be replayed onto the fresh copy.
foreach ($stale in 'clip.db-wal', 'clip.db-shm') { Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $target $stale) }
Copy-Item -Force (Join-Path $source 'clip.db') (Join-Path $target 'clip.db')
Copy-Item -Force (Join-Path $source 'config.json') (Join-Path $target 'config.json')
Write-Output "Installed stress DB into $target"
