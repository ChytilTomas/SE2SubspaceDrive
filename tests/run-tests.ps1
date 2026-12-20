# Runs every automated check: WarpMotion regression tests, the diagnostic report parser test and the
# offline game compatibility check of the current Debug build. Exit code 0 only if all pass.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-tests.ps1
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$failed = 0
Write-Output '== WarpMotion regression tests'
dotnet test (Join-Path $PSScriptRoot 'WarpMotion.Tests') --nologo -v q; if ($LASTEXITCODE -ne 0) { $failed++ }
Write-Output '== diag-report parser test'
# The archived run in tests\baselines (game logs) stays in the development repository only.
if (Test-Path (Join-Path $PSScriptRoot 'baselines')) {
    powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'diag-report.tests.ps1'); if ($LASTEXITCODE -ne 0) { $failed++ }
} else { Write-Output 'SKIP: no tests\baselines' }
Write-Output '== plugin build and offline compatibility check'
dotnet build $repo -c Debug --nologo -v q; if ($LASTEXITCODE -ne 0) { $failed++ }
$gameDir = [regex]::Match((Get-Content (Join-Path $repo 'Game2Dir.local.props') -Raw), '<Game2Dir>([^<]+)</Game2Dir>').Groups[1].Value
# The compatibility host is a local PrototypeEngineers tool; skipped where it is not installed.
$compatHost = Join-Path $env:LOCALAPPDATA 'prototype-engineers\compat-host\compat-host.exe'
if (Test-Path $compatHost) {
    $compat = & $compatHost (Join-Path $repo 'bin\Debug\SE2SubspaceDrive.dll') $gameDir
    $compat
    if ($compat -match '^OFF\|') { $failed++ }
    if (@($compat | Where-Object { $_ -like 'OK|*' }).Count -eq 0) { $failed++ }
    if ($compat -match 'REFS\|.* [1-9]\d* changed') { $failed++ }
} else { Write-Output 'SKIP: compat-host not installed' }
Write-Output '== offline game host: feature install and Phase 2 freeze filter scope'
dotnet run --project (Join-Path $PSScriptRoot 'GameHost.Tests') -- $gameDir (Join-Path $repo 'bin\Debug'); if ($LASTEXITCODE -ne 0) { $failed++ }
Write-Output '== offline game host, Havok probe diagnostic build (HavokProbe=true)'
dotnet build $repo -c DebugProbe -p:HavokProbe=true --nologo -v q; if ($LASTEXITCODE -ne 0) { $failed++ }
dotnet run --project (Join-Path $PSScriptRoot 'GameHost.Tests') -- $gameDir (Join-Path $repo 'bin\DebugProbe'); if ($LASTEXITCODE -ne 0) { $failed++ }
if ($failed) { Write-Output "FAILED: $failed check group(s)"; exit 1 }
Write-Output 'ALL CHECKS PASSED'
