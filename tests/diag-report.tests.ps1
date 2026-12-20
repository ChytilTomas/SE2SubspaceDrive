# Regression tests for tools\diag-report.ps1:
#   1. the small hand-made fixture run;
#   2. the archived Phase 1 run (tests\baselines): the quantitative baseline for Phase 2;
#   3. synthetic shutdown and crash cases for the termination classifier.
#   powershell -NoProfile -ExecutionPolicy Bypass -File tests\diag-report.tests.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$report = Join-Path $root 'tools\diag-report.ps1'
$checks = 0

function Run-Report([string]$source, [scriptblock]$prepare) {
    $work = Join-Path ([IO.Path]::GetTempPath()) "diag-report-test-$PID-$([guid]::NewGuid().ToString('N').Substring(0, 6))"
    Copy-Item $source $work -Recurse
    try {
        if ($prepare) { & $prepare $work }
        (& $report -Run $work | Out-String)
    } finally { Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue }
}
function Expect([string]$name, [string]$out, [string[]]$expect) {
    $script:checks += $expect.Count
    $missing = $expect | Where-Object { -not $out.Contains($_) }
    if ($missing) { $out; throw "diag-report test '$name' FAILED, missing: $($missing -join ' | ')" }
}

# 1. fixture: fatal exception with no exit marker is a runtime crash
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') $null
Expect 'fixture' $out @(
    'VERDICT dcs-phase: PASS', 'VERDICT warp-observed: YES', 'VERDICT marker-divergence: OBSERVED',
    'VERDICT replication-exception: NONE', 'VERDICT assertions-in-game-log: 1', 'VERDICT stale-spawn-despawns: 1',
    'VERDICT encounter-hypothesis: SUPPORTED', 'VERDICT termination: RUNTIME-CRASH', 'VERDICT crash: YES',
    'sector.init: 1 logged (1 attributed', 'short-lived encounter EncA', 'cluster creations from per-second stats: 2',
    'Procedural Generation Trigger', 'max |server-client|=1', 'Blacklisted module', 'VERDICT assertion-burst: signatures=1 total=1')

# 2. archived Phase 1 run (23:37 to 23:55, 7 December 2026, 14 warps, game 4.1.1.84): shutdown-time report, not a crash
$base = Join-Path $PSScriptRoot 'baselines\phase1-20261207_233752_107660'
$out = Run-Report $base $null
Expect 'baseline' $out @(
    'VERDICT dcs-phase: PASS', 'VERDICT warp-observed: YES', 'VERDICT marker-divergence: NONE',
    'VERDICT termination: SHUTDOWN-REPORT', 'VERDICT crash: NO',
    'VERDICT assertion-burst: signatures=1 total=82869 firstInWarpWindow=True',
    'signature: PendingEntitiesForClose.Contains(entity) [Session.cs:556]',
    'first: game log line 997, server tick 18080', 'inside warp run #3 (begin tick 17745, +335 ticks)',
    'nearest preceding encounter event: enc.tryspawn at tick 18074',
    'VERDICT marker-divergence-stats: episodes=212 maxMagnitude=7 longestTicks=4 divergentTicks=329',
    'episodes >=5 ticks=0', 'starting inside a warp window=210',
    'VERDICT stale-spawn-despawns: 27', 'VERDICT encounter-hypothesis: NOT TESTED',
    'spawn=147 tryspawn=147 delete=143 despawn=143 stale-spawn despawns=27',
    'sector queue totals from per-second stats: init=43010 destroy=41976 blocking=1098')

# 3. synthetic termination cases, built from the archived run by replacing its game log
function With-GameLog([string[]]$lines, [switch]$Dump) {
    Run-Report $base {
        param($w)
        $log = Get-ChildItem $w -Filter 'SpaceEngineers2_*_107660.log' | Select-Object -First 1
        Set-Content $log.FullName $lines -Encoding utf8
        if ($Dump) { Set-Content (Join-Path $w 'crash.dmp') 'x' }
    }
}
$ts = '2026-12-07 23:55:08.4'
$exit = "$ts - Main Thread ->  [VRAGE_CORE]: Exiting application loop."
$fatal = "$ts - Main Thread ->  [Crash Handler]: A fatal exception was caught by the crash handler. Preparing the crash report."
$first = "$ts - Main Thread ->  Exception occurred: Keen.VRage.Core.Platform.CrashReporting.FirstLogMessageException: x"
$other = "$ts - Main Thread ->  Exception occurred: System.AccessViolationException: x"

Expect 'normal shutdown' (With-GameLog @($exit)) @('VERDICT termination: NORMAL-SHUTDOWN', 'VERDICT crash: NO', 'VERDICT assertion-burst: signatures=0')
Expect 'shutdown report (warning)' (With-GameLog @($exit, $fatal, $first)) @('VERDICT termination: SHUTDOWN-REPORT', 'VERDICT crash: NO')
Expect 'crash before exit' (With-GameLog @($fatal, $other)) @('VERDICT termination: RUNTIME-CRASH', 'VERDICT crash: YES', 'no exit marker before it')
Expect 'crash with other exception after exit marker' (With-GameLog @($exit, $fatal, $other)) @('VERDICT termination: RUNTIME-CRASH', 'VERDICT crash: YES')
Expect 'no markers, minidump' (With-GameLog @('x') -Dump) @('VERDICT termination: RUNTIME-CRASH', '1 minidump')
Expect 'no markers, no dump' (With-GameLog @('x')) @('VERDICT termination: INDETERMINATE', 'VERDICT crash: UNKNOWN')
Expect 'dump does not override clean exit' (With-GameLog @($exit) -Dump) @('VERDICT termination: NORMAL-SHUTDOWN', 'VERDICT crash: NO')
# the parser falls back to the live game log folder, so hide it from this case
$realAppData = $env:APPDATA; $env:APPDATA = Join-Path ([IO.Path]::GetTempPath()) "diag-empty-$PID"
try { Expect 'no game log' (Run-Report $base { param($w) Get-ChildItem $w -Filter 'SpaceEngineers2_*.log' | Remove-Item; Remove-Item (Join-Path $w 'violation_assertion.gamelog.txt') }) @('VERDICT termination: INDETERMINATE', 'game log not available') } finally { $env:APPDATA = $realAppData }

# assertion without an exit summary is a lower bound, counted from logged lines
$a = "$ts - Main Thread ->  Assertion Failure: 'Foo.Bar(x)' evaluated to true"
Expect 'assertion without summary' (With-GameLog @($a, $a, $exit)) @('signature: Foo.Bar(x)', 'total: 2 (logged lines only', 'tick unknown')

# 4. Phase 2 transit section on synthetic events: member sector inits are counted only while registered
$transitEvents = @(
    '{"t":400,"ms":1,"k":"transit.begin","e":"370:2","d":"gen=1 members=370:2,3598:1,81:1","n":0}',
    '{"t":401,"ms":1,"k":"transit.commit","e":"370:2","d":"gen=1 registered=370:2,3598:1,81:1","n":0}',
    '{"t":450,"ms":1,"k":"sector.init","e":"81:1","d":"RefCountingSectorsInfo/4096 [X:1, Y:2, Z:3]","n":1}',
    '{"t":451,"ms":1,"k":"sector.init","e":"999:1","d":"RefCountingSectorsInfo/4096 [X:1, Y:2, Z:4]","n":1}',
    '{"t":500,"ms":1,"k":"transit.exit","e":"370:2","d":"gen=1 reason=complete finalWrite=True","n":0}',
    '{"t":501,"ms":1,"k":"sector.init","e":"370:2","d":"RefCountingSectorsInfo/4096 [X:9, Y:2, Z:3]","n":1}',
    '{"t":502,"ms":1,"k":"transit.verify","e":"370:2","d":"gen=1 ok=True moved=180000.0","n":0}',
    '{"t":601,"ms":1,"k":"transit.commit","e":"370:2","d":"gen=2 registered=370:2,3598:1,81:1","n":0}',
    '{"t":650,"ms":1,"k":"transit.abort","e":"","d":"gen=2 from=Transit reason=world unloading writes=False","n":0}',
    '{"t":660,"ms":1,"k":"tick.stat","e":"","d":"ticks=60 avg=1.00 max=2.00 init=0 destroy=0 blocking=0 cl+=0 cl-=0 migrate=0 reorder=0 warp=False transit=[state=Idle gen=2 suppressed=812 refreshes=9 relocations=600] triggers=[]","n":60}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $transitEvents -Encoding utf8 }
Expect 'transit section' $out @('VERDICT transit: commits=2 exits=1 verified=1/1 aborts=1 memberSectorInits=1',
    'counters: state=Idle gen=2 suppressed=812', 'sector inits attributed to a registered member during transit: 1')
Expect 'baseline has no transit' (Run-Report $base $null) @('VERDICT transit: NOT USED')

# 5. Phase 3 route section on synthetic events: brakes, failures, emergency stops, release accounting, deviation
$routeEvents = @(
    '{"t":400,"ms":1,"k":"route.start","e":"370:2","d":"transit=1 offset=41.0 margin=241.0 box=30.0x20.0x40.0 dcsThread=True","n":0}',
    '{"t":405,"ms":1,"k":"route.load","e":"","d":"transit=1 seg=1 start=0 latency=50ms","n":0}',
    '{"t":405,"ms":1,"k":"route.selfcheck","e":"","d":"transit=1 seen=True","n":0}',
    '{"t":406,"ms":1,"k":"route.spool","e":"370:2","d":"waited=100ms cleared=4096","n":0}',
    '{"t":407,"ms":1,"k":"route.load","e":"","d":"transit=1 seg=2 start=4096 latency=120ms","n":0}',
    '{"t":408,"ms":1,"k":"route.refine","e":"","d":"transit=1 seg=2 start=4096","n":0}',
    '{"t":412,"ms":1,"k":"route.refine.load","e":"","d":"transit=1 seg=2 latency=240ms","n":0}',
    '{"t":450,"ms":1,"k":"route.block","e":"","d":"transit=1 seg=3 at=9000 progress=2000","n":0}',
    '{"t":451,"ms":1,"k":"route.brake","e":"370:2","d":"progress=2100 speed=2900 cleared=9000","n":0}',
    '{"t":600,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=route obstruction ahead commanded=6500.0 elapsed=4.100 maxDeviation=0.0003 checkedTicks=240 started=True","n":0}',
    '{"t":604,"ms":1,"k":"route.release","e":"","d":"transit=1 reason=transit released segments=3 orphans=0","n":0}',
    '{"t":700,"ms":1,"k":"route.start","e":"370:2","d":"transit=2 offset=41.0 margin=241.0 box=30.0x20.0x40.0 dcsThread=True","n":0}',
    '{"t":710,"ms":1,"k":"route.refine","e":"","d":"transit=2 seg=1 start=0","n":0}',
    '{"t":720,"ms":1,"k":"route.fail","e":"","d":"transit=2 seg=2 reason=preload timed out","n":0}',
    '{"t":725,"ms":1,"k":"route.refine.fail","e":"","d":"transit=2 seg=1 reason=refinement timed out","n":0}',
    '{"t":730,"ms":1,"k":"route.fail","e":"","d":"transit=2 seg=3 reason=released while pending","n":0}',
    '{"t":800,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=route clearance lost: emergency stop commanded=900.0 elapsed=2.000 maxDeviation=0.0120 checkedTicks=100 started=True","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $routeEvents -Encoding utf8 }
Expect 'route section' $out @('VERDICT route: transits=2 failures=1 brakes=1 emergencyStops=1 selfCheckFailed=0 maxDeviation=0.0120 released=1/2',
    'preload latency ms: min=50 mean=85 max=120', 'precise refinements: requested=2 loaded=1 failed=1', 'preloads still pending at release (orphaned, not failures): 1', 'max commanded/observed position deviation: 0.0120 m')
Expect 'baseline has no route probe' (Run-Report $base $null) @('VERDICT route: NOT USED')

# 6. Phase 4A flight-control section: moving engages, handover pose, rotation never ends a run, lock released
$flightEvents = @(
    '{"t":400,"ms":1,"k":"warp.engage","e":"370:2","d":"level=I forward=98.5 limit=100 lateral=0.40 angular=0.001","n":0}',
    '{"t":400,"ms":1,"k":"heading.lock","e":"370:2","d":"","n":0}',
    '{"t":414,"ms":1,"k":"route.handover","e":"370:2","d":"waited=233ms progress=24.1 lateral=0.120 heading=0.050 speed=98.5 forward=98.5","n":0}',
    '{"t":700,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=pilot disengaged commanded=9000.0 elapsed=5.000 maxDeviation=0.0040 checkedTicks=300 started=True rotationTicks=42 movementTicks=17 charged=True","n":0}',
    '{"t":700,"ms":1,"k":"heading.release","e":"370:2","d":"reason=pilot disengaged overrides=600 thrustOverrides=300","n":0}',
    '{"t":800,"ms":1,"k":"warp.engage","e":"370:2","d":"level=II forward=0.0 limit=100 lateral=0.00 angular=0.000","n":0}',
    '{"t":800,"ms":1,"k":"heading.lock","e":"370:2","d":"","n":0}',
    '{"t":805,"ms":1,"k":"route.handover","e":"370:2","d":"waited=80ms progress=0.0 lateral=0.000 heading=0.210 speed=0.0 forward=0.0","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $flightEvents -Encoding utf8 }
Expect 'flight section' $out @('VERDICT flight: engages=2 moving=1 handovers=2 inputEnded=0 lockedMovement=17 lockedRotation=42 lockReleased=1/2 maxLateral=0.120 maxHeading=0.210',
    'locked input while committed: rotation 42 ticks in 1 runs, movement 17 ticks in 1 runs, runs ended by flight input: 0, thrust-job overrides: 300')
Expect 'baseline has no flight events' (Run-Report $base $null) @('VERDICT flight: NOT USED')

# 6A. Phase 6A assembly census: multi-body press, static press, false-positive passengers, attach and topology events
$censusEvents = @(
    '{"t":400,"ms":1,"k":"census.start","e":"1:1","d":"anchor=370:2 seated=True members=5 grids=2 characters=1 seats=1 other=1 static=0 connectedToStatic=False links=1 rigidGroups=1 attaching=False box=(0.00,0.00,0.00)..(10.00,5.00,5.00)","n":0}',
    '{"t":400,"ms":1,"k":"census.link","e":"370:2","d":"a=370:2 b=371:1 kinds=SharedMotion","n":0}',
    '{"t":400,"ms":1,"k":"census.nearby","e":"380:1","d":"class=AggregateBoxOnly inHull=False inAggregate=True dist=40.0 npc=True alive=True parent=none seat=none support=none","n":0}',
    '{"t":400,"ms":1,"k":"census.nearby","e":"381:1","d":"class=HullBoxOnly inHull=True inAggregate=True dist=4.0 npc=False alive=True parent=none seat=none support=none","n":0}',
    '{"t":400,"ms":1,"k":"census.nearby","e":"","d":"outside characters not listed=3","n":0}',
    '{"t":460,"ms":1,"k":"census.change","e":"","d":"sample=2 link+ 370:2-372:1 SixDof; attaching False->True","n":0}',
    '{"t":470,"ms":1,"k":"census.topology","e":"","d":"a=370:2 b=372:1 aMember=True bMember=False","n":0}',
    '{"t":500,"ms":1,"k":"census.end","e":"","d":"reason=window elapsed samples=20 changes=1 topologyMember=1 topologyOther=0 maxBoxDrift=0.00","n":0}',
    '{"t":900,"ms":1,"k":"census.start","e":"1:1","d":"anchor=370:2 seated=True members=3 grids=1 characters=1 seats=1 other=0 static=0 connectedToStatic=True links=0 rigidGroups=1 attaching=False box=none","n":0}',
    '{"t":950,"ms":1,"k":"census.skip","e":"","d":"alive characters=2","n":0}',
    '{"t":960,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=pilot or grid no longer eligible commanded=900.0 elapsed=2.000 maxDeviation=0.0010 checkedTicks=100 started=True rotationTicks=0 movementTicks=0 charged=True pilotDistance=143.2","n":0}',
    '{"t":970,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=pilot disengaged commanded=900.0 elapsed=2.000 maxDeviation=0.0010 checkedTicks=100 started=True rotationTicks=0 movementTicks=0 charged=True pilotDistance=3.1","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $censusEvents -Encoding utf8 }
Expect 'census section' $out @('VERDICT census: presses=2 skipped=1 multiBody=1 withStatic=1 attaching=1 changes=1 topologyEvents=1 aggregateBoxOnly=1 hullBoxOnly=1 errors=0',
    'characters not natively connected: hullBoxOnly=1 aggregateBoxOnly=1 npc=1',
    'pilot to cockpit distance at finish: runs=2 max=143.2 m, over 25 m (pilot not carried): 1', 'VERDICT pilot-distance: runs=2 max=143.2 over25m=1')
Expect 'baseline pilot distance not measured' (Run-Report $base $null) @('VERDICT pilot-distance: NOT MEASURED')
Expect 'baseline has no census events' (Run-Report $base $null) @('VERDICT census: NOT USED')

# 6B. Phase 6B rigid assemblies: multi-grid charge, rejection, clean and bad exits, near-field hit, integrity end
$assemblyEvents = @(
    '{"t":400,"ms":1,"k":"assembly.start","e":"370:2","d":"anchor=370:2 grids=3 links=2 registered=370:2,371:1,372:1,373:1,1:1 sweepRadius=40.0 mass=[370:2=90000,371:1=5000,372:1=5000] totalMass=100000","n":0}',
    '{"t":420,"ms":1,"k":"route.nearfield","e":"370:2","d":"progress=12.0 member=371:1 hitBody=500:1 hitAt=(1.0,2.0,3.0) fraction=0.400 segment=1/1 box=10.0x4.0x6.0 center=(0.0,0.0,0.0) sweep=30.0","n":0}',
    '{"t":430,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=stopped short (obstacle detected) commanded=12.0 elapsed=1.000 maxDeviation=0.0010 checkedTicks=50 started=True rotationTicks=0 movementTicks=0 charged=True pilotDistance=0.8 grids=3 maxDrift=0.0004","n":0}',
    '{"t":432,"ms":1,"k":"assembly.exit","e":"370:2","d":"grids=3 missing=0 drift=0.0004 maxSpeed=0.010","n":0}',
    '{"t":500,"ms":1,"k":"assembly.start","e":"380:1","d":"anchor=380:1 grids=1 links=0 registered=380:1,381:1,1:1 sweepRadius=12.0 mass=[380:1=20000] totalMass=20000","n":0}',
    '{"t":530,"ms":1,"k":"warp.finish","e":"380:1","d":"reason=assembly topology changed (380:1-390:1) commanded=0.0 elapsed=0.000 maxDeviation=0.0000 checkedTicks=0 started=False rotationTicks=0 movementTicks=0 charged=False pilotDistance=0.8 grids=1 maxDrift=0.0000","n":0}',
    '{"t":560,"ms":1,"k":"assembly.exit","e":"380:1","d":"grids=1 missing=1 drift=NaN maxSpeed=0.000","n":0}',
    '{"t":600,"ms":1,"k":"assembly.reject","e":"","d":"reason=ship attached to a static object","n":0}',
    '{"t":420,"ms":1,"k":"assembly.sample","e":"370:2","d":"phase=pre reloc=1 tick=420 worstSpeed=370:2:0.000 worstErr=371:1:0.001 dvPred=(0.000,0.000,0.000) members=[370:2 err=0.000 v=(0.00,0.00,0.00) w=0.0000 pv=(0.00,0.00,0.00) pw=0.0000;]","n":0}',
    '{"t":433,"ms":1,"k":"violation","e":"","d":"exit-speed: member 371:1 at 563.5 m/s one tick after the exit write; warp disabled for this launch","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $assemblyEvents -Encoding utf8 }
Expect 'assembly section' $out @('  t=420 sample phase=pre reloc=1 tick=420 worstSpeed=370:2:0.000 worstErr=371:1:0.001 dvPred=(0.000,0.000,0.000)',
    'VERDICT assembly: charges=2 multiGrid=1 rejected=1 exits=2 badExits=1 nearfieldHits=1 integrityEnds=1 samples=1 speedViolations=1 maxDrift=0.0004 maxMass=100000')
Expect 'baseline has no assembly events' (Run-Report $base $null) @('VERDICT assembly: NOT USED')

# 6B fix. Invariants I1-I7 per engagement: a probe build, two docked engagements 12 s apart (I7), a single grid (I1-I3
# n/a), and a docked engagement whose idle window was cut short (unmeasured, never pass).
function Inv-Events([string]$i2, [string]$idle2, [string]$probe) {
    @(
    '{"t":1,"ms":1,"k":"diag.start","e":"","d":"plugin=x dll=y havokProbe=@PROBE@","n":0}',
    '{"t":2,"ms":1,"k":"transit.slot","e":"","d":"usable=True slot=412 group=OnAddGravity reason=none","n":0}',
    '{"t":100,"ms":1,"k":"warp.engage","e":"370:2","d":"level=I forward=0.0 grids=3 phase=slot412 engagement=1 sinceSettle=NaN","n":0}',
    '{"t":150,"ms":1,"k":"havok.motion","e":"370:2","d":"phase=tick tick=150 grids=3 i1=pass i2=pass i3=pass group=1","n":0}',
    '{"t":200,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=maximum activation duration reached started=True grids=3 engagement=1 phase=slot412 transitSpeed=0.0001 speedTicks=90 i4=pass","n":0}',
    '{"t":202,"ms":1,"k":"assembly.exit","e":"370:2","d":"grids=3 missing=0 drift=0.0004 maxSpeed=0.000 fastest=371:1 engagement=1 i5=pass","n":0}',
    '{"t":204,"ms":1,"k":"warp.settle","e":"370:2","d":"outcome=ready ticks=3 engagement=1 i5=pass","n":0}',
    '{"t":500,"ms":1,"k":"havok.motion","e":"370:2","d":"phase=idle grids=3 i1=pass i2=pass i3=pass group=1","n":0}',
    '{"t":804,"ms":1,"k":"assembly.idle","e":"370:2","d":"verdict=Pass engagement=1 grids=3 samples=600 maxSpeed=0.0001 maxSpin=0.00001 maxResidual=0 maxSpread=0 baseline=ok baseSpeed=0 baseSpin=0 baseResidual=0 baseSpread=0 limitSpeed=0.01 limitSpin=0.0005 limitResidual=0.000001 limitSpread=0.000001 margin=1.1 spinScale=1.00 why=none","n":0}',
    '{"t":1000,"ms":1,"k":"warp.engage","e":"370:2","d":"level=III forward=0.0 grids=3 phase=slot412 engagement=2 sinceSettle=13.2","n":0}',
    '{"t":1050,"ms":1,"k":"havok.motion","e":"370:2","d":"phase=migrate tick=1050 grids=3 i1=pass i2=@I2@ i3=pass group=1","n":0}',
    '{"t":1100,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=pilot disengaged started=True grids=3 engagement=2 phase=slot412 transitSpeed=0.0001 speedTicks=60 i4=pass","n":0}',
    '{"t":1102,"ms":1,"k":"assembly.exit","e":"370:2","d":"grids=3 missing=0 drift=0.0004 maxSpeed=0.000 fastest=371:1 engagement=2 i5=pass","n":0}',
    '{"t":1104,"ms":1,"k":"warp.settle","e":"370:2","d":"outcome=ready ticks=3 engagement=2 i5=pass","n":0}',
    '{"t":1704,"ms":1,"k":"assembly.idle","e":"370:2","d":"verdict=@IDLE2@ engagement=2 grids=3 samples=600 maxSpeed=0.0001 maxSpin=0.00001 maxResidual=0 maxSpread=0 baseline=ok baseSpeed=0 baseSpin=0 baseResidual=0 baseSpread=0 limitSpeed=0.01 limitSpin=0.0005 limitResidual=0.000001 limitSpread=0.000001 margin=1.1 spinScale=1.00 why=none","n":0}',
    '{"t":2000,"ms":1,"k":"warp.engage","e":"380:1","d":"level=I forward=0.0 grids=1 phase=teleport engagement=3 sinceSettle=4.9","n":0}',
    '{"t":2100,"ms":1,"k":"warp.finish","e":"380:1","d":"reason=maximum activation duration reached started=True grids=1 engagement=3 phase=teleport transitSpeed=0.0000 speedTicks=90 i4=pass","n":0}',
    '{"t":2102,"ms":1,"k":"assembly.exit","e":"380:1","d":"grids=1 missing=0 drift=NaN maxSpeed=0.000 fastest=380:1 engagement=3 i5=pass","n":0}',
    '{"t":2104,"ms":1,"k":"warp.settle","e":"380:1","d":"outcome=ready ticks=3 engagement=3 i5=pass","n":0}',
    '{"t":2704,"ms":1,"k":"assembly.idle","e":"380:1","d":"verdict=Pass engagement=3 grids=1 samples=600 maxSpeed=0.0000 maxSpin=0.00000 maxResidual=0 maxSpread=0 baseline=ok baseSpeed=0 baseSpin=0 baseResidual=0 baseSpread=0 limitSpeed=0.01 limitSpin=0.0005 limitResidual=0.000001 limitSpread=0.000001 margin=1.1 spinScale=1.00 why=none","n":0}') |
        ForEach-Object { $_.Replace('@PROBE@', $probe).Replace('@I2@', $i2).Replace('@IDLE2@', $idle2) }
}
function Inv-Report([string[]]$lines) { Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $lines -Encoding utf8 }.GetNewClosure() }
Expect 'invariants pass' (Inv-Report (Inv-Events 'pass' 'Pass' 'True')) @('VERDICT relocation-slot: slot=412 group=OnAddGravity',
    'VERDICT invariants: engagements=3 multiGrid=2 probe=True I1=PASS I2=PASS I3=PASS I4=PASS I5=PASS I6=PASS I7=PASS',
    'engagement 3: grids=1 phase=teleport sinceSettle=4.9 I1=n/a I2=n/a I3=n/a I4=pass I5=pass I6=pass')
Expect 'invariants com failure' (Inv-Report (Inv-Events 'fail' 'Pass' 'True')) @('I2=FAIL', 'I7=FAIL')
Expect 'invariants idle cut short' (Inv-Report (Inv-Events 'pass' 'Incomplete' 'True')) @('I6=UNMEASURED', 'I7=UNMEASURED')
Expect 'invariants unmeasured probe sample' (Inv-Report (Inv-Events 'unmeasured' 'Pass' 'True')) @('I2=UNMEASURED', 'I7=UNMEASURED')
Expect 'invariants without a probe build' (Inv-Report (Inv-Events 'pass' 'Pass' 'False')) @('probe=False I1=UNMEASURED I2=UNMEASURED I3=UNMEASURED I4=PASS I5=PASS I6=PASS I7=UNMEASURED')
Expect 'invariants unverified baseline' (Inv-Report (Inv-Events 'pass' 'Unverified' 'True')) @('I6=UNVERIFIED', 'I7=UNMEASURED', 'I6 pass: absolute maxSpeed=0.0001')
$legacyIdle = @(
    '{"t":50,"ms":1,"k":"rest.baseline","e":"","d":"complete=@COMPLETE@ samples=600 missing=0 seconds=10.02 maxSpeed=0.0000 maxSpin=0.01086 peakSpinAt=8.07 flips=156 lastExceedAt=10.02 maxTangential=0.0000 maxResidual=0.00000 maxSpread=0.000000","n":0}',
    '{"t":100,"ms":1,"k":"warp.engage","e":"380:1","d":"level=I forward=0.0 grids=1 phase=teleport engagement=1 sinceSettle=NaN","n":0}',
    '{"t":300,"ms":1,"k":"rel.summary","e":"380:1","d":"engagement=1 end=window-complete outcome=ready grids=1 gyroCalls=18 samples=602 missing=0 seconds=10.02 maxSpeed=0.0000 maxSpin=@SPIN@ maxSpeedX=0 peakSpinAt=9.65 flips=152 lastExceedAt=10.02 maxTangential=0.0000 maxResidual=0.00000 maxSpread=0.000000","n":0}',
    '{"t":304,"ms":1,"k":"assembly.idle","e":"380:1","d":"verdict=Fail engagement=1 grids=1 samples=3 maxSpeed=0.0000 maxSpin=0.00390 why=member spin","n":0}')
function Legacy-Report([string]$complete, [string]$spin) { $l = @($legacyIdle | ForEach-Object { $_.Replace('@COMPLETE@', $complete).Replace('@SPIN@', $spin) }); Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $l -Encoding utf8 }.GetNewClosure() }
Expect 'archived idle re-judged against its baseline' (Legacy-Report 'true' '0.01141') @('engagement 1 I6 pass: offline', 'I6=PASS')
Expect 'archived idle above the baseline margin' (Legacy-Report 'true' '0.01300') @('engagement 1 I6 fail: offline', 'exceeded: spin')
Expect 'archived idle without a complete baseline' (Legacy-Report 'false' '0.01141') @('engagement 1 I6 unverified: offline: no complete rest baseline', 'I6=UNVERIFIED')
# spin scaling and a baseline kept across a cancelled charge (run 20261209_022012_34324, engagements 3 and 5)
function Scaled-Report([string]$spin, [string]$residual, [string]$baseLines) {
    $l = @(
        '{"t":50,"ms":1,"k":"rest.baseline","e":"152:1","d":"complete=true grids=6 samples=601 missing=0 seconds=10.02 maxSpeed=0.0069 maxSpin=0.00023 peakSpinAt=7.38 flips=0 lastExceedAt=NaN maxTangential=0.0089 maxResidual=0.00388 maxSpread=0.000000","n":0}',
        '{"t":60,"ms":1,"k":"rest.baseline","e":"152:1","d":"complete=false grids=6 samples=34 missing=0 seconds=0.55 maxSpeed=0.0055 maxSpin=0.00018 peakSpinAt=0.35 flips=0 lastExceedAt=NaN maxTangential=0.0066 maxResidual=0.00296 maxSpread=0.000000","n":0}',
        '{"t":100,"ms":1,"k":"warp.engage","e":"152:1","d":"level=I forward=0.0 grids=6 phase=slot439 engagement=1 sinceSettle=NaN","n":0}',
        ('{"t":300,"ms":1,"k":"rel.summary","e":"152:1","d":"engagement=1 end=window-complete outcome=ready grids=6 gyroCalls=160 samples=602 missing=0 seconds=10.02 maxSpeed=0.0108 maxSpin=' + $spin + ' maxSpeedX=0 peakSpinAt=0.03 flips=0 lastExceedAt=NaN maxTangential=0.0135 maxResidual=' + $residual + ' maxSpread=0.000000","n":0}'),
        '{"t":304,"ms":1,"k":"assembly.idle","e":"152:1","d":"verdict=Unverified engagement=1 grids=6 samples=601 maxSpeed=0.0108 maxSpin=0.00035 maxResidual=0.00592 maxSpread=0.000000 baseline=missing margin=1.1 why=no complete 10 s rest window before the charge","n":0}')
    Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $l -Encoding utf8 }.GetNewClosure()
}
Expect 'baseline kept across a cancelled charge, start-up spin scales the limits' (Scaled-Report '0.00035' '0.00592') @('engagement 1 I6 pass: offline', 'spin scale 1.52', 'runtime verdict Unverified')
Expect 'residual the spin does not explain still fails' (Scaled-Report '0.00023' '0.00592') @('engagement 1 I6 fail: offline', 'exceeded: speed,residual')
Expect 'baseline has no invariants' (Run-Report $base $null) @('VERDICT invariants: NOT USED', 'VERDICT relocation-slot: NOT USED')

# 6b. Phase 6B release diagnostics: rest baseline, native stop, release summary and the first post-release samples
$relEvents = @(
    '{"t":100,"ms":1,"k":"rest.baseline","e":"","d":"complete=true samples=600 missing=0 seconds=10.00 maxSpeed=0.0000 maxSpin=0.00002 peakSpinAt=3.10 flips=2 lastExceedAt=NaN maxTangential=0.0001 maxResidual=0.00000 maxSpread=0.000000","n":0}',
    '{"t":900,"ms":1,"k":"native.stop","e":"134:1","d":"end=complete grids=1 samples=600 missing=0 seconds=10.00 maxSpeed=0.0000 maxSpin=0.00120 peakSpinAt=0.05 flips=40 lastExceedAt=0.70 maxTangential=0.0000 maxResidual=0.00000 maxSpread=0.000000","n":0}',
    '{"t":1500,"ms":1,"k":"rel.sample","e":"134:1","d":"engagement=1 rel=1 locked=False memberSpeed=0.00000(134:1) memberSpin=0.003900 w=(-0.001,-0.0017,0.0034) comSpeed=0.00000 comSpin=0.003900 tangential=0.00000 residual=0.000000 spread=0.0000000 grids=[134:1 angTarget=0;]","n":0}',
    '{"t":1501,"ms":1,"k":"rel.sample","e":"134:1","d":"engagement=1 rel=2 locked=False memberSpeed=0.00000(134:1) memberSpin=0.000400 w=(0.0003,-0.0001,0.0003) comSpeed=0.00000 comSpin=0.000400 tangential=0.00000 residual=0.000000 spread=0.0000000 grids=[134:1 angTarget=0;]","n":0}',
    '{"t":2100,"ms":1,"k":"rel.summary","e":"134:1","d":"engagement=1 end=window-complete outcome=ready grids=1 gyroCalls=18 samples=600 missing=0 seconds=10.00 maxSpeed=0.0000 maxSpin=0.00390 peakSpinAt=0.02 flips=9 lastExceedAt=0.35 maxTangential=0.0000 maxResidual=0.00000 maxSpread=0.000000","n":0}')
Expect 'release diagnostics' (Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $relEvents -Encoding utf8 }) @(
    'release engagement 1 (t=2100) end=window-complete outcome=ready gyroCalls=18',
    'rel=1 memberSpin=0.003900', 'native.stop t=900 end=complete',
    'VERDICT release-transient: releases=1 baselines=1 baselinesComplete=1 nativeStops=1 releaseMaxSpin=0.0039 baselineMaxSpin=0.00002 nativeMaxSpin=0.0012 releaseFlips=9 baselineFlips=2 rigidResidualMax=0 gyroArgs=0')
Expect 'baseline has no release diagnostics' (Run-Report $base $null) @('VERDICT release-transient: NOT USED')

# 7. Phase 4B destination section: preload, checks, hold, stop-short, settle, ungated (fault) exits
$arrivalEvents = @(
    '{"t":400,"ms":1,"k":"arrival.start","e":"","d":"transit=1 target=18000.0 approach=17960.0 failure=none","n":0}',
    '{"t":412,"ms":1,"k":"arrival.load","e":"","d":"transit=1 latency=200ms","n":0}',
    '{"t":412,"ms":1,"k":"arrival.check","e":"370:2","d":"target=18000.0 ship=16000.0 freeSpace=True occupied=False","n":0}',
    '{"t":590,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=maximum activation duration reached commanded=18000.0 elapsed=10.000 maxDeviation=0.0010 checkedTicks=600 started=True rotationTicks=0 latch=False","n":0}',
    '{"t":593,"ms":1,"k":"warp.settle","e":"370:2","d":"outcome=ready ticks=3 reason=maximum activation duration reached","n":0}',
    '{"t":700,"ms":1,"k":"arrival.start","e":"","d":"transit=2 target=900.0 approach=860.0 failure=none","n":0}',
    '{"t":706,"ms":1,"k":"arrival.load","e":"","d":"transit=2 latency=100ms","n":0}',
    '{"t":706,"ms":1,"k":"arrival.check","e":"370:2","d":"target=900.0 ship=700.0 freeSpace=False occupied=False","n":0}',
    '{"t":707,"ms":1,"k":"arrival.stop-short","e":"370:2","d":"reason=destination not free at=720.0 speed=40","n":0}',
    '{"t":707,"ms":1,"k":"arrival.hold","e":"370:2","d":"reason=exit space not verified","n":0}',
    '{"t":720,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=pilot disengaged; stopped short (destination not free) commanded=720.0 elapsed=2.000 maxDeviation=0.0010 checkedTicks=100 started=True rotationTicks=0 latch=True","n":0}',
    '{"t":760,"ms":1,"k":"warp.settle","e":"370:2","d":"outcome=occupied ticks=120 reason=pilot disengaged","n":0}',
    '{"t":800,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=pilot or grid no longer eligible commanded=50.0 elapsed=1.000 maxDeviation=0.0010 checkedTicks=60 started=True rotationTicks=0 latch=False","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $arrivalEvents -Encoding utf8 }
Expect 'arrival section' $out @('VERDICT arrival: arrivals=2 failures=0 holds=1 stopShort=1 settles=2 notReady=1 ungated=1',
    'destination preload latency ms: min=100 mean=150 max=200', 'ungated finish reason=pilot or grid no longer eligible')
Expect 'baseline has no arrival events' (Run-Report $base $null) @('VERDICT arrival: NOT USED')

# 8. Phase 4C engagement section: complete 3,2,1 charge to exit; a cancelled charge; a delayed clearance; ordering faults
$chargeEvents = @(
    '{"t":100,"ms":1,"k":"charge.start","e":"370:2","d":"level=I forward=40.0 limit=300","n":0}',
    '{"t":100,"ms":1,"k":"presentation.charging","e":"","d":"value=0 detail=","n":0}',
    '{"t":100,"ms":1,"k":"presentation.countdown","e":"","d":"value=3 detail=","n":0}',
    '{"t":160,"ms":1,"k":"presentation.countdown","e":"","d":"value=2 detail=","n":0}',
    '{"t":220,"ms":1,"k":"presentation.countdown","e":"","d":"value=1 detail=","n":0}',
    '{"t":280,"ms":1,"k":"charge.complete","e":"370:2","d":"held=3.00s onRoute=True","n":0}',
    '{"t":283,"ms":1,"k":"presentation.breach","e":"","d":"value=0 detail=","n":0}',
    '{"t":400,"ms":1,"k":"presentation.sustained","e":"","d":"value=3000 detail=","n":0}',
    '{"t":900,"ms":1,"k":"presentation.exit","e":"","d":"value=0 detail=maximum activation duration reached","n":0}',
    '{"t":1000,"ms":1,"k":"presentation.charging","e":"","d":"value=0 detail=","n":0}',
    '{"t":1000,"ms":1,"k":"presentation.countdown","e":"","d":"value=3 detail=","n":0}',
    '{"t":1060,"ms":1,"k":"presentation.countdown","e":"","d":"value=2 detail=","n":0}',
    '{"t":1090,"ms":1,"k":"presentation.cancelled","e":"","d":"value=0 detail=activation key released","n":0}',
    '{"t":1200,"ms":1,"k":"presentation.charging","e":"","d":"value=0 detail=","n":0}',
    '{"t":1200,"ms":1,"k":"presentation.countdown","e":"","d":"value=3 detail=","n":0}',
    '{"t":1260,"ms":1,"k":"presentation.countdown","e":"","d":"value=2 detail=","n":0}',
    '{"t":1320,"ms":1,"k":"presentation.countdown","e":"","d":"value=1 detail=","n":0}',
    '{"t":1380,"ms":1,"k":"charge.complete","e":"370:2","d":"held=3.00s onRoute=False","n":0}',
    '{"t":1381,"ms":1,"k":"presentation.waiting","e":"","d":"value=0 detail=re-aiming route","n":0}',
    '{"t":1381,"ms":1,"k":"route.reaim","e":"370:2","d":"","n":0}',
    '{"t":1420,"ms":1,"k":"presentation.breach","e":"","d":"value=0 detail=","n":0}',
    '{"t":1500,"ms":1,"k":"presentation.exit","e":"","d":"value=0 detail=pilot disengaged","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $chargeEvents -Encoding utf8 }
Expect 'charge section' $out @('VERDICT charge: activations=3 engaged=2 cancelled=1 waited=1 reaims=1 badCountdown=0 badOrder=0 shortCharge=0',
    'activations=3 engaged=2 cancelled=1 waited=1 sustained=1 reaims=1')
$badCharge = @(
    '{"t":100,"ms":1,"k":"presentation.charging","e":"","d":"value=0 detail=","n":0}',
    '{"t":100,"ms":1,"k":"presentation.countdown","e":"","d":"value=3 detail=","n":0}',
    '{"t":160,"ms":1,"k":"charge.complete","e":"370:2","d":"held=2.10s onRoute=True","n":0}',
    '{"t":161,"ms":1,"k":"presentation.breach","e":"","d":"value=0 detail=","n":0}',
    '{"t":170,"ms":1,"k":"presentation.waiting","e":"","d":"value=0 detail=late","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $badCharge -Encoding utf8 }
Expect 'charge faults flagged' $out @('VERDICT charge: activations=1 engaged=1 cancelled=0 waited=1 reaims=0 badCountdown=1 badOrder=1 shortCharge=1')
Expect 'baseline has no charge events' (Run-Report $base $null) @('VERDICT charge: NOT USED')

# 9. Phase 5 autotest and save sections: live and injected cases, a failed case, a cleanup breach, an abort; saves by phase
$autoEvents = @(
    '{"t":10,"ms":1,"k":"autotest.start","e":"","d":"cases=3 cycles=1 prolonged=60 faultInjection=True","n":0}',
    '{"t":800,"ms":1,"k":"autotest.case","e":"","d":"n=1 case=charge-cancel kind=Live pass=True reason=activation key released started=False marks=None","n":0}',
    '{"t":900,"ms":1,"k":"autotest.cleanup","e":"","d":"case=charge-cancel ok=True orphans=0 violations=","n":0}',
    '{"t":1800,"ms":1,"k":"autotest.case","e":"","d":"n=2 case=destination-hold kind=Injected pass=False reason=maximum activation duration reached started=True marks=None failure=missing Held","n":0}',
    '{"t":1900,"ms":1,"k":"autotest.cleanup","e":"","d":"case=destination-hold ok=False orphans=0 violations=flight input still locked","n":0}',
    '{"t":1900,"ms":1,"k":"autotest.end","e":"","d":"aborted=True reason=cleanup invariant broken after destination-hold done=2/3 passed=1 failed=1","n":0}',
    '{"t":2000,"ms":1,"k":"save.capture","e":"","d":"phase=idle transit=Idle registry=False preloads=0 progress=0.0 speed=0 inputLocked=False","n":0}',
    '{"t":2500,"ms":1,"k":"save.capture","e":"370:2","d":"phase=transit transit=Transit registry=True preloads=6 progress=41000.0 speed=3000 inputLocked=True","n":0}',
    '{"t":2900,"ms":1,"k":"save.capture","e":"","d":"phase=settling transit=Releasing registry=False preloads=1 progress=0.0 speed=0 inputLocked=True","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $autoEvents -Encoding utf8 }
Expect 'autotest and save sections' $out @('VERDICT autotest: cases=2 passed=1 failed=1 live=1 injected=1 cleanupViolations=1 aborted=1',
    'VERDICT save: captures=3 duringWarp=2 inTransit=1')
Expect 'baseline has no autotest or save' (Run-Report $base $null) @('VERDICT autotest: NOT USED', 'VERDICT save: NOT USED')

# 10. Phase 6C articulated assemblies: joint error, a joint violation, a classified topology end, the suite verdict and restore
$artEvents = @(
    '{"t":100,"ms":1,"k":"assembly.start","e":"370:2","d":"anchor=370:2 grids=3 core=1 articulated=True reach=[h:9.0]","n":0}',
    '{"t":900,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=maximum activation duration reached core=1 jointError=0.0123 jointTicks=50 started=True","n":0}',
    '{"t":1200,"ms":1,"k":"violation","e":"","d":"invariant-joint: tick 9: Hinge 5:1 joint error 0.300 m (rest 0.010)","n":0}',
    '{"t":1300,"ms":1,"k":"warp.finish","e":"370:2","d":"reason=assembly topology changed (attachment: 1-2) core=1 jointError=0.0010 jointTicks=0 started=True","n":0}',
    '{"t":1400,"ms":1,"k":"autotest.start","e":"","d":"cases=2 cycles=2 prolonged=60 faultInjection=True suite=articulated","n":0}',
    '{"t":1500,"ms":1,"k":"autotest.case","e":"","d":"n=1 case=warpI-sweep-rotor kind=Live pass=False result=SKIPPED reason=no usable rotor on this ship","n":0}',
    '{"t":1600,"ms":1,"k":"autotest.case","e":"","d":"n=2 case=warpI-stationary kind=Live pass=True result=PASS reason=maximum activation duration reached started=True","n":0}',
    '{"t":1700,"ms":1,"k":"autotest.end","e":"","d":"aborted=False done=2/2 passed=1 failed=0 verdict=PARTIAL pass=1 fail=0 skipped=1 unverified=0","n":0}',
    '{"t":1710,"ms":1,"k":"autotest.mech-restore","e":"","d":"restored=True reason=suite ended blocks=[]","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $artEvents -Encoding utf8 }
Expect 'articulated section' $out @('VERDICT articulated: charges=1 jointRuns=1 maxJointError=0.0123 jointViolations=1 topologyEnds=1 suites=1 suiteVerdict=PARTIAL restored=1/1',
    'kinds=[attachment=1]', 'VERDICT autotest: cases=2 passed=1 failed=0')
Expect 'baseline has no articulated use' (Run-Report $base $null) @('VERDICT articulated: NOT USED')

# 11. Phase 6C I6 baseline ownership: a kept native stop used for the start-up only, one rejected, and a window without a stop
$stopEvents = @(
    '{"t":2100,"ms":1,"k":"native.stop","e":"370:2","d":"end=complete grids=3 samples=602 missing=0 seconds=10.02 maxSpeed=0.0480 maxSpin=0.00157 peakSpinAt=0.02 flips=0 lastExceedAt=0.40 maxTangential=0.0606 maxResidual=0.02041 maxSpread=0.000000","n":0}',
    '{"t":2200,"ms":1,"k":"native.stop","e":"","d":"kept=true spin=0.00157 speed=0.0480 residual=0.02041","n":0}',
    '{"t":2300,"ms":1,"k":"native.stop","e":"","d":"kept=false why=mechanical configuration changed","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $stopEvents -Encoding utf8 }
Expect 'native stop ownership' $out @('stopKept=1 stopRejected=1', 'nativeStops=1 ')
$refEvents = @(
    '{"t":2400,"ms":1,"k":"reference.window","e":"370:2","d":"accepted why=complete, still and uninterrupted; grids=3 mass=3326593 joints=3 warpsSoFar=0 windows=1 frozen=False start=10.0 samples=602","n":0}',
    '{"t":2500,"ms":1,"k":"reference.window","e":"370:2","d":"rejected why=configuration changed during the window (mechanical block moved) windows=1 frozen=False start=20.0 samples=602","n":0}',
    '{"t":2600,"ms":1,"k":"reference.frozen","e":"","d":"windows=3 maxResidual=0.00370 why=first warp engaged: no later observation can enlarge it","n":0}',
    '{"t":2700,"ms":1,"k":"reference.window","e":"370:2","d":"ignored why=reference frozen at the first warp windows=3 frozen=True start=40.0 samples=602","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $refEvents -Encoding utf8 }
Expect 'reference windows' $out @('refAccepted=1 refIgnored=1 refRejected=1 refRecalibrated=0 refFrozen=1', 'reference.frozen t=2600')

# 12. Phase 6D-0 passenger diagnostics: slot, census classes, a pending unseat placed one tick later, carry, death
$paxEvents = @(
    '{"t":3000,"ms":1,"k":"pax.slot","e":"","d":"usable=True slot=412 group=PhysicsUpdate+OnCollectMutatedBodies teleport=88-88 reason=none jobs=[]","n":0}',
    '{"t":3010,"ms":1,"k":"pax.census","e":"9:1","d":"reason=charge class=Seated alive=True seat=5:1 seatMember=True pending=False","n":0}',
    '{"t":3010,"ms":1,"k":"pax.census","e":"10:1","d":"reason=charge class=Ambiguous alive=True seat=none seatMember=False pending=False","n":0}',
    '{"t":3100,"ms":1,"k":"pax.seat","e":"9:1","d":"step=start-unseat tick=3100 group=120 dcs=True pending=True seat=5:1 phase=transit","n":0}',
    '{"t":3101,"ms":1,"k":"pax.seat","e":"9:1","d":"step=placed tick=3101 group=90 latency=1 startGroup=120 fromStoredSeat=0.80 fromSeatNow=50.70 startPhase=transit phase=transit","n":0}',
    '{"t":3200,"ms":1,"k":"pax.carry","e":"9:1","d":"run=1 class=Supported ticks=300 seatedMaxMove=0.0002 freeMaxMove=50.0000 c4Stranded=99 c5Left=98","n":0}',
    '{"t":3300,"ms":1,"k":"pax.death","e":"10:1","d":"tick=3300 group=200 lastClass=Ambiguous phase=idle pos=(1.0,2.0,3.0) backpack=at-pose","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $paxEvents -Encoding utf8 }
Expect 'passenger section' $out @('VERDICT passengers: slot=True@412 census=2 classes=[Ambiguous=1,Seated=1] seatExits=1 placed=1 maxLatency=1 maxFromSeat=50.7 pauseExceeded=0 carryRuns=1 seatedMaxMove=0.0002 freeMaxMove=50 stranded=99 left=98 tracks=0 trackMaxMove=- deaths=1 restContacts=0')
Expect 'baseline has no passenger diagnostics' (Run-Report $base $null) @('VERDICT passengers: NOT USED')

# 13. Heading-lock fix: the stored gyro target at release and the drift the client reset removed
$lockEvents = @(
    '{"t":4000,"ms":1,"k":"warp.engage","e":"154:1","d":"level=I engagement=1","n":0}',
    '{"t":4001,"ms":1,"k":"heading.lock","e":"154:1","d":"","n":0}',
    '{"t":4700,"ms":1,"k":"heading.release","e":"154:1","d":"reason=maximum activation duration reached overrides=10 thrustOverrides=10 targetOffset=0.012 reticlePrevented=41.30 reticleMaxStep=0.420 reticleResets=600","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $lockEvents -Encoding utf8 }
Expect 'release target offset' $out @('releaseTargetOffset=0.012 reticlePrevented=41.3')

# 14. Phase 6D-1: free-pilot transit summaries
$freeEvents = @(
    '{"t":5000,"ms":1,"k":"pax.free","e":"9:1","d":"step=latch tick=5000 slot=shared-motion","n":0}',
    '{"t":5300,"ms":1,"k":"pax.transit","e":"154:1","d":"reason=maximum activation duration reached unseats=1 reseats=1 carried=180 holds=1 maxHeldRun=1 doubleWrites=0 maxCarryError=0.00002 maxCarryAngle=0.000001 maxVelocityError=0.000000 maxMove=0.120 maxOutside=0.00 latched=True seatedAtEnd=True unsupported=False failure=none","n":0}',
    '{"t":6300,"ms":1,"k":"pax.transit","e":"154:1","d":"reason=stopped short unseats=1 reseats=0 carried=90 holds=0 maxHeldRun=0 doubleWrites=0 maxCarryError=0.00001 maxCarryAngle=0.000002 maxVelocityError=0.000000 maxMove=0.300 maxOutside=10.00 latched=False seatedAtEnd=False unsupported=False failure=passenger left the ship (C5)","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $freeEvents -Encoding utf8 }
Expect 'free-pilot verdict' $out @('VERDICT free-pilot: transits=2 unseats=2 reseats=1 carried=270 holds=1 maxHeldRun=1 doubleWrites=0 maxCarryError=0.00002 maxCarryAngle=0 maxVelocityError=0 maxMove=0.3 maxOutside=10 latched=1 failures=1')
Expect 'baseline has no free pilot' (Run-Report $base $null) @('VERDICT free-pilot: NOT USED')

# 15. Phase 6D-2/3: the combined movement and lifecycle suite
$moveEvents = @(
    '{"t":7000,"ms":1,"k":"autotest.start","e":"","d":"cases=4 cycles=2 prolonged=60 faultInjection=True suite=movement","n":0}',
    '{"t":7100,"ms":1,"k":"autotest.case","e":"","d":"n=1 case=pax-seated-warpI kind=Live pass=True result=PASS reason=maximum activation duration reached started=True","n":0}',
    '{"t":7200,"ms":1,"k":"autotest.case","e":"","d":"n=2 case=move-rest kind=Live pass=True result=PASS reason=native baseline complete started=False move=[ticks=500 path=4.100] inputFrames=300","n":0}',
    '{"t":7300,"ms":1,"k":"autotest.move-restore","e":"","d":"jetpack=False requested","n":0}',
    '{"t":7400,"ms":1,"k":"autotest.case","e":"","d":"n=3 case=move-warpI kind=Live pass=False result=FAIL reason=maximum activation duration reached started=True failure=path 1.00 m","n":0}',
    '{"t":7500,"ms":1,"k":"autotest.case","e":"","d":"n=4 case=life-death-native kind=Live pass=False result=SKIPPED reason=requires user action","n":0}',
    '{"t":7600,"ms":1,"k":"autotest.end","e":"","d":"aborted=True reason=move-warpI: FAIL done=4/4 passed=2 failed=1 verdict=FAIL pass=2 fail=1 skipped=1 unverified=0","n":0}')
$out = Run-Report (Join-Path $PSScriptRoot 'fixtures\diag-run') { param($w) Add-Content (Join-Path $w 'events.jsonl') $moveEvents -Encoding utf8 }
Expect 'movement verdict' $out @('VERDICT movement: suiteVerdict=FAIL cases=3 pass=1 fail=1 skipped=1 unverified=0 rest=PASS restores=1')
Expect 'baseline has no movement suite' (Run-Report $base $null) @('VERDICT movement: NOT USED')

Write-Output "diag-report tests: PASS ($checks checks)"
