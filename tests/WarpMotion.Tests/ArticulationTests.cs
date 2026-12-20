using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 6C: articulated eligibility, kinematic tree, reach envelope, relative motion, joint invariant and the
// classification of topology changes, on plain data.
public class ArticulationTests
{
    private const string Pilot = "pilot", Anchor = "g1";

    private static CensusSample Sample(params (string A, string B, LinkKind K)[] links) =>
        new([new("g1", MemberKind.Grid, false), new("g2", MemberKind.Grid, false), new("g3", MemberKind.Grid, false), new(Pilot, MemberKind.Character, false)],
            [.. links.Select(l => new CensusLink(l.A, l.B, l.K))], null, null, false);

    private static JointState Joint(string id, JointKind kind, string b, string t, bool locked = false, double pos = 0, double min = -1, double max = 1,
        double[]? pivot = null, double[]? local = null) =>
        new(id, kind, b, t, locked, pos, min, max, 0, kind == JointKind.Piston ? 1 : 0.5, pivot ?? [0, 0, 0], local ?? [0, 0, 0]);

    [Fact]
    public void Rigid_assemblies_keep_the_6B_answer()
    {
        var rigid = Sample(("g1", "g2", LinkKind.SharedMotion), ("g2", "g3", LinkKind.SharedMotion));
        Assert.Null(Articulation.Rejection(rigid, [Joint("h", JointKind.Hinge, "g1", "g2", locked: true)], Pilot, Anchor, 0));
        var split = Sample(("g1", "g2", LinkKind.SharedMotion));
        Assert.Equal(split.RigidRejection(Pilot, 0), Articulation.Rejection(split, [], Pilot, Anchor, 0));
        Assert.Equal("another character is aboard", Articulation.Rejection(rigid, [], Pilot, Anchor, 1));
    }

    [Fact]
    public void Unlocked_hinges_and_pistons_joining_every_group_may_travel()
    {
        var s = Sample(("g1", "g2", LinkKind.Hinge), ("g2", "g3", LinkKind.Prismatic));
        JointState[] joints = [Joint("h", JointKind.Hinge, "g1", "g2"), Joint("p", JointKind.Piston, "g2", "g3")];
        Assert.Null(Articulation.Rejection(s, joints, Pilot, Anchor, 0));
        var tree = Articulation.Tree(s.RigidGroups(), joints, Anchor, out _)!;
        Assert.Equal(3, tree.Order.Count);
        Assert.Equal(0, tree.Carrier[s.RigidGroups()["g2"]]);
        Assert.Equal(1, tree.Carrier[s.RigidGroups()["g3"]]);
        Assert.Equal([0], tree.JointsOf(tree.AnchorGroup));
        Assert.Equal("another character is aboard", Articulation.Rejection(s, joints, Pilot, Anchor, 1));
    }

    [Fact]
    public void Invalid_topologies_fail_closed()
    {
        var hinge = Sample(("g1", "g2", LinkKind.Hinge), ("g2", "g3", LinkKind.SharedMotion));
        Assert.StartsWith("unsupported mechanical link (Wheel", Articulation.Rejection(Sample(("g1", "g2", LinkKind.Hinge | LinkKind.Wheel)), [Joint("h", JointKind.Hinge, "g1", "g2")], Pilot, Anchor, 0));
        Assert.StartsWith("ship is attaching", Articulation.Rejection(Sample(("g1", "g2", LinkKind.Hinge), ("g2", "g3", LinkKind.SixDof)), [Joint("h", JointKind.Hinge, "g1", "g2")], Pilot, Anchor, 0));
        Assert.Contains("0 unlocked", Articulation.Rejection(hinge, [Joint("h", JointKind.Hinge, "g1", "g2", locked: true)], Pilot, Anchor, 0));
        Assert.Contains("2 unlocked", Articulation.Rejection(hinge, [Joint("a", JointKind.Hinge, "g1", "g2"), Joint("b", JointKind.Hinge, "g2", "g1")], Pilot, Anchor, 0));
        Assert.Contains("for Piston", Articulation.Rejection(hinge, [Joint("p", JointKind.Piston, "g1", "g2")], Pilot, Anchor, 0));
        Assert.Contains("outside the ship", Articulation.Rejection(hinge, [Joint("h", JointKind.Hinge, "g1", "g2"), Joint("x", JointKind.Hinge, "g3", "far")], Pilot, Anchor, 0));
        Assert.Contains("has no native joint", Articulation.Rejection(hinge, [Joint("h", JointKind.Hinge, "g1", "g2"), Joint("x", JointKind.Hinge, "g1", "g3")], Pilot, Anchor, 0));
        // Two joints between the same two groups close a loop.
        var loop = Sample(("g1", "g2", LinkKind.Hinge), ("g1", "g3", LinkKind.Hinge), ("g2", "g3", LinkKind.Hinge));
        Assert.Contains("closed mechanical loop", Articulation.Rejection(loop,
            [Joint("a", JointKind.Hinge, "g1", "g2"), Joint("b", JointKind.Hinge, "g1", "g3"), Joint("c", JointKind.Hinge, "g2", "g3")], Pilot, Anchor, 0));
        // A group joined to nothing.
        var loose = Sample(("g1", "g2", LinkKind.Hinge));
        Assert.Equal("ship parts are not rigidly or mechanically joined", Articulation.Rejection(loose, [Joint("h", JointKind.Hinge, "g1", "g2")], Pilot, Anchor, 0));
        var stat = Sample(("g1", "g2", LinkKind.Hinge)) with { ConnectedToStatic = true };
        Assert.Equal("ship attached to a static object", Articulation.Rejection(stat, [Joint("h", JointKind.Hinge, "g1", "g2")], Pilot, Anchor, 0));
    }

    [Fact]
    public void Envelope_covers_every_joint_pose_and_piston_travel()
    {
        var s = Sample(("g1", "g2", LinkKind.Hinge), ("g2", "g3", LinkKind.Prismatic));
        JointState[] joints =
        [
            Joint("h", JointKind.Hinge, "g1", "g2", pivot: [10, 0, 0]),
            Joint("p", JointKind.Piston, "g2", "g3", pos: 1, min: 0, max: 3, pivot: [14, 0, 0]),
        ];
        var groups = s.RigidGroups();
        var tree = Articulation.Tree(groups, joints, Anchor, out _)!;
        Hull[] hulls = [new("g1", [0, 0, 0], 5), new("g2", [12, 0, 0], 1), new("g3", [16, 0, 0], 1)];
        var reach = Assert.Single(Articulation.Envelope(tree, joints, groups, hulls));
        Assert.Equal("h", reach.Joint);
        // g2: 2 + 1 = 3. g3 through the piston: 4 to its pivot + (2 + 1) + its remaining travel 2 = 9.
        Assert.Equal(9, reach.Radius, 6);
        Assert.Equal(2, joints[1].Stroke);
        Assert.Equal(0, joints[0].Stroke);
    }

    [Fact]
    public void Relative_motion_removes_the_anchor_rigid_motion()
    {
        var (v, w) = Articulation.Relative([1, 2, 0], [0, 0, 1.5], [10, 0, 0], [1, 0, 0], [0, 0, 0.5], [0, 0, 0]);
        // Anchor point velocity at r=(10,0,0): (1,0,0) + (0,0,0.5)x(10,0,0) = (1,5,0).
        Assert.Equal([0, -3, 0], v);
        Assert.Equal([0, 0, 1], w);
    }

    [Fact]
    public void Joint_invariant_is_relative_to_rest_and_bounded_by_the_block()
    {
        var h = Joint("h", JointKind.Hinge, "g1", "g2", local: [0.03, 0, 0.04]);
        Assert.Equal(0.05, Articulation.Error(h), 9);
        Assert.Null(Articulation.Check(h, 0.0, 0.2));
        Assert.Contains("joint error", Articulation.Check(h with { Local = [0.2, 0, 0] }, 0.05, 0));
        Assert.Null(Articulation.Check(h with { Local = [0.2, 0, 0] }, 0.15, 0));   // the same error at rest
        Assert.Contains("rate", Articulation.Check(h, 0, Articulation.RateLimit(h) + 0.01));
        Assert.Contains("not measurable", Articulation.Check(h, 0, double.NaN));
        var p = Joint("p", JointKind.Piston, "g1", "g2", min: 0, max: 2, local: [0.03, 0.04, 1]);
        Assert.Equal(0.05, Articulation.Error(p), 9);
        Assert.Equal(0.5, Articulation.Error(p with { Local = [0, 0, 2.5] }), 9);
        Assert.Equal(1.55, Articulation.RateLimit(p), 9);
    }

    [Fact]
    public void Topology_changes_are_told_apart()
    {
        var before = Sample(("g1", "g2", LinkKind.Hinge), ("g2", "g3", LinkKind.Prismatic));
        Assert.Equal("destruction", Articulation.Classify(before, before, 1));
        Assert.Equal("invalid topology", Articulation.Classify(before, null, 0));
        var added = before with { Members = [.. before.Members, new("g4", MemberKind.Grid, false)] };
        Assert.Equal("attachment", Articulation.Classify(before, added, 0));
        Assert.Equal("attachment", Articulation.Classify(before, before with { Links = [.. before.Links, new("g1", "g3", LinkKind.SixDof)] }, 0));
        Assert.Equal("attachment", Articulation.Classify(before, before with { ConnectedToStatic = true }, 0));
        var lost = before with { Members = [.. before.Members.Where(m => m.Id != "g3")], Links = [before.Links[0]] };
        Assert.Equal("detachment", Articulation.Classify(before, lost, 0));
        var locked = before with { Links = [new("g1", "g2", LinkKind.SharedMotion), before.Links[1]] };
        Assert.Equal("joint lock change", Articulation.Classify(before, locked, 0));
        Assert.Equal("invalid topology", Articulation.Classify(before, before, 0));
    }
}
