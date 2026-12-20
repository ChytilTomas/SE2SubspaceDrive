using System.Globalization;

namespace SE2SubspaceDrive;

[Flags]
internal enum LinkKind
{
    None = 0, SharedMotion = 1, Fixed = 2, Hinge = 4, Prismatic = 8, Wheel = 16, SixDof = 32, BallSocket = 64,
}

internal enum MemberKind { Grid, Character, Seat, Other }

/// <summary>How a character that is not in the native connected set relates to the assembly box.</summary>
internal enum NearbyClass
{
    /// <summary>Found by the native search (seated, supported or constrained).</summary>
    Native,
    /// <summary>Inside a member's own oriented hull box, though not connected natively.</summary>
    HullBoxOnly,
    /// <summary>Only inside the axis-aligned aggregate box: the false-positive case of a box rule.</summary>
    AggregateBoxOnly,
    Outside,
}

internal sealed record CensusMember(string Id, MemberKind Kind, bool Static);

/// <summary>One body pair joined by one or more constraint kinds. Ids are ordered so a pair appears once.</summary>
internal sealed record CensusLink(string A, string B, LinkKind Kinds);

/// <summary>Phase 6A census on plain data (unit-tested offline). Boxes are in the anchor grid's frame.</summary>
internal sealed record CensusSample(
    IReadOnlyList<CensusMember> Members, IReadOnlyList<CensusLink> Links,
    double[]? BoxMin, double[]? BoxMax, bool ConnectedToStatic)
{
    public const double BoxTolerance = 0.25;     // m: smaller drift is sensor noise, not a geometry change

    /// <summary>Kinds that make bodies move as one: they must be relocated by the same transform together.</summary>
    public const LinkKind Rigid = LinkKind.SharedMotion | LinkKind.Fixed;

    public bool Attaching => Links.Any(l => (l.Kinds & LinkKind.SixDof) != 0);

    /// <summary>Group index per grid id: grids joined through <see cref="Rigid"/> links share an index.</summary>
    public Dictionary<string, int> RigidGroups()
    {
        var parent = new Dictionary<string, string>();
        string Find(string x)
        {
            while (parent[x] != x)
                x = parent[x] = parent[parent[x]];
            return x;
        }
        foreach (var m in Members.Where(m => m.Kind == MemberKind.Grid))
            parent[m.Id] = m.Id;
        foreach (var l in Links.Where(l => (l.Kinds & Rigid) != 0 && parent.ContainsKey(l.A) && parent.ContainsKey(l.B)))
            parent[Find(l.A)] = Find(l.B);
        var index = new Dictionary<string, int>();
        var result = new Dictionary<string, int>();
        foreach (var id in parent.Keys)
        {
            string root = Find(id);
            if (!index.TryGetValue(root, out int g))
                index[root] = g = index.Count;
            result[id] = g;
        }
        return result;
    }

    /// <summary>
    /// Phase 6B eligibility: null when the assembly may travel as one rigid body. Fails closed: static, attaching or
    /// articulated links, more than one rigid group, unknown members and any character other than the pilot refuse.
    /// <paramref name="strayCharacters"/>: characters outside the native set but inside a member hull box (NPCs included).
    /// </summary>
    public string? RigidRejection(string pilotId, int strayCharacters)
    {
        if (!Members.Any(m => m.Kind == MemberKind.Grid))
            return "no ship found";
        if (ConnectedToStatic || Members.Any(m => m.Static))
            return "ship attached to a static object";
        if (Attaching)
            return "ship is attaching (connector or merge block engaging)";
        var moving = Links.Aggregate(LinkKind.None, (k, l) => k | (l.Kinds & ~Rigid));
        if (moving != LinkKind.None)
            return $"articulated ship ({moving}): lock its moving parts";
        if (RigidGroups().Values.Distinct().Count() != 1)
            return "ship parts are not rigidly joined";
        if (!Members.Any(m => m.Id == pilotId && m.Kind == MemberKind.Character))
            return "pilot not part of the ship";
        if (strayCharacters > 0 || Members.Any(m => m.Kind == MemberKind.Character && m.Id != pilotId))
            return "another character is aboard";
        if (Members.Any(m => m.Kind == MemberKind.Other))
            return "unsupported object attached";
        return null;
    }

    public static NearbyClass Classify(bool native, bool inHullBox, bool inAggregateBox) =>
        native ? NearbyClass.Native
        : inHullBox ? NearbyClass.HullBoxOnly
        : inAggregateBox ? NearbyClass.AggregateBoxOnly
        : NearbyClass.Outside;

    public static bool Contains(double[] min, double[] max, double x, double y, double z, double margin) =>
        x >= min[0] - margin && x <= max[0] + margin &&
        y >= min[1] - margin && y <= max[1] + margin &&
        z >= min[2] - margin && z <= max[2] + margin;

    /// <summary>Largest change of any box face, m. 0 when either sample has no box.</summary>
    public static double BoxDrift(CensusSample a, CensusSample b)
    {
        if (a.BoxMin == null || b.BoxMin == null || a.BoxMax == null || b.BoxMax == null)
            return 0;
        double d = 0;
        for (int i = 0; i < 3; i++)
            d = Math.Max(d, Math.Max(Math.Abs(a.BoxMin[i] - b.BoxMin[i]), Math.Abs(a.BoxMax[i] - b.BoxMax[i])));
        return d;
    }

    /// <summary>Human-readable differences, at most <paramref name="max"/>. Empty when nothing material changed.</summary>
    public static List<string> Diff(CensusSample a, CensusSample b, int max = 8)
    {
        var changes = new List<string>();
        var before = a.Members.ToDictionary(m => m.Id);
        var after = b.Members.ToDictionary(m => m.Id);
        foreach (var id in after.Keys.Where(id => !before.ContainsKey(id)).OrderBy(id => id, StringComparer.Ordinal))
            changes.Add($"member+ {id} {after[id].Kind}");
        foreach (var id in before.Keys.Where(id => !after.ContainsKey(id)).OrderBy(id => id, StringComparer.Ordinal))
            changes.Add($"member- {id} {before[id].Kind}");
        foreach (var id in after.Keys.Where(id => before.TryGetValue(id, out var m) && m.Static != after[id].Static))
            changes.Add($"static {id} {before[id].Static}->{after[id].Static}");
        var linksBefore = a.Links.ToDictionary(l => (l.A, l.B), l => l.Kinds);
        var linksAfter = b.Links.ToDictionary(l => (l.A, l.B), l => l.Kinds);
        foreach (var (key, kinds) in linksAfter.Where(p => !linksBefore.TryGetValue(p.Key, out var k) || k != p.Value))
            changes.Add($"link+ {key.A}-{key.B} {kinds}");
        foreach (var (key, kinds) in linksBefore.Where(p => !linksAfter.ContainsKey(p.Key)))
            changes.Add($"link- {key.A}-{key.B} {kinds}");
        if (a.ConnectedToStatic != b.ConnectedToStatic)
            changes.Add($"connectedToStatic {a.ConnectedToStatic}->{b.ConnectedToStatic}");
        if (a.Attaching != b.Attaching)
            changes.Add($"attaching {a.Attaching}->{b.Attaching}");
        double drift = BoxDrift(a, b);
        if (drift > BoxTolerance)
            changes.Add(string.Create(CultureInfo.InvariantCulture, $"box drift {drift:F2} m"));
        return changes.Count > max ? [.. changes.Take(max), $"+{changes.Count - max} more"] : changes;
    }
}

/// <summary>One parking brake block on a member grid, as the native grid reports it.</summary>
internal sealed record BrakeState(string Block, bool Enabled, bool Parked, string? Target);

internal static class ParkingRules
{
    /// <summary>
    /// Phase 6B: a parked brake is fine only when it is parked on another member of the travelling assembly (an internal
    /// docking). An unresolved target (a wheel brake, a lost constraint) or any other target (static or not) refuses.
    /// Brakes with parking control off do not count, as in the native grid state.
    /// </summary>
    public static string? Rejection(IEnumerable<BrakeState> brakes, IReadOnlySet<string> members)
    {
        foreach (var b in brakes.Where(b => b.Enabled && b.Parked))
        {
            if (b.Target == null)
                return $"parking brake {b.Block} is engaged with an unresolved target";
            if (!members.Contains(b.Target))
                return $"parking brake {b.Block} is attached outside the ship (to {b.Target})";
        }
        return null;
    }
}
