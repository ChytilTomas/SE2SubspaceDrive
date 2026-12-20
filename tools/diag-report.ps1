# Phase 1 diagnostic report. Reads one diag run folder (events.jsonl, meta.json, violation_*.json) plus the
# game log and plugin log of the same process, and prints a report ending in machine-greppable VERDICT lines.
#   diag-report.ps1                       latest run under %APPDATA%\SpaceEngineers2\SubspaceDrive\diag
#   diag-report.ps1 -Run <folder>         a specific run (for example one copied by diag-collect.ps1)
#   diag-report.ps1 -Run <folder> -GameLog <file> -PluginLog <file>
param(
    [string]$Run,
    [string]$GameLog,
    [string]$PluginLog,
    [int]$CorrelateTicks = 300,  # window before a violation in which churn counts as correlated (5 s at 60 Hz)
    [int]$GraceTicks = 600        # how long after warp.end a fault still counts as inside the warp window (10 s)
)
$ErrorActionPreference = 'Stop'
[Threading.Thread]::CurrentThread.CurrentCulture = [Globalization.CultureInfo]::InvariantCulture   # same report text on every locale
$appData = Join-Path $env:APPDATA 'SpaceEngineers2'
if (-not $Run) {
    $Run = Get-ChildItem (Join-Path $appData 'SubspaceDrive\diag') -Directory | Where-Object { $_.Name -notlike '_*' } |
        Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Run -or -not (Test-Path $Run)) { throw "No diag run folder found." }

$meta = if (Test-Path "$Run\meta.json") { Get-Content "$Run\meta.json" -Raw | ConvertFrom-Json } else { $null }
$events = @()
if (Test-Path "$Run\events.jsonl") {
    $events = @(Get-Content "$Run\events.jsonl" | Where-Object { $_.Trim() } | ForEach-Object { $_ | ConvertFrom-Json })
}
$violations = @(Get-ChildItem $Run -Filter 'violation_*.json' -ErrorAction SilentlyContinue | ForEach-Object { Get-Content $_.FullName -Raw | ConvertFrom-Json })
$runPid = if ($meta) { $meta.pid } else { ($Run -split '_')[-1] }

if (-not $GameLog) {
    $GameLog = Get-ChildItem $Run -Filter '*.gamelog.txt' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
    $copy = Get-ChildItem $Run -Filter "SpaceEngineers2_*_$runPid.log" -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($copy) { $GameLog = $copy.FullName }
    elseif (Test-Path "$appData\Temp\Logs") {
        $live = Get-ChildItem "$appData\Temp\Logs" -Filter "SpaceEngineers2_*_$runPid.log" | Select-Object -First 1
        if ($live) { $GameLog = $live.FullName }
    }
}
if (-not $PluginLog) {
    $PluginLog = Get-ChildItem $Run -Filter "SubspaceDrive_*_$runPid.log" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
    if (-not $PluginLog) { $PluginLog = Get-ChildItem "$appData\SubspaceDrive" -Filter "SubspaceDrive_*_$runPid.log" -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName }
}

function Count($kind) { @($events | Where-Object { $_.k -eq $kind }).Count }
function Stat($e) {
    $h = @{}
    foreach ($m in [regex]::Matches($e.d, '(\w+[+-]?)=([\d.]+)')) { $h[$m.Groups[1].Value] = [double]$m.Groups[2].Value }
    $h
}

$lines = New-Object System.Collections.Generic.List[string]
function Say($s) { $lines.Add($s); Write-Output $s }

Say "== Run"
Say "folder: $Run"
if ($meta) { Say "plugin: $($meta.plugin)  dll: $($meta.dllSha256.Substring(0, [Math]::Min(12, $meta.dllSha256.Length)))  game: $($meta.game)  pid: $($meta.pid)" }
$maxTick = ($events | Measure-Object -Property t -Maximum).Maximum
Say "events: $($events.Count)  server ticks: $maxTick"
Say ("events per kind: " + (($events | Group-Object k | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ' '))

Say ""
Say "== Plugin features"
$featureLines = @()
if ($PluginLog -and (Test-Path $PluginLog)) {
    $featureLines = @(Get-Content $PluginLog | Where-Object { $_ -match 'Feature "|Phase 0 runtime check|Diagnostics' })
    $featureLines | ForEach-Object { Say $_ }
} else { Say "(plugin log not found)" }

Say ""
Say "== DCS relocation phase (Phase 0 runtime check)"
$dcs = @($events | Where-Object { $_.k -eq 'dcs.phase' })
if ($dcs.Count -gt 0) { $dcs | ForEach-Object { Say "t=$($_.t) $($_.d)" } } else { Say "no server scene was observed" }

Say ""
Say "== Warp runs"
$warps = @($events | Where-Object { $_.k -in 'warp.begin', 'warp.end' })
$warps | ForEach-Object { Say "t=$($_.t) $($_.k) $($_.e) $($_.d)" }
if ($warps.Count -eq 0) { Say "none" }
# warp window = begin .. end + grace (churn and faults trail the end by a few seconds)
$warpWin = @(); $openAt = $null; $n = 0
foreach ($w in $warps) {
    if ($w.k -eq 'warp.begin') { $openAt = $w.t } elseif ($openAt -ne $null) { $n++; $warpWin += [pscustomobject]@{ n = $n; b = $openAt; e = $w.t }; $openAt = $null }
}
if ($openAt -ne $null) { $n++; $warpWin += [pscustomobject]@{ n = $n; b = $openAt; e = [int64]$maxTick } }
function WarpOf([long]$t) { $warpWin | Where-Object { $t -ge $_.b -and $t -le ($_.e + $GraceTicks) } | Select-Object -First 1 }

Say ""
Say "== Procedural sector churn (individual events are logged during warp and for 10 s after)"
foreach ($kind in 'sector.init', 'sector.destroy', 'sector.blocking') {
    $set = @($events | Where-Object { $_.k -eq $kind })
    $byLayer = $set | Group-Object { ($_.d -split ' ')[0] } | ForEach-Object { "$($_.Name)=$($_.Count)" }
    $attributed = @($set | Where-Object { $_.e }).Count
    Say "${kind}: $($set.Count) logged ($attributed attributed to a warping entity)  by layer: $($byLayer -join ' ')"
}
$stats = @($events | Where-Object { $_.k -eq 'tick.stat' })
$tot = @{ init = 0; destroy = 0; blocking = 0 }
foreach ($s in $stats) { $h = Stat $s; foreach ($key in $tot.Keys.Clone()) { if ($h.ContainsKey($key)) { $tot[$key] += $h[$key] } } }
Say "sector queue totals from per-second stats: init=$($tot.init) destroy=$($tot.destroy) blocking=$($tot.blocking)"

Say ""
Say "== Encounters"
$spawn = @($events | Where-Object { $_.k -eq 'enc.spawn' }); $del = @($events | Where-Object { $_.k -eq 'enc.delete' })
$desp = @($events | Where-Object { $_.k -eq 'enc.despawn' }); $stale = @($desp | Where-Object { $_.d -like '*stale-spawn*' })
Say "spawn=$($spawn.Count) tryspawn=$(Count 'enc.tryspawn') delete=$($del.Count) despawn=$($desp.Count) stale-spawn despawns=$($stale.Count)"
$short = 0
foreach ($s in $spawn) {
    $d = $del | Where-Object { $_.d -eq $s.d -and $_.t -ge $s.t -and ($_.t - $s.t) -le 120 } | Select-Object -First 1
    if ($d) { $short++; Say "short-lived encounter $($s.d): spawned t=$($s.t), deleted t=$($d.t)" }
}
Say "encounters spawned and deleted within 120 ticks (2 s): $short"

Say ""
Say "== Antenna markers"
$mc = @($events | Where-Object { $_.k -eq 'marker.count' })
$maxDiv = if ($mc.Count) { ($mc | ForEach-Object { [Math]::Abs([int]$_.n) } | Measure-Object -Maximum).Maximum } else { 0 }
Say "antenna.add=$(Count 'antenna.add') antenna.remove=$(Count 'antenna.remove') count changes=$($mc.Count) max |server-client|=$maxDiv"
# Divergence episodes, independent of the 5-tick violation threshold: from a non-zero server-client difference
# to the next zero (marker.count is logged on change; n = server - client). An open episode ends at the last tick.
$eps = @(); $cur = $null
foreach ($m in $mc) {
    $d = [int]$m.n
    if ($d -ne 0) {
        if (-not $cur) { $cur = [pscustomobject]@{ start = [long]$m.t; end = [long]$m.t; max = [Math]::Abs($d) } }
        elseif ([Math]::Abs($d) -gt $cur.max) { $cur.max = [Math]::Abs($d) }
    } elseif ($cur) { $cur.end = [long]$m.t; $eps += $cur; $cur = $null }
}
if ($cur) { $cur.end = [long]$maxTick; $eps += $cur }
foreach ($e in $eps) { $e | Add-Member -NotePropertyName dur -NotePropertyValue ($e.end - $e.start); $e | Add-Member -NotePropertyName warp -NotePropertyValue ([bool](WarpOf $e.start)) }
$divTicks = [long](($eps | Measure-Object dur -Sum).Sum)
$maxEpMag = if ($eps.Count) { ($eps | Measure-Object max -Maximum).Maximum } else { 0 }
$maxEpDur = if ($eps.Count) { ($eps | Measure-Object dur -Maximum).Maximum } else { 0 }
$ge5 = @($eps | Where-Object { $_.dur -ge 5 }).Count
$inWarp = @($eps | Where-Object { $_.warp }).Count
$per1000 = if ($maxTick) { [Math]::Round(1000.0 * $eps.Count / $maxTick, 2) } else { 0 }
$pct = if ($maxTick) { [Math]::Round(100.0 * $divTicks / $maxTick, 2) } else { 0 }
Say "divergence episodes: $($eps.Count)  max magnitude=$maxEpMag  longest=$maxEpDur ticks  total divergent ticks=$divTicks ($pct% of $maxTick)  episodes >=5 ticks=$ge5  per 1000 ticks=$per1000  starting inside a warp window=$inWarp"
$eps | Sort-Object dur -Descending | Select-Object -First 5 | ForEach-Object { Say "  longest: tick $($_.start)..$($_.end) ($($_.dur) ticks) max |diff|=$($_.max) inWarp=$($_.warp)" }

Say ""
Say "== Havok cluster churn"
Say "create=$(Count 'havok.create') remove=$(Count 'havok.remove') migrate=$(Count 'havok.migrate') reorder=$(Count 'havok.reorder') (individual events during warp only)"
$cl = 0; foreach ($s in $stats) { $h = Stat $s; if ($h.ContainsKey('cl+')) { $cl += $h['cl+'] } }
Say "cluster creations from per-second stats: $cl"

Say ""
Say "== Simulation timing"
$avg = @($stats | ForEach-Object { (Stat $_)['avg'] }); $max = @($stats | ForEach-Object { (Stat $_)['max'] })
if ($avg.Count) { Say ("windows: {0}  mean tick {1:F2} ms  worst tick {2:F2} ms  slow ticks (>100 ms): {3}" -f $avg.Count, ($avg | Measure-Object -Average).Average, ($max | Measure-Object -Maximum).Maximum, (Count 'tick.slow')) }
else { Say "no statistics (no server scene)" }
$trig = @{}
foreach ($s in $stats) { if ($s.d -match 'triggers=\[(.*)\]') { foreach ($p in ($Matches[1] -split ',' | Where-Object { $_ })) { $kv = $p -split '=(?=[^=]*$)'; $trig[$kv[0]] += [int]$kv[1] } } }
if ($trig.Count) { Say "trigger evaluations of warping entities:"; $trig.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { Say "  $($_.Value)  $($_.Key)" } }

Say ""
Say "== Game log"
$gameHits = @{}; $text = @()
if ($GameLog -and (Test-Path $GameLog)) {
    $text = @(Get-Content $GameLog)
    foreach ($pat in 'Assertion Failure', 'Antenna marker positions do not match', 'ArgumentOutOfRangeException', 'Exception raised during NetworkStory', 'PendingEntitiesForClose', '\[Crash Handler\]: A fatal', 'BlacklistedPlugin', 'Blacklisted module') {
        $hits = @($text | Where-Object { $_ -match $pat })
        $gameHits[$pat] = $hits.Count
        Say ("{0,-45} {1}" -f $pat.Replace('\', ''), $hits.Count)
        $hits | Select-Object -First 2 | ForEach-Object { Say ("    " + $_.Substring(0, [Math]::Min(200, $_.Length))) }
    }
} else { Say "(game log not found)" }

Say ""
Say "== Subspace transit (Phase 2)"
$tx = @($events | Where-Object { $_.k -like 'transit.*' })
$commits = @($tx | Where-Object { $_.k -eq 'transit.commit' })
$exits = @($tx | Where-Object { $_.k -eq 'transit.exit' })
$verifies = @($tx | Where-Object { $_.k -eq 'transit.verify' })
$verifyBad = @($verifies | Where-Object { $_.d -match 'ok=False' })
$aborts = @($tx | Where-Object { $_.k -eq 'transit.abort' })
$lastTransit = $stats | Where-Object { $_.d -match 'transit=\[(.*?)\]' } | Select-Object -Last 1
$transitStat = if ($lastTransit -and $lastTransit.d -match 'transit=\[(.*?)\]') { $Matches[1] } else { '' }
# Procedural sector inits attributed to a registered member while it was registered (commit .. exit).
$inTransitInits = 0
foreach ($c in $commits) {
    $members = if ($c.d -match 'registered=(\S+)') { $Matches[1] -split ',' } else { @() }
    $end = ($exits + $aborts | Where-Object { $_.t -ge $c.t } | Sort-Object t | Select-Object -First 1).t
    if ($null -eq $end) { $end = $maxTick }
    $inTransitInits += @($events | Where-Object { $_.k -eq 'sector.init' -and $_.e -in $members -and $_.t -gt $c.t -and $_.t -lt $end }).Count
}
if ($tx.Count -eq 0) { Say "no transit (Phase 1 build or no warp)" }
else {
    Say "begin=$(@($tx | Where-Object { $_.k -eq 'transit.begin' }).Count) commit=$($commits.Count) exit=$($exits.Count) verify=$($verifies.Count) verifyFailed=$($verifyBad.Count) abort=$($aborts.Count)"
    Say "counters: $transitStat"
    Say "sector inits attributed to a registered member during transit: $inTransitInits"
    $exits | ForEach-Object { Say "  t=$($_.t) exit $($_.d)" }
    $verifies | ForEach-Object { Say "  t=$($_.t) verify $($_.d)" }
    $aborts | ForEach-Object { Say "  t=$($_.t) abort $($_.d)" }
}

Say ""
Say "== Route probe (Phase 3)"
$route = @($events | Where-Object { $_.k -like 'route.*' })
$finishes = @($events | Where-Object { $_.k -eq 'warp.finish' })
$routeStarts = @($route | Where-Object { $_.k -eq 'route.start' })
# A preload still pending when the route is released is an orphan (disposed later), not a failure.
$routeFails = @($route | Where-Object { $_.k -eq 'route.fail' -and $_.d -notmatch 'reason=released while pending' })
$routeReleasedPending = @($route | Where-Object { $_.k -eq 'route.fail' -and $_.d -match 'reason=released while pending' })
$routeBlocks = @($route | Where-Object { $_.k -eq 'route.block' })
$routeBrakes = @($route | Where-Object { $_.k -eq 'route.brake' })
$selfBad = @($route | Where-Object { $_.k -eq 'route.selfcheck' -and $_.d -match 'seen=False' })
$emergency = @($finishes | Where-Object { $_.d -match 'reason=route clearance lost' })
$notReady = @($finishes | Where-Object { $_.d -match 'reason=route clearance not ready' })
$maxDev = 0.0
foreach ($f in $finishes) { if ($f.d -match 'maxDeviation=([\d.]+)') { $maxDev = [Math]::Max($maxDev, [double]$Matches[1]) } }
$lastRoute = $stats | Where-Object { $_.d -match 'route=\[(.*?)\]' } | Select-Object -Last 1
$routeStat = if ($lastRoute -and $lastRoute.d -match 'route=\[(.*?)\]') { $Matches[1] } else { '' }
$latencies = @($route | Where-Object { $_.k -eq 'route.load' -and $_.d -match 'latency=(\d+)ms' } | ForEach-Object { [int]$Matches[1] })
$routeReleases = @($route | Where-Object { $_.k -eq 'route.release' })
if ($route.Count -eq 0 -and $finishes.Count -eq 0) { Say "no route probe (Phase 2 build or no warp)" }
else {
    Say "transits=$($routeStarts.Count) loads=$($latencies.Count) failures=$($routeFails.Count) blocks=$($routeBlocks.Count) brakes=$($routeBrakes.Count) emergencyStops=$($emergency.Count) notReady=$($notReady.Count) selfCheckFailed=$($selfBad.Count)"
    if ($latencies.Count) { Say "preload latency ms: min=$(($latencies | Measure-Object -Minimum).Minimum) mean=$([Math]::Round(($latencies | Measure-Object -Average).Average)) max=$(($latencies | Measure-Object -Maximum).Maximum)" }
    if ($routeReleasedPending.Count) { Say "preloads still pending at release (orphaned, not failures): $($routeReleasedPending.Count)" }
    Say "counters: $routeStat"
    Say "max commanded/observed position deviation: $($maxDev.ToString("F4")) m"
    $finishes | ForEach-Object { Say "  t=$($_.t) finish $($_.d)" }
    $refines = @($route | Where-Object { $_.k -eq 'route.refine' })
    if ($refines.Count) { Say "precise refinements: requested=$($refines.Count) loaded=$(@($route | Where-Object { $_.k -eq 'route.refine.load' }).Count) failed=$(@($route | Where-Object { $_.k -eq 'route.refine.fail' }).Count)" }
    $route | Where-Object { $_.k -in 'route.start', 'route.spool', 'route.block', 'route.brake', 'route.fail', 'route.exclude', 'route.selfcheck', 'route.release', 'route.refine', 'route.refine.load', 'route.refine.fail' } |
        Select-Object -First 60 | ForEach-Object { Say "  t=$($_.t) $($_.k) $($_.d)" }
}

Say ""
Say "== Flight controls (Phase 4A)"
$engages = @($events | Where-Object { $_.k -eq 'warp.engage' })
$handovers = @($events | Where-Object { $_.k -eq 'route.handover' })
$locks = @($events | Where-Object { $_.k -eq 'heading.lock' })
$unlocks = @($events | Where-Object { $_.k -eq 'heading.release' })
$moving = @($engages | Where-Object { $_.d -match 'forward=([\d.-]+)' -and [double]$Matches[1] -gt 2 })
$rotTicks = 0; $rotRuns = 0
foreach ($f in $finishes) { if ($f.d -match 'rotationTicks=(\d+)' -and [int]$Matches[1] -gt 0) { $rotTicks += [int]$Matches[1]; $rotRuns++ } }
$moveTicks = 0; $moveRuns = 0
foreach ($f in $finishes) { if ($f.d -match 'movementTicks=(\d+)' -and [int]$Matches[1] -gt 0) { $moveTicks += [int]$Matches[1]; $moveRuns++ } }
$rotEnded = @($finishes | Where-Object { $_.d -match 'reason=pilot (flight|translational) input' })
$thrustOv = 0
foreach ($u in $unlocks) { if ($u.d -match 'thrustOverrides=(\d+)') { $thrustOv += [int]$Matches[1] } }
$maxLat = 0.0; $maxHead = 0.0
foreach ($h in $handovers) {
    if ($h.d -match 'lateral=([\d.]+)') { $maxLat = [Math]::Max($maxLat, [double]$Matches[1]) }
    if ($h.d -match 'heading=([\d.]+)') { $maxHead = [Math]::Max($maxHead, [double]$Matches[1]) }
}
if ($engages.Count -eq 0) { Say "no Phase 4A engagement events" }
else {
    Say "engages=$($engages.Count) moving=$($moving.Count) handovers=$($handovers.Count) locks=$($locks.Count) releases=$($unlocks.Count)"
    Say "locked input while committed: rotation $rotTicks ticks in $rotRuns runs, movement $moveTicks ticks in $moveRuns runs, runs ended by flight input: $($rotEnded.Count), thrust-job overrides: $thrustOv"
    Say "handover max lateral=$($maxLat.ToString("F3")) m, max heading error=$($maxHead.ToString("F3")) deg"
    $events | Where-Object { $_.k -in 'warp.engage', 'route.handover', 'heading.release' } | Select-Object -First 60 | ForEach-Object { Say "  t=$($_.t) $($_.k) $($_.d)" }
}

Say ""
Say "== Engagement (Phase 4C)"
$pres = @($events | Where-Object { $_.k -like 'presentation.*' })
$acts = New-Object System.Collections.Generic.List[object]
$cur = $null
foreach ($e in $pres) {
    $kind = $e.k.Substring(13)
    if ($kind -eq 'charging') { $cur = [pscustomobject]@{ kinds = New-Object System.Collections.Generic.List[string]; counts = New-Object System.Collections.Generic.List[int] }; $acts.Add($cur) }
    if ($cur) { $cur.kinds.Add($kind); if ($kind -eq 'countdown' -and $e.d -match 'value=(\d+)') { $cur.counts.Add([int]$Matches[1]) } }
}
$chEngaged = @($acts | Where-Object { $_.kinds -contains 'breach' })
$chCancelled = @($acts | Where-Object { $_.kinds -contains 'cancelled' })
$chWaited = @($acts | Where-Object { $_.kinds -contains 'waiting' })
$chSustained = @($acts | Where-Object { $_.kinds -contains 'sustained' })
$chBadCount = @($chEngaged | Where-Object { ($_.counts -join ',') -ne '3,2,1' })
$chBadOrder = @($acts | Where-Object { ($_.kinds -join ',') -notmatch '^charging(,countdown)*(,waiting)?(,cancelled|,breach(,sustained)?(,exit)?)?$' })
$chComplete = @($events | Where-Object { $_.k -eq 'charge.complete' })
$chShort = @($chComplete | Where-Object { $_.d -match 'held=([\d.]+)s' -and [double]$Matches[1] -lt 2.995 })
$chReaims = @($events | Where-Object { $_.k -eq 'route.reaim' })
if ($acts.Count -eq 0) { Say "no Phase 4C activation events" }
else {
    Say "activations=$($acts.Count) engaged=$($chEngaged.Count) cancelled=$($chCancelled.Count) waited=$($chWaited.Count) sustained=$($chSustained.Count) reaims=$($chReaims.Count)"
    Say "countdown not 3,2,1 before an engage: $($chBadCount.Count), out-of-order presentation: $($chBadOrder.Count), charges completed under 3 s: $($chShort.Count)"
    $events | Where-Object { $_.k -like 'presentation.*' -or $_.k -in 'charge.start', 'charge.complete', 'charge.waiting', 'route.reaim' } | Select-Object -First 80 | ForEach-Object { Say "  t=$($_.t) $($_.k) $($_.d)" }
}

Say ""
Say "== Destination safety (Phase 4B)"
$arr = @($events | Where-Object { $_.k -like 'arrival.*' })
$arrStarts = @($arr | Where-Object { $_.k -eq 'arrival.start' })
$arrLoads = @($arr | Where-Object { $_.k -eq 'arrival.load' -and $_.d -match 'latency=(\d+)ms' } | ForEach-Object { [int]$Matches[1] })
$arrFails = @($arr | Where-Object { $_.k -eq 'arrival.fail' })
$arrHolds = @($arr | Where-Object { $_.k -eq 'arrival.hold' })
$arrShort = @($arr | Where-Object { $_.k -eq 'arrival.stop-short' })
$arrRetry = @($arr | Where-Object { $_.k -eq 'arrival.retry' })
$arrNotFree = @($arr | Where-Object { $_.k -eq 'arrival.check' -and $_.d -match 'freeSpace=False' })
$arrOccupied = @($arr | Where-Object { $_.k -eq 'arrival.check' -and $_.d -match 'occupied=True' })
$settles = @($events | Where-Object { $_.k -eq 'warp.settle' })
$settleBad = @($settles | Where-Object { $_.d -notmatch 'outcome=(ready|ship or session gone)' })
$settleTicks = @($settles | Where-Object { $_.d -match 'ticks=(\d+)' } | ForEach-Object { [int]$Matches[1] })
$unverified = @($finishes | Where-Object { $_.d -match 'started=True' -and $_.d -notmatch 'reason=(pilot disengaged|maximum activation duration reached|route obstruction ahead|pilot translational input|route clearance lost: emergency stop|stopped short|.*; stopped short)' })
if ($arr.Count -eq 0 -and $settles.Count -eq 0) { Say "no Phase 4B arrival events" }
else {
    Say "arrivals=$($arrStarts.Count) loads=$($arrLoads.Count) failures=$($arrFails.Count) holds=$($arrHolds.Count) stopShort=$($arrShort.Count) retries=$($arrRetry.Count) notFree=$($arrNotFree.Count) occupiedChecks=$($arrOccupied.Count)"
    if ($arrLoads.Count) { Say "destination preload latency ms: min=$(($arrLoads | Measure-Object -Minimum).Minimum) mean=$([Math]::Round(($arrLoads | Measure-Object -Average).Average)) max=$(($arrLoads | Measure-Object -Maximum).Maximum)" }
    Say "settles=$($settles.Count) notReady=$($settleBad.Count)$(if ($settleTicks.Count) { " ticks max=$(($settleTicks | Measure-Object -Maximum).Maximum)" })"
    Say "transit exits without the arrival gate (fault paths): $($unverified.Count)"
    $unverified | ForEach-Object { Say "  t=$($_.t) ungated finish $($_.d)" }
    $events | Where-Object { $_.k -in 'arrival.start', 'arrival.load', 'arrival.fail', 'arrival.check', 'arrival.hold', 'arrival.stop-short', 'arrival.retry', 'warp.settle' } |
        Select-Object -First 80 | ForEach-Object { Say "  t=$($_.t) $($_.k) $($_.d)" }
}

Say ""
Say "== Autotest (Phase 5)"
# Live: the engine decided every check. Injected: one check's result was replaced (fault injection, simulated fault).
$atCases = @($events | Where-Object { $_.k -eq 'autotest.case' })
$atStarts = @($events | Where-Object { $_.k -eq 'autotest.start' })
$atEnds = @($events | Where-Object { $_.k -eq 'autotest.end' })
$atAborted = @($atEnds | Where-Object { $_.d -match 'aborted=True' })
# Phase 6C: result=PASS|FAIL|SKIPPED|UNVERIFIED; only FAIL is a failure, and only PASS a pass (older logs: pass=).
$atFailed = @($atCases | Where-Object { $_.d -match 'result=FAIL' -or ($_.d -notmatch 'result=' -and $_.d -match 'pass=False') })
$atPassed = @($atCases | Where-Object { $_.d -match 'pass=True' })
$atLive = @($atCases | Where-Object { $_.d -match 'kind=Live' })
$atCleanup = @($events | Where-Object { $_.k -eq 'autotest.cleanup' })
$atCleanBad = @($atCleanup | Where-Object { $_.d -match 'ok=False' })
if ($atStarts.Count -eq 0) { Say "autotest not armed" }
else {
    Say "sessions=$($atStarts.Count) cases=$($atCases.Count) passed=$($atPassed.Count) failed=$($atFailed.Count) live=$($atLive.Count) injected=$($atCases.Count - $atLive.Count) cleanupChecks=$($atCleanup.Count) cleanupViolations=$($atCleanBad.Count) aborted=$($atAborted.Count)"
    $events | Where-Object { $_.k -in 'autotest.start', 'autotest.case', 'autotest.end' -or ($_.k -eq 'autotest.cleanup' -and $_.d -match 'ok=False') } |
        ForEach-Object { Say "  t=$($_.t) $($_.k) $($_.d)" }
}

Say ""
Say "== Save captures (Phase 5)"
$saves = @($events | Where-Object { $_.k -eq 'save.capture' })
$savesInWarp = @($saves | Where-Object { $_.d -notmatch 'phase=idle' })
if ($saves.Count -eq 0) { Say "no save captured while the plugin ran" }
else {
    Say "captures=$($saves.Count) duringWarp=$($savesInWarp.Count)"
    $saves | ForEach-Object { Say "  t=$($_.t) save.capture $($_.d)" }
}

Say ""
Say "== Process termination"
# The game turns the first logged Warning or assertion into an exception when it exits and reports it through the
# crash handler, so "fatal exception" after "Exiting application loop" is a shutdown report, not a crash.
$exitIdx = -1; $fatalIdx = -1; $fatalExc = ''
for ($i = 0; $i -lt $text.Count; $i++) {
    if ($exitIdx -lt 0 -and $text[$i] -match 'Exiting application loop') { $exitIdx = $i }
    if ($fatalIdx -lt 0 -and $text[$i] -match '\[Crash Handler\]: A fatal') { $fatalIdx = $i }
    if ($fatalIdx -ge 0 -and -not $fatalExc -and $text[$i] -match 'Exception occurred: ([\w.]+)') { $fatalExc = $Matches[1] }
}
$dumps = @(Get-ChildItem $Run -Filter '*.dmp' -ErrorAction SilentlyContinue)
$shutdownReport = $exitIdx -ge 0 -and $fatalIdx -gt $exitIdx -and $fatalExc -match 'First(LogMessage|Assertion)Exception$'
$termination =
    if ($text.Count -eq 0) { 'INDETERMINATE' }
    elseif ($fatalIdx -ge 0 -and -not $shutdownReport) { 'RUNTIME-CRASH' }
    elseif ($shutdownReport) { 'SHUTDOWN-REPORT' }
    elseif ($exitIdx -ge 0) { 'NORMAL-SHUTDOWN' }
    elseif ($dumps.Count -gt 0) { 'RUNTIME-CRASH' }
    else { 'INDETERMINATE' }
$why = switch ($termination) {
    'RUNTIME-CRASH' { if ($fatalIdx -ge 0) { "fatal exception '$fatalExc' at game log line $($fatalIdx + 1)$(if ($exitIdx -ge 0) { ", after the exit marker but not a First*Exception report" } else { ', no exit marker before it' })" } else { "no exit marker and $($dumps.Count) minidump(s)" } }
    'SHUTDOWN-REPORT' { "exit marker at line $($exitIdx + 1), then $fatalExc at line $($fatalIdx + 1): the exit-time report of the first logged Warning or assertion" }
    'NORMAL-SHUTDOWN' { "exit marker at line $($exitIdx + 1), no fatal exception" }
    default { if ($text.Count -eq 0) { 'game log not available' } else { 'no exit marker, no fatal exception and no minidump: the process ended without a trace (killed, power loss, or log cut off)' } }
}
Say "termination: $termination ($why)"
Say "minidumps in run folder: $($dumps.Count) (supporting evidence only)"

Say ""
Say "== Assertion burst"
# The game logs the first occurrence of each assertion in full and prints "triggered N time(s)" per assertion at exit.
$asserts = [ordered]@{}
for ($i = 0; $i -lt $text.Count; $i++) {
    if ($text[$i] -notmatch "Assertion Failure: '(.+?)'") { continue }
    $expr = $Matches[1]
    if (-not $asserts.Contains($expr)) { $asserts[$expr] = [pscustomobject]@{ expr = $expr; first = $text[$i]; line = $i + 1; where = ''; total = 0; summarised = $false } }
    $a = $asserts[$expr]
    if ($text[$i] -match '\((?<loc>[^()]+:\d+)\) triggered (?<n>\d+) time') { $a.total = [int64]$Matches['n']; $a.summarised = $true; $a.where = ($Matches['loc'] -split '\\')[-1] }
    elseif (-not $a.where -and $i + 1 -lt $text.Count -and $text[$i + 1] -match 'at .*\\(?<loc>[^\\]+:\d+)\s*$') { $a.where = $Matches['loc'] }
    if (-not $a.summarised) { $a.total++ }
}
$burst = @()
foreach ($a in $asserts.Values) {
    $ev = $events | Where-Object { $_.k -eq 'gamelog' -and $_.d -like "*Assertion Failure*$($a.expr)*" } | Select-Object -First 1
    $tick = if ($ev) { [long]$ev.t } else { $null }
    $win = if ($tick -ne $null) { WarpOf $tick } else { $null }
    $span = if ($tick -ne $null -and $maxTick -gt $tick) { $maxTick - $tick } else { 0 }
    $rate = if ($span -gt 0) { [Math]::Round($a.total / $span, 2) } else { 0 }
    $prior = if ($tick -ne $null) { $events | Where-Object { $_.k -like 'enc.*' -and $_.t -le $tick } | Select-Object -Last 1 } else { $null }
    $corr = if ($win) { "inside warp run #$($win.n) (begin tick $($win.b), +$($tick - $win.b) ticks)" } elseif ($tick -ne $null) { 'outside every warp window' } else { 'tick unknown (not seen by the diagnostics)' }
    Say "signature: $($a.expr) [$($a.where)]"
    Say "  first: game log line $($a.line), server tick $(if ($tick -ne $null) { $tick } else { '?' })  $($a.first.Substring(0, [Math]::Min(23, $a.first.Length)))"
    Say "  total: $($a.total)$(if (-not $a.summarised) { ' (logged lines only: no exit summary, so a lower bound)' })  mean per server tick since first: $rate"
    Say "  warp correlation: $corr"
    if ($prior) { Say "  nearest preceding encounter event: $($prior.k) at tick $($prior.t) ($($tick - $prior.t) ticks before)" }
    $burst += [pscustomobject]@{ total = $a.total; inWarp = [bool]$win }
}
if ($asserts.Count -eq 0) { Say "none" }
$burstTotal = [int64](($burst | Measure-Object total -Sum).Sum)

Say ""
Say "== Violations (first of each reason)"
foreach ($v in $violations) {
    Say "[$($v.reason)] tick=$($v.tick) $($v.detail.Substring(0, [Math]::Min(160, $v.detail.Length)))"
    $before = @($v.ring | Where-Object { $_.t -ge ($v.tick - $CorrelateTicks) -and $_.k -notin 'tick.stat', 'violation' })
    $summary = ($before | Group-Object k | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ' '
    Say "  events in the $CorrelateTicks ticks before: $summary"
}
if ($violations.Count -eq 0) { Say "none" }

# --- verdicts
$divergence = @($violations | Where-Object { $_.reason -eq 'marker-divergence' })
$replEx = @($violations | Where-Object { $_.reason -eq 'replication-exception' })
$churn = $spawn.Count + $del.Count + $desp.Count
$correlated = 0
foreach ($v in $divergence + $replEx) {
    $correlated += @($v.ring | Where-Object { $_.k -like 'enc.*' -and $_.t -ge ($v.tick - $CorrelateTicks) }).Count
}
Say ""
Say "== Assembly census (Phase 6A)"
$census = @($events | Where-Object { $_.k -like 'census.*' })
$cStarts = @($census | Where-Object { $_.k -eq 'census.start' })
$cSkips = @($census | Where-Object { $_.k -eq 'census.skip' })
$cChanges = @($census | Where-Object { $_.k -eq 'census.change' })
$cTopo = @($census | Where-Object { $_.k -eq 'census.topology' })
$cErrors = @($census | Where-Object { $_.k -eq 'census.error' })
$cNearby = @($census | Where-Object { $_.k -eq 'census.nearby' -and $_.d -match '^class=' })
$cAggOnly = @($cNearby | Where-Object { $_.d -match '^class=AggregateBoxOnly' })
$cHullOnly = @($cNearby | Where-Object { $_.d -match '^class=HullBoxOnly' })
$cNpc = @($cNearby | Where-Object { $_.d -match 'npc=True' })
$cMulti = @($cStarts | Where-Object { $_.d -match ' grids=(\d+)' -and [int]$Matches[1] -gt 1 })
$cStatic = @($cStarts | Where-Object { $_.d -match 'connectedToStatic=True' -or $_.d -match ' static=[1-9]' })
$cAttach = @($cStarts + $cChanges | Where-Object { $_.d -match 'attaching=True' -or $_.d -match 'attaching False->True' })
$pilotDist = @($finishes | Where-Object { $_.d -match 'pilotDistance=([\d.]+)' } | ForEach-Object { [double]$Matches[1] })
$pilotFar = @($pilotDist | Where-Object { $_ -gt 25 })
$pilotMax = if ($pilotDist.Count) { ($pilotDist | Measure-Object -Maximum).Maximum } else { 0 }
if ($census.Count -eq 0) { Say "no census events (pre-6A build or no warp key press)" }
else {
    Say "presses=$($cStarts.Count) skipped=$($cSkips.Count) multiBody=$($cMulti.Count) withStatic=$($cStatic.Count) attaching=$($cAttach.Count) changes=$($cChanges.Count) topologyEvents=$($cTopo.Count) errors=$($cErrors.Count)"
    if ($pilotDist.Count) { Say "pilot to cockpit distance at finish: runs=$($pilotDist.Count) max=$($pilotMax.ToString("F1")) m, over 25 m (pilot not carried): $($pilotFar.Count)" }
    Say "characters not natively connected: hullBoxOnly=$($cHullOnly.Count) aggregateBoxOnly=$($cAggOnly.Count) npc=$($cNpc.Count)"
    $census | Where-Object { $_.k -ne 'census.nearby' -or $_.d -match '^class=(HullBoxOnly|AggregateBoxOnly)' } |
        Select-Object -First 80 | ForEach-Object { Say "  t=$($_.t) $($_.k) $(if ($_.e) { "[$($_.e)] " })$($_.d)" }
}

Say "== Rigid assemblies (Phase 6B)"
$aStarts = @($events | Where-Object { $_.k -eq 'assembly.start' })
$aMulti = @($aStarts | Where-Object { $_.d -match ' grids=(\d+)' -and [int]$Matches[1] -gt 1 })
$aRejects = @($events | Where-Object { $_.k -eq 'assembly.reject' })
$aExits = @($events | Where-Object { $_.k -eq 'assembly.exit' })
$aBadExits = @($aExits | Where-Object { $_.d -notmatch 'missing=0 ' -or $_.d -notmatch 'drift=0\.0\d' -or ($_.d -match 'maxSpeed=([\d.]+)' -and [double]$Matches[1] -gt 0.05) })
$aNear = @($events | Where-Object { $_.k -eq 'route.nearfield' })
$aSamples = @($events | Where-Object { $_.k -eq 'assembly.sample' })
$aSpeedBad = @($events | Where-Object { $_.k -eq 'violation' -and $_.d -match '^(exit-speed|settle-speed|invariant-I\d[-\w]*):' })
$aEnds = @($finishes | Where-Object { $_.d -match 'reason=assembly (integrity|topology|membership)' })
$aDrift = @($finishes | Where-Object { $_.d -match 'maxDrift=([\d.]+)' } | ForEach-Object { [double]$Matches[1] })
$aDriftMax = if ($aDrift.Count) { ($aDrift | Measure-Object -Maximum).Maximum } else { 0 }
$aMass = @($aStarts | Where-Object { $_.d -match 'totalMass=([\d.]+)' } | ForEach-Object { [double]$Matches[1] })
$aMassMax = if ($aMass.Count) { ($aMass | Measure-Object -Maximum).Maximum } else { 0 }
if ($aStarts.Count + $aRejects.Count -eq 0) { Say "no assembly events (pre-6B build or no eligible press)" }
else {
    $aStarts + $aRejects + $aExits + $aNear + $aEnds + $aSpeedBad | Sort-Object t | Select-Object -First 60 |
        ForEach-Object { Say "  t=$($_.t) $($_.k) $(if ($_.e) { "[$($_.e)] " })$($_.d)" }
    # Phase 6B velocity samples: phase, worst members and predicted group velocity change only (members are in events.jsonl).
    $aSamples | Select-Object -First 60 | ForEach-Object {
        Say "  t=$($_.t) sample $(($_.d -replace ' members=\[.*$', ''))" }
}

# Phase 6B fix: invariants I1-I7 per engagement (warp.engage engagement=n). A missing or skipped reading is UNMEASURED,
# never PASS. I1-I3 (Havok motion identity, centre of mass, mass) are measured in probe builds only, for multi-grid
# assemblies, from every havok.motion sample between the engagement and the end of its idle window.
Say "== Phase 6B invariants (I1-I7)"
function Field($e, [string]$name) { if ($e -and $e.d -match "(?:^| )$name=(\S+)") { $Matches[1] } else { $null } }
function Num($e, [string]$name) { $v = Field $e $name; if ($null -ne $v) { [double]::Parse($v, [Globalization.CultureInfo]::InvariantCulture) } else { [double]::NaN } }
function Combine($vals) {
    $vals = @($vals)
    if ($vals.Count -eq 0) { return 'NOT USED' }
    if ($vals -contains 'fail') { return 'FAIL' }
    if ($vals -contains 'unverified') { return 'UNVERIFIED' }
    if (@($vals | Where-Object { $_ -ne 'pass' -and $_ -ne 'n/a' }).Count) { return 'UNMEASURED' }
    if (@($vals | Where-Object { $_ -eq 'pass' }).Count -eq 0) { return 'N/A' }
    'PASS'
}
$probeBuild = [bool]($meta -and $meta.havokProbe) -or @($events | Where-Object { $_.k -eq 'diag.start' -and $_.d -match 'havokProbe=True' }).Count -gt 0
$slotEvents = @($events | Where-Object { $_.k -eq 'transit.slot' })
$hMotion = @($events | Where-Object { $_.k -eq 'havok.motion' })
$inv = @()
foreach ($g in @($events | Where-Object { $_.k -eq 'warp.engage' -and $_.d -match 'engagement=\d' })) {
    $n = Field $g 'engagement'
    $grids = [int](Field $g 'grids')
    $fin = $finishes | Where-Object { (Field $_ 'engagement') -eq $n } | Select-Object -First 1
    $exit = $aExits | Where-Object { (Field $_ 'engagement') -eq $n } | Select-Object -First 1
    $settle = $settles | Where-Object { (Field $_ 'engagement') -eq $n } | Select-Object -First 1
    $idle = $events | Where-Object { $_.k -eq 'assembly.idle' -and (Field $_ 'engagement') -eq $n } | Select-Object -First 1
    $i4 = switch (Field $fin 'i4') { 'pass' { 'pass' } 'fail' { 'fail' } default { 'unmeasured' } }
    $i5e = Field $exit 'i5'; $i5s = Field $settle 'i5'
    $i5 = if ($i5e -eq 'fail' -or $i5s -eq 'fail') { 'fail' } elseif ($i5e -eq 'pass' -and $i5s -eq 'pass') { 'pass' } else { 'unmeasured' }
    # I6 is baseline-relative: the runtime verdict (assembly.idle with baseline= fields). An archived run without them is
    # re-judged offline from rel.summary against the last complete rest.baseline before the charge (growth is not evaluable offline).
    $i6 = switch (Field $idle 'verdict') { 'Pass' { 'pass' } 'Fail' { 'fail' } 'Unverified' { 'unverified' } default { 'unmeasured' } }
    $i6note = ''
    if ($idle -and $idle.d -notmatch 'spinScale=') {   # a build before the spin-scaled rule: re-judge from the summary
        $sum = $events | Where-Object { $_.k -eq 'rel.summary' -and (Field $_ 'engagement') -eq $n } | Select-Object -First 1
        # the last complete rest window since the previous engagement (it survives a cancelled charge), of this assembly when both name it
        $prev = @($events | Where-Object { $_.k -eq 'warp.engage' -and $_.t -lt $g.t } | Select-Object -Last 1)
        $since = if ($prev.Count) { $prev[0].t } else { -1 }
        $base = $events | Where-Object { $_.k -eq 'rest.baseline' -and $_.t -lt $g.t -and $_.t -gt $since -and (Field $_ 'complete') -eq 'true' -and (-not $_.e -or -not $g.e -or $_.e -eq $g.e) } | Select-Object -Last 1
        $earlier = [string]$idle.d -replace '^verdict=(\w+).*$', '$1'
        if (-not $sum -or (Field $sum 'end') -ne 'window-complete') { $i6 = 'unmeasured'; $i6note = 'offline: no full release window' }
        elseif (-not $base) { $i6 = 'unverified'; $i6note = 'offline: no complete rest baseline since the previous engagement' }
        else {
            # residual, spread and rotational member speed scale with a window spin above the baseline's (limit stays 1.1 x baseline otherwise)
            $bs = Num $base 'maxSpin'
            $scale = if ($bs -gt 1e-5) { [math]::Max(1.0, (Num $sum 'maxSpin') / $bs) } else { 1 }
            $lim = @{ speed = [math]::Max(0.01, 1.1 * [math]::Max((Num $base 'maxSpeed'), (Num $base 'maxTangential') * $scale)); spin = [math]::Max(0.0005, 1.1 * $bs); residual = [math]::Max(1e-6, 1.1 * $scale * (Num $base 'maxResidual')); spread = [math]::Max(1e-6, 1.1 * $scale * (Num $base 'maxSpread')) }
            $bad = @()
            if ((Num $sum 'maxSpeed') -gt $lim.speed) { $bad += 'speed' }
            if ((Num $sum 'maxSpin') -gt $lim.spin) { $bad += 'spin' }
            if ((Num $sum 'maxResidual') -gt $lim.residual) { $bad += 'residual' }
            if ((Num $sum 'maxSpread') -gt $lim.spread) { $bad += 'spread' }
            $i6 = if ($bad.Count) { 'fail' } else { 'pass' }
            $i6note = "offline (runtime verdict $earlier; comparability assumed where grids were not recorded; growth not evaluated; spin scale $($scale.ToString('0.00'))): speed $(Field $sum 'maxSpeed')/$($lim.speed.ToString('0.#####')) spin $(Field $sum 'maxSpin')/$($lim.spin.ToString('0.#####')) residual $(Field $sum 'maxResidual')/$($lim.residual.ToString('0.#####')) spread $(Field $sum 'maxSpread')/$($lim.spread.ToString('0.######'))$(if ($bad.Count) { ' exceeded: ' + ($bad -join ',') })"
        }
    } elseif ($idle) {
        $i6note = "absolute maxSpeed=$(Field $idle 'maxSpeed') maxSpin=$(Field $idle 'maxSpin') maxResidual=$(Field $idle 'maxResidual') maxSpread=$(Field $idle 'maxSpread'); " +
            $(if ($idle.d -match 'baseline=ok') { "baseline speed=$(Field $idle 'baseSpeed') spin=$(Field $idle 'baseSpin') residual=$(Field $idle 'baseResidual') spread=$(Field $idle 'baseSpread'); limits speed=$(Field $idle 'limitSpeed') spin=$(Field $idle 'limitSpin') residual=$(Field $idle 'limitResidual') spread=$(Field $idle 'limitSpread') (margin $(Field $idle 'margin'))" } else { 'baseline missing' })
        if ($idle.d -match 'stop=kept') { $i6note += "; native stop kept (spin=$(Field $idle 'stopSpin')): start-up limits speed=$(Field $idle 'startLimitSpeed') spin=$(Field $idle 'startLimitSpin') residual=$(Field $idle 'startLimitResidual'); sustained max speed=$(Field $idle 'sustainedSpeed') spin=$(Field $idle 'sustainedSpin') residual=$(Field $idle 'sustainedResidual')" }
        elseif ($idle.d -match 'stop=none') { $i6note += '; no native stop kept for this window' }
    }
    $end = if ($idle) { $idle.t } elseif ($settle) { $settle.t } elseif ($fin) { $fin.t } else { $g.t }
    $win = @($hMotion | Where-Object { $_.t -ge $g.t -and $_.t -le $end })
    $i123 = foreach ($k in 'i1', 'i2', 'i3') {
        if ($grids -le 1) { 'n/a' }
        elseif (-not $probeBuild) { 'unmeasured' }
        else {
            $v = @($win | ForEach-Object { Field $_ $k })
            if ($v.Count -eq 0) { 'unmeasured' } elseif ($v -contains 'fail') { 'fail' } elseif (@($v | Where-Object { $_ -ne 'pass' }).Count) { 'unmeasured' } else { 'pass' }
        }
    }
    $inv += [pscustomobject]@{ n = [int]$n; grids = $grids; phase = (Field $g 'phase'); since = (Field $g 'sinceSettle')
        i1 = $i123[0]; i2 = $i123[1]; i3 = $i123[2]; i4 = $i4; i5 = $i5; i6 = $i6; i6note = $i6note; samples = $win.Count; idle = (Field $idle 'why') }
}
# I7: a multi-grid engagement begun within 30 s of the previous multi-grid engagement's settle (same session: a
# finite sinceSettle); both engagements hold I1-I6.
$i7 = @()
for ($i = 1; $i -lt $inv.Count; $i++) {
    $a = $inv[$i - 1]; $b = $inv[$i]
    $since = [double]::NaN
    if ($a.grids -le 1 -or $b.grids -le 1 -or $b.n -ne $a.n + 1) { continue }
    if (-not [double]::TryParse([string]$b.since, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$since) -or -not ($since -le 30)) { continue }
    $all = @($a, $b | ForEach-Object { $_.i1, $_.i2, $_.i3, $_.i4, $_.i5, $_.i6 })
    $i7 += if ($all -contains 'fail') { 'fail' } elseif (@($all | Where-Object { $_ -ne 'pass' }).Count) { 'unmeasured' } else { 'pass' }
}
$slotEvents | ForEach-Object { Say "  t=$($_.t) $($_.k) $($_.d)" }
if ($inv.Count -eq 0) { Say "no engagements with invariant records (pre-fix build or no transit)" }
else {
    Say "probe build: $probeBuild (I1-I3 $(if ($probeBuild) { 'required' } else { 'not measured' }) for multi-grid engagements)"
    $inv | ForEach-Object { Say "  engagement $($_.n): grids=$($_.grids) phase=$($_.phase) sinceSettle=$($_.since) I1=$($_.i1) I2=$($_.i2) I3=$($_.i3) I4=$($_.i4) I5=$($_.i5) I6=$($_.i6) havokSamples=$($_.samples)$(if ($_.idle -and $_.idle -ne 'none') { " idle=$($_.idle)" })" }
    $inv | Where-Object { $_.i6note } | ForEach-Object { Say "    engagement $($_.n) I6 $($_.i6): $($_.i6note)" }
    $hMotion | Where-Object { $_.d -match 'i[123]=(fail|unmeasured)' } | Select-Object -First 20 | ForEach-Object { Say "  t=$($_.t) havok.motion $($_.d)" }
}
$slotVerdict = if ($slotEvents.Count -eq 0) { 'NOT USED' } elseif (@($slotEvents | Where-Object { $_.d -match 'usable=False' }).Count) { "UNAVAILABLE ($(($slotEvents | Where-Object { $_.d -match 'usable=False' } | Select-Object -First 1).d -replace '^.*? reason=', ''))" } else { "slot=$(Field $slotEvents[0] 'slot') group=$(Field $slotEvents[0] 'group')" }
$invVerdict = if ($inv.Count -eq 0) { 'NOT USED' } else {
    "engagements=$($inv.Count) multiGrid=$(@($inv | Where-Object { $_.grids -gt 1 }).Count) probe=$probeBuild I1=$(Combine $inv.i1) I2=$(Combine $inv.i2) I3=$(Combine $inv.i3) I4=$(Combine $inv.i4) I5=$(Combine $inv.i5) I6=$(Combine $inv.i6) I7=$(if ($i7.Count) { Combine $i7 } else { 'NOT TESTED' })" }

$dcsVerdict = if ($dcs.Count -eq 0) { 'PENDING' } elseif (@($dcs | Where-Object { $_.d -like '*ok=True*' }).Count -gt 0) { 'PASS' } else { 'FAIL' }

Say ""
# Phase 6B release diagnostics (read-only, no correction): the motion after the heading-lock release, set against the
# assembly's own rest baseline before the charge and the game's behaviour after an ordinary flight stop. Descriptive:
# the I1-I7 verdicts above are unchanged and nothing here gates them.
Say "== Phase 6B release transient"
function MaxOf($evs, [string]$name) {
    $v = @($evs | ForEach-Object { Num $_ $name } | Where-Object { -not [double]::IsNaN($_) })
    if ($v.Count -eq 0) { '-' } else { ($v | Measure-Object -Maximum).Maximum.ToString('0.#####', [Globalization.CultureInfo]::InvariantCulture) }
}
function TraceText($e) { "samples=$(Field $e 'samples') seconds=$(Field $e 'seconds') maxSpeed=$(Field $e 'maxSpeed') maxSpin=$(Field $e 'maxSpin') peakSpinAt=$(Field $e 'peakSpinAt') flips=$(Field $e 'flips') lastExceedAt=$(Field $e 'lastExceedAt') maxTangential=$(Field $e 'maxTangential') maxResidual=$(Field $e 'maxResidual')" }
$relSum = @($events | Where-Object { $_.k -eq 'rel.summary' })
$relSamples = @($events | Where-Object { $_.k -eq 'rel.sample' })
$restBase = @($events | Where-Object { $_.k -eq 'rest.baseline' })
$natStops = @($events | Where-Object { $_.k -eq 'native.stop' -and $_.d -match 'end=' })
$refEvents = @($events | Where-Object { $_.k -like 'reference.*' })
$stopUse = @($events | Where-Object { $_.k -eq 'native.stop' -and $_.d -match 'kept=' })
$gyroArgs = @($events | Where-Object { $_.k -eq 'gyro.args' })
foreach ($b in $restBase) { Say "  rest.baseline t=$($b.t) complete=$(Field $b 'complete'): $(TraceText $b)" }
foreach ($e in $refEvents) { Say "  $($e.k) t=$($e.t): $($e.d)" }
foreach ($n in $natStops) { Say "  native.stop t=$($n.t) end=$(Field $n 'end'): $(TraceText $n)" }
foreach ($r in $relSum) {
    $eng = Field $r 'engagement'
    Say "  release engagement $eng (t=$($r.t)) end=$(Field $r 'end') outcome=$(Field $r 'outcome') gyroCalls=$(Field $r 'gyroCalls'): $(TraceText $r)"
    foreach ($s in @($relSamples | Where-Object { (Field $_ 'engagement') -eq $eng -and (Field $_ 'rel') -match '^[1-4]$' })) {
        Say "    rel=$(Field $s 'rel') memberSpin=$(Field $s 'memberSpin') comSpeed=$(Field $s 'comSpeed') comSpin=$(Field $s 'comSpin') tangential=$(Field $s 'tangential') residual=$(Field $s 'residual') spread=$(Field $s 'spread')"
    }
}
$relVerdict = if ($relSum.Count + $restBase.Count + $natStops.Count + $refEvents.Count -eq 0) { 'NOT USED' } else {
    "releases=$($relSum.Count) baselines=$($restBase.Count) baselinesComplete=$(@($restBase | Where-Object { (Field $_ 'complete') -eq 'true' }).Count) nativeStops=$($natStops.Count) " +
    "releaseMaxSpin=$(MaxOf $relSum 'maxSpin') baselineMaxSpin=$(MaxOf $restBase 'maxSpin') nativeMaxSpin=$(MaxOf $natStops 'maxSpin') " +
    "releaseFlips=$(MaxOf $relSum 'flips') baselineFlips=$(MaxOf $restBase 'flips') rigidResidualMax=$(MaxOf $relSum 'maxResidual') gyroArgs=$($gyroArgs.Count) stopKept=$(@($stopUse | Where-Object { $_.d -match 'kept=true' }).Count) stopRejected=$(@($stopUse | Where-Object { $_.d -match 'kept=false' }).Count) " +
    "refAccepted=$(@($refEvents | Where-Object { $_.k -eq 'reference.window' -and $_.d -match '^accepted' }).Count) refIgnored=$(@($refEvents | Where-Object { $_.k -eq 'reference.window' -and $_.d -match '^ignored' }).Count) " +
    "refRejected=$(@($refEvents | Where-Object { $_.k -eq 'reference.window' -and $_.d -match '^(rejected|refused)' }).Count) refRecalibrated=$(@($refEvents | Where-Object { $_.k -eq 'reference.invalidated' }).Count) refFrozen=$(@($refEvents | Where-Object { $_.k -eq 'reference.frozen' }).Count)" }

Say "== Articulated assemblies (Phase 6C)"
$arStarts = @($events | Where-Object { $_.k -eq 'assembly.start' -and $_.d -match 'articulated=True' })
$arFin = @($events | Where-Object { $_.k -eq 'warp.finish' -and $_.d -match 'jointTicks=[1-9]' })
$arJoint = @($events | Where-Object { $_.k -eq 'violation' -and $_.d -match '^invariant-joint' })
$arTopo = @($events | Where-Object { $_.k -eq 'warp.finish' -and $_.d -match 'reason=assembly (topology|membership) changed \(([a-z ]+)' })
$arSuites = @($events | Where-Object { $_.k -eq 'autotest.start' -and $_.d -match 'suite=articulated' })
$arEnd = @($events | Where-Object { $_.k -eq 'autotest.end' -and $_.d -match 'verdict=' }) | Select-Object -Last 1
$arRestore = @($events | Where-Object { $_.k -eq 'autotest.mech-restore' })
$arJointMax = (@($arFin | ForEach-Object { Num $_ 'jointError' }) + 0 | Measure-Object -Maximum).Maximum
$arKinds = ($arTopo | ForEach-Object { if ($_.d -match 'changed \(([a-z ]+)') { $Matches[1] } } | Group-Object | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ','
$arUsed = $arStarts.Count + $arSuites.Count -gt 0
if (-not $arUsed) { Say "no articulated assembly charged and no articulated suite armed" }
else {
    Say "articulatedCharges=$($arStarts.Count) jointCheckedRuns=$($arFin.Count) maxJointError=$($arJointMax.ToString('F4')) jointViolations=$($arJoint.Count) topologyEnds=$($arTopo.Count) kinds=[$arKinds]"
    $arStarts | Select-Object -First 3 | ForEach-Object { Say "  t=$($_.t) assembly.start $($_.d)" }
    $events | Where-Object { $_.k -in 'autotest.mech-start', 'autotest.mech-record', 'autotest.mech-case', 'autotest.mech-restore' } | ForEach-Object { Say "  t=$($_.t) $($_.k) $($_.d)" }
    $arJoint | ForEach-Object { Say "  t=$($_.t) violation $($_.d)" }
}

# Phase 6D-0: read-only passenger diagnostics. Descriptive: nothing here gates another verdict.
Say "== Passengers (Phase 6D-0, read-only)"
$pax = @($events | Where-Object { $_.k -like 'pax.*' })
$pxSlot = @($pax | Where-Object { $_.k -eq 'pax.slot' }) | Select-Object -Last 1
$pxCensus = @($pax | Where-Object { $_.k -eq 'pax.census' })
$pxSeat = @($pax | Where-Object { $_.k -eq 'pax.seat' })
$pxStart = @($pxSeat | Where-Object { (Field $_ 'step') -eq 'start-unseat' })
$pxPlaced = @($pxSeat | Where-Object { (Field $_ 'step') -eq 'placed' })
$pxPause = @($pxSeat | Where-Object { (Field $_ 'step') -eq 'pause-exceeded' })
$pxCarry = @($pax | Where-Object { $_.k -eq 'pax.carry' })
$pxTrack = @($pax | Where-Object { $_.k -eq 'pax.track' })
$pxDeath = @($pax | Where-Object { $_.k -eq 'pax.death' })
$pxRest = @($pax | Where-Object { $_.k -eq 'pax.rest-contact' })
$pxClasses = ($pxCensus | Group-Object { Field $_ 'class' } | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ','
function SumOf($evs, [string]$name) { $v = @($evs | ForEach-Object { Num $_ $name } | Where-Object { -not [double]::IsNaN($_) }); if ($v.Count) { ($v | Measure-Object -Sum).Sum } else { 0 } }
$pxSlotText = if ($pxSlot) { "$(Field $pxSlot 'usable')@$(Field $pxSlot 'slot')" } else { 'none' }
if ($pax.Count -eq 0) { Say "no passenger diagnostics" }
else {
    if ($pxSlot) { Say "  pax.slot $($pxSlot.d)" }
    $pxCensus | Where-Object { (Field $_ 'reason') -ne 'change' } | Select-Object -First 12 | ForEach-Object { Say "  t=$($_.t) $($_.e) census $($_.d)" }
    $pxSeat | Select-Object -First 20 | ForEach-Object { Say "  t=$($_.t) $($_.e) seat $($_.d)" }
    $pxCarry | ForEach-Object { Say "  t=$($_.t) $($_.e) carry $($_.d)" }
    $pxDeath | ForEach-Object { Say "  t=$($_.t) $($_.e) death $($_.d)" }
    $pxRest | ForEach-Object { Say "  t=$($_.t) $($_.e) rest-contact $($_.d)" }
}
$pxVerdict = if ($pax.Count -eq 0) { 'NOT USED' } else {
    "slot=$pxSlotText census=$($pxCensus.Count) classes=[$pxClasses] seatExits=$($pxStart.Count) placed=$($pxPlaced.Count) maxLatency=$(MaxOf $pxPlaced 'latency') " +
    "maxFromSeat=$(MaxOf $pxPlaced 'fromSeatNow') pauseExceeded=$($pxPause.Count) carryRuns=$($pxCarry.Count) seatedMaxMove=$(MaxOf $pxCarry 'seatedMaxMove') " +
    "freeMaxMove=$(MaxOf $pxCarry 'freeMaxMove') stranded=$(SumOf $pxCarry 'c4Stranded') left=$(SumOf $pxCarry 'c5Left') tracks=$($pxTrack.Count) trackMaxMove=$(MaxOf $pxTrack 'maxMove') " +
    "deaths=$($pxDeath.Count) restContacts=$($pxRest.Count)" }

# Phase 6D-1: the free pilot carried during a transit (one pax.transit summary per transit).
$fpTransit = @($events | Where-Object { $_.k -eq 'pax.transit' })
$fpFree = @($events | Where-Object { $_.k -eq 'pax.free' })
if ($fpTransit.Count) {
    Say "== Free pilot (Phase 6D-1)"
    $fpFree | Where-Object { $_.d -notmatch '^step=hold' } | Select-Object -First 30 | ForEach-Object { Say "  t=$($_.t) $($_.e) $($_.d)" }
    $fpTransit | ForEach-Object { Say "  t=$($_.t) transit $($_.d)" }
}
$fpVerdict = if ($fpTransit.Count -eq 0) { 'NOT USED' } else {
    "transits=$($fpTransit.Count) unseats=$(SumOf $fpTransit 'unseats') reseats=$(SumOf $fpTransit 'reseats') carried=$(SumOf $fpTransit 'carried') holds=$(SumOf $fpTransit 'holds') " +
    "maxHeldRun=$(MaxOf $fpTransit 'maxHeldRun') doubleWrites=$(SumOf $fpTransit 'doubleWrites') maxCarryError=$(MaxOf $fpTransit 'maxCarryError') maxCarryAngle=$(MaxOf $fpTransit 'maxCarryAngle') " +
    "maxVelocityError=$(MaxOf $fpTransit 'maxVelocityError') maxMove=$(MaxOf $fpTransit 'maxMove') maxOutside=$(MaxOf $fpTransit 'maxOutside') latched=$(@($fpTransit | Where-Object { $_.d -match 'latched=True' }).Count) " +
    "failures=$(@($fpTransit | Where-Object { $_.d -notmatch 'failure=none' }).Count)" }

# 6D-2/3: the combined movement and lifecycle suite (native character input; rest baseline; lifecycle SKIPPED entries).
$mvStart = @($events | Where-Object { $_.k -eq 'autotest.start' -and $_.d -match 'suite=movement' }) | Select-Object -Last 1
$mvVerdict = 'NOT USED'
if ($mvStart) {
    $mvCases = @($events | Where-Object { $_.k -eq 'autotest.case' -and $_.t -ge $mvStart.t -and $_.d -match 'case=(move|life)-' })
    $mvEnd = @($events | Where-Object { $_.k -eq 'autotest.end' -and $_.t -ge $mvStart.t }) | Select-Object -First 1
    $mvRest = @($mvCases | Where-Object { $_.d -match 'case=move-rest ' }) | Select-Object -Last 1
    function MvCount([string]$r) { @($mvCases | Where-Object { $_.d -match "result=$r " }).Count }
    Say "== Movement and lifecycle (Phase 6D-2/3)"
    $mvCases | ForEach-Object { Say "  t=$($_.t) $($_.d)" }
    $mvVerdict = "suiteVerdict=$(if ($mvEnd) { Field $mvEnd 'verdict' } else { 'NONE' }) cases=$($mvCases.Count) pass=$(MvCount 'PASS') fail=$(MvCount 'FAIL') skipped=$(MvCount 'SKIPPED') unverified=$(MvCount 'UNVERIFIED') " +
        "rest=$(if ($mvRest) { Field $mvRest 'result' } else { 'NONE' }) restores=$(@($events | Where-Object { $_.k -eq 'autotest.move-restore' -and $_.t -ge $mvStart.t }).Count)"
}

Say "== Verdict"
Say "VERDICT dcs-phase: $dcsVerdict"
Say "VERDICT warp-observed: $(if (@($warps | Where-Object { $_.k -eq 'warp.begin' }).Count) { 'YES' } else { 'NO' })"
Say "VERDICT marker-divergence: $(if ($divergence.Count) { 'OBSERVED' } else { 'NONE' })"
Say "VERDICT replication-exception: $(if ($replEx.Count) { 'OBSERVED' } else { 'NONE' })"
Say "VERDICT assertions-in-game-log: $(if ($gameHits.Count) { [int]$gameHits['Assertion Failure'] } else { 'UNKNOWN' })"
Say "VERDICT stale-spawn-despawns: $($stale.Count)"
Say "VERDICT encounter-hypothesis: $(
    if (-not ($divergence.Count -or $replEx.Count)) { 'NOT TESTED (no divergence or exception reproduced)' }
    elseif ($correlated -gt 0) { "SUPPORTED ($correlated encounter events within $CorrelateTicks ticks before the first failure)" }
    else { 'FALSIFIED (failure without preceding encounter churn: look at antenna and sector events)' })"
Say "VERDICT marker-divergence-stats: episodes=$($eps.Count) maxMagnitude=$maxEpMag longestTicks=$maxEpDur divergentTicks=$divTicks per1000Ticks=$per1000"
Say "VERDICT assertion-burst: signatures=$($asserts.Count) total=$burstTotal firstInWarpWindow=$(if ($burst.Count) { @($burst | Where-Object { $_.inWarp }).Count -eq $burst.Count } else { 'n/a' })"
Say "VERDICT transit: $(if ($tx.Count -eq 0) { 'NOT USED' } else { "commits=$($commits.Count) exits=$($exits.Count) verified=$($verifies.Count - $verifyBad.Count)/$($verifies.Count) aborts=$($aborts.Count) memberSectorInits=$inTransitInits" })"
Say "VERDICT route: $(if ($route.Count -eq 0) { 'NOT USED' } else { "transits=$($routeStarts.Count) failures=$($routeFails.Count) brakes=$($routeBrakes.Count) emergencyStops=$($emergency.Count) selfCheckFailed=$($selfBad.Count) maxDeviation=$($maxDev.ToString("F4")) released=$($routeReleases.Count)/$($routeStarts.Count)" })"
Say "VERDICT flight: $(if ($engages.Count -eq 0) { 'NOT USED' } else { "engages=$($engages.Count) moving=$($moving.Count) handovers=$($handovers.Count) inputEnded=$($rotEnded.Count) lockedMovement=$moveTicks lockedRotation=$rotTicks lockReleased=$($unlocks.Count)/$($locks.Count) maxLateral=$($maxLat.ToString("F3")) maxHeading=$($maxHead.ToString("F3")) releaseTargetOffset=$(MaxOf $unlocks 'targetOffset') reticlePrevented=$(MaxOf $unlocks 'reticlePrevented')" })"
Say "VERDICT charge: $(if ($acts.Count -eq 0) { 'NOT USED' } else { "activations=$($acts.Count) engaged=$($chEngaged.Count) cancelled=$($chCancelled.Count) waited=$($chWaited.Count) reaims=$($chReaims.Count) badCountdown=$($chBadCount.Count) badOrder=$($chBadOrder.Count) shortCharge=$($chShort.Count)" })"
Say "VERDICT arrival: $(if ($arr.Count -eq 0 -and $settles.Count -eq 0) { 'NOT USED' } else { "arrivals=$($arrStarts.Count) failures=$($arrFails.Count) holds=$($arrHolds.Count) stopShort=$($arrShort.Count) settles=$($settles.Count) notReady=$($settleBad.Count) ungated=$($unverified.Count)" })"
Say "VERDICT autotest: $(if ($atStarts.Count -eq 0) { 'NOT USED' } else { "cases=$($atCases.Count) passed=$($atPassed.Count) failed=$($atFailed.Count) live=$($atLive.Count) injected=$($atCases.Count - $atLive.Count) cleanupViolations=$($atCleanBad.Count) aborted=$($atAborted.Count)" })"
Say "VERDICT articulated: $(if (-not $arUsed) { 'NOT USED' } else { "charges=$($arStarts.Count) jointRuns=$($arFin.Count) maxJointError=$($arJointMax.ToString('F4')) jointViolations=$($arJoint.Count) topologyEnds=$($arTopo.Count) suites=$($arSuites.Count) suiteVerdict=$(if ($arEnd) { Field $arEnd 'verdict' } else { 'NONE' }) restored=$(@($arRestore | Where-Object { $_.d -match 'restored=True' }).Count)/$($arRestore.Count)" })"
Say "VERDICT save: $(if ($saves.Count -eq 0) { 'NOT USED' } else { "captures=$($saves.Count) duringWarp=$($savesInWarp.Count) inTransit=$(@($savesInWarp | Where-Object { $_.d -match 'registry=True' }).Count)" })"
Say "VERDICT pilot-distance: $(if ($pilotDist.Count -eq 0) { 'NOT MEASURED' } else { "runs=$($pilotDist.Count) max=$($pilotMax.ToString("F1")) over25m=$($pilotFar.Count)" })"
Say "VERDICT census: $(if ($census.Count -eq 0) { 'NOT USED' } else { "presses=$($cStarts.Count) skipped=$($cSkips.Count) multiBody=$($cMulti.Count) withStatic=$($cStatic.Count) attaching=$($cAttach.Count) changes=$($cChanges.Count) topologyEvents=$($cTopo.Count) aggregateBoxOnly=$($cAggOnly.Count) hullBoxOnly=$($cHullOnly.Count) errors=$($cErrors.Count)" })"
Say "VERDICT assembly: $(if ($aStarts.Count + $aRejects.Count -eq 0) { 'NOT USED' } else { "charges=$($aStarts.Count) multiGrid=$($aMulti.Count) rejected=$($aRejects.Count) exits=$($aExits.Count) badExits=$($aBadExits.Count) nearfieldHits=$($aNear.Count) integrityEnds=$($aEnds.Count) samples=$($aSamples.Count) speedViolations=$($aSpeedBad.Count) maxDrift=$($aDriftMax.ToString("F4")) maxMass=$($aMassMax.ToString("F0"))" })"
Say "VERDICT relocation-slot: $slotVerdict"
Say "VERDICT invariants: $invVerdict"
Say "VERDICT release-transient: $relVerdict"
Say "VERDICT passengers: $pxVerdict"
Say "VERDICT free-pilot: $fpVerdict"
Say "VERDICT movement: $mvVerdict"
$clm = @($events | Where-Object { $_.k -eq 'client.members' -and $_.d -match 'worst=' })
Say "VERDICT client-members: $(if ($clm.Count -eq 0) { 'NOT MEASURED' } else { "transits=$($clm.Count) trailing=$(@($clm | Where-Object { [int](Field $_ 'trailing') -gt 0 }).Count) maxWorst=$(($clm | ForEach-Object { Num $_ 'worst' } | Measure-Object -Maximum).Maximum)" })"
Say "VERDICT termination: $termination"
Say "VERDICT crash: $(switch ($termination) { 'RUNTIME-CRASH' { 'YES' } 'INDETERMINATE' { 'UNKNOWN' } default { 'NO' } })"

$lines | Set-Content (Join-Path $Run 'report.txt') -Encoding utf8
