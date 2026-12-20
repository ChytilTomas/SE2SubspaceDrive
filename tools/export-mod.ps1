# Exports the Subspace Drive block mod (mod\SubspaceDrive) with the installed Mod SDK into <bin\DeployFolder>\Mod,
# next to the deployed plugin DLL. Run after build-diag.ps1 -DeployFolder <name>. Regenerate the sources first with
# `python tools\make-generator-mod.py` when the block definitions change. Exit code 0 of the SDK is required (no tolerated warnings).
param([Parameter(Mandatory)][string]$DeployFolder)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$line = & (Join-Path $PSScriptRoot 'find-game.ps1') | Select-Object -First 1
if ($line -notmatch '^Steam\|') { throw "$line" }
$game2 = ($line -split '\|')[1]
$sdk = Join-Path (Split-Path (Split-Path $game2 -Parent) -Parent) 'Space Engineers 2 - Mod SDK'
$builder = Join-Path $sdk 'Editor\VRage.ContentPipeline.Builder.exe'
if (-not (Test-Path -LiteralPath $builder)) { throw "SDK exporter not found: $builder" }
$deployMod = Join-Path $repo "bin\$DeployFolder\Mod"
if (-not (Test-Path -LiteralPath (Join-Path $repo "bin\$DeployFolder\SE2SubspaceDrive.dll"))) { throw "Deploy the plugin first: bin\$DeployFolder has no SE2SubspaceDrive.dll." }
$stage = Join-Path $env:TEMP ('SD-mod-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $stage | Out-Null
try {
    Copy-Item -Path (Join-Path $repo 'mod\SubspaceDrive\*') -Destination $stage -Recurse -Force
    $project = Join-Path $stage 'SubspaceDrive.vrgproj'
    $common = @('--project', $project, '--globalProjectDirs', (Join-Path $sdk 'GameData'), '--globalAssemblyDirs', (Join-Path $sdk 'Editor'))
    foreach ($extra in @(@(), @('--generateCaches', '--metadata'))) {
        $out = & $builder @common @extra 2>&1 | ForEach-Object { [string]$_ }
        if ($LASTEXITCODE -ne 0) { $out | Where-Object { $_ -notmatch 'loose metafile' } | ForEach-Object { Write-Host $_ }; throw "SDK export failed with exit code $LASTEXITCODE." }
        $bad = @($out | Where-Object { $_ -match '\b(fail|error|crit):' })
        if ($bad.Count) { $bad | ForEach-Object { Write-Host $_ }; throw 'SDK export reported errors.' }
    }
    foreach ($file in 'contentcache.vrb', 'definitionsets.vrb') { if (-not (Test-Path (Join-Path $stage "Content\$file"))) { throw "SDK cache missing: $file" } }
    if (Test-Path -LiteralPath $deployMod) { Remove-Item -LiteralPath $deployMod -Recurse -Force }
    New-Item -ItemType Directory $deployMod | Out-Null
    Copy-Item -LiteralPath $project -Destination $deployMod
    Copy-Item -LiteralPath (Join-Path $stage 'Content') -Destination (Join-Path $deployMod 'Content') -Recurse
    # Mod shaders (material states point at <project guid>:subspace\*.hlsl); the game compiles them from the project's Shaders folder.
    $shaders = Join-Path $repo 'mod\SubspaceDrive\Shaders'
    if (Test-Path -LiteralPath $shaders) { Copy-Item -LiteralPath $shaders -Destination (Join-Path $deployMod 'Shaders') -Recurse }
} finally { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
Write-Output "Mod exported: $deployMod"
