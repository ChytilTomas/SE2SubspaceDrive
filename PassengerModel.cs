namespace SE2SubspaceDrive;

/// <summary>
/// Phase 6D-0: passenger membership and the C1-C9 measures, on plain data (unit-tested). Diagnostic only: in 6D-0 the
/// game logs these answers and nothing acts on them. A hull box alone never makes a passenger: membership needs a
/// native signal (seat, support contact, or the relative-dampening target together with recent support).
/// </summary>
internal enum PassengerClass
{
    Seated,        // P1: SeatableComponent.CurrentSeat is a seat on a member grid
    Supported,     // P2: every native support contact is a member grid
    Corroborated,  // P3: unsupported, inside a member hull box since the charge, with a native signal tying it to the ship
    Ambiguous,     // aboard by geometry only, mixed support, or mid seat transition: would refuse the engagement
    Unrelated,     // nothing ties it to the ship: never carried, never refuses
    Dead,          // not carried (collider off, motion stopped, backpack dropped): like loose objects
}

/// <param name="Alive">CharacterLifeComponent.IsAlive.</param>
/// <param name="SeatedOnMember">CurrentSeat is a seat whose grid is a member.</param>
/// <param name="SeatedElsewhere">CurrentSeat is a seat on a non-member grid.</param>
/// <param name="UnseatPending">UnseatingComputationData present: StartUnseating ran, OnUnseating has not placed it yet.</param>
/// <param name="SupportedByMember">A CharacterSupportData contact entity is a member grid.</param>
/// <param name="SupportedByOther">A contact entity that is not a member (another grid, a voxel, a floating object).</param>
/// <param name="DampenerOnMember">RelativeDampeningData.Target is a member grid (set natively when leaving a member seat).</param>
/// <param name="RecentMemberSupport">Supported by a member within <see cref="Passengers.RecentSupportSeconds"/>, inside a hull box since.</param>
/// <param name="InsideAtCharge">Inside a member hull box (<see cref="Passengers.HullMargin"/>) at the charge start.</param>
/// <param name="InsideNow">Inside a member hull box now.</param>
internal readonly record struct PassengerEvidence(bool Alive, bool SeatedOnMember, bool SeatedElsewhere, bool UnseatPending,
    bool SupportedByMember, bool SupportedByOther, bool DampenerOnMember, bool RecentMemberSupport, bool InsideAtCharge, bool InsideNow);

/// <summary>Rigid pose: position and unit quaternion (x, y, z, w), doubles.</summary>
internal readonly record struct RigidPose(double X, double Y, double Z, double Qx, double Qy, double Qz, double Qw)
{
    public static readonly RigidPose Identity = new(0, 0, 0, 0, 0, 0, 1);

    public (double X, double Y, double Z) Rotate(double x, double y, double z)
    {
        // v' = v + 2w(q x v) + 2 q x (q x v)
        double tx = 2 * (Qy * z - Qz * y), ty = 2 * (Qz * x - Qx * z), tz = 2 * (Qx * y - Qy * x);
        return (x + Qw * tx + (Qy * tz - Qz * ty), y + Qw * ty + (Qz * tx - Qx * tz), z + Qw * tz + (Qx * ty - Qy * tx));
    }

    public RigidPose Inverse()
    {
        var c = new RigidPose(0, 0, 0, -Qx, -Qy, -Qz, Qw);
        var (x, y, z) = c.Rotate(-X, -Y, -Z);
        return c with { X = x, Y = y, Z = z };
    }

    /// <summary>this * b: b first, then this (b expressed in this pose's frame).</summary>
    public RigidPose Compose(RigidPose b)
    {
        var (x, y, z) = Rotate(b.X, b.Y, b.Z);
        return new(X + x, Y + y, Z + z,
            Qw * b.Qx + Qx * b.Qw + Qy * b.Qz - Qz * b.Qy,
            Qw * b.Qy - Qx * b.Qz + Qy * b.Qw + Qz * b.Qx,
            Qw * b.Qz + Qx * b.Qy - Qy * b.Qx + Qz * b.Qw,
            Qw * b.Qw - Qx * b.Qx - Qy * b.Qy - Qz * b.Qz);
    }

    /// <summary>This pose in the frame of <paramref name="anchor"/>.</summary>
    public RigidPose In(RigidPose anchor) => anchor.Inverse().Compose(this);

    public static double Distance(RigidPose a, RigidPose b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>
    /// Rotation angle between the two orientations, rad. From the relative rotation's vector part (atan2): acos of the dot
    /// product turns float32 quaternion rounding (1e-7) into about 1e-3 rad, which failed C2 live on exact carries.
    /// </summary>
    public static double Angle(RigidPose a, RigidPose b)
    {
        // r = conj(a) * b
        double w = a.Qw * b.Qw + a.Qx * b.Qx + a.Qy * b.Qy + a.Qz * b.Qz;
        double x = a.Qw * b.Qx - a.Qx * b.Qw - a.Qy * b.Qz + a.Qz * b.Qy;
        double y = a.Qw * b.Qy + a.Qx * b.Qz - a.Qy * b.Qw - a.Qz * b.Qx;
        double z = a.Qw * b.Qz - a.Qx * b.Qy + a.Qy * b.Qx - a.Qz * b.Qw;
        return 2 * Math.Atan2(Math.Sqrt(x * x + y * y + z * z), Math.Abs(w));
    }
}

internal static class Passengers
{
    public const double HullMargin = 1;             // m, the hull box margin Strays already uses
    public const double BoundaryMargin = 5;         // m, C5 (provisional): outside every hull box by more ends the transit
    public const double CarryTolerance = 0.001;     // m, C2: anchor-frame position change across one carry write
    public const double CarryAngleTolerance = 1e-4; // rad, C2: anchor-frame orientation change across one carry write
    public const double StrandStep = 10;            // m, C4: anchor-frame displacement in one tick that means left behind
    public const int SeatPauseTicks = 3;            // C8: relocation held while an unseat is pending, at most this many ticks
    public const double RecentSupportSeconds = 2;   // P3: a jump or a step off the deck stays corroborated this long
    public const double PinStep = 0.05;             // m, 6.5-7: a still pilot's per-tick native change up to this is physics rounding, not movement
    public const double PinSpeed = 0.25;            // m/s, 6.5-7 r5: a supported idle pilot slower than this is still (live: the native controller
                                                    // keeps 0.04-0.06 m/s on an idle pilot during transit, so 0.05 let it slide)
    public const double RestSpeed = 0.5;            // m/s, C10: below this (no input, supported) the pilot is standing still
    public const double RestDriftTolerance = 0.1;   // m, C10: a standing pilot's anchor-frame displacement over one standing stretch

    /// <summary>6.5-7: whether a still pilot's carried position is its kept anchor-frame position (the native change is rounding).</summary>
    public static bool Pins(bool still, double nativeChange) => still && nativeChange <= PinStep;

    /// <summary>C10: a standing pilot slid relative to the ship.</summary>
    public static bool Drifted(double restDrift) => !(restDrift <= RestDriftTolerance);

    public static PassengerClass Classify(PassengerEvidence e)
    {
        if (!e.Alive)
            return PassengerClass.Dead;
        if (e.SeatedOnMember)
            return e.UnseatPending ? PassengerClass.Ambiguous : PassengerClass.Seated;
        if (e.SeatedElsewhere)
            return PassengerClass.Unrelated;
        if (e.UnseatPending)
            return PassengerClass.Ambiguous;
        if (e.SupportedByMember)
            return e.SupportedByOther ? PassengerClass.Ambiguous : PassengerClass.Supported;
        if (e.SupportedByOther)
            return e.InsideNow ? PassengerClass.Ambiguous : PassengerClass.Unrelated;
        if (e.InsideNow && e.InsideAtCharge && (e.RecentMemberSupport || e.DampenerOnMember))
            return PassengerClass.Corroborated;
        return e.InsideNow ? PassengerClass.Ambiguous : PassengerClass.Unrelated;
    }

    /// <summary>C1: carried by the transit (seated ones ride their seat natively and are never written).</summary>
    public static bool IsMember(PassengerClass c) => c is PassengerClass.Seated or PassengerClass.Supported or PassengerClass.Corroborated;

    /// <summary>C1: would refuse the engagement.</summary>
    public static bool Refuses(PassengerClass c) => c == PassengerClass.Ambiguous;

    /// <summary>
    /// C2: change of the character's anchor-frame pose across one carry write (anchor and character read immediately
    /// before and after the write, same continuation). Legitimate movement happens in the native step, never between
    /// the two reads, so it is not part of this number.
    /// </summary>
    public static (double Position, double Angle) CarryError(RigidPose anchorBefore, RigidPose before, RigidPose anchorAfter, RigidPose after)
    {
        RigidPose a = before.In(anchorBefore), b = after.In(anchorAfter);
        return (RigidPose.Distance(a, b), RigidPose.Angle(a, b));
    }

    /// <summary>The carry map M = anchorTarget * anchorLive^-1 applied to a character pose (the 6D-1 write).</summary>
    public static RigidPose Carry(RigidPose anchorLive, RigidPose anchorTarget, RigidPose character) =>
        anchorTarget.Compose(anchorLive.Inverse()).Compose(character);

    /// <summary>
    /// Legitimate movement over one tick: the anchor-frame displacement between two end-of-tick samples. With exact
    /// carry this is what the character did relative to the ship; a missed carry shows up as the ship's own step.
    /// </summary>
    public static double Movement(RigidPose anchorPrev, RigidPose prev, RigidPose anchorNow, RigidPose now) =>
        RigidPose.Distance(prev.In(anchorPrev), now.In(anchorNow));

    /// <summary>C4: one tick's anchor-frame displacement that can only be a missed or duplicated carry.</summary>
    public static bool Stranded(double movement) => !(movement <= StrandStep);

    /// <summary>C5: distance outside the nearest box (0 inside), boxes in the anchor frame; point in the anchor frame.</summary>
    public static double OutsideBy(IEnumerable<(double[] Min, double[] Max)> boxes, double x, double y, double z)
    {
        double best = double.PositiveInfinity;
        foreach (var (min, max) in boxes)
        {
            double dx = Math.Max(0, Math.Max(min[0] - x, x - max[0]));
            double dy = Math.Max(0, Math.Max(min[1] - y, y - max[1]));
            double dz = Math.Max(0, Math.Max(min[2] - z, z - max[2]));
            best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy + dz * dz));
        }
        return best;
    }

    /// <summary>C5: a passenger this far outside every hull box has left the ship.</summary>
    public static bool Left(double outsideBy) => !(outsideBy <= BoundaryMargin);
}

internal enum SeatStep { Relocate, Hold, StopShort }

/// <summary>
/// C8: a pending unseat stored the seat's pose; moving the ship before the native placement would put the character
/// one tick of travel behind. Relocation holds (the ship stays where the stored pose is valid) for at most
/// <see cref="Passengers.SeatPauseTicks"/> ticks; longer, the transit ends stop-short where it stands, so the native
/// placement is still correct.
/// </summary>
internal static class SeatPause
{
    public static SeatStep Decide(int pendingTicks) => pendingTicks <= 0 ? SeatStep.Relocate
        : pendingTicks <= Passengers.SeatPauseTicks ? SeatStep.Hold : SeatStep.StopShort;
}

/// <summary>
/// 6D single-grid phase choice: a multi-grid assembly always relocates at the shared-motion slot. A single grid keeps
/// the FastTravel Teleport phase until a passenger is free, then latches the late slot until the transit ends (no
/// switching back). The phase is chosen when the next tick's continuation is armed, and the transaction token still
/// allows one run per tick, so a switch can neither duplicate nor skip a relocation.
/// </summary>
internal sealed class PhaseLatch
{
    public bool Late { get; private set; }

    /// <summary>True: arm the shared-motion slot; false: the Teleport phase.</summary>
    public bool Choose(bool shared, bool freePassenger) => shared || (Late |= freePassenger);

    public void Reset() => Late = false;
}

/// <summary>6D-1: what the postfix does about the free pilot this tick.</summary>
internal enum FreeAction { Continue, StopShort, Exit, Violation }

/// <summary>
/// 6D-1: the free pilot's checks after a tick, in order: C6 liveness, seated on a non-member, C1 mixed support (a
/// non-member also supports it: ambiguous), C4 stranding, then C5 boundary. Membership itself was fixed at the commit
/// (the pilot was seated in a member cockpit); geometry alone never adds or keeps a passenger.
/// </summary>
internal static class FreePilotCheck
{
    // NPC by owner or by AI marker (only NPC characters carry one). Everyone else, unknown characters included, blocks transit.
    public static bool BlocksC7(bool npc, bool scripted) => !(npc || scripted);

    public static (FreeAction Action, string? Reason) After(bool alive, bool seatedElsewhere, bool parented, bool supportedByOther,
        double movement, double outsideBy)
    {
        if (!alive)
            return (FreeAction.Exit, "passenger not alive or gone (C6)");
        if (seatedElsewhere)
            return (FreeAction.Exit, "pilot seated outside the ship (C1)");
        if (parented)
            return (FreeAction.Exit, "free pilot has a native parent (C1)");
        if (supportedByOther)
            return (FreeAction.Exit, "free pilot supported by a non-member (C1 ambiguous)");
        if (Passengers.Stranded(movement))
            return (FreeAction.Violation, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"passenger stranded ({movement:F1} m in one tick, C4)"));
        if (Passengers.Left(outsideBy))
            return (FreeAction.StopShort, "passenger left the ship (C5)");
        return (FreeAction.Continue, null);
    }

    /// <summary>
    /// 6D-1, in the relocation continuation before any write. C6 and C7 exit without relocating; C8 holds while a native
    /// unseat is pending, in the tick the pilot left the seat (<paramref name="justUnseated"/>: live, the native seat exit
    /// restores the character's pose after slot 439 that tick, so a carry then was lost and the pilot left one ship step
    /// behind), or, in the Teleport phase, while the pilot is unseated at all (free passengers are written only at the
    /// slot); at most <see cref="Passengers.SeatPauseTicks"/> ticks in a row, then stops short.
    /// </summary>
    public static (SeatStep Step, string? Reason) Before(bool alive, bool present, int otherCharacters, bool pending, bool free,
        bool slot, int heldBefore, bool justUnseated = false)
    {
        if (!alive || !present)
            return (SeatStep.StopShort, "passenger not alive or gone (C6)");
        if (otherCharacters > 0)
            return (SeatStep.StopShort, "foreign character in the world (C7)");
        bool hold = pending || (free && (!slot || justUnseated));
        return !hold ? (SeatStep.Relocate, null)
            : SeatPause.Decide(heldBefore + 1) == SeatStep.Hold ? (SeatStep.Hold, null)
            : (SeatStep.StopShort, "seat transition exceeded 3 ticks (C8)");
    }
}

/// <summary>6D-1: one transit's free-pilot record (diagnostics, autotest judgement).</summary>
internal sealed class FreePilotStats
{
    public int Unseats, Reseats, Carried, Holds, MaxHeldRun, DoubleWrites, Pinned;
    public double MaxCarryError, MaxCarryAngle, MaxVelocityError, MaxMove, MaxOutside, MaxPinCorrection, MaxRestDrift;
    public bool Latched, SeatedAtEnd, Unsupported;
    public string? Failure;

    public string Text => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"unseats={Unseats} reseats={Reseats} carried={Carried} holds={Holds} maxHeldRun={MaxHeldRun} doubleWrites={DoubleWrites} " +
        $"maxCarryError={MaxCarryError:F5} maxCarryAngle={MaxCarryAngle:F6} maxVelocityError={MaxVelocityError:F6} maxMove={MaxMove:F3} " +
        $"maxOutside={MaxOutside:F2} pinned={Pinned} maxPinCorrection={MaxPinCorrection:F4} maxRestDrift={MaxRestDrift:F3} latched={Latched} seatedAtEnd={SeatedAtEnd} unsupported={Unsupported} failure={Failure ?? "none"}");
}

/// <summary>6D-2/3 movement kinds a script asks for (and a trace can show).</summary>
[Flags]
internal enum MoveKinds { None = 0, Walk = 1, Jump = 2, Jetpack = 4 }

/// <summary>
/// 6D-2/3: one server tick of the standing pilot, read natively. Position in the cockpit's frame (rigid with its grid),
/// so a native rest run and a carried transit run give the same numbers when the carry preserves native movement.
/// </summary>
internal readonly record struct MoveSample(double X, double Y, double Z, bool Ground, bool Jumping, bool Falling, bool Floating,
    bool Jetpack, bool Supported, double Gravity);

/// <summary>6D-2/3: what the pilot did during a movement script (read-only measurement; rest and transit alike).</summary>
internal sealed class MoveTrace
{
    public const double GravityStep = 0.5;   // m/s^2 change in one tick that counts as a gravity discontinuity (H4 flicker)
    public int Ticks, Jumps, AirTicks, FloatTicks, JetpackTicks, GroundTicks, UnsupportedGroundTicks, GravityChanges;
    public double Path, GroundPath, MinG = double.PositiveInfinity, MaxG, SumG;
    private MoveSample? _last;

    public void Add(MoveSample s)
    {
        Ticks++;
        if (_last is { } l)
        {
            double step = Math.Sqrt((s.X - l.X) * (s.X - l.X) + (s.Y - l.Y) * (s.Y - l.Y) + (s.Z - l.Z) * (s.Z - l.Z));
            Path += step;
            if (s.Ground && l.Ground && !s.Jetpack) GroundPath += step;   // walking: on the ground, jetpack off (thrust flight is not a walk)
            if (s.Jumping && !l.Jumping) Jumps++;
            if (Math.Abs(s.Gravity - l.Gravity) > GravityStep) GravityChanges++;
        }
        else if (s.Jumping)
            Jumps++;
        if (s.Jumping || s.Falling) AirTicks++;
        if (s.Floating) FloatTicks++;
        if (s.Jetpack) JetpackTicks++;
        if (s.Ground) { GroundTicks++; if (!s.Supported) UnsupportedGroundTicks++; }
        MinG = Math.Min(MinG, s.Gravity);
        MaxG = Math.Max(MaxG, s.Gravity);
        SumG += s.Gravity;
        _last = s;
    }

    public double MeanG => Ticks > 0 ? SumG / Ticks : double.NaN;

    /// <summary>The kinds this trace shows: a walk moved the pilot, a jump started, the jetpack was on.</summary>
    public MoveKinds Seen => (GroundPath >= MoveJudge.MinPath ? MoveKinds.Walk : 0) | (Jumps > 0 ? MoveKinds.Jump : 0) | (JetpackTicks > 0 ? MoveKinds.Jetpack : 0);

    public string Text => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"ticks={Ticks} path={Path:F3} walk={GroundPath:F3} jumps={Jumps} air={AirTicks} float={FloatTicks} jetpack={JetpackTicks} ground={GroundTicks} " +
        $"unsupportedGround={UnsupportedGroundTicks} g={(Ticks > 0 ? MinG : 0):F2}..{MaxG:F2} gMean={(Ticks > 0 ? MeanG : 0):F2} gChanges={GravityChanges} seen={Seen}");
}

/// <summary>
/// 6D-2/3 judgement of a movement script: native evidence first (UNVERIFIED without it, never PASS), then the transit
/// run against the same script at rest (the native baseline): the carry must leave native movement, support and gravity
/// as they are at rest. These are test criteria only; no transit threshold or invariant changes.
/// </summary>
internal static class MoveJudge
{
    public const double MinPath = 0.3;        // m in the cockpit frame: the walk input reached the character
    public const double MinRatio = 2.0 / 3;   // transit against rest, path and air time
    public const double MaxRatio = 1.5;
    public const int TickSlack = 10;          // ticks: small counts compare absolutely
    public const double GravitySlack = 0.1;   // m/s^2 (+5 % of the rest value)

    /// <summary>Null when every kind of movement the script asked for was seen; otherwise why not (UNVERIFIED, never PASS).</summary>
    public static string? Evidence(MoveKinds asked, MoveTrace t, long inputFrames)
    {
        if (inputFrames == 0)
            return "character input path unavailable (no local character input handler)";
        if (t.Ticks == 0)
            return "pilot never stood during the script";
        var missing = asked & ~t.Seen;
        return missing != MoveKinds.None ? $"scripted movement not observed: {missing} (asked {asked}, saw {t.Seen})" : null;
    }

    /// <summary>Null when the transit run matches the native rest run; otherwise the failure.</summary>
    public static string? Compare(MoveTrace transit, MoveTrace rest)
    {
        string F(FormattableString f) => f.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var missing = rest.Seen & ~transit.Seen;
        if (missing != MoveKinds.None)
            return $"movement seen at rest but not in transit: {missing}";
        if (rest.Seen.HasFlag(MoveKinds.Walk) && !Within(transit.GroundPath, rest.GroundPath))
            return F($"walk {transit.GroundPath:F2} m in transit against {rest.GroundPath:F2} m at rest");
        if (rest.Seen.HasFlag(MoveKinds.Jump) && transit.Jumps != rest.Jumps)
            return $"{transit.Jumps} jumps in transit against {rest.Jumps} at rest";
        if (!Close(transit.AirTicks, rest.AirTicks))
            return $"airborne {transit.AirTicks} ticks in transit against {rest.AirTicks} at rest";
        if (!Close(transit.JetpackTicks, rest.JetpackTicks))
            return $"jetpack on {transit.JetpackTicks} ticks in transit against {rest.JetpackTicks} at rest";
        if (transit.UnsupportedGroundTicks > rest.UnsupportedGroundTicks + TickSlack)
            return $"support lost on the ground {transit.UnsupportedGroundTicks} ticks in transit against {rest.UnsupportedGroundTicks} at rest";
        if (transit.GravityChanges > rest.GravityChanges)
            return $"gravity discontinuities: {transit.GravityChanges} in transit against {rest.GravityChanges} at rest (H4)";
        if (Math.Abs(transit.MeanG - rest.MeanG) > GravitySlack + 0.05 * rest.MeanG)
            return F($"mean gravity {transit.MeanG:F2} m/s2 in transit against {rest.MeanG:F2} at rest");
        return null;
    }

    private static bool Within(double transit, double rest) => transit >= rest * MinRatio && transit <= rest * MaxRatio;

    private static bool Close(int transit, int rest) => Math.Abs(transit - rest) <= TickSlack || Within(transit, rest);
}
