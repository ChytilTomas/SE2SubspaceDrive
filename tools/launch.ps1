# Starts Space Engineers 2 (retail, Steam) with the SE2SubspaceDrive.dll sitting next to this script.
# A plugin needs the game build it was made for or newer - an older game refuses it. package-release.ps1
# records that build in built-for.txt; if Steam's install is older, update the game in Steam.
# -Deploy <folder>: launch a deployed build (bin\<name>) instead; its Mod\*.vrgproj, when present, is passed as -projectPaths
# together with the vanilla project, and Steam's stored launch options are bypassed (they would append another -plugins).
param([string]$Deploy)
$ErrorActionPreference = "Stop"
$root = if ($Deploy) { (Resolve-Path $Deploy).Path } else { $PSScriptRoot }
$plugin = Join-Path $root "SE2SubspaceDrive.dll"
if (-not (Test-Path $plugin)) { throw "SE2SubspaceDrive.dll not found in $root." }
$minVersion = [version]"0.0"
$builtFor = Join-Path $PSScriptRoot "built-for.txt"
if (Test-Path $builtFor) { [void][version]::TryParse((Get-Content $builtFor -Raw).Trim(), [ref]$minVersion) }

# Judge by output, not $LASTEXITCODE: a script that succeeds without calling exit leaves it unset,
# and in a fresh PowerShell an unset (null) exit code is -ne 0.
$line = & (Join-Path $PSScriptRoot "find-game.ps1") | Select-Object -First 1
if ($line -notmatch '^Steam\|') { throw "$line" }
$p = $line -split '\|'
$gameDir = $p[1]
$version = $null
[void][version]::TryParse($p[2], [ref]$version)
if ($version -and $version -lt $minVersion) {
    throw "This plugin needs Space Engineers 2 $minVersion or newer; Steam has $version installed. Update the game in Steam and run again."
}

$gameExe = Join-Path $gameDir "SpaceEngineers2.exe"
Write-Host "Game:   $gameExe ($version)"
Write-Host "Plugin: $plugin"
Write-Host "Log:    $env:APPDATA\SpaceEngineers2\SubspaceDrive\"
# Launching the exe directly is fine: the game asks Steam to relaunch it and -plugins: survives.
$arguments = "`"-plugins:$plugin`""
$mod = Get-ChildItem (Join-Path $root "Mod") -Filter *.vrgproj -ErrorAction SilentlyContinue | Select-Object -First 1
if ($mod) {
    $vanilla = Join-Path (Split-Path $gameDir -Parent) "GameData\Vanilla\Vanilla.vrgproj"
    if (-not (Test-Path $vanilla)) { throw "Vanilla project not found: $vanilla" }
    $arguments += " `"-projectPaths:$vanilla;$($mod.FullName)`""
    Write-Host "Mod:    $($mod.FullName)"
}
if ($Deploy) { $env:SteamAppId = "1133870"; $env:SteamGameId = "1133870" }   # started as if by Steam: no stored launch options appended
Start-Process $gameExe -WorkingDirectory $gameDir -ArgumentList $arguments
