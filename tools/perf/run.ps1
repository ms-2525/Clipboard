# Clip perf + reliability harness. Runs an isolated "ClipProbe" copy (own data folder %APPDATA%\ClipProbe,
# hotkey Ctrl+Alt+F11) - never the owner's Clip.exe or %APPDATA%\Clip. Install data first with
# tools\StressDb\install-probe.ps1 (or copy any clip.db + config.json into %APPDATA%\ClipProbe).
#   powershell -File tools\perf\run.ps1                       full run (10 reps, CPU capped to 4 threads)
#   powershell -File tools\perf\run.ps1 -Reps 2 -Only open,tabs   quick look
# Results: tools\perf\results\<timestamp>\summary.md (plain English table) + results.json + stalls.jsonl
param(
    [int]$Reps = 10,
    [int]$Cores = 4,
    [string]$Only = 'open,reopen,arrows,tabs,search,paste,capture',
    [string]$Gaps = '120,40',
    [int]$Port = 9333,
    [switch]$NoBuild,
    [switch]$KeepRunning
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..\..").Path
$data = Join-Path $env:APPDATA 'ClipProbe'
$exe = Join-Path $repo 'bin\Probe\ClipProbe.exe'
$out = Join-Path $PSScriptRoot ("results\" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force $out | Out-Null

if (-not (Test-Path (Join-Path $data 'clip.db'))) { throw "No probe data in $data - run tools\StressDb\install-probe.ps1 first." }

# The toast scenario needs notifications on and the probe hotkeys; patch only the probe's own config.
$cfgPath = Join-Path $data 'config.json'
$cfg = Get-Content $cfgPath -Raw | ConvertFrom-Json
$cfg.hotkey = 'Ctrl+Alt+F11'; $cfg.hotkeyPlain = 'Ctrl+Alt+F10'; $cfg.notification.enabled = $true
[IO.File]::WriteAllText($cfgPath, ($cfg | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding $false))

Get-Process ClipProbe -ErrorAction SilentlyContinue | Stop-Process -Force
if (-not $NoBuild) {
    & dotnet build (Join-Path $repo 'Clip.csproj') -c Debug -p:AssemblyName=ClipProbe -o (Join-Path $repo 'bin\Probe') -v q -nologo
    if ($LASTEXITCODE -ne 0) { throw 'probe build failed' }
}

$code = 1
$app = $null
try {
    $env:CLIP_V2_DEBUG_PORT = "$Port"
    $app = Start-Process -FilePath $exe -PassThru
    Remove-Item Env:CLIP_V2_DEBUG_PORT
    # The shell is lazy (no WebView2 until first demand): tap the probe hotkey until its CDP port is up.
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class PerfWarmHotkey {
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public static void Send() {
        keybd_event(0x11, 0, 0, UIntPtr.Zero); keybd_event(0x12, 0, 0, UIntPtr.Zero); keybd_event(0x7A, 0, 0, UIntPtr.Zero);
        keybd_event(0x7A, 0, 2, UIntPtr.Zero); keybd_event(0x12, 0, 2, UIntPtr.Zero); keybd_event(0x11, 0, 2, UIntPtr.Zero);
    }
}
'@
    $ready = $false
    for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
        Start-Sleep -Milliseconds 500
        try { $ready = (Invoke-WebRequest -UseBasicParsing "http://127.0.0.1:$Port/json" -TimeoutSec 2).Content -match 'clip.local' } catch { } # not listening yet
        if (-not $ready) { [PerfWarmHotkey]::Send() }
    }
    if (-not $ready) { throw 'ClipProbe page never came up on the debug port' }
    Start-Sleep -Seconds 2 # first paint + tab warm-up, as after a real login start

    # The driver's python helper also runs the UI-hang sampler and the CPU cap / memory reads (no extra processes).
    & node (Join-Path $PSScriptRoot 'drive.cjs') --out $out --stalls (Join-Path $out 'stalls.jsonl') --port $Port --reps $Reps --cores $Cores --gaps $Gaps --only $Only
    $code = $LASTEXITCODE
}
finally {
    if ($app -and -not $KeepRunning) { Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue }
}
Write-Host "`nResults: $out\summary.md"
exit $code
