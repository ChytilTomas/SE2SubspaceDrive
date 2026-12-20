# Reproducible diagnostic build: builds a git ref (default HEAD) from a clean export, so uncommitted
# working-tree changes never leak in, then deploys it to bin\<DeployFolder> with a build-info.json.
# The build runs twice from two different export paths and must produce a byte-identical DLL.
#   build-diag.ps1                         build HEAD, verify reproducibility, deploy to bin\Deploy-Phase1
#   build-diag.ps1 -Launch                 ... and start the game with -plugins:<deployed dll>
#   build-diag.ps1 -Ref transit-phase1-diagnostics -DeployFolder Deploy-Phase1
#   build-diag.ps1 -HavokProbe ...         Phase 6B: include the read-only native Havok motion probe
param(
    [string]$Ref = 'HEAD',
    [ValidatePattern('^Deploy(?:-[A-Za-z0-9-]+)?$')][string]$DeployFolder = 'Deploy-Phase1',
    [switch]$Launch,
    [switch]$HavokProbe
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$commit = (git -C $repo rev-parse --verify "$Ref^{commit}").Trim()
$gameDir = [regex]::Match((Get-Content (Join-Path $repo 'Game2Dir.local.props') -Raw), '<Game2Dir>([^<]+)</Game2Dir>').Groups[1].Value
if (-not (Test-Path (Join-Path $gameDir 'Game2.Simulation.dll'))) { throw "Game2Dir not found: $gameDir" }
$gameVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $gameDir 'VRage.Core.dll')).Version.ToString()
if (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue) { Write-Warning "Space Engineers 2 is running. Building and deploying is safe; launching needs it closed." }

function Build-Once([string]$tag) {
    $tmp = Join-Path ([IO.Path]::GetTempPath()) "se2diag-$tag-$PID"
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory $tmp | Out-Null
    $tar = Join-Path $tmp 'src.tar'
    git -C $repo archive --format=tar -o $tar $commit | Out-Host
    $src = Join-Path $tmp 'src'; New-Item -ItemType Directory $src | Out-Null
    tar -xf $tar -C $src | Out-Host
    dotnet build (Join-Path $src 'SE2SubspaceDrive.csproj') -c Release "-p:Game2Dir=$gameDir" -p:ContinuousIntegrationBuild=true "-p:SourceRevisionId=$commit" "-p:HavokProbe=$($HavokProbe.IsPresent.ToString().ToLower())" --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($tag)." }
    return Join-Path $src 'bin\Release'
}

$a = Build-Once 'a'
$b = Build-Once 'b'
$hashA = (Get-FileHash (Join-Path $a 'SE2SubspaceDrive.dll')).Hash
$hashB = (Get-FileHash (Join-Path $b 'SE2SubspaceDrive.dll')).Hash
if ($hashA -ne $hashB) { throw "Build is not reproducible: $hashA vs $hashB" }
Write-Output "Reproducible: two clean builds of $commit give $hashA"

$deploy = Join-Path $repo "bin\$DeployFolder"
New-Item -ItemType Directory -Force $deploy | Out-Null
Copy-Item (Join-Path $a '*.dll') $deploy -Force
if (-not (Test-Path (Join-Path $deploy 'warp.json'))) { git -C $repo show "${commit}:warp.json" | Set-Content (Join-Path $deploy 'warp.json') -Encoding utf8 }
# Undertow sounds and warning voice lines: copied only when absent, so replaced files beside the DLL survive redeploys.
foreach ($folder in 'audio', 'voice') {
    $target = Join-Path $deploy $folder
    New-Item -ItemType Directory -Force $target | Out-Null
    Get-ChildItem (Join-Path (Split-Path (Split-Path $a)) "$folder\*.wav") -ErrorAction SilentlyContinue |
        Where-Object { -not (Test-Path (Join-Path $target $_.Name)) } | Copy-Item -Destination $target
}
# Phase 5: the autotest stays off until the user renames this to autotest.json and arms it in game.
git -C $repo cat-file -e "${commit}:autotest.example.json" 2>$null
if ($LASTEXITCODE -eq 0) { git -C $repo show "${commit}:autotest.example.json" | Set-Content (Join-Path $deploy 'autotest.example.json') -Encoding utf8 }
# Phase 6C: the articulated suite; rename to autotest.json instead of the standard one.
git -C $repo cat-file -e "${commit}:autotest.articulated.example.json" 2>$null
if ($LASTEXITCODE -eq 0) { git -C $repo show "${commit}:autotest.articulated.example.json" | Set-Content (Join-Path $deploy 'autotest.articulated.example.json') -Encoding utf8 }
# 6D-1 passengers and 6D-2/3 movement suites: same, one example each.
# Phase 6.5-2: the subspace charge suite (needs dev-subspace.txt beside the DLL, never shipped) and the balancing values.
foreach ($example in 'autotest.passengers.example.json', 'autotest.movement.example.json', 'autotest.subspace.example.json', 'autotest.endurance.example.json', 'autotest.engage.example.json', 'subspace.json') {
    git -C $repo cat-file -e "${commit}:$example" 2>$null
    if ($LASTEXITCODE -eq 0) { git -C $repo show "${commit}:$example" | Set-Content (Join-Path $deploy $example) -Encoding utf8 }
}
[ordered]@{
    commit = $commit; ref = $Ref; dllSha256 = $hashA; harmonySha256 = (Get-FileHash (Join-Path $deploy '0Harmony.dll')).Hash
    sdk = (dotnet --version); game = $gameVersion; havokProbe = $HavokProbe.IsPresent; built = (Get-Date -Format 'o')
} | ConvertTo-Json | Set-Content (Join-Path $deploy 'build-info.json') -Encoding utf8
Write-Output "Deployed: $(Join-Path $deploy 'SE2SubspaceDrive.dll')"

if ($Launch) {
    if (Get-Process SpaceEngineers2 -ErrorAction SilentlyContinue) { throw "Space Engineers 2 is running and has a plugin DLL locked. Close it first." }
    # launch.ps1 -Deploy passes the deploy's Mod project (-projectPaths) and keeps Steam's stored options (another -plugins) out.
    & (Join-Path $PSScriptRoot 'launch.ps1') -Deploy $deploy
    Write-Output "Launched."
}
