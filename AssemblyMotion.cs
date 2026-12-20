using System.Globalization;

namespace SE2SubspaceDrive;

/// <summary>
/// One shared-motion member as the game data holds it: mass (kg, <c>1/InvMass</c>), current and previous linear
/// velocity (m/s), and the position error from its commanded pose (m).
/// </summary>
internal readonly record struct MemberMotion(string Id, double Mass, double[] Velocity, double[] Previous, double Error);

/// <summary>
/// Phase 6B diagnostics on plain data (unit-tested). Native semantics, from
/// <c>MultiEntitySharedMotionSessionComponent.ApplyPendingVelocityChanges</c>: a write to a member's
/// <c>RigidBodyData</c> is not absolute. The group motion receives the linear impulse
/// sum(mass * (current - previous)), applied with the group mass. <see cref="PredictedDelta"/> is that change divided by
/// the summed member mass, which the group mass is computed from (<c>ComputeGroupMassProperties</c>).
/// </summary>
internal static class AssemblyMotion
{
    /// <summary>Predicted change of the group linear velocity from the members' pending writes, m/s. Null without mass.</summary>
    public static double[]? PredictedDelta(IReadOnlyList<MemberMotion> members)
    {
        double mass = 0;
        var impulse = new double[3];
        foreach (var m in members)
        {
            if (!(m.Mass > 0) || !double.IsFinite(m.Mass))
                continue;
            mass += m.Mass;
            for (int i = 0; i < 3; i++)
                impulse[i] += m.Mass * (m.Velocity[i] - m.Previous[i]);
        }
        return mass > 0 ? [impulse[0] / mass, impulse[1] / mass, impulse[2] / mass] : null;
    }

    public static double Length(double[] v) => Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);

    /// <summary>The member with the highest speed and the member with the largest pose error (null when empty).</summary>
    public static (MemberMotion? Fastest, MemberMotion? Farthest) Worst(IReadOnlyList<MemberMotion> members) =>
        members.Count == 0 ? (null, null)
            : (members.MaxBy(m => Length(m.Velocity)), members.MaxBy(m => m.Error));
}

/// <summary>
/// Phase 6B fix (option C): the DCS job-group index where a shared-motion assembly is relocated. A continuation armed for
/// index k runs on the DCS thread after every job of the groups before k and before any job of group k
/// (<c>Scene.ExecuteAsync</c>). The slot is the index right after <c>OnProcessSharedMotionChanges</c>, where the native
/// group motion is created and its mass properties recalculated from the DCS poses.
/// </summary>
internal static class RelocationSlot
{
    /// <param name="sharedEnd">Last index of <c>OnProcessSharedMotionChanges</c>.</param>
    /// <param name="before">Groups whose jobs must all have run before the slot (index range end).</param>
    /// <param name="after">Groups that must not have started at the slot (index range begin).</param>
    /// <param name="groups">Job groups in the scene.</param>
    /// <returns>The slot, or -1 with the reason.</returns>
    public static (int Slot, string? Why) Choose(int sharedEnd, IEnumerable<(string Name, int End)> before,
        IEnumerable<(string Name, int Begin)> after, int groups)
    {
        int slot = sharedEnd + 1;
        if (sharedEnd < 0 || slot >= groups)
            return (-1, $"slot {slot} outside the {groups} job groups");
        foreach (var (name, end) in before)
            if (end >= slot)
                return (-1, $"{name} ends at {end}, not before slot {slot}");
        foreach (var (name, begin) in after)
            if (begin < slot)
                return (-1, $"{name} begins at {begin}, before slot {slot}");
        return (slot, null);
    }
}

internal enum Verdict { Pending, Pass, Fail, Incomplete, Unverified }

/// <summary>
/// Phase 6B invariants on plain data (unit-tested). Limits are fixed. A measurement that is missing, skipped or not
/// finite never passes. I1 (motion identity) is checked by the Havok probe itself; I7 (a second docked transit in the
/// same launch, no reload, within <see cref="RepeatWindow"/> of the first settle) is evaluated over the diagnostics.
/// </summary>
internal static class AssemblyInvariants
{
    public const double ComTolerance = 0.01;     // I2: m, Havok group centre of mass against the DCS mass-weighted one
    public const double MassTolerance = 0.01;    // I3: relative, inverse mass and inverse inertia diagonal
    public const double TransitSpeed = 0.05;     // I4: m/s, any member after a zero-velocity relocation and the step
    public const double GrowthFloor = 0.02;      // I4: m/s, above this no tick-to-tick growth (one tolerated excursion, see I4Monitor)
    public const double ExitSpeed = 0.05;        // I5: m/s, one tick after the exit write and at the settle release
    public const double IdleSpeed = 0.01;        // I6: m/s
    public const double IdleSpin = 0.0005;       // I6: rad/s
    public const double IdleSeconds = 10;        // I6: window after the settle
    public const double RepeatWindow = 30;       // I7: s from the first settle to the second charge
    public const double BaselineMargin = 1.10;   // I6: provisional, 10 % above the game's own rest baseline
    public const double RelativeFloor = 1e-6;    // I6: rounding floor for the residual and spread limits (no absolute limit exists)
    public const double GrowthFactor = 2;        // I6: last third of the window against the first, regardless of the baseline
    public const double RelativeSpin = 1e-5;     // I6: below this baseline spin (rad/s) a residual-per-spin ratio is noise, so no scaling
    public const double TransientSeconds = 1;    // I6: start of the window judged against the native stop; later samples only against the rest baseline (provisional)
    public const double PistonKeyTolerance = 0.25;   // m, a piston further from its recorded stroke is another configuration for a kept stop baseline
    public const double HingeKeyTolerance = 0.1;     // rad, the same for a hinge (a free rotor's angle does not matter)
    public const double StillTolerance = 0.001;      // m or rad, a rest window sees no mechanical block move further than this between readings

    /// <summary>I4 for one relocation tick: null when it holds. <paramref name="previous"/> is NaN without an earlier tick.</summary>
    public static string? Transit(double speed, double previous)
    {
        if (!double.IsFinite(speed))
            return "member speed not measurable";
        if (speed > TransitSpeed)
            return Inv($"member speed {speed:F4} m/s above {TransitSpeed} m/s");
        if (speed > GrowthFloor && speed > previous)
            return Inv($"member speed grows {previous:F4} -> {speed:F4} m/s above {GrowthFloor} m/s");
        return null;
    }

    /// <summary>The I4 ceiling alone: not measurable, or above <see cref="TransitSpeed"/>. Never tolerated.</summary>
    public static string? Ceiling(double speed) =>
        !double.IsFinite(speed) ? "member speed not measurable"
        : speed > TransitSpeed ? Inv($"member speed {speed:F4} m/s above {TransitSpeed} m/s") : null;

    /// <summary>I5 for one exit or settle reading: null when it holds.</summary>
    public static string? Exit(double speed) =>
        !double.IsFinite(speed) ? "member speed not measurable"
        : speed > ExitSpeed ? Inv($"member speed {speed:F4} m/s above {ExitSpeed} m/s") : null;

    /// <summary>I2 for one Havok reading (distance of the Havok group centre of mass from the DCS one, m): null when it holds.</summary>
    public static string? Com(double comDelta) =>
        !double.IsFinite(comDelta) ? "centre of mass not measurable"
        : comDelta > ComTolerance ? Inv($"centre of mass {comDelta:F4} m from DCS (limit {ComTolerance} m)") : null;

    /// <summary>
    /// I3 for one Havok reading: null when it holds. Havok inverse mass and inertia are the game values times
    /// <paramref name="massScale"/> (<c>MassConverter.MassPropertiesToHavok</c>). <paramref name="memberMass"/> is the DCS member sum, kg.
    /// </summary>
    public static string? Mass(double invMassHavok, double invMassGroup, double[] invInertiaHavok, double[] invInertiaGroup,
        double massScale, double memberMass)
    {
        if (!(massScale > 0) || !(invMassGroup > 0) || !(memberMass > 0) || !double.IsFinite(invMassHavok))
            return "mass not measurable";
        if (Relative(invMassHavok / massScale, invMassGroup) is var m && !(m <= MassTolerance))
            return Inv($"inverse mass differs {m:P2} from the group record");
        if (Relative(1 / invMassGroup, memberMass) is var g && !(g <= MassTolerance))
            return Inv($"group mass differs {g:P2} from the member sum");
        for (int i = 0; i < 3; i++)
            if (Relative(invInertiaHavok[i] / massScale, invInertiaGroup[i]) is var r && !(r <= MassTolerance))
                return Inv($"inverse inertia [{i}] differs {r:P2} from the group record");
        return null;
    }

    private static double Relative(double value, double reference) => Math.Abs(value - reference) / Math.Abs(reference);

    internal static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The game's own rest behaviour of one assembly, from a complete, uninterrupted 10 s window (and a complete native stop
/// window of the same assembly, when there is one), as the largest readings of that window.
/// </summary>
internal readonly record struct RestBaseline(double Speed, double Spin, double Residual, double Spread, double Tangential = 0)
{
    /// <summary>The larger reading of each quantity.</summary>
    public static RestBaseline Largest(RestBaseline a, RestBaseline b) =>
        new(Math.Max(a.Speed, b.Speed), Math.Max(a.Spin, b.Spin), Math.Max(a.Residual, b.Residual), Math.Max(a.Spread, b.Spread), Math.Max(a.Tangential, b.Tangential));
}

/// <summary>One mechanical block in a <see cref="BaselineKey"/>: <paramref name="Tolerance"/> is how far its position may move (infinite: it may not matter, a free rotor).</summary>
internal readonly record struct JointKey(string Id, bool Locked, double Position, double Tolerance);

/// <summary>
/// What a kept native-stop baseline was recorded on. It is used again only while the assembly is still that assembly:
/// the same grids (identity and topology), mass and inertia within <see cref="AssemblyInvariants.MassTolerance"/>, the
/// same flight-control state and the same mechanical blocks, locked or free, with their positions within tolerance.
/// </summary>
internal sealed record BaselineKey(string Grids, double Mass, double[] Inertia, string Control, JointKey[] Joints)
{
    /// <summary>Why <paramref name="now"/> is not the assembly this key was taken on; null when it is.</summary>
    public string? Mismatch(BaselineKey now)
    {
        if (Grids != now.Grids)
            return "assembly or topology changed";
        if (!Close(Mass, now.Mass))
            return "mass changed";
        if (Inertia.Length != now.Inertia.Length || Inertia.Zip(now.Inertia).Any(p => !Close(p.First, p.Second)))
            return "inertia changed";
        if (Control != now.Control)
            return "flight-control settings changed";
        if (Joints.Length != now.Joints.Length)
            return "mechanical blocks changed";
        for (int i = 0; i < Joints.Length; i++)
        {
            var (a, b) = (Joints[i], now.Joints[i]);
            if (a.Id != b.Id || a.Locked != b.Locked)
                return "mechanical configuration changed";
            if (Math.Abs(a.Position - b.Position) > a.Tolerance)
                return "mechanical block moved";
        }
        return null;
    }

    private static bool Close(double a, double b) =>
        double.IsFinite(a) && double.IsFinite(b) && Math.Abs(a - b) <= AssemblyInvariants.MassTolerance * Math.Max(Math.Abs(a), Math.Abs(b));

    /// <summary>
    /// True when no mechanical block moved between two readings: the same blocks, lock states and positions within
    /// <see cref="AssemblyInvariants.StillTolerance"/> (a free rotor's angle compared modulo a turn). A rest window that saw a joint
    /// move is not a native rest window.
    /// </summary>
    public static bool Still(JointKey[] a, JointKey[] b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; i++)
        {
            double d = b[i].Position - a[i].Position;
            if (double.IsPositiveInfinity(a[i].Tolerance))
                d = Math.IEEERemainder(d, 2 * Math.PI);
            if (a[i].Id != b[i].Id || a[i].Locked != b[i].Locked || !(Math.Abs(d) <= AssemblyInvariants.StillTolerance))
                return false;
        }
        return true;
    }
}

internal enum ReferenceOutcome { Added, FrozenIgnored, Recalibrate, Refused }

/// <summary>
/// The native rest reference of one assembly in one configuration: the largest readings of up to
/// <see cref="MaxWindows"/> complete, still, uninterrupted 10 s rest windows (at least <see cref="MinWindows"/> to be
/// <see cref="Ready"/>). Every window is compared to the first one's <see cref="BaselineKey"/>, never to the previous.
/// It is frozen when the first warp engages: no later observation, however native it looks, can enlarge it, so physics
/// corruption that builds up over warps cannot raise its own acceptance threshold. A window of another configuration is
/// not added; outside a locked suite it starts a new reference (recalibration), inside one it is refused.
/// </summary>
internal sealed class ReferenceEnvelope(BaselineKey key)
{
    public const int MinWindows = 3, MaxWindows = 5;
    private readonly List<RestBaseline> _windows = [];

    public BaselineKey Key => key;
    public bool Frozen { get; private set; }
    public int Count => _windows.Count;
    public bool Ready => _windows.Count >= MinWindows;
    public RestBaseline? Maximum => _windows.Count == 0 ? null : _windows.Aggregate(RestBaseline.Largest);

    public void Freeze() => Frozen = true;

    /// <summary>Offer one complete native rest window with the assembly's key at its end. <paramref name="why"/> says what the answer rests on.</summary>
    public ReferenceOutcome Offer(BaselineKey windowKey, RestBaseline window, bool locked, out string why)
    {
        why = key.Mismatch(windowKey) ?? "";
        if (why.Length > 0)
            return locked ? ReferenceOutcome.Refused : ReferenceOutcome.Recalibrate;
        if (Frozen)
        {
            why = "reference frozen at the first warp";
            return ReferenceOutcome.FrozenIgnored;
        }
        _windows.Add(window);
        if (_windows.Count > MaxWindows)
            _windows.RemoveAt(0);
        return ReferenceOutcome.Added;
    }
}

/// <summary>
/// I6 (revised, baseline-relative): for <see cref="AssemblyInvariants.IdleSeconds"/> after the settle the assembly must not
/// move more than the game itself moves it at rest. The full window is always read; a breach does not end it early.
/// <list type="bullet">
/// <item>Limits: speed and spin <c>max(absolute limit, baseline * 1.10)</c>; the non-rigid residual and spread
/// <c>baseline * 1.10</c> (no absolute limit exists; the floor only absorbs rounding). The 10 % margin is provisional.</item>
/// <item>Spin scaling: the residual, the spread and the rotational member speed are driven by the spin (residual / spin never
/// exceeded 16.9 m over 174 docked samples, rest, native stop and release alike), so a window spin above the baseline's, still
/// inside its own limit, scales those three limits by the same ratio. The start-up transient (about 0.2 s) is explained by
/// this and needs no separate envelope; sustained growth is still rejected.</item>
/// <item>Regardless of the baseline: a speed or spin in the last third of the window above both the absolute limit and
/// twice the first third's is runaway growth, and a non-finite reading ends the window Incomplete.</item>
/// <item>No valid baseline: the measurements are kept but the verdict is <see cref="Verdict.Unverified"/>, never a pass.</item>
/// <item>A native stop baseline (<c>stop</c>) is a separate allowance for the start-up only: samples in the first
/// <see cref="AssemblyInvariants.TransientSeconds"/> are judged against the larger of the rest and stop baselines, every
/// later sample against the rest baseline alone. A high native-stop peak never excuses sustained motion. Without a stop
/// baseline the whole window is judged against the rest baseline, as before.</item>
/// </list>
/// Pilot input or a lost member ends the window Incomplete.
/// </summary>
internal sealed class IdleWindow(double start, RestBaseline? baseline = null, string? baselineWhy = null, RestBaseline? stop = null)
{
    private readonly double[] _speed = new double[3], _spin = new double[3];
    private readonly double[] _early = new double[4], _late = new double[4];   // speed, spin, residual, spread: before and after the transient

    public RestBaseline? Stop => baseline == null ? null : stop;

    public double Start => start;
    public RestBaseline? Baseline => baseline;
    public string? BaselineWhy => baselineWhy;
    public double MaxSpeed { get; private set; }
    public double MaxSpin { get; private set; }
    public double MaxResidual { get; private set; }
    public double MaxSpread { get; private set; }
    public int Samples { get; private set; }
    public string? Why { get; private set; }
    public Verdict Verdict { get; private set; } = Verdict.Pending;

    /// <summary>The window's spin relative to the baseline's (at least 1); 1 when the baseline spin is too small to be a ratio.</summary>
    public double SpinScale => baseline is { } b ? Scale(b, Stop != null ? _late[1] : MaxSpin) : 1;

    /// <summary>Limits in force (after the transient when there is a stop baseline): absolute when there is no baseline, otherwise the baseline-relative ones.</summary>
    public (double Speed, double Spin, double Residual, double Spread) Limits => baseline is { } b
        ? LimitsFor(b, Stop != null ? _late[1] : MaxSpin)
        : (AssemblyInvariants.IdleSpeed, AssemblyInvariants.IdleSpin, double.NaN, double.NaN);

    /// <summary>Limits of the first <see cref="AssemblyInvariants.TransientSeconds"/>, from the rest and stop baselines together; null without a stop baseline.</summary>
    public (double Speed, double Spin, double Residual, double Spread)? TransientLimits =>
        baseline is { } b && Stop is { } s ? LimitsFor(RestBaseline.Largest(b, s), _early[1]) : null;

    /// <summary>Largest readings after the transient (only tracked with a stop baseline).</summary>
    public (double Speed, double Spin, double Residual, double Spread) Sustained => (_late[0], _late[1], _late[2], _late[3]);

    private static double Scale(RestBaseline b, double maxSpin) =>
        b.Spin > AssemblyInvariants.RelativeSpin ? Math.Max(1, maxSpin / b.Spin) : 1;

    private static (double Speed, double Spin, double Residual, double Spread) LimitsFor(RestBaseline b, double maxSpin)
    {
        double scale = Scale(b, maxSpin);
        return (Math.Max(AssemblyInvariants.IdleSpeed, Math.Max(b.Speed, b.Tangential * scale) * AssemblyInvariants.BaselineMargin),
            Math.Max(AssemblyInvariants.IdleSpin, b.Spin * AssemblyInvariants.BaselineMargin),
            Math.Max(AssemblyInvariants.RelativeFloor, b.Residual * scale * AssemblyInvariants.BaselineMargin),
            Math.Max(AssemblyInvariants.RelativeFloor, b.Spread * scale * AssemblyInvariants.BaselineMargin));
    }

    public Verdict Add(double now, double speed, double spin, double residual, double spread, bool input, bool present)
    {
        if (Verdict != Verdict.Pending)
            return Verdict;
        if (!present)
            return End(Verdict.Incomplete, "assembly member gone");
        if (input)
            return End(Verdict.Incomplete, "pilot flight input");
        if (!double.IsFinite(speed) || !double.IsFinite(spin) || !double.IsFinite(residual) || !double.IsFinite(spread))
            return End(Verdict.Incomplete, "motion not measurable");
        Samples++;
        MaxSpeed = Math.Max(MaxSpeed, speed);
        MaxSpin = Math.Max(MaxSpin, spin);
        MaxResidual = Math.Max(MaxResidual, residual);
        MaxSpread = Math.Max(MaxSpread, spread);
        var phase = Stop != null && now - start >= AssemblyInvariants.TransientSeconds ? _late : _early;
        phase[0] = Math.Max(phase[0], speed);
        phase[1] = Math.Max(phase[1], spin);
        phase[2] = Math.Max(phase[2], residual);
        phase[3] = Math.Max(phase[3], spread);
        int third = Math.Clamp((int)((now - start) / AssemblyInvariants.IdleSeconds * 3), 0, 2);
        _speed[third] = Math.Max(_speed[third], speed);
        _spin[third] = Math.Max(_spin[third], spin);
        return now - start >= AssemblyInvariants.IdleSeconds ? Decide() : Verdict.Pending;
    }

    private Verdict Decide()
    {
        const double Growth = AssemblyInvariants.GrowthFactor;
        if (_speed[2] > AssemblyInvariants.IdleSpeed && _speed[2] > Growth * _speed[0])
            return End(Verdict.Fail, string.Create(CultureInfo.InvariantCulture, $"runaway: speed {_speed[0]:F4} -> {_speed[2]:F4} m/s over the window"));
        if (_spin[2] > AssemblyInvariants.IdleSpin && _spin[2] > Growth * _spin[0])
            return End(Verdict.Fail, string.Create(CultureInfo.InvariantCulture, $"runaway: spin {_spin[0]:F5} -> {_spin[2]:F5} rad/s over the window"));
        if (baseline is not { } b)
            return End(Verdict.Unverified, baselineWhy ?? "no rest baseline");
        if (Stop is not { } s)
            return Breach("", b, MaxSpeed, MaxSpin, MaxResidual, MaxSpread, Limits) is { } why ? End(Verdict.Fail, why) : End(Verdict.Pass, null);
        var early = RestBaseline.Largest(b, s);
        if (Breach("start-up ", early, _early[0], _early[1], _early[2], _early[3], TransientLimits!.Value) is { } first)
            return End(Verdict.Fail, first);
        return Breach("sustained ", b, _late[0], _late[1], _late[2], _late[3], Limits) is { } later ? End(Verdict.Fail, later) : End(Verdict.Pass, null);
    }

    private static string? Breach(string label, RestBaseline b, double speed, double spin, double residual, double spread, (double Speed, double Spin, double Residual, double Spread) l)
    {
        if (speed > l.Speed)
            return string.Create(CultureInfo.InvariantCulture, $"{label}member speed {speed:F4} m/s above {l.Speed:F4} (baseline {b.Speed:F4})");
        if (spin > l.Spin)
            return string.Create(CultureInfo.InvariantCulture, $"{label}member spin {spin:F5} rad/s above {l.Spin:F5} (baseline {b.Spin:F5})");
        if (residual > l.Residual)
            return string.Create(CultureInfo.InvariantCulture, $"{label}non-rigid residual {residual:F5} m/s above {l.Residual:F5} (baseline {b.Residual:F5})");
        if (spread > l.Spread)
            return string.Create(CultureInfo.InvariantCulture, $"{label}member spin spread {spread:F6} rad/s above {l.Spread:F6} (baseline {b.Spread:F6})");
        return null;
    }

    /// <summary>The window cannot finish (warp engaged, session gone): Incomplete unless already decided.</summary>
    public Verdict Cancel(string why) => Verdict == Verdict.Pending ? End(Verdict.Incomplete, why) : Verdict;

    private Verdict End(Verdict verdict, string? why)
    {
        Why = why;
        return Verdict = verdict;
    }
}

/// <summary>One body of a shared-motion assembly: mass (kg), centre of mass in world space (m), linear velocity (m/s), angular velocity (rad/s).</summary>
internal readonly record struct BodyState(double Mass, double[] Center, double[] Velocity, double[] Spin);

/// <summary>
/// The assembly's motion split into its parts. <see cref="Speed"/> is the mass-weighted linear velocity at the centre of
/// mass, <see cref="Spin"/> the mass-weighted angular velocity, <see cref="Tangential"/> the largest member velocity that
/// the rotation alone implies (|w x r|), <see cref="Residual"/> the largest member velocity the rigid model does not
/// explain, <see cref="Spread"/> the largest member spin deviation from the mean.
/// </summary>
internal readonly record struct RigidSplit(double Speed, double Spin, double Tangential, double Residual, double Spread);

internal static class RigidMotion
{
    /// <summary>Null when a body has no mass or a reading is not finite: an unmeasurable split is never a zero one.</summary>
    public static RigidSplit? Split(IReadOnlyList<BodyState> bodies)
    {
        if (bodies.Count == 0)
            return null;
        double mass = 0;
        double[] c = new double[3], v = new double[3], w = new double[3];
        foreach (var b in bodies)
        {
            if (!(b.Mass > 0) || !double.IsFinite(b.Mass) || b.Center.Concat(b.Velocity).Concat(b.Spin).Any(x => !double.IsFinite(x)))
                return null;
            mass += b.Mass;
            for (int i = 0; i < 3; i++)
            {
                c[i] += b.Mass * b.Center[i];
                v[i] += b.Mass * b.Velocity[i];
                w[i] += b.Mass * b.Spin[i];
            }
        }
        for (int i = 0; i < 3; i++)
        {
            c[i] /= mass;
            v[i] /= mass;
            w[i] /= mass;
        }
        double tangential = 0, residual = 0, spread = 0;
        foreach (var b in bodies)
        {
            double[] r = [b.Center[0] - c[0], b.Center[1] - c[1], b.Center[2] - c[2]];
            double[] t = Cross(w, r);
            tangential = Math.Max(tangential, AssemblyMotion.Length(t));
            residual = Math.Max(residual, AssemblyMotion.Length([b.Velocity[0] - v[0] - t[0], b.Velocity[1] - v[1] - t[1], b.Velocity[2] - v[2] - t[2]]));
            spread = Math.Max(spread, AssemblyMotion.Length([b.Spin[0] - w[0], b.Spin[1] - w[1], b.Spin[2] - w[2]]));
        }
        return new RigidSplit(AssemblyMotion.Length(v), AssemblyMotion.Length(w), tangential, residual, spread);
    }

    private static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
}

/// <summary>
/// Phase 6B release diagnostics: what a window of readings looked like. <see cref="Flips"/> counts the samples whose
/// angular velocity points against the previous one (both above <see cref="FlipFloor"/>): a damped oscillation reverses
/// every tick, a steady drift never does. <see cref="LastExceedAt"/> is the time (seconds from the start) of the last
/// reading above the I6 limits, NaN when none was. Non-finite readings are counted in <see cref="Missing"/>, not folded in.
/// </summary>
internal sealed class MotionTrace(double start)
{
    public const double FlipFloor = 1e-4;
    private double[]? _previous;

    public double Start => start;
    public int Samples { get; private set; }
    public int Missing { get; private set; }
    public int Flips { get; private set; }
    public double Last { get; private set; }
    public double MaxSpeed { get; private set; }
    public double MaxSpin { get; private set; }
    public double PeakSpinAt { get; private set; } = double.NaN;
    public double LastExceedAt { get; private set; } = double.NaN;
    public double MaxTangential { get; private set; }
    public double MaxResidual { get; private set; }
    public double MaxSpread { get; private set; }

    public void Add(double now, double speed, double spin, double[] w, RigidSplit? split)
    {
        if (!double.IsFinite(speed) || !double.IsFinite(spin) || w.Any(x => !double.IsFinite(x)))
        {
            Missing++;
            return;
        }
        Samples++;
        Last = now - start;
        MaxSpeed = Math.Max(MaxSpeed, speed);
        if (spin > MaxSpin)
            (MaxSpin, PeakSpinAt) = (spin, Last);
        if (speed > AssemblyInvariants.IdleSpeed || spin > AssemblyInvariants.IdleSpin)
            LastExceedAt = Last;
        if (_previous is { } p && AssemblyMotion.Length(p) > FlipFloor && AssemblyMotion.Length(w) > FlipFloor &&
            p[0] * w[0] + p[1] * w[1] + p[2] * w[2] < 0)
            Flips++;
        _previous = w;
        if (split is { } s)
        {
            MaxTangential = Math.Max(MaxTangential, s.Tangential);
            MaxResidual = Math.Max(MaxResidual, s.Residual);
            MaxSpread = Math.Max(MaxSpread, s.Spread);
        }
    }

    public string Text => string.Create(CultureInfo.InvariantCulture,
        $"samples={Samples} missing={Missing} seconds={Last:F2} maxSpeed={MaxSpeed:F4} maxSpin={MaxSpin:F5} peakSpinAt={PeakSpinAt:F2} flips={Flips} " +
        $"lastExceedAt={LastExceedAt:F2} maxTangential={MaxTangential:F4} maxResidual={MaxResidual:F5} maxSpread={MaxSpread:F6}");
}

/// <summary>
/// I4 over a transit with one tolerated excursion: a tick that grows above <see cref="AssemblyInvariants.GrowthFloor"/> (the engine's
/// physics-region migrations leave a residual of about 1 cm/s) is tolerated once, and the following <see cref="SettleTicks"/> ticks
/// must be strictly decaying and end at or below the floor. Growth or a plateau while it settles, a slower settle, and more than
/// <see cref="MaxTolerated"/> excursions in the transit fail; a new excursion never restarts a running settle. The absolute ceiling
/// and an unmeasurable speed fail at once, tolerated or not.
/// </summary>
internal sealed class I4Monitor
{
    public const int SettleTicks = 2;
    public const int MaxTolerated = 3;
    public enum Outcome { Ok, Tolerated, Settling, Recovered, Failed }

    private double _previous = double.NaN, _peak;
    private int _settle;
    private bool _pending;
    public int Tolerated { get; private set; }
    public double Peak => _peak;

    public Outcome Step(double speed, out string? failure)
    {
        failure = AssemblyInvariants.Ceiling(speed);
        if (failure != null)
            return Outcome.Failed;
        var outcome = Outcome.Ok;
        if (_pending)
        {
            if (speed <= AssemblyInvariants.GrowthFloor)
            {
                _pending = false;
                outcome = Outcome.Recovered;
            }
            else if (speed < _previous && ++_settle <= SettleTicks)
                outcome = Outcome.Settling;
            else
            {
                failure = AssemblyInvariants.Inv($"residual speed {speed:F4} m/s did not settle after the excursion to {_peak:F4} m/s ({_settle} ticks, previous {_previous:F4})");
                return Outcome.Failed;
            }
        }
        else if (speed > AssemblyInvariants.GrowthFloor && speed > _previous)
        {
            if (Tolerated >= MaxTolerated)
            {
                failure = AssemblyInvariants.Inv($"member speed grows {_previous:F4} -> {speed:F4} m/s above {AssemblyInvariants.GrowthFloor} m/s ({Tolerated} excursions already tolerated)");
                return Outcome.Failed;
            }
            Tolerated++;
            (_pending, _settle, _peak) = (true, 0, speed);
            outcome = Outcome.Tolerated;
        }
        _previous = speed;
        return outcome;
    }
}
