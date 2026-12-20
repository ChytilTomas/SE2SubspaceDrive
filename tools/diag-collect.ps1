# Collects everything about one game run into bin\TestRuns\<timestamp> and writes report.txt there.
#   diag-collect.ps1                 latest run (works while the game is still running)
#   diag-collect.ps1 -Run <folder>   a specific diag run folder
# Copies: the diag run folder, the plugin log, the game logs and minidumps written since that run started.
# The plugin also preserves earlier logs and dumps itself, in diag\_preserved, at every startup.
param([string]$Run)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$appData = Join-Path $env:APPDATA 'SpaceEngineers2'
$diag = Join-Path $appData 'SubspaceDrive\diag'
if (-not $Run) {
    $Run = Get-ChildItem $diag -Directory | Where-Object { $_.Name -notlike '_*' } | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Run -or -not (Test-Path $Run)) { throw "No diag run folder found under $diag" }
$name = Split-Path $Run -Leaf
$runPid = ($name -split '_')[-1]
$started = [datetime]::ParseExact(($name -split '_')[0] + ($name -split '_')[1], 'yyyyMMddHHmmss', $null)

$dest = Join-Path $repo "bin\TestRuns\$(Get-Date -Format 'yyyyMMdd_HHmmss')"
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item "$Run\*" $dest -Recurse -Force
Get-ChildItem "$appData\SubspaceDrive" -Filter "SubspaceDrive_*_$runPid.log" -ErrorAction SilentlyContinue | Copy-Item -Destination $dest
# The game log of the run, its Render/Stats siblings, and the crash-report restarts that follow a crash.
$logs = Get-ChildItem "$appData\Temp\Logs" -Filter 'SpaceEngineers2_*.log' | Where-Object { $_.Name -like "*_$runPid*" -or $_.LastWriteTime -ge $started }
$logs | ForEach-Object {
    $in = [IO.File]::Open($_.FullName, 'Open', 'Read', 'ReadWrite,Delete'); $out = [IO.File]::Create((Join-Path $dest $_.Name)); $in.CopyTo($out); $out.Dispose(); $in.Dispose()
}
Get-ChildItem "$appData\Temp\MiniDumps" -Filter '*.dmp' -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -ge $started } | Copy-Item -Destination $dest
Write-Output "Collected into $dest"
Get-ChildItem $dest | Select-Object Name, Length | Format-Table -AutoSize | Out-String | Write-Output
& (Join-Path $PSScriptRoot 'diag-report.ps1') -Run $dest | Out-Null
Get-Content (Join-Path $dest 'report.txt') | Select-String '^VERDICT|^== '
Write-Output "Full report: $dest\report.txt"
