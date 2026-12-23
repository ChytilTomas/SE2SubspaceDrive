# Release package for players who launch without the plugin loader (the hub entry is the main way; see README).
# Everything comes from one git commit (default HEAD, which must be clean): the DLL is built twice from clean exports of
# that commit and must be byte-identical; Mod\ (the committed SDK export in plugin-content\Mod), audio, voice, configuration and
# licences are taken from the same commit. Never touches bin\ deployments or any world; does not launch the game.
#   .\package-release.ps1                          -> dist\SubspaceDrive-v0.2.0.zip (+ .sha256)
# Run it from PowerShell (Windows tar.exe); Git Bash's tar breaks the clean export.
param([string]$Version = '0.2.0', [string]$Ref = 'HEAD')
$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$name = 'SE2SubspaceDrive'
$commit = (git -C $repo rev-parse --verify "$Ref^{commit}").Trim()
if ($Ref -eq 'HEAD' -and (git -C $repo status --porcelain --untracked-files=no)) { throw 'Working tree has uncommitted changes: commit first.' }
$game2 = [regex]::Match((Get-Content (Join-Path $repo 'Game2Dir.local.props') -Raw), '<Game2Dir>([^<]+)</Game2Dir>').Groups[1].Value
if (-not (Test-Path (Join-Path $game2 'Game2.Simulation.dll'))) { throw "Game2Dir not found: $game2" }
$gameVersion = (Get-Item (Join-Path $game2 'Game2.Simulation.dll')).VersionInfo.FileVersion
$dist = Join-Path $repo 'dist'
$out = Join-Path $dist "SubspaceDrive-v$Version"
$zip = "$out.zip"
$tmp = Join-Path ([IO.Path]::GetTempPath()) "sd-release-$PID"
foreach ($d in $out, $tmp) { if (Test-Path $d) { Remove-Item $d -Recurse -Force } }
New-Item -ItemType Directory -Force $out, $tmp | Out-Null

function Export([string]$dir, [string[]]$paths) {
    New-Item -ItemType Directory -Force $dir | Out-Null
    $tar = "$dir.tar"
    git -C $repo archive --format=tar -o $tar $commit -- @paths
    if ($LASTEXITCODE -ne 0) { throw "git archive failed: $paths" }
    tar -xf $tar -C $dir
    if ($LASTEXITCODE -ne 0) { throw 'tar failed' }
    Remove-Item $tar
}

# 1. Reproducible DLL: two clean builds of the commit, from two different paths.
$hashes = foreach ($tag in 'a', 'b') {
    $src = Join-Path $tmp "src-$tag"
    Export $src @("$name.csproj", ':(glob)*.cs', 'Game', 'SE2Core', 'tools/find-game.ps1', 'subspace.json', 'warp.json')
    dotnet build (Join-Path $src "$name.csproj") -c Release "-p:Game2Dir=$game2" -p:ContinuousIntegrationBuild=true "-p:SourceRevisionId=$commit" --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Release build failed ($tag)." }
    (Get-FileHash (Join-Path $src "bin\Release\$name.dll") -Algorithm SHA256).Hash
}
if ($hashes[0] -ne $hashes[1]) { throw "Build is not reproducible: $($hashes[0]) vs $($hashes[1])" }
$bin = Join-Path $tmp 'src-a\bin\Release'
Copy-Item (Join-Path $bin "$name.dll"), (Join-Path $bin '0Harmony.dll') $out

# 2. Content and files from the same commit.
$files = Join-Path $tmp 'files'
$paths = @('plugin-content/Mod', 'audio', 'voice', 'subspace.json', 'warp.json', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'tools/0Harmony-LICENSE.txt',
    'tools/find-game.ps1', 'release/launch.cmd', 'release/launch.ps1', 'release/README.txt')
Export $files $paths
Move-Item (Join-Path $files 'plugin-content\Mod') (Join-Path $out 'Mod')
foreach ($f in 'audio', 'voice', 'subspace.json', 'warp.json', 'LICENSE', 'THIRD_PARTY_NOTICES.md') { Move-Item (Join-Path $files $f) $out }
Move-Item (Join-Path $files 'tools\0Harmony-LICENSE.txt'), (Join-Path $files 'tools\find-game.ps1') $out
Move-Item (Join-Path $files 'release\launch.cmd'), (Join-Path $files 'release\launch.ps1'), (Join-Path $files 'release\README.txt') $out
Set-Content (Join-Path $out 'built-for.txt') $gameVersion -Encoding ascii

# 3. Verify: required files, nothing from development, nothing machine-specific.
$required = "$name.dll", '0Harmony.dll', '0Harmony-LICENSE.txt', 'LICENSE', 'THIRD_PARTY_NOTICES.md', 'README.txt', 'launch.cmd', 'launch.ps1',
    'find-game.ps1', 'built-for.txt', 'subspace.json', 'warp.json', 'Mod\SubspaceDrive.vrgproj', 'Mod\Content\contentcache.vrb',
    'Mod\Content\definitionsets.vrb', 'audio\engage.wav', 'audio\generator_compact_loop.wav', 'audio\generator_standard_loop.wav', 'audio\generator_capital_loop.wav', 'voice\emergency.wav', 'voice\insufficient.wav', 'voice\obstacle.wav'
foreach ($r in $required) { if (-not (Test-Path -LiteralPath (Join-Path $out $r))) { throw "Package is missing $r" } }
$all = Get-ChildItem $out -Recurse -File
$bad = $all | Where-Object { $_.Name -match '^(autotest.*\.json|dev-subspace\.txt|experimental-creative\.txt|keys\.(json|log)|build-info\.json|no-.*\.txt)$' -or $_.Extension -in '.pdb', '.props', '.local', '.dmp', '.log' }
if ($bad) { throw "Package contains development files: $($bad.Name -join ', ')" }
$dll = [IO.File]::ReadAllBytes((Join-Path $out "$name.dll"))
if (([Text.Encoding]::Unicode.GetString($dll) + [Text.Encoding]::UTF8.GetString($dll)).Contains($env:USERNAME)) { throw 'Plugin DLL contains the local user name.' }
$text = $all | Where-Object { $_.Extension -in '.json', '.ps1', '.cmd', '.md', '.txt', '.def', '.vrgproj', '.loc-texts' }
# Machine paths only: the author's name in LICENSE and the repository URL are intended attribution.
$hit = $text | Select-String -Pattern ('[\\/]Users[\\/]' + [regex]::Escape($env:USERNAME)) | Select-Object -First 1
if ($hit) { throw "Package text files contain a local user path: $($hit.Path):$($hit.LineNumber)" }

# 4. Hash manifest, zip (forward-slash entry names), zip checksum.
$lines = foreach ($f in $all | Sort-Object FullName) { '{0}  {1}' -f (Get-FileHash $f.FullName -Algorithm SHA256).Hash.ToLower(), $f.FullName.Substring($out.Length + 1).Replace('\', '/') }
Set-Content (Join-Path $out 'SHA256SUMS.txt') $lines -Encoding ascii
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    foreach ($f in Get-ChildItem $out -Recurse -File | Sort-Object FullName) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $f.FullName, $f.FullName.Substring($out.Length + 1).Replace('\', '/'), [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose() }
$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
[IO.File]::WriteAllText("$zip.sha256", "$zipHash  $(Split-Path $zip -Leaf)`n")   # LF: sha256sum -c reads it on any OS
Remove-Item $tmp -Recurse -Force
Write-Host "Commit:  $commit"
Write-Host "Game:    $gameVersion"
Write-Host "DLL:     SHA-256 $($hashes[0]) (reproducible)"
Write-Host "Package: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB, $($all.Count + 1) files)"
Write-Host "ZIP:     SHA-256 $zipHash"
