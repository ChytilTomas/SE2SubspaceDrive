# Starts Space Engineers 2 (retail, Steam) with the Subspace Drive plugin in this folder.
# The plugin loads its block content (Mod\SubspaceDrive.vrgproj) itself, so only -plugins: is passed.
$ErrorActionPreference = "Stop"
$plugin = Join-Path $PSScriptRoot "SE2SubspaceDrive.dll"
$mod = Join-Path $PSScriptRoot "Mod\SubspaceDrive.vrgproj"
foreach ($f in $plugin, $mod) { if (-not (Test-Path -LiteralPath $f)) { throw "Missing: $f" } }
$minVersion = [version]"0.0"
$builtFor = Join-Path $PSScriptRoot "built-for.txt"
if (Test-Path $builtFor) { [void][version]::TryParse((Get-Content $builtFor -Raw).Trim(), [ref]$minVersion) }
$line = & (Join-Path $PSScriptRoot "find-game.ps1") | Select-Object -First 1
if ($line -notmatch '^Steam\|') { throw "$line" }
$p = $line -split '\|'
$gameDir = $p[1]
$version = $null
[void][version]::TryParse($p[2], [ref]$version)
if ($version -and $version -lt $minVersion) {
    throw "This release needs Space Engineers 2 $minVersion or newer; Steam has $version installed. Update the game in Steam and run again."
}
Write-Host "Game:   $gameDir ($version)"
Write-Host "Plugin: $plugin"
Write-Host "Log:    $env:APPDATA\SpaceEngineers2\SubspaceDrive\"
# Started directly: SteamAppId marks it as Steam-launched, so the game does not relaunch itself and drop the argument.
$env:SteamAppId = '1133870'
$env:SteamGameId = '1133870'
Start-Process (Join-Path $gameDir "SpaceEngineers2.exe") -WorkingDirectory $gameDir -ArgumentList ('"-plugins:{0}"' -f $plugin)
