# StressDb — the permanent perf-test database

Regenerate (photos download once into `testdata\photos`, capped at 1 GB):
`dotnet run --project tools/StressDb -c Release` → `testdata\stress\clip.db` + `config.json`
Options: `--plain 200 --tables 800 --images 1000 --seed 42 --maxItems 1000 --out <dir>`

Install into the isolated probe (never touches `%APPDATA%\Clip`):
`dotnet build Clip.csproj -c Debug -p:AssemblyName=ClipProbe -o bin/Probe`
`powershell -File tools\StressDb\install-probe.ps1` then start `bin\Probe\ClipProbe.exe` (hotkey Ctrl+Alt+F11).

Rows go through the real `ClipboardStore` and capture size rules; Inbox is capped at 1000 by Config, overflow sits in the Archive tab.
