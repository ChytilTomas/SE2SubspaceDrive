using System.Globalization;

namespace SE2SubspaceDrive;

/// <summary>Phase 6C autotest result of one case. A missing component or measurement is never <see cref="Pass"/>.</summary>
internal enum CaseResult { Pass, Fail, Skipped, Unverified }

/// <summary>From <paramref name="At"/> s after the operation starts, the joint runs at <paramref name="Sign"/> (+1, -1 or 0) times its test speed.</summary>
internal readonly record struct MechStep(double At, double Sign);

/// <param name="Op">"sweep" (move, stop, reverse through the start, stop, return) or "extend" (pistons to near full travel and back).</param>
/// <param name="Joint">Index into the discovered joints; -1 operates every usable joint at once; -2 none (stationary).</param>
/// <param name="Native">No warp: the native mechanical-motion baseline of the same operation.</param>
/// <param name="Repeat">Times the script runs back to back (sustained cases).</param>
internal sealed record MechPlan(string Op, int Joint, bool Native = false, int Repeat = 1)
{
    public const double Delay = 1;        // s after the breach (or the case start, native) before the script starts
    public const double StopBefore = 2.5; // s of stillness before the planned exit: the post-exit window sees stopped joints
}

/// <summary>
/// Phase 6C autotest on plain data (unit-tested): test speeds, scripts that stay inside each joint's verified travel,
/// movement verification against the native baseline, and the consolidated verdict.
/// </summary>
internal static class MechanicalTest
{
    public const double HingeSpeed = 0.15;   // rad/s (8.6 deg/s), at most half the block's maximum
    public const double PistonSpeed = 0.25;  // m/s, at most half the block's maximum
    public const double HingeMargin = 0.1;   // rad kept from each end of the travel
    public const double PistonMargin = 0.2;  // m kept from each end of the travel
    public const double MinScale = 0.25;     // a script that must be slowed below this is skipped
    public const double MovedFraction = 0.5; // at least half the commanded (and the native) displacement

    /// <summary>Move, stop, reverse through the start, stop, return: zero net displacement, peak +1.5 and low -1.5 speed-seconds.</summary>
    public static readonly MechStep[] Sweep = [new(0, 1), new(1.5, 0), new(2.5, -1), new(5.5, 0), new(6, 1), new(7.5, 0)];

    /// <summary>For a joint near one end of its travel: move, stop, reverse back to the start, stop.</summary>
    public static readonly MechStep[] OneSided = [new(0, 1), new(1.5, 0), new(2.5, -1), new(4, 0)];

    public static double Duration(IReadOnlyList<MechStep> s) => s[^1].At;

    /// <summary>The commanded sign at <paramref name="t"/> s into the script (0 before and after).</summary>
    public static double Sign(IReadOnlyList<MechStep> s, double t)
    {
        double sign = 0;
        foreach (var step in s)
            if (t >= step.At)
                sign = step.Sign;
        return t < 0 ? 0 : sign;
    }

    /// <summary>Highest and lowest commanded displacement over the script, in speed-seconds.</summary>
    public static (double Peak, double Low) Excursion(IReadOnlyList<MechStep> s)
    {
        double x = 0, peak = 0, low = 0;
        for (int i = 0; i + 1 < s.Count; i++)
        {
            x += s[i].Sign * (s[i + 1].At - s[i].At);
            peak = Math.Max(peak, x);
            low = Math.Min(low, x);
        }
        return (peak, low);
    }

    /// <summary>Test speed of a joint: the fixed test speed, at most half its own maximum; 0 when it cannot move.</summary>
    public static double Speed(JointState j) =>
        j.VelocityMax > 0 && double.IsFinite(j.VelocityMax) ? Math.Min(j.Kind == JointKind.Piston ? PistonSpeed : HingeSpeed, 0.5 * j.VelocityMax) : 0;

    /// <summary>Piston extension script: out to the end of the travel less the margin, a pause, and back. Null when there is no room.</summary>
    public static MechStep[]? Extension(JointState j, double speed)
    {
        double room = j.Max - PistonMargin - j.Position;
        if (j.Kind != JointKind.Piston || !(speed > 0) || room < 0.3)
            return null;
        double t = Math.Min(room / speed, 6);
        return [new(0, 1), new(t, 0), new(t + 1, -1), new(2 * t + 1, 0)];
    }

    /// <summary>
    /// The signed speed at which <paramref name="script"/> keeps the joint inside its travel less the margin: as planned,
    /// mirrored, or slowed. 0 when it would have to run slower than <see cref="MinScale"/> of the test speed.
    /// </summary>
    public static double Fit(JointState j, IReadOnlyList<MechStep> script, double speed)
    {
        if (!(speed > 0))
            return 0;
        if (j.Kind == JointKind.Rotor && double.IsInfinity(j.Min) && double.IsInfinity(j.Max))
            return speed;   // free rotor: no travel limit
        double margin = j.Kind == JointKind.Piston ? PistonMargin : HingeMargin;
        double up = j.Max - margin - j.Position, down = j.Position - (j.Min + margin);
        if (double.IsNaN(up) || double.IsNaN(down))
            return 0;   // a side outside its travel gives negative room: no usable speed that way
        var (peak, low) = Excursion(script);
        double Allowed(double forward, double back) => Math.Min(peak > 0 ? forward / peak : double.PositiveInfinity, low < 0 ? back / -low : double.PositiveInfinity);
        double plain = Allowed(up, down), mirrored = Allowed(down, up);
        double best = Math.Max(plain, mirrored);
        double used = Math.Min(speed, best);
        if (used < MinScale * speed)
            return 0;
        return plain >= mirrored ? used : -used;
    }

    /// <summary>
    /// Movement check of one joint: the displacement at the first stop of the script (<paramref name="moved"/>) went the
    /// commanded way by at least <see cref="MovedFraction"/> of the commanded amount and of the native baseline's.
    /// <paramref name="native"/> NaN: no baseline yet (native case itself).
    /// </summary>
    public static string? Movement(string block, double moved, double commanded, double native)
    {
        if (!double.IsFinite(moved))
            return $"{block} movement not measurable";
        double need = MovedFraction * Math.Abs(commanded);
        if (double.IsFinite(native) && Math.Sign(native) == Math.Sign(commanded))
            need = Math.Max(need, MovedFraction * Math.Abs(native));
        if (Math.Sign(moved) != Math.Sign(commanded) || Math.Abs(moved) < need)
            return string.Create(CultureInfo.InvariantCulture, $"{block} moved {moved:F3}, commanded {commanded:F3}, native {native:F3}");
        return null;
    }

    /// <summary>Activation limit that ends the run <see cref="MechPlan.StopBefore"/> s after a script of this length.</summary>
    public static int Activation(double scriptSeconds) => (int)Math.Ceiling(MechPlan.Delay + scriptSeconds + MechPlan.StopBefore);

    public const double MaxExtendScript = 13;   // s: Extension caps its stroke time at 6 s each way plus the 1 s pause
    public const double IdleSeconds = 10;       // s: the native stationary baseline

    /// <summary>Script of one joint in an operation; null when the joint takes no part.</summary>
    public static MechStep[]? Script(string op, JointState j, double speed) => op switch
    {
        "sweep" or "extend" when j.Kind != JointKind.Piston || op == "sweep" => Fit(j, Sweep, speed) != 0 ? Sweep : OneSided,
        "extend" => Extension(j, speed),
        _ => null,
    };

    /// <summary>Length of a case's script, s (all repeats).</summary>
    public static double Length(MechPlan plan, IReadOnlyList<MechStep>[] scripts) =>
        plan.Op == "idle" ? IdleSeconds : scripts.Length == 0 ? 0 : scripts.Max(Duration) * plan.Repeat;

    /// <summary>
    /// Phase 6C articulated suite for the discovered joints, lower speeds first: native baselines (stationary 10 s, then each
    /// joint's own operation without warp), Warp I (stationary, each joint alone, each piston extending), Warp II
    /// (stationary, all joints at once, geometry expansion, an immediate repeat), Warp III (stationary, all at once, sustained).
    /// A case for a kind of joint the ship lacks is planned SKIPPED, never dropped.
    /// </summary>
    public static List<AutotestCase> Plan(IReadOnlyList<JointState> joints, int sustainedSeconds)
    {
        const string Max = AutotestPlan.Max;
        var live = AutotestKind.Live;
        var cases = new List<AutotestCase>();
        string Name(int i) => $"{joints[i].Kind.ToString().ToLowerInvariant()}{i + 1}";
        var usable = Enumerable.Range(0, joints.Count).Where(i => Speed(joints[i]) > 0).ToList();
        var pistons = usable.Where(i => joints[i].Kind == JointKind.Piston).ToList();
        string? none = usable.Count == 0 ? "no usable rotor, hinge or piston on this ship" : null;
        int sweep = Activation(Duration(Sweep)), extend = Activation(MaxExtendScript);
        void Missing(string name, JointKind kind)
        {
            if (!usable.Any(i => joints[i].Kind == kind))
                cases.Add(new(name, live, 0, Max, true) { Skip = $"no usable {kind.ToString().ToLowerInvariant()} on this ship" });
        }

        cases.Add(new("native-idle", live, 0, "", false) { Mech = new("idle", -2, Native: true), Skip = none });
        foreach (int i in usable)
            cases.Add(new($"native-sweep-{Name(i)}", live, 0, "", false) { Mech = new("sweep", i, Native: true) });
        foreach (int i in pistons)
            cases.Add(new($"native-extend-{Name(i)}", live, 0, "", false) { Mech = new("extend", i, Native: true) });

        cases.Add(new("warpI-stationary", live, 0, Max, true) { Mech = new("idle", -2), MaxActivationSeconds = 6, Skip = none });
        foreach (int i in usable)
            cases.Add(new($"warpI-sweep-{Name(i)}", live, 0, Max, true) { Mech = new("sweep", i), MaxActivationSeconds = sweep });
        foreach (int i in pistons)
            cases.Add(new($"warpI-extend-{Name(i)}", live, 0, Max, true) { Mech = new("extend", i), MaxActivationSeconds = extend });
        Missing("warpI-sweep-rotor", JointKind.Rotor);
        Missing("warpI-sweep-hinge", JointKind.Hinge);
        Missing("warpI-extend-piston", JointKind.Piston);

        cases.Add(new("warpII-stationary", live, 1, Max, true) { Mech = new("idle", -2), MaxActivationSeconds = 6, Skip = none });
        cases.Add(new("warpII-simultaneous", live, 1, Max, true) { Mech = new("sweep", -1), MaxActivationSeconds = sweep, Skip = usable.Count < 2 ? "fewer than two usable joints" : null });
        cases.Add(new("warpII-expand", live, 1, Max, true) { Mech = new("extend", -1), MaxActivationSeconds = extend, Skip = pistons.Count == 0 ? "no usable piston on this ship" : null });
        // Phase 6B I7 for articulated assemblies: an immediate second engagement within the repeat window.
        cases.Add(new("repeat-warpII-simultaneous", live, 1, Max, true) { Mech = new("sweep", -1), MaxActivationSeconds = sweep, Skip = none });

        cases.Add(new("warpIII-stationary", live, 2, Max, true) { Mech = new("idle", -2), MaxActivationSeconds = 6, Skip = none });
        cases.Add(new("warpIII-simultaneous", live, 2, Max, true) { Mech = new("sweep", -1), MaxActivationSeconds = sweep, Skip = none });
        int repeat = Math.Max(1, (int)((sustainedSeconds - MechPlan.Delay - MechPlan.StopBefore) / Duration(Sweep)));
        cases.Add(new("sustained-warpIII", live, 2, Max, true)
        {
            Mech = new("sweep", -1, Repeat: repeat), MaxActivationSeconds = Activation(Duration(Sweep) * repeat), Skip = none,
        });
        return cases;
    }

    /// <summary>Signed difference of two joint positions; rotor angles wrap to (-pi, pi].</summary>
    public static double Moved(JointKind kind, double from, double to)
    {
        double d = to - from;
        if (kind == JointKind.Rotor && double.IsFinite(d))
            d = Math.IEEERemainder(d, 2 * Math.PI);
        return d;
    }

    /// <summary>When to read a joint for its movement check, s into the script: inside the first stop after the first move.</summary>
    public static double MeasureAt(IReadOnlyList<MechStep> s)
    {
        for (int i = 1; i < s.Count; i++)
            if (s[i].Sign == 0 && s[i - 1].Sign != 0)
                return i + 1 < s.Count ? s[i].At + 0.9 * (s[i + 1].At - s[i].At) : s[i].At + 0.5;
        return double.NaN;
    }

    /// <summary>Commanded displacement up to <see cref="MeasureAt"/>, in speed-seconds.</summary>
    public static double CommandedAt(IReadOnlyList<MechStep> s, double t)
    {
        double x = 0;
        for (int i = 0; i < s.Count; i++)
        {
            double end = i + 1 < s.Count ? Math.Min(s[i + 1].At, t) : t;
            if (end > s[i].At)
                x += s[i].Sign * (end - s[i].At);
        }
        return x;
    }

    /// <summary>FAIL beats UNVERIFIED beats PARTIAL (something skipped) beats PASS; nothing run is UNVERIFIED.</summary>
    public static string Consolidate(IReadOnlyCollection<CaseResult> results)
    {
        if (results.Contains(CaseResult.Fail))
            return "FAIL";
        if (results.Contains(CaseResult.Unverified) || !results.Contains(CaseResult.Pass))
            return "UNVERIFIED";
        return results.Contains(CaseResult.Skipped) ? "PARTIAL" : "PASS";
    }
}
