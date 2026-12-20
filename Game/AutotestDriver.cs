using System.Globalization;
using System.Text.Json;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Subspace Transit Phase 5: opt-in, explicitly armed autotest (matrix in <see cref="AutotestPlan"/>).
/// <list type="bullet">
/// <item>Two user steps: an <c>autotest.json</c> beside the plugin, then the arm key (NumPad *) while seated in
/// single-player Creative. Nothing runs without both.</item>
/// <item>It drives only the plugin's own activation input (a synthetic hold, release and press of the warp key) and
/// per-case fault injection (<see cref="FaultState"/>). It never creates, loads, saves or edits a world, and never
/// seats, builds, spawns or moves anything itself: every move is a normal warp run with all its checks.</item>
/// <item>It stops on the arm key, on any physical press of the warp key, on a session change, on a refused or
/// timed-out case, and on the first cleanup invariant breach after a run. Phase 6B: after each run that started a
/// transit it waits for the post-exit idle window (I6) and requires its pass; exit speed is I5.</item>
/// <item>Server tick thread only, except <see cref="Poll"/> (engine pump: file I/O).</item>
/// <item>Phase 6C: <c>"suite": "articulated"</c> in autotest.json runs <see cref="MechanicalTest.Plan"/> instead: the
/// ship's own rotors, hinges and pistons are operated through their native controls (<see cref="AutotestMechanics"/>).
/// Each case is PASS, FAIL, SKIPPED or UNVERIFIED; the first safety violation stops the suite; the end event carries the
/// consolidated verdict.</item>
/// </list>
/// </summary>
internal static class AutotestDriver
{
    private sealed record Config(int Cycles, int ProlongedSeconds, bool FaultInjection, bool Articulated, int SustainedSeconds, bool Passengers = false, bool Movement = false, bool Subspace = false, bool Endurance = false, bool Engage = false)
    {
        /// <summary>Case names from autotest.json "skip" (e.g. cases that already passed); they are left out of the run.</summary>
        public HashSet<string> Skip { get; init; } = [];
    }
    private enum Step { Off, Gap, Running }

    private const double Quiet = 1;          // s after a run has settled before the cleanup check
    private const double OrphanGrace = 6;    // s for orphaned preloads to complete natively
    private const double StartGrace = 0.5;   // s for a pressed case to become a warp run
    private const double RestWait = 90;      // s to wait for the native rest reference (3 complete 10 s windows) before the first warp

    private static readonly string ConfigPath = Path.Combine(
        Path.GetDirectoryName(typeof(AutotestDriver).Assembly.Location)!, "autotest.json");
    private static volatile Config? _config;
    private static Step _step;
    private static List<AutotestCase> _cases = [];
    private static int _index, _passed, _failed, _refusedRun;
    private static readonly List<string> _failedNames = [];   // cases that failed: the suite goes on and lists them at the end
    private static int _checked;                     // Phase 6C: cases whose cleanup was verified (the check runs once per case)
    private static Session? _session;
    private static double _caseStart, _quietSince = double.NaN, _restSince = double.NaN;
    private static bool _down, _pressed, _repeated, _finished;
    private static int _shiftsFired;   // 6.5-9: scripted level changes already made in this case
    private static bool _lastStarted;               // Phase 6B: the previous case's run started a transit
    private static long _releases = 1_000_000_000;   // separate from the physical release counter
    private static FaultState? _faults;
    private static readonly List<CaseResult> Results = [];   // Phase 6C: per case, for the consolidated verdict
    private static bool _articulated;
    // 6D-1 passenger suite: the pilot and its cockpit at the arm key; seat script progress; results per level
    private static bool _passengers;
    private static bool _subspace;                  // Phase 6.5-2 subspace charge suite
    private static bool _endurance;                 // Phase 6.5-7 endurance suite (runs on the subspace suite's energy set-up)
    private static bool _engage;                    // 6.5-8 moving-engagement suite (the same set-up)
    // 6.5-8 approach: native flight to the case's speed before the warp key
    private static bool _approached;
    private static (long Blocks, long Exclusions, long Failures) _probe0;   // route probe counters at the case start
    private static (long Started, long Ended, long Failures, int Tracked, int Forced) _freeLook0;   // warp free-look camera state at the case start
    private static double _approachStart = double.NaN, _reachedAt = double.NaN, _lastSweep = double.NaN, _engageForward = double.NaN, _engageLimit = double.NaN;
    private static double _rechargeFrom = double.NaN;
    private static Entity? _pilot, _cockpit;
    private static int _seatStep;
    private static double _sitSince = double.NaN;
    private static readonly List<(int Level, CaseResult Result)> PaxResults = [];
    private const double SitWait = 5;   // s for a between-case re-seat to take effect
    // 6D-2/3 movement suite: the script's trace this case, the last passing native rest run, presses already sent
    private static bool _movement;
    private static MoveTrace _trace = new();
    private static MoveTrace? _restTrace;
    private static double _moveT = double.NaN;
    private static readonly HashSet<int> _fired = [];   // state-driven steps already done this case
    private static bool? _jetpackBefore;

    public static bool Running => _step != Step.Off;
    public static bool KeyHeld => _down;
    public static long Releases => _releases;
    /// <summary>Fault injection of the case in progress; null otherwise (also between runs).</summary>
    public static FaultState? Faults => _step == Step.Running ? _faults : null;
    private static AutotestCase Current => _cases[_index];
    /// <summary>Activation limit of the case in progress, if it overrides warp.json.</summary>
    /// <summary>Phase 6.5-2: the running case's energy plan (test accounting, charge preparation, injected faults); null otherwise.</summary>
    public static EnergyPlan? Energy => _step == Step.Running ? Current.Energy : null;
    // 6.5-8: autotest cases keep a development limit (their own, else the 10 s stage); normal play has none
    public static int? MaxActivationSeconds => _step == Step.Running ? Current.MaxActivationSeconds ?? WarpSettings.Default.MaxActivationSeconds : null;

    /// <summary>Engine pump: (re)read autotest.json. Missing or unreadable: the autotest is unavailable.</summary>
    public static void Poll()
    {
        Config? config = null;
        try
        {
            if (File.Exists(ConfigPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ConfigPath));
                var root = doc.RootElement;
                int Int(string name, int fallback, int min, int max) =>
                    root.TryGetProperty(name, out var v) && v.TryGetInt32(out int i) ? Math.Clamp(i, min, max) : fallback;
                config = new Config(Int("cycles", 2, 1, 50), Int("prolongedSeconds", 60, 10, 300),
                    !root.TryGetProperty("faultInjection", out var f) || f.ValueKind != JsonValueKind.False,
                    root.TryGetProperty("suite", out var suite) && suite.ValueKind == JsonValueKind.String && suite.GetString() == "articulated",
                    Int("sustainedSeconds", 30, 15, 120),
                    suite.ValueKind == JsonValueKind.String && suite.GetString() == "passengers",
                    suite.ValueKind == JsonValueKind.String && suite.GetString() == "movement",
                    suite.ValueKind == JsonValueKind.String && suite.GetString() == "subspace",
                    suite.ValueKind == JsonValueKind.String && suite.GetString() == "endurance",
                    suite.ValueKind == JsonValueKind.String && suite.GetString() == "engage")
                {
                    Skip = root.TryGetProperty("skip", out var skip) && skip.ValueKind == JsonValueKind.Array
                        ? skip.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase)
                        : [],
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            config = null;
        }
        _config = config;
    }

    /// <summary>The arm key: start when idle, stop when running.</summary>
    public static void Toggle(Session server, double now, bool idle)
    {
        if (Running)
        {
            Abort("stopped with the arm key");
            return;
        }
        if (_config is not { } config)
        {
            Log.Write("AUTOTEST UNAVAILABLE · put autotest.json beside the plugin DLL to allow it");   // a player's stray NumPad * shows nothing
            return;
        }
        if (!idle)
        {
            Hooks.Feedback("AUTOTEST NOT STARTED · finish the current warp first");
            return;
        }
        _articulated = config.Articulated;
        _movement = config.Movement;
        _endurance = config.Endurance;
        _engage = config.Engage;
        _subspace = config.Subspace || _endurance || _engage;
        // Phase 6.5-6 E10: a paused save/reload check comes before any new suite (it never saves or loads a world itself).
        if (_subspace && SubspaceEnergy.E10Pending)
        {
            Hooks.Feedback(SubspaceEnergy.E10Check(server));
            return;
        }
        _passengers = config.Passengers || _movement || _subspace;
        _restTrace = null;
        if (_passengers)
        {
            // 6D-1: scripted stand-up and re-seat through the native seat requests; needs the pilot seated in an eligible ship.
            if (Hooks.ControlledSeat(server) is not { } seat)
            {
                Hooks.Feedback("AUTOTEST NOT STARTED · sit in the cockpit of an eligible ship");
                DiagLog.Event("autotest.end", "aborted=True reason=not started: pilot not seated done=0/0 passed=0 failed=0 verdict=UNVERIFIED");
                return;
            }
            (_pilot, _cockpit) = seat;
            // Phase 6.5-2: development arming and a working generator on the pilot's grid; the original charge is restored at the end.
            if (_subspace && (Hooks.ControlledAssembly(server, out string? why) is not { } ship
                    ? why ?? "no eligible ship" : SubspaceEnergy.BeginSuite(server, ship, _pilot!)) is { } energyRefusal)
            {
                Hooks.Feedback($"AUTOTEST NOT STARTED · {energyRefusal}");
                DiagLog.Event("autotest.end", Inv($"aborted=True reason=not started: {energyRefusal} done=0/0 passed=0 failed=0 verdict=UNVERIFIED"));
                (_pilot, _cockpit) = (null, null);
                return;
            }
            _cases = _engage ? AutotestPlan.Engage() : _endurance ? Endurance.Plan(config.FaultInjection) : _subspace ? AutotestPlan.Subspace(config.FaultInjection)
                : _movement ? AutotestPlan.Movement(config.SustainedSeconds, config.FaultInjection) : AutotestPlan.Passengers(config.SustainedSeconds, config.FaultInjection);
            PaxResults.Clear();
            DiagLog.Event("autotest.passengers", $"pilot={_pilot.DEntity} cockpit={_cockpit.DEntity} reseat={AutotestSeat.ReseatRefusal(server) ?? "allowed (autosave off)"}");
        }
        else if (_articulated)
        {
            // Phase 6C: discover, record, stop and unlock the ship's mechanisms; the plan follows what is there.
            if (AutotestMechanics.Start(server, out string? refusal) is not { } joints)
            {
                Hooks.Feedback($"AUTOTEST NOT STARTED · {refusal}");
                DiagLog.Event("autotest.end", Inv($"aborted=True reason=not started: {refusal} done=0/0 passed=0 failed=0 verdict=UNVERIFIED"));
                return;
            }
            // I6 needs the game's own native stop on this assembly as it is now (joints unlocked): a gap is refused, never a silent Unverified.
            if (Hooks.ControlledAssembly(server, out _) is { } assembly && ReleaseProbe.NativeStopGap(server, assembly.Core) is { } gap)
            {
                AutotestMechanics.Finish();
                Hooks.Feedback($"AUTOTEST NOT STARTED · {gap}");
                DiagLog.Event("autotest.end", Inv($"aborted=True reason=not started: {gap} done=0/0 passed=0 failed=0 verdict=UNVERIFIED"));
                return;
            }
            _cases = MechanicalTest.Plan(joints, config.SustainedSeconds);
        }
        else
            _cases = AutotestPlan.Standard(config.Cycles, config.ProlongedSeconds, config.FaultInjection);
        if (config.Skip.Count > 0)
        {
            int all = _cases.Count;
            _cases = _cases.Where(c => !config.Skip.Contains(c.Name)).ToList();
            DiagLog.Event("autotest.skip", Inv($"left out={all - _cases.Count} names=[{string.Join(" ", config.Skip)}]"));
        }
        // Cases that already passed on this build are left out (this session or an earlier one) until a run ends clean.
        _suiteName = _engage ? "engage" : _endurance ? "endurance" : _subspace ? "subspace" : _movement ? "movement" : _passengers ? "passengers" : _articulated ? "articulated" : "standard";
        _passedBefore = Passed.Load(_suiteName);
        int before = _cases.Count;
        if (_cases.All(c => _passedBefore.Contains(c.Name)))
        {
            // Everything passed already: start over with a full run.
            Passed.Clear(_suiteName);
            _passedBefore.Clear();
        }
        _cases = _cases.Where(c => !_passedBefore.Contains(c.Name)).ToList();
        if (before != _cases.Count)
            DiagLog.Event("autotest.skip", Inv($"passedBefore={before - _cases.Count} build={Passed.Build} file={Passed.Path(_suiteName)}"));
        Results.Clear();
        _index = _passed = _failed = _checked = _refusedRun = 0;
        _failedNames.Clear();
        _session = server;
        _step = Step.Gap;
        _quietSince = _restSince = double.NaN;
        _down = false;
        DiagLog.Event("autotest.start", Inv($"cases={_cases.Count} cycles={config.Cycles} prolonged={config.ProlongedSeconds} faultInjection={config.FaultInjection} suite={_suiteName}"));
        string plan = "";
        if (_endurance)
        {
            // Phase 6.5-7: every leg flies on from where the last one stopped, so the whole distance must be clear ahead.
            var w = Hooks.CurrentWarpSettings;
            var (metres, seconds) = Endurance.Estimate(_cases, Hooks.LevelSpeeds, w.AccelerationSeconds, w.DecelerationSeconds,
                c => Endurance.FlightSeconds(c, w.AccelerationSeconds, w.DecelerationSeconds));
            DiagLog.Event("endurance.plan", Inv($"cases={_cases.Count} clearAheadKm={metres / 1000:F0} estimatedMin={seconds / 60:F1}"));
            plan = Inv($" · needs ≈{metres / 1000:N0} km clear ahead · ≈{Math.Ceiling(seconds / 60):F0} min");
            EnduranceMonitor.BeginSuite();
        }
        else if (_engage)
        {
            // 6.5-8: each case flies on from where the last stopped: its approach, then a 10 s leg
            var w = Hooks.CurrentWarpSettings;
            var (metres, seconds) = Endurance.Estimate(_cases, Hooks.LevelSpeeds, w.AccelerationSeconds, w.DecelerationSeconds,
                c => Endurance.FlightSeconds(c, w.AccelerationSeconds, w.DecelerationSeconds));
            double limit = AutotestApproach.Limit(server) ?? 100;
            foreach (var c in _cases)   // ≈ an approach at 5 m/s², then its coast or the thrust held 1 s past the breach
                if (c.Approach is { } a)
                    (metres, seconds) = (metres + a.Target(limit) * a.Target(limit) / 10 + 5 * a.Target(limit), seconds + a.Target(limit) / 5 + 2);
            DiagLog.Event("engage.plan", Inv($"cases={_cases.Count} limit={limit:F0} clearAheadKm={metres / 1000:F0} estimatedMin={seconds / 60:F1}"));
            plan = Inv($" · needs ≈{metres / 1000:N0} km clear ahead · ≈{Math.Ceiling(seconds / 60):F0} min");
        }
        Hooks.Feedback($"AUTOTEST ARMED · {_cases.Count} cases{(before != _cases.Count ? $" ({before - _cases.Count} passed earlier, skipped)" : "")}{plan} · NumPad * or the warp key stops it");
    }

    private static string _suiteName = "standard";
    private static HashSet<string> _passedBefore = [];

    /// <summary>The cases that passed on this exact build (module version id), per suite, kept beside the logs.</summary>
    private static class Passed
    {
        // 6.5-8: one record per suite, so running one suite keeps another's progress (autotest-passed.<suite>.json)
        public static string Path(string suite) => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SpaceEngineers2", "SubspaceDrive", $"autotest-passed.{suite}.json");
        public static readonly string Build = typeof(AutotestDriver).Assembly.ManifestModule.ModuleVersionId.ToString();
        private sealed record Record(string Build, string Suite, List<string> Cases);

        public static HashSet<string> Load(string suite)
        {
            try
            {
                if (File.Exists(Path(suite)) && JsonSerializer.Deserialize<Record>(File.ReadAllText(Path(suite))) is { } r && r.Build == Build && r.Suite == suite)
                    return new HashSet<string>(r.Cases, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        public static void Save(string suite, HashSet<string> cases)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path(suite))!);
                File.WriteAllText(Path(suite), JsonSerializer.Serialize(new Record(Build, suite, [.. cases.Order(StringComparer.Ordinal)])));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write($"autotest pass record not saved: {ex.Message}"); }
        }

        public static void Clear(string suite)
        {
            try { File.Delete(Path(suite)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void Abort(string reason)
    {
        if (!Running)
            return;
        _step = Step.Off;
        _faults = null;
        _down = false;
        AutotestMouse.Set((0, 0));
        AutotestMouse.SetThrust(0);
        RestoreCharacter();
        AutotestMechanics.Finish();   // stop now, restore settings once no run is busy
        RestoreSeat();
        SubspaceEnergy.EndSuite();
        SubspaceHud.EndSuite();
        EnduranceMonitor.EndSuite();
        DiagLog.Event("autotest.end", Inv($"aborted=True reason={reason} done={_index}/{_cases.Count} passed={_passed} failed={_failed} {Verdict(aborted: true)} failedCases=[{string.Join(", ", _failedNames)}]"));
        Hooks.Feedback($"AUTOTEST STOPPED · {reason} · {_passed} passed, {_failed} failed");
    }

    /// <summary>Once per server tick, before the warp logic. True: a synthetic press of the warp key this tick.</summary>
    public static bool Tick(Session server, double now)
    {
        AutotestMechanics.Pump(server);
        if (!Running)
            return false;
        if (!ReferenceEquals(server, _session) || server.IsUnloading)
        {
            Abort("session changed");
            return false;
        }
        return _step == Step.Gap ? Gap(now) : Drive(now);
    }

    private static bool Gap(double now)
    {
        if (Hooks.Busy)
        {
            _quietSince = double.NaN;
            return false;
        }
        if (double.IsNaN(_quietSince))
            _quietSince = now;
        if (now - _quietSince < Quiet)
            return false;
        if (_index > _checked)
        {
            if (_lastStarted && Hooks.IdlePending)
                return false;   // Phase 6B I6: the post-exit idle window runs to its verdict first
            // Phase 6C: I6 is judged only after a case that warped; an older result (an earlier run) is not this case's.
            var snapshot = Hooks.Cleanup();
            if (!_lastStarted)
                snapshot = snapshot with { Idle = null, IdleWhy = null };
            bool graceOver = now - _quietSince >= OrphanGrace;
            var violations = snapshot.Violations(graceOver);
            if (_subspace)
                violations.AddRange(SubspaceHud.CleanupViolations());   // Phase 6.5-4: nothing of the activation left on screen
            if (_lastStarted && snapshot.Idle == null)
                violations.Add("post-exit idle not measured");   // a missing measurement is not a pass
            if (violations.Count == 0 && snapshot.PendingOrphans > 0)
                return false;   // wait for native completion within the grace
            if (_endurance && EnduranceMonitor.AfterCase(_cases[_index - 1].Name) is { } memory)
                violations.Add(memory);   // Phase 6.5-7: managed memory after a full collection, once per leg
            string name = _cases[_index - 1].Name;
            DiagLog.Event("autotest.cleanup", Inv($"case={name} ok={violations.Count == 0} orphans={snapshot.PendingOrphans} violations={string.Join("; ", violations)}"));
            if (violations.Count > 0)
            {
                DiagLog.Violation("autotest-cleanup", $"after {name}: {string.Join("; ", violations)}");
                Abort($"cleanup invariant broken after {name}");
                return false;
            }
            _checked = _index;
        }
        if (_index >= _cases.Count)
        {
            _step = Step.Off;
            AutotestMechanics.Finish();
            RestoreSeat();
            // Phase 6.5-6 E10: a passed real-charge case keeps its debit and waits for the user's save and reload.
            int e10 = _cases.FindIndex(x => x.Energy?.RealCharge == true);
            bool pause = e10 >= 0 && e10 < Results.Count && Results[e10] == CaseResult.Pass && _failed == 0;
            SubspaceEnergy.EndSuite(pause);
            SubspaceHud.EndSuite();
            EnduranceMonitor.EndSuite();
            DiagLog.Event("autotest.end", Inv($"aborted=False done={_index}/{_cases.Count} passed={_passed} failed={_failed} {Verdict(aborted: false)} failedCases=[{string.Join(", ", _failedNames)}]"));
            // A run that ends with nothing failed or unverified clears the pass record: the next NumPad * is a full run again.
            if (_failed == 0 && !Results.Contains(CaseResult.Unverified))
                Passed.Clear(_suiteName);
            Hooks.Feedback(pause
                ? $"AUTOTEST COMPLETE · {_passed} passed, {_failed} failed · E10: save the world (Esc → Save), load that save, sit down, press NumPad *"
                : $"AUTOTEST COMPLETE · {_passed} passed, {_failed} failed{(_failedNames.Count > 0 ? $" ({string.Join(", ", _failedNames)})" : "")}");
            return false;
        }
        if (Hooks.Disabled is { } why)
        {
            Abort(why);
            return false;
        }
        var c = Current;
        // Phase 6C: the first warp needs the native rest reference (3 complete, still 10 s windows); it is frozen from then on.
        if (c.Skip == null && c.Mech is not { Native: true } && !c.Rest && !ReleaseProbe.ReferenceReady)
        {
            if (double.IsNaN(_restSince))
                _restSince = now;
            if (now - _restSince > RestWait)
                Abort($"{c.Name}: no native rest reference before the charge ({ReleaseProbe.ReferenceWindows} of {ReferenceEnvelope.MinWindows} windows)");
            return false;
        }
        _restSince = double.NaN;
        // 6D-1: every passenger case starts seated (the commit needs it); a standing pilot is seated again only with autosave off.
        if (_passengers && _pilot != null && _cockpit != null && !AutotestSeat.Seated(_pilot))
        {
            var server = _session!;
            if (AutotestSeat.ReseatRefusal(server) is null)
            {
                if (double.IsNaN(_sitSince))
                {
                    _sitSince = now;
                    if (AutotestSeat.Sit(server, _pilot, _cockpit) is { } refused)
                    {
                        Abort($"{c.Name}: re-seat refused ({refused})");
                        return false;
                    }
                }
                if (now - _sitSince > SitWait)
                    Abort($"{c.Name}: the pilot was not seated again within {SitWait:F0} s");
                return false;
            }
        }
        _sitSince = double.NaN;
        // Phase 6C: a case for a missing component, or one that cannot operate safely now, is SKIPPED, never run.
        string? skip = c.Skip ?? (c.Mech is { } mech ? AutotestMechanics.BeginCase(mech) : null) ?? PassengerSkip(c) ??
            (c.Energy is { } energy && _session != null
                ? SubspaceEnergy.PrepareCase(energy, Hooks.ControlledAssembly(_session, out _), _pilot, c.Level, Hooks.CurrentWarpSettings) : null);
        if (skip != null)
        {
            _lastStarted = false;
            Results.Add(CaseResult.Skipped);
            if (c.Passenger)
                PaxResults.Add((c.Level, CaseResult.Skipped));
            DiagLog.Event("autotest.case", Inv($"n={_index + 1} case={c.Name} kind={c.Kind} pass=False result=SKIPPED reason={skip}"));
            _index++;
            return false;
        }
        Hooks.SelectLevel(c.Level);
        _faults = new FaultState(c.Faults, now);
        AutotestMouse.Reset();
        _freeLook0 = WarpFreeLook.Snapshot();
        AutotestCharacter.Reset();
        _trace = new MoveTrace();
        _moveT = double.NaN;
        _fired.Clear();
        _jetpackBefore = null;
        _caseStart = now;
        _rechargeFrom = double.NaN;
        _down = _pressed = _repeated = _finished = false;
        _shiftsFired = 0;
        _approached = c.Approach == null;
        _approachStart = _reachedAt = _lastSweep = _engageForward = _engageLimit = double.NaN;
        _probe0 = (RouteProbe.Blocks, RouteProbe.Exclusions, RouteProbe.Failures);
        _seatStep = 0;
        _step = Step.Running;
        if (_subspace)
            SubspaceHud.BeginCase(_session!, now);   // Phase 6.5-4: level selected and charge prepared: sample now
        if (_endurance)
            EnduranceMonitor.BeginCase();
        DiagLog.Event("autotest.case-start", Inv($"n={_index + 1} case={c.Name} kind={c.Kind} level={c.Level + 1}"));
        Hooks.Feedback($"AUTOTEST {_index + 1}/{_cases.Count} · {c.Name}{(c.Kind == AutotestKind.Injected ? " · injected fault" : "")}");
        return Drive(now);
    }

    private static bool Drive(double now)
    {
        var c = Current;
        double t = now - _caseStart;
        if (c.Mech is { Native: true })
        {
            // Phase 6C native baseline: no warp; the case ends when its script and measurement are complete.
            if (AutotestMechanics.Tick(now, _caseStart))
                Complete(c, "native baseline complete", started: false, null, null);
            return false;
        }
        if (c.Energy is { Recharge: true } recharge)
        {
            // Phase 6.5-2: no warp; native charging is observed for a few seconds (after a transit: it resumed).
            if (double.IsNaN(_rechargeFrom))
                _rechargeFrom = SubspaceEnergy.SuiteStored;
            if (t >= recharge.RechargeFor)
            {
                var (failure, unverified, detail) = SubspaceEnergy.JudgeRecharge(_rechargeFrom, SubspaceEnergy.SuiteStored, t);
                _rechargeFrom = double.NaN;
                Complete(c, failure == null ? "recharge observed" : "recharge failed", started: false, failure, detail, unverified);
            }
            return false;
        }
        if (c.Rest)
        {
            // 6D-2/3 native baseline: no warp; the pilot stands up and runs the script with the ship at rest.
            SeatScript(c, t, 0);
            Moves(c, t, 0);
            if (t > c.MoveEnd)
                Complete(c, "native baseline complete", started: false, null, $"move=[{_trace.Text}] inputFrames={AutotestCharacter.Frames}",
                    MoveJudge.Evidence(c.MoveKinds, _trace, AutotestCharacter.Frames));
            return false;
        }
        if (c.Approach is { } approach && !_approached)
        {
            Approach(c, approach, now);
            return false;
        }
        if (_faults!.BreachAt is double.NaN && Hooks.RunStarted)
            _faults.BreachAt = now;
        double breach = _faults.BreachAt - _caseStart;
        AutotestMouse.Set(c.MouseAt(t, breach));   // heading-lock fix: real mouse look through the cockpit's native handler
        if (c.Approach is { HoldThrust: true } && t >= breach + ApproachPlan.ThrustRelease ||
            c.Approach is { HoldThrust: false } && t >= ApproachPlan.CoastRelease)
            AutotestMouse.SetThrust(0);   // released once (never pressed again): after the handover, or into a coast before the engage
        bool down = c.KeyDown(t, breach);
        bool press = down && !_down;
        if (_down && !down)
            _releases++;
        if (!_repeated && !double.IsNaN(c.RepeatAfterBreach) && t >= breach + c.RepeatAfterBreach)
        {
            _repeated = true;
            press = true;   // an edge with no release since the charge began: must not disengage
            DiagLog.Event("autotest.repeat", Inv($"case={c.Name} held={down}"));
        }
        _down = down;
        _pressed |= press;
        // Phase 6.5-9: scripted level changes in transit, through the cycle key's own path (never while braking)
        if (c.Energy?.Shifts is { } shifts && !double.IsNaN(breach))
            while (_shiftsFired < shifts.Length && t >= breach + shifts[_shiftsFired].After)
            {
                Hooks.RequestLevel(_session!, shifts[_shiftsFired].To);
                _shiftsFired++;
            }
        if (c.Mech != null)
            AutotestMechanics.Tick(now, _faults.BreachAt);   // NaN before the breach: joints held still
        // 6D-1: the case's seat script, each step once, after the breach (in transit); 6D-2/3: then its movement script
        if (!double.IsNaN(breach))
        {
            SeatScript(c, t, breach);
            Moves(c, t, breach);
        }
        if (_pressed && !_finished && !Hooks.RunActive && t > StartGrace)
        {
            Complete(c, "warp refused (see the HUD line before this)", started: false, "warp refused", null);
            return false;
        }
        if (t > 40 + (c.MaxActivationSeconds ?? 10))
        {
            // recorded as a failed case; the suite goes on only when nothing of the case is still running
            Complete(c, "case timed out", started: Hooks.RunStarted, "case timed out", null);
            if (Hooks.Busy)
                Abort($"{c.Name}: case timed out and the warp is still busy");
            return false;
        }
        return press;
    }

    // 6.5-8: native flight on the cockpit's own thrust key to the case's speed, never toward anything the sweep can see.
    private static void Approach(AutotestCase c, ApproachPlan a, double now)
    {
        if (double.IsNaN(_approachStart))
            _approachStart = now;
        if (AutotestApproach.Read(_session!, _cockpit!) is not { } f || !double.IsFinite(f.Limit))
        {
            AutotestMouse.SetThrust(0);
            Abort($"{c.Name}: ship or native speed limit unavailable for the approach");
            return;
        }
        double elapsed = now - _approachStart, target = a.Target(f.Limit);
        if (double.IsNaN(_lastSweep) || now - _lastSweep >= ApproachPlan.SweepEvery)
        {
            _lastSweep = now;
            double ahead = ApproachPlan.ClearAhead(Math.Max(f.Forward, target), elapsed > 1 ? f.Forward / elapsed : 0);
            if (AutotestApproach.Blocked(_session!, f, ahead) is { } hit)
            {
                AutotestMouse.SetThrust(0);   // the native dampeners brake; the obstacle is never approached further
                Obstructed(c, $"approach path obstructed within {ahead / 1000:F1} km: {hit}", started: false, Inv($"forward={f.Forward:F1}"));
                return;
            }
        }
        if (elapsed > ApproachPlan.Timeout)
        {
            AutotestMouse.SetThrust(0);
            Complete(c, "approach speed not reached", started: false, null, Inv($"approach=[forward={f.Forward:F1} target={target:F1}]"),
                Inv($"reached {f.Forward:F1} of {target:F0} m/s in {ApproachPlan.Timeout:F0} s"));
            return;
        }
        if (double.IsNaN(_reachedAt))
        {
            AutotestMouse.SetThrust(1);
            if (f.Forward >= target && elapsed >= ApproachPlan.MinThrust)
                _reachedAt = now;   // the key stays down into the warp charge (a coast case releases it during the charge)
            if (double.IsNaN(_reachedAt))
                return;
        }
        Hooks.EngagedForward = double.NaN;
        (_approached, _caseStart, _engageForward, _engageLimit) = (true, now, f.Forward, f.Limit);
        DiagLog.Event("autotest.approach", Inv($"case={c.Name} forward={f.Forward:F1} lateral={f.Lateral:F2} target={target:F1} limit={f.Limit:F0} thrustHeld={a.HoldThrust} seconds={elapsed:F1}"));
    }

    // 6D-1 seat script: each step once, at origin + At (origin: the breach, or the case start for a rest case).
    private static void SeatScript(AutotestCase c, double t, double origin)
    {
        if (_seatStep >= c.Seat.Length || t < origin + c.Seat[_seatStep].At || _pilot == null || _cockpit == null)
            return;
        var (_, stand) = c.Seat[_seatStep++];
        string? refused = stand ? AutotestSeat.Stand(_pilot) : AutotestSeat.Sit(_session!, _pilot, _cockpit);
        DiagLog.Event("autotest.seat-step", $"case={c.Name} step={_seatStep} request={(stand ? "stand" : "sit")} t={t - origin:F2} result={refused ?? "requested"}");
    }

    // 6D-2/3 movement script: held keys and mouse yaw now, each press once; the trace samples the standing pilot.
    private static void Moves(AutotestCase c, double t, double origin)
    {
        if (c.Moves.Length == 0 || _pilot == null || _cockpit == null)
            return;
        double s = t - origin;
        _moveT = s;
        var (forward, right, up, yaw) = MoveStep.Held(c.Moves, s);
        AutotestCharacter.Set(forward, right, up, yaw);
        var sample = AutotestCharacter.Sample(_session!, _pilot, _cockpit);
        if (sample is not { } now)
            return;   // seated or gone: state steps wait for the standing pilot
        _jetpackBefore ??= now.Jetpack;
        // State-driven steps, each once: the jetpack is toggled only when it differs from the wanted state, and the jump
        // is pressed only while the pilot is on the ground with the jetpack off (a jump from anywhere else does nothing).
        for (int i = 0; i < c.Moves.Length; i++)
        {
            var m = c.Moves[i];
            if (!m.Press || _fired.Contains(i) || s < m.At)
                continue;
            if (m.Action == MoveAction.Jump)
            {
                if (s > m.At + m.For)
                    _fired.Add(i);   // window over: the case's evidence says whether a jump was ever seen
                else if (now.Ground && !now.Jetpack)
                {
                    _fired.Add(i);
                    AutotestCharacter.Jump();
                    DiagLog.Event("autotest.move", Inv($"case={c.Name} press=Jump t={s:F2} ground=True"));
                }
                continue;
            }
            _fired.Add(i);
            bool want = m.Action == MoveAction.JetpackOn;
            if (now.Jetpack != want)
            {
                AutotestCharacter.ToggleJetpack();
                DiagLog.Event("autotest.move", Inv($"case={c.Name} press=Jetpack want={want} t={s:F2}"));
            }
        }
        if (s >= c.Moves[0].At && s <= c.MoveEnd)
            _trace.Add(now);
    }

    // 6D-2/3: release every key; a jetpack the script left on is switched off again (the test owns only its own toggles).
    private static void RestoreCharacter()
    {
        AutotestCharacter.Stop();
        if (_jetpackBefore is { } was && _pilot != null && _session is { IsUnloading: false } s && s.IsEntityInScene(_pilot) &&
            !AutotestSeat.Seated(_pilot) && AutotestCharacter.JetpackOn(_pilot) != was)
        {
            AutotestCharacter.ToggleJetpack();
            DiagLog.Event("autotest.move-restore", $"jetpack={was} requested");
        }
        _jetpackBefore = null;
    }

    /// <summary>From Hooks.Finish while a case runs.</summary>
    /// <param name="rotationTicks">Committed ticks with pilot rotation input (proof the mouse reached the ship).</param>
    public static void OnFinish(string reason, bool started, AutotestMark marks, string detail, int rotationTicks = 0, bool shared = false)
    {
        if (_step != Step.Running || _finished)
            return;
        var c = Current;
        string? failure = c.Judge(reason, started, marks), unverified = null;
        if (_endurance)
        {
            // Phase 6.5-7: a leg the route ended is an obstruction only when the probe found one; otherwise it is ours.
            var stats = EnduranceMonitor.EndCase();
            switch (Endurance.Classify(c.Kind, reason, stats.Blocks, stats.Exclusions, stats.Failures))
            {
                case EnduranceOutcome.Obstruction when Endurance.Judge(stats, started, true).Failure is { } broken:
                    failure = broken;   // 6.5-8: a leg an obstacle ended is still judged on what it flew
                    break;
                case EnduranceOutcome.Obstruction:
                    Obstructed(c, reason, started, Inv($"flew={stats.Ticks / 60.0:F1}s of={c.MaxActivationSeconds ?? WarpSettings.Default.MaxActivationSeconds}s completed=False endurance=[{stats.Text}]"));   // never a pass: actual duration logged
                    return;
                case EnduranceOutcome.Implementation:
                    failure = $"route ended without an obstacle found (implementation, not an obstruction): {reason}";
                    break;
                default:
                    var (enduranceFailure, enduranceWhy) = Endurance.Judge(stats, started, c.Kind == AutotestKind.Live);
                    failure ??= enduranceFailure;
                    unverified ??= failure == null ? enduranceWhy : null;
                    break;
            }
            detail += $" endurance=[{stats.Text}]";
        }
        if (c.Approach is { } a)
        {
            // an engage leg the route ended: an obstruction only when the probe found one; otherwise it is ours
            switch (Endurance.Classify(c.Kind, reason, RouteProbe.Blocks - _probe0.Blocks, RouteProbe.Exclusions - _probe0.Exclusions, RouteProbe.Failures - _probe0.Failures))
            {
                case EnduranceOutcome.Obstruction:
                    Obstructed(c, reason, started, Inv($"approach=[forward={_engageForward:F1} limit={_engageLimit:F0}] completed=False"));
                    return;
                case EnduranceOutcome.Implementation:
                    failure ??= $"route ended without an obstacle found (implementation, not an obstruction): {reason}";
                    break;
            }
            // 6.5-8: the engage ran at the speed asked for (the finish reason and I4 are judged as for every case)
            double engaged = Hooks.EngagedForward;
            if (failure == null && started && !a.EngagedAtSpeed(engaged, _engageLimit))
                unverified ??= Inv($"engaged at {engaged:F1} m/s, below {ApproachPlan.Reached:P0} of the {a.Target(_engageLimit):F0} m/s target");
            detail += Inv($" approach=[forward={_engageForward:F1} engaged={engaged:F1} limit={_engageLimit:F0} thrustHeld={a.HoldThrust} memberThrustOverrides={HeadingLock.MemberThrustOverrides}]");
        }
        if (c.Mouse != null)
        {
            AutotestMouse.Set((0, 0));
            var r = HeadingLock.Reticle();
            var (mouseFailure, why) = c.JudgeMouse(AutotestMouse.Frames, rotationTicks, r.OffsetDeg);
            failure ??= mouseFailure;
            unverified = failure == null ? why ?? (AutotestMouse.Frames == 0 ? AutotestMouse.Why : null) : null;
            detail += Inv($" mouseFrames={AutotestMouse.Frames} rotationTicks={rotationTicks} targetOffset={r.OffsetDeg:F3} reticlePrevented={r.PreventedDeg:F2} reticleResets={r.Resets}");
            // Warp free-look camera (mouse goes to the camera while the heading is locked): started once per locked camera, never
            // without a lock, no failure; its end follows the lock release by one input update (counted with the next case).
            var look = WarpFreeLook.Snapshot();
            long lookStarted = look.Started - _freeLook0.Started;
            detail += Inv($" freeLook=[tracked={look.Tracked} started={lookStarted} ended={look.Ended - _freeLook0.Ended} failures={look.Failures - _freeLook0.Failures} held={look.Forced}]");
            if (failure == null && look.Failures != _freeLook0.Failures)
                failure = "warp free-look camera failed (see freeLook.* log lines)";
            else if (failure == null && !c.ExpectStarted && lookStarted > 0)
                failure = "warp free-look camera started although the heading lock never engaged";
            else if (failure == null && c.ExpectStarted && look.Tracked > 0 && lookStarted == 0 && WarpFreeLook.Enabled)
                failure = "warp free-look camera never started during the locked warp";
        }
        if (c.Passenger)
        {
            var stats = FreePilot.Record();
            var (paxFailure, paxWhy) = c.JudgePax(stats, shared);
            failure ??= paxFailure;
            unverified ??= failure == null ? paxWhy : null;
            detail += $" shared={shared} pax=[{stats?.Text ?? "none"}]";
        }
        if (c.Moves.Length > 0)
        {
            // 6D-2/3: evidence that the native input moved the pilot, then the same script at rest as the baseline
            string? evidence = c.Kind == AutotestKind.Live ? MoveJudge.Evidence(c.MoveKinds, _trace, AutotestCharacter.Frames) : null;
            string? compare = c.CompareRest && evidence == null && _restTrace != null ? MoveJudge.Compare(_trace, _restTrace) : null;
            failure ??= compare;
            unverified ??= failure == null ? evidence : null;
            detail += $" move=[{_trace.Text}] inputFrames={AutotestCharacter.Frames}" + (c.CompareRest && _restTrace != null ? $" rest=[{_restTrace.Text}]" : "");
        }
        if (c.Energy != null)
        {
            var (energyFailure, energyWhy, energyDetail) = SubspaceEnergy.Judge(c, started);
            failure ??= energyFailure;
            unverified ??= failure == null ? energyWhy : null;
            detail += " " + energyDetail;
        }
        if (_subspace)
        {
            var (hudFailure, hudWhy, hudDetail) = SubspaceHud.Judge(c, started, marks);
            failure ??= hudFailure;
            unverified ??= failure == null ? hudWhy : null;
            detail += " " + hudDetail;
        }
        Complete(c, reason, started, failure, $"marks={marks} {detail}", unverified);
    }

    /// <summary>Phase 6.5-2: an activation refused before any run existed (generator, charge) ends the case like a finish.</summary>
    public static void OnRefused(string reason) => OnFinish(reason, false, AutotestMark.None, "refused at activation");

    // Phase 6.5-7: an obstacle or a planetary zone on the route is neither a pass nor a failure: SKIPPED, and the suite
    // stops, since every later leg would fly into the same obstruction. Obstacles are never bypassed.
    private static void Obstructed(AutotestCase c, string reason, bool started, string evidence)
    {
        AutotestMouse.Set((0, 0));
        AutotestMouse.SetThrust(0);
        RestoreCharacter();
        _finished = true;
        _lastStarted = started;
        Results.Add(CaseResult.Skipped);
        if (c.Passenger)
            PaxResults.Add((c.Level, CaseResult.Skipped));
        DiagLog.Event("autotest.case", Inv($"n={_index + 1} case={c.Name} kind={c.Kind} pass=False result=SKIPPED reason=route obstructed ({reason}), not an implementation failure started={started} {evidence}"));
        _faults = null;
        _down = false;
        _index++;
        _step = Step.Gap;
        _quietSince = double.NaN;
        Abort($"{c.Name}: route obstructed ({reason}) · turn toward clear space and press NumPad * again");
    }

    // 6D-1: a passenger case that cannot run safely here is SKIPPED, never PASS.
    private static string? PassengerSkip(AutotestCase c)
    {
        if (!c.Passenger || _session == null)
            return null;
        if (c.Reseats && AutotestSeat.ReseatRefusal(_session) is { } refusal)
            return $"needs a re-seat: {refusal}";
        if (_pilot == null || !AutotestSeat.Seated(_pilot))
            return $"pilot not seated ({AutotestSeat.ReseatRefusal(_session) ?? "re-seat failed"}): sit down and re-arm";
        if (c.Level > 0 && PaxResults.Any(r => r.Level < c.Level && r.Result != CaseResult.Pass))
            return "a lower-speed passenger case did not pass";
        if (c.CompareRest && _restTrace == null)
            return "no passing native rest baseline (move-rest) to compare with";
        return null;
    }

    // 6D-1: leave the pilot seated as the suite found it, when that is safe (autosave off); otherwise it stays standing.
    private static void RestoreSeat()
    {
        if (_passengers && _session is { IsUnloading: false } s && _pilot != null && _cockpit != null && s.IsEntityInScene(_pilot) &&
            !AutotestSeat.Seated(_pilot) && !Hooks.Busy)
            DiagLog.Event("autotest.seat-restore", $"result={AutotestSeat.Sit(s, _pilot, _cockpit) ?? "requested"}");
        _sitSince = double.NaN;
        (_pilot, _cockpit, _restTrace) = (null, null, null);   // 6D-3: no entity of this session is kept after the suite (unload)
    }

    // Phase 6C: one result per case; a safety violation (wrong finish reason, joint integrity, any violation) stops the suite.
    private static void Complete(AutotestCase c, string reason, bool started, string? failure, string? detail, string? unverified = null)
    {
        AutotestMouse.Set((0, 0));
        AutotestMouse.SetThrust(0);
        RestoreCharacter();
        var (result, safety, mech) = c.Mech != null ? AutotestMechanics.EndCase()
            : (failure != null ? CaseResult.Fail : unverified != null ? CaseResult.Unverified : CaseResult.Pass, false, "");
        if (failure != null)
            (result, safety) = (CaseResult.Fail, true);
        _finished = true;
        _lastStarted = started;
        Results.Add(result);
        if (result == CaseResult.Pass && _passedBefore.Add(c.Name))
            Passed.Save(_suiteName, _passedBefore);
        if (c.Passenger)
            PaxResults.Add((c.Level, result));
        if (c.Rest && result == CaseResult.Pass)
            _restTrace = _trace;   // 6D-2/3: the native baseline the transit runs of this script are judged against
        if (result == CaseResult.Pass) _passed++;
        if (result == CaseResult.Fail)
        {
            _failed++;
            _failedNames.Add(c.Name);
        }
        _refusedRun = failure == "warp refused" ? _refusedRun + 1 : 0;
        DiagLog.Event("autotest.case", Inv($"n={_index + 1} case={c.Name} kind={c.Kind} pass={result == CaseResult.Pass} result={result.ToString().ToUpperInvariant()} reason={reason} started={started} {detail} {mech}") +
            (failure != null ? $" failure={failure}" : "") + (unverified != null ? $" unverified={unverified}" : ""));
        _faults = null;
        _down = false;
        _index++;
        _step = Step.Gap;
        _quietSince = double.NaN;
        // A failed case no longer stops the suite: the next cases still run (the gap check after each case still stops it when the
        // case left the ship, the pilot or the presentation in a state the next one could not be judged from). Only a run of refused
        // activations (a setup problem that every case would hit) stops it.
        if (_refusedRun >= 3)
            Abort($"{c.Name}: warp refused in {_refusedRun} cases in a row");
    }

    /// <summary>Phase 6C consolidated verdict; an aborted suite is at best UNVERIFIED (not every case ran).</summary>
    private static string Verdict(bool aborted)
    {
        var results = aborted ? Results.Append(CaseResult.Unverified).ToList() : Results;
        return $"verdict={MechanicalTest.Consolidate(results)} pass={results.Count(r => r == CaseResult.Pass)} fail={results.Count(r => r == CaseResult.Fail)} " +
            $"skipped={results.Count(r => r == CaseResult.Skipped)} unverified={Results.Count(r => r == CaseResult.Unverified)}";
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
