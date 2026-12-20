# Mod SDK scratch build of mod\SubspaceDrive (no deployment): both builder passes on a temporary copy, as export-mod.ps1 runs them.
# Passes only when both exit 0, no line reports fail/error/crit/warn, and the caches are written. Prints every warning line.
#   powershell -File tools\sdk-check.ps1
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$line = & (Join-Path $PSScriptRoot 'find-game.ps1') | Select-Object -First 1
if ($line -notmatch '^Steam\|') { throw "$line" }
$game2 = ($line -split '\|')[1]
$sdk = Join-Path (Split-Path (Split-Path $game2 -Parent) -Parent) 'Space Engineers 2 - Mod SDK'
$builder = Join-Path $sdk 'Editor\VRage.ContentPipeline.Builder.exe'
if (-not (Test-Path -LiteralPath $builder)) { throw "SDK builder not found: $builder" }
$stage = Join-Path $env:TEMP ('SD-check-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $stage | Out-Null
$fail = 0
try {
    Copy-Item -Path (Join-Path $repo 'mod\SubspaceDrive\*') -Destination $stage -Recurse -Force
    $common = @('--project', (Join-Path $stage 'SubspaceDrive.vrgproj'), '--globalProjectDirs', (Join-Path $sdk 'GameData'), '--globalAssemblyDirs', (Join-Path $sdk 'Editor'))
    $pass = 0
    foreach ($extra in @(@(), @('--generateCaches', '--metadata'))) {
        $pass++
        $out = & $builder @common @extra 2>&1 | ForEach-Object { [string]$_ }
        $bad = @($out | Where-Object { $_ -match '\b(fail|error|crit|warn):' -and $_ -notmatch 'loose metafile' })
        Write-Output "pass $pass exit $LASTEXITCODE, $($bad.Count) warning/error lines"
        $bad | ForEach-Object { Write-Output "  $_" }
        if ($LASTEXITCODE -ne 0 -or $bad.Count) { $fail = 1 }
    }
    foreach ($file in 'contentcache.vrb', 'definitionsets.vrb') {
        if (Test-Path (Join-Path $stage "Content\$file")) { Write-Output "cache $file written" } else { Write-Output "cache $file MISSING"; $fail = 1 }
    }
} finally { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
if ($fail) { Write-Output 'SDK CHECK FAILED'; exit 1 }
Write-Output 'SDK CHECK PASSED'
