using System.Globalization;
using Keen.VRage.Core.Game.Systems;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6C: the mechanical side of the articulated autotest suite (<see cref="MechanicalTest.Plan"/>). It operates the
/// ship's own rotors, hinges and pistons through their native controls only (<see cref="Mechanisms.SetVelocity"/>,
/// <see cref="Mechanisms.SetLocked"/>), inside each joint's travel less a margin, and measures what they did. At the start
/// it records every block's settings, stops and unlocks them; at the end, on cancellation or failure, it stops them and
/// restores the recorded lock and velocity (deferred while a warp run is busy, so no lock change happens in transit).
/// Positions return by the scripts themselves (zero net travel); the residual is reported, never forced. Server tick only.
/// </summary>
internal static class AutotestMechanics
{
    private sealed class Op(Mechanisms.Block block, MechStep[] script, double speed)
    {
        public readonly Mechanisms.Block Block = block;
        public readonly MechStep[] Script = script;
        public readonly double Speed = speed;      // signed test speed (Fit)
        public double Start = double.NaN, Moved = double.NaN;
        public float Applied = float.NaN;
    }

    private static Session? _server;
    private static List<Mechanisms.Block> _blocks = [];
    private static List<Mechanisms.Settings> _original = [];
    private static bool _restorePending;
    private static readonly Dictionary<(string Block, string Op), double> NativeRatio = new();   // moved / commanded without warp
    private static readonly HashSet<string> Unusable = new();
    private static readonly List<Op> Ops = [];
    private static readonly Dictionary<string, double> Rest = new();   // joint error at the case start (native integrity)
    private static MechPlan? _plan;
    private static double _length;
    private static int _violations, _samples;
    private static double _coreSpeed, _coreSpin;
    private static string? _integrity;

    public static bool Active => _server != null;

    /// <summary>Discover, record, stop and unlock. The joint states for planning, or null with the reason.</summary>
    public static List<JointState>? Start(Session server, out string? why)
    {
        why = null;
        if (Hooks.ControlledAssembly(server, out why) is not { } assembly)
            return null;
        _server = server;
        _blocks = Mechanisms.Discover(server, assembly.Grids);
        _original = [.. _blocks.Select(b => new Mechanisms.Settings(b, b.Component switch
            {
                Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.HingeComponent h => h.Locked,
                Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks.PistonComponent p => p.Locked,
                _ => true,
            }, Mechanisms.Velocity(b), Mechanisms.Read(server, b)?.Position ?? double.NaN))];
        NativeRatio.Clear();
        Unusable.Clear();
        _restorePending = false;
        foreach (var o in _original)
        {
            DiagLog.Event("autotest.mech-record", Mechanisms.Read(server, o.Block) is { } j ? Mechanisms.Text(j) : $"{o.Block.Id} unreadable");
            Mechanisms.SetVelocity(o.Block, 0);
            Mechanisms.SetLocked(o.Block, false);
        }
        var states = new List<JointState>();
        foreach (var b in _blocks)
            if (Mechanisms.Read(server, b) is { } j)
                states.Add(j with { Locked = false });
            else
            {
                why = $"{b.Kind} {b.Id} unreadable";
                Restore("discovery failed");
                return null;
            }
        DiagLog.Event("autotest.mech-start", Inv($"blocks={_blocks.Count} rotors={states.Count(s => s.Kind == JointKind.Rotor)} hinges={states.Count(s => s.Kind == JointKind.Hinge)} pistons={states.Count(s => s.Kind == JointKind.Piston)} wasLocked={_original.Count(o => o.Locked)}"));
        return states;
    }

    /// <summary>Prepare a case. Null when it can run; otherwise why it is skipped.</summary>
    public static string? BeginCase(MechPlan plan)
    {
        var server = _server!;
        _plan = plan;
        Ops.Clear();
        Rest.Clear();
        _integrity = null;
        _samples = 0;
        _coreSpeed = _coreSpin = 0;
        _violations = DiagLog.ViolationCount;
        foreach (var b in _blocks)
            if (Mechanisms.Read(server, b) is { } j)
                Rest[b.Id] = Articulation.Error(j);
        if (plan.Op == "idle")
        {
            _length = MechanicalTest.IdleSeconds;
            return null;
        }
        var indices = plan.Joint >= 0 ? [plan.Joint] : Enumerable.Range(0, _blocks.Count);
        foreach (int i in indices)
        {
            var b = _blocks[i];
            var j = Mechanisms.Read(server, b);
            string? why = Unusable.Contains(b.Id) ? "did not move in its native baseline" : j == null ? "unreadable" : null;
            if (j != null && why == null)
            {
                double speed = MechanicalTest.Speed(j);
                if (MechanicalTest.Script(plan.Op, j, speed) is not { } script)
                    why = "no room to operate";
                else if (MechanicalTest.Fit(j, script, speed) is var signed && signed == 0)
                    why = "no safe travel left";
                else
                    Ops.Add(new Op(b, script, signed));
            }
            if (why != null && plan.Joint >= 0)
                return $"{b.Kind} {b.Id} {why}";
        }
        if (Ops.Count == 0)
            return "no joint can operate safely";
        _length = Ops.Max(o => MechanicalTest.Duration(o.Script)) * plan.Repeat;
        DiagLog.Event("autotest.mech-case", Inv($"op={plan.Op} native={plan.Native} repeat={plan.Repeat} seconds={_length:F1} ops=[{string.Join(", ", Ops.Select(o => $"{o.Block.Id}:{o.Speed:F3}"))}]"));
        return null;
    }

    /// <summary>
    /// Each tick of a case: drive the scripts from <paramref name="scriptStart"/> (the breach, or the case start for a
    /// native case; NaN: not yet) plus <see cref="MechPlan.Delay"/>, and measure. True when a native case is complete.
    /// </summary>
    public static bool Tick(double now, double scriptStart)
    {
        var server = _server!;
        double t = now - scriptStart - MechPlan.Delay;
        foreach (var op in Ops)
        {
            double period = MechanicalTest.Duration(op.Script);
            double local = !(t >= 0) || t >= period * _plan!.Repeat ? -1 : t % period;
            float v = local < 0 ? 0 : (float)(MechanicalTest.Sign(op.Script, local) * op.Speed);
            if (v != op.Applied)
            {
                Mechanisms.SetVelocity(op.Block, v);
                op.Applied = v;
            }
            if (t >= 0 && Mechanisms.Read(server, op.Block) is { } j)
            {
                if (double.IsNaN(op.Start))
                    op.Start = j.Position;
                else if (double.IsNaN(op.Moved) && t >= MechanicalTest.MeasureAt(op.Script))
                    op.Moved = MechanicalTest.Moved(j.Kind, op.Start, j.Position);
            }
        }
        if (_plan!.Native)
        {
            // Native baselines: the core's own motion and every joint's integrity, with no warp involved.
            if (t >= 0 && Hooks.CoreMotion(server) is var (speed, spin) && double.IsFinite(speed) && double.IsFinite(spin))
            {
                _samples++;
                _coreSpeed = Math.Max(_coreSpeed, speed);
                _coreSpin = Math.Max(_coreSpin, spin);
            }
            foreach (var b in _blocks)
                if (_integrity == null && Rest.TryGetValue(b.Id, out double rest))
                    _integrity = Mechanisms.Read(server, b) is { } j
                        ? Articulation.Check(j, rest, b.Kind == JointKind.Piston ? 0 : Mechanisms.AngularRate(b))
                        : $"{b.Kind} {b.Id} lost";
            return t > _length + 0.5;
        }
        return false;
    }

    /// <summary>End of a case: stop the joints and judge the measurements. Safety: the suite must stop.</summary>
    public static (CaseResult Result, bool Safety, string Detail) EndCase()
    {
        StopAll();
        var plan = _plan!;
        var notes = new List<string>();
        bool failed = false, unverified = false, safety = false;
        foreach (var op in Ops)
        {
            double at = MechanicalTest.MeasureAt(op.Script);
            double commanded = op.Speed * MechanicalTest.CommandedAt(op.Script, at);
            var key = (op.Block.Id, plan.Op);
            double native = !plan.Native && NativeRatio.TryGetValue(key, out double ratio) ? ratio * commanded : double.NaN;
            string? why = MechanicalTest.Movement(op.Block.Id, op.Moved, commanded, native);
            notes.Add(Inv($"{op.Block.Id}:moved={op.Moved:F3}/commanded={commanded:F3}/native={native:F3}"));
            if (why == null)
            {
                if (plan.Native)
                    NativeRatio[key] = op.Moved / commanded;
                continue;
            }
            notes.Add(why);
            if (plan.Native || double.IsNaN(op.Moved))
            {
                unverified = true;      // a joint that does not move natively, or a missing reading, is not a pass
                if (plan.Native)
                    Unusable.Add(op.Block.Id);
            }
            else
                failed = true;
        }
        if (plan.Native)
        {
            notes.Add(Inv($"coreSpeed={_coreSpeed:F4} coreSpin={_coreSpin:F5} samples={_samples}"));
            if (_samples < 60 * Math.Min(_length, MechanicalTest.IdleSeconds) / 2)
            {
                unverified = true;
                notes.Add("native baseline not measured");
            }
            if (_integrity != null)
            {
                safety = true;
                notes.Add($"integrity: {_integrity}");
            }
        }
        if (DiagLog.ViolationCount > _violations)
        {
            safety = true;
            notes.Add($"{DiagLog.ViolationCount - _violations} violations during the case");
        }
        var result = safety || failed ? CaseResult.Fail : unverified ? CaseResult.Unverified : CaseResult.Pass;
        Ops.Clear();
        return (result, safety, string.Join(" ", notes));
    }

    public static void StopAll()
    {
        foreach (var op in Ops)
            if (op.Applied != 0)
            {
                Mechanisms.SetVelocity(op.Block, 0);
                op.Applied = 0;
            }
    }

    /// <summary>Stop now; restore the recorded lock and velocity as soon as no warp run is busy.</summary>
    public static void Finish()
    {
        if (!Active)
            return;
        StopAll();
        Ops.Clear();
        _restorePending = true;
    }

    /// <summary>Every server tick, also after the suite ended: completes a deferred restore.</summary>
    public static void Pump(Session server)
    {
        if (!_restorePending || _server == null)
            return;
        if (!ReferenceEquals(server, _server) || server.IsUnloading)
        {
            DiagLog.Event("autotest.mech-restore", "restored=False reason=session changed");
            _server = null;
            _restorePending = false;
            return;
        }
        if (!Hooks.Busy)
            Restore("suite ended");
    }

    private static void Restore(string reason)
    {
        var server = _server!;
        var parts = new List<string>();
        foreach (var o in _original)
        {
            try
            {
                Mechanisms.SetVelocity(o.Block, 0);
                Mechanisms.SetLocked(o.Block, o.Locked);
                Mechanisms.SetVelocity(o.Block, o.Velocity);
                double now = Mechanisms.Read(server, o.Block)?.Position ?? double.NaN;
                parts.Add(Inv($"{o.Block.Id}:locked={o.Locked} v={o.Velocity:F3} residual={MechanicalTest.Moved(o.Block.Kind, o.Position, now):F3}"));
            }
            catch (Exception ex)
            {
                parts.Add($"{o.Block.Id}:failed {ex.GetType().Name}");
                Log.Write($"Autotest: restoring {o.Block.Id} failed: {ex.Message}");
            }
        }
        DiagLog.Event("autotest.mech-restore", $"restored=True reason={reason} blocks=[{string.Join(" ", parts)}]");
        _server = null;
        _restorePending = false;
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
