using System.Globalization;

namespace SE2SubspaceDrive;

internal enum JointKind { Rotor, Hinge, Piston }

/// <summary>
/// One rotor, hinge or piston as its native block reports it (Phase 6C, plain data). <paramref name="Base"/> is the grid
/// that holds the block, <paramref name="Top"/> the grid on its head. <paramref name="Position"/>, <paramref name="Min"/>,
/// <paramref name="Max"/>, <paramref name="Velocity"/> and <paramref name="VelocityMax"/> are radians (rad/s) for rotors
/// and hinges, metres (m/s) for pistons. <paramref name="Pivot"/> is the base pivot in world space; <paramref name="Local"/>
/// is the head's pivot in the base pivot frame (its length is the joint error of a rotor or hinge; for a piston, x and y
/// are the lateral error and z the extension).
/// </summary>
internal sealed record JointState(string Block, JointKind Kind, string Base, string Top, bool Locked,
    double Position, double Min, double Max, double Velocity, double VelocityMax, double[] Pivot, double[] Local)
{
    /// <summary>Piston travel still possible from here in either direction, m; 0 for rotors and hinges.</summary>
    public double Stroke => Kind == JointKind.Piston ? Math.Max(Math.Max(Max - Position, Position - Min), 0) : 0;
}

/// <summary>One member hull for the reach envelope: its box centre in world space and the radius that encloses the box.</summary>
internal readonly record struct Hull(string Grid, double[] Center, double Radius);

/// <summary>A sphere in world space that a part of the assembly can reach by moving its joints (conservative).</summary>
internal readonly record struct Reach(string Joint, double[] Center, double Radius);

/// <summary>
/// The kinematic tree of an articulated assembly: rigid groups (shared-motion or fixed links) joined by unlocked rotors,
/// hinges and pistons. <see cref="Carrier"/> maps every group but the anchor's to the joint that carries it,
/// <see cref="Up"/> to the group on the other side of that joint, <see cref="Child"/> each joint to the group it carries.
/// <see cref="Order"/> lists groups from the anchor's outward.
/// </summary>
internal sealed record JointTree(int AnchorGroup, Dictionary<int, int> Carrier, Dictionary<int, int> Up,
    Dictionary<int, int> Child, List<int> Order)
{
    /// <summary>Joints whose parent side is <paramref name="group"/>.</summary>
    public IEnumerable<int> JointsOf(int group) => Carrier.Where(p => Up[p.Key] == group).Select(p => p.Value);
}

/// <summary>
/// Phase 6C on plain data (unit-tested): which articulated assemblies may travel, their kinematic tree, the reach envelope
/// used for clearance, relative motion and the joint invariants.
/// </summary>
internal static class Articulation
{
    public const LinkKind Moving = LinkKind.Hinge | LinkKind.Prismatic;
    public const double JointTolerance = 0.1;   // m: joint error growth over its rest value (the 6B member drift limit)
    public const double RateMargin = 1.5;       // joint rate up to 1.5x the block's own maximum velocity
    public const double RateFloor = 0.05;       // rad/s or m/s added to the rate limit (sensor noise of a stopped joint)

    /// <summary>
    /// Phase 6C eligibility: null when the assembly may travel. A rigid assembly gives the 6B answer unchanged. Otherwise
    /// only rotor, hinge and piston links are allowed, each explained by exactly one unlocked block between the same two
    /// grids, every rigid group reachable from the anchor's through them, without a closed loop. Fails closed.
    /// </summary>
    public static string? Rejection(CensusSample sample, IReadOnlyList<JointState> joints, string pilotId, string anchorId, int strays)
    {
        var moving = sample.Links.Aggregate(LinkKind.None, (k, l) => k | (l.Kinds & ~CensusSample.Rigid));
        if (moving == LinkKind.None || !sample.Members.Any(m => m.Kind == MemberKind.Grid) || sample.ConnectedToStatic ||
            sample.Members.Any(m => m.Static) || sample.Attaching)
            return sample.RigidRejection(pilotId, strays);
        if ((moving & ~Moving) is var other && other != LinkKind.None)
            return $"unsupported mechanical link ({other})";
        var grids = sample.Members.Where(m => m.Kind == MemberKind.Grid).Select(m => m.Id).ToHashSet();
        var open = joints.Where(j => !j.Locked).ToList();
        foreach (var j in open)
            if (!grids.Contains(j.Base) || !grids.Contains(j.Top))
                return $"invalid topology: {j.Kind} {j.Block} joins a grid outside the ship";
        foreach (var l in sample.Links.Where(l => (l.Kinds & Moving) != 0))
        {
            var matching = open.Where(j => (j.Base == l.A && j.Top == l.B) || (j.Base == l.B && j.Top == l.A)).ToList();
            if (matching.Count != 1)
                return $"invalid topology: {l.Kinds} link {l.A}-{l.B} has {matching.Count} unlocked rotor, hinge or piston blocks";
            var expected = matching[0].Kind == JointKind.Piston ? LinkKind.Prismatic : LinkKind.Hinge;
            if ((l.Kinds & Moving) != expected)
                return $"invalid topology: {l.Kinds} link {l.A}-{l.B} for {matching[0].Kind} {matching[0].Block}";
        }
        foreach (var j in open)
            if (!sample.Links.Any(l => (l.Kinds & Moving) != 0 && ((l.A == j.Base && l.B == j.Top) || (l.A == j.Top && l.B == j.Base))))
                return $"invalid topology: {j.Kind} {j.Block} has no native joint";
        var groups = sample.RigidGroups();
        if (Tree(groups, open, anchorId, out string? why) == null)
            return why;
        if (!sample.Members.Any(m => m.Id == pilotId && m.Kind == MemberKind.Character))
            return "pilot not part of the ship";
        if (strays > 0 || sample.Members.Any(m => m.Kind == MemberKind.Character && m.Id != pilotId))
            return "another character is aboard";
        if (sample.Members.Any(m => m.Kind == MemberKind.Other))
            return "unsupported object attached";
        return null;
    }

    /// <summary>Breadth-first tree of rigid groups from the anchor's, through unlocked joints. Null on a loop or an unreachable group.</summary>
    public static JointTree? Tree(IReadOnlyDictionary<string, int> groups, IReadOnlyList<JointState> joints, string anchorId, out string? why)
    {
        why = null;
        if (!groups.TryGetValue(anchorId, out int anchor))
        {
            why = "anchor grid not in the ship";
            return null;
        }
        var tree = new JointTree(anchor, new(), new(), new(), [anchor]);
        var order = tree.Order;
        var seen = new HashSet<int> { anchor };
        var used = new HashSet<int>();
        for (int k = 0; k < order.Count; k++)
        {
            int g = order[k];
            for (int i = 0; i < joints.Count; i++)
            {
                if (used.Contains(i) || joints[i].Locked || !groups.TryGetValue(joints[i].Base, out int a) || !groups.TryGetValue(joints[i].Top, out int b))
                    continue;
                if (a != g && b != g)
                    continue;
                used.Add(i);
                int other = a == g ? b : a;
                if (a == b || !seen.Add(other))
                {
                    why = $"closed mechanical loop through {joints[i].Kind} {joints[i].Block}";
                    return null;
                }
                tree.Carrier[other] = i;
                tree.Up[other] = g;
                tree.Child[i] = other;
                order.Add(other);
            }
        }
        if (groups.Values.Distinct().Count() != order.Count)
        {
            why = "ship parts are not rigidly or mechanically joined";
            return null;
        }
        return tree;
    }

    /// <summary>
    /// Conservative reach of everything a top-level joint carries: a sphere around its pivot that holds every hull of the
    /// subtree at any joint angle, plus the remaining travel of every piston on the way.
    /// </summary>
    public static List<Reach> Envelope(JointTree tree, IReadOnlyList<JointState> joints, IReadOnlyDictionary<string, int> groups, IReadOnlyList<Hull> hulls)
    {
        var result = new List<Reach>();
        foreach (int j in tree.JointsOf(tree.AnchorGroup))
            result.Add(new Reach(joints[j].Block, joints[j].Pivot, Radius(tree, joints, groups, hulls, j, joints[j].Pivot)));
        return result;
    }

    // Radius around p of the subtree carried by joint j (its own stroke included).
    private static double Radius(JointTree tree, IReadOnlyList<JointState> joints, IReadOnlyDictionary<string, int> groups,
        IReadOnlyList<Hull> hulls, int j, double[] p)
    {
        int g = tree.Child[j];
        double r = 0;
        foreach (var h in hulls.Where(h => groups.TryGetValue(h.Grid, out int hg) && hg == g))
            r = Math.Max(r, Distance(h.Center, p) + h.Radius);
        foreach (int next in tree.JointsOf(g))
            r = Math.Max(r, Distance(joints[next].Pivot, p) + Radius(tree, joints, groups, hulls, next, joints[next].Pivot));
        return r + joints[j].Stroke;
    }

    /// <summary>Velocity of a member relative to the anchor body's rigid motion (both world space, at the member's centre of mass).</summary>
    public static (double[] Linear, double[] Angular) Relative(double[] v, double[] w, double[] c, double[] vAnchor, double[] wAnchor, double[] cAnchor)
    {
        double[] r = [c[0] - cAnchor[0], c[1] - cAnchor[1], c[2] - cAnchor[2]];
        double[] t = Cross(wAnchor, r);
        return ([v[0] - vAnchor[0] - t[0], v[1] - vAnchor[1] - t[1], v[2] - vAnchor[2] - t[2]],
            [w[0] - wAnchor[0], w[1] - wAnchor[1], w[2] - wAnchor[2]]);
    }

    /// <summary>Joint error, m: the distance between the two pivots of a rotor or hinge; a piston's lateral error or its distance outside its travel.</summary>
    public static double Error(JointState j)
    {
        var l = j.Local;
        if (j.Kind != JointKind.Piston)
            return Length(l);
        double lateral = Math.Sqrt(l[0] * l[0] + l[1] * l[1]);
        double outside = Math.Max(Math.Max(j.Min - l[2], l[2] - j.Max), 0);
        return Math.Max(lateral, outside);
    }

    public static double RateLimit(JointState j) => RateMargin * Math.Abs(j.VelocityMax) + RateFloor;

    /// <summary>
    /// The joint invariant: its error grew at most <see cref="JointTolerance"/> over its value at rest before the charge,
    /// and its rate (relative angular speed of the two sides, or the piston's axial speed) stays within the block's
    /// capability. Null when it holds; a non-finite reading never passes.
    /// </summary>
    public static string? Check(JointState now, double restError, double rate)
    {
        double error = Error(now);
        if (!double.IsFinite(error) || !double.IsFinite(rate) || !double.IsFinite(restError))
            return $"{now.Kind} {now.Block} not measurable";
        if (error > restError + JointTolerance)
            return Inv($"{now.Kind} {now.Block} joint error {error:F3} m (rest {restError:F3})");
        if (rate > RateLimit(now))
            return Inv($"{now.Kind} {now.Block} rate {rate:F3} above {RateLimit(now):F3}");
        return null;
    }

    /// <summary>
    /// What changed the assembly, for the finish reason: destruction (a member grid gone or closing), attachment (a new
    /// member, a static or engaging link), detachment (a member lost), a joint locked or unlocked (a link turned rigid or
    /// moving), otherwise invalid topology. Fails closed: no census now is invalid topology.
    /// </summary>
    public static string Classify(CensusSample before, CensusSample? after, int gone)
    {
        if (gone > 0)
            return "destruction";
        if (after == null)
            return "invalid topology";
        var was = before.Members.Select(m => m.Id).ToHashSet();
        var now = after.Members.Select(m => m.Id).ToHashSet();
        if (now.Except(was).Any() || (after.Attaching && !before.Attaching) || (after.ConnectedToStatic && !before.ConnectedToStatic))
            return "attachment";
        if (was.Except(now).Any())
            return "detachment";
        var links = before.Links.ToDictionary(l => (l.A, l.B), l => l.Kinds);
        foreach (var l in after.Links)
            if (links.TryGetValue((l.A, l.B), out var k) && k != l.Kinds &&
                ((k & Moving) != 0) != ((l.Kinds & Moving) != 0) && ((k | l.Kinds) & ~(Moving | CensusSample.Rigid)) == 0)
                return "joint lock change";
        return "invalid topology";
    }

    public static double Distance(double[] a, double[] b) => Length([a[0] - b[0], a[1] - b[1], a[2] - b[2]]);
    public static double Length(double[] v) => Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);

    public static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
