using Xunit;

namespace SE2SubspaceDrive.Tests;

// Phase 6A census on plain data: rigid groups, passenger box classes and change detection.
public class CensusModelTests
{
    private static CensusMember Grid(string id, bool isStatic = false) => new(id, MemberKind.Grid, isStatic);
    private static CensusMember Person(string id) => new(id, MemberKind.Character, false);
    private static CensusSample Sample(CensusMember[] members, CensusLink[] links, double[]? min = null, double[]? max = null, bool toStatic = false) =>
        new(members, links, min, max, toStatic);

    [Fact]
    public void Rigid_links_join_grids_and_articulated_links_do_not()
    {
        var s = Sample([Grid("A"), Grid("B"), Grid("C"), Grid("D"), Person("P")],
            [new("A", "B", LinkKind.SharedMotion), new("B", "C", LinkKind.Hinge), new("C", "D", LinkKind.Fixed | LinkKind.Hinge)]);
        var g = s.RigidGroups();
        Assert.Equal(g["A"], g["B"]);
        Assert.Equal(g["C"], g["D"]);
        Assert.NotEqual(g["B"], g["C"]);
        Assert.False(g.ContainsKey("P"));   // characters are never part of a rigid grid group
    }

    [Fact]
    public void Link_to_an_unknown_body_is_ignored()
    {
        var g = Sample([Grid("A")], [new("A", "Z", LinkKind.SharedMotion)]).RigidGroups();
        Assert.Single(g);
    }

    [Fact]
    public void Six_dof_link_means_an_attach_is_in_progress()
    {
        Assert.False(Sample([Grid("A")], [new("A", "B", LinkKind.Hinge)]).Attaching);
        Assert.True(Sample([Grid("A")], [new("A", "B", LinkKind.SixDof)]).Attaching);
    }

    [Theory]
    [InlineData(true, true, true, "Native")]
    [InlineData(false, true, true, "HullBoxOnly")]
    [InlineData(false, false, true, "AggregateBoxOnly")]
    [InlineData(false, false, false, "Outside")]
    public void Passenger_classes(bool native, bool hull, bool aggregate, string expected) =>
        Assert.Equal(expected, CensusSample.Classify(native, hull, aggregate).ToString());

    [Fact]
    public void Contains_honours_the_margin_on_every_axis()
    {
        double[] min = [0, 0, 0], max = [10, 4, 6];
        Assert.True(CensusSample.Contains(min, max, 5, 2, 3, 0));
        Assert.False(CensusSample.Contains(min, max, 10.5, 2, 3, 0));
        Assert.True(CensusSample.Contains(min, max, 10.5, 2, 3, 1));
        Assert.False(CensusSample.Contains(min, max, 5, -1.5, 3, 1));
    }

    [Fact]
    public void Identical_samples_have_no_diff()
    {
        var a = Sample([Grid("A"), Person("P")], [new("A", "B", LinkKind.Hinge)], [0, 0, 0], [10, 5, 5]);
        var b = Sample([Grid("A"), Person("P")], [new("A", "B", LinkKind.Hinge)], [0, 0, 0], [10, 5, 5]);
        Assert.Empty(CensusSample.Diff(a, b));
    }

    [Fact]
    public void Box_drift_below_tolerance_is_noise_and_above_is_reported()
    {
        var a = Sample([Grid("A")], [], [0, 0, 0], [10, 5, 5]);
        var small = Sample([Grid("A")], [], [0, 0, 0], [10.1, 5, 5]);
        var big = Sample([Grid("A")], [], [0, 0, 0], [12, 5, 5]);
        Assert.Empty(CensusSample.Diff(a, small));
        Assert.Equal(["box drift 2.00 m"], CensusSample.Diff(a, big));
        Assert.Equal(0, CensusSample.BoxDrift(a, Sample([Grid("A")], [])));
    }

    [Fact]
    public void Diff_reports_members_links_static_and_attach_changes()
    {
        var a = Sample([Grid("A"), Grid("B"), Person("P")], [new("A", "B", LinkKind.SharedMotion)]);
        var b = Sample([Grid("A"), Grid("C", isStatic: true), Person("P")], [new("A", "C", LinkKind.SixDof)], toStatic: true);
        var d = CensusSample.Diff(a, b, max: 20);
        Assert.Contains("member+ C Grid", d);
        Assert.Contains("member- B Grid", d);
        Assert.Contains("link+ A-C SixDof", d);
        Assert.Contains("link- A-B SharedMotion", d);
        Assert.Contains("connectedToStatic False->True", d);
        Assert.Contains("attaching False->True", d);
    }

    [Fact]
    public void Diff_is_capped_with_a_remainder_note()
    {
        var a = Sample([], []);
        var b = Sample([.. Enumerable.Range(0, 12).Select(i => Grid($"G{i:D2}"))], []);
        var d = CensusSample.Diff(a, b, max: 8);
        Assert.Equal(9, d.Count);
        Assert.Equal("+4 more", d[^1]);
    }

    // Phase 6B eligibility: only one rigid, dynamic, unattached group with the pilot alone aboard travels.
    [Fact]
    public void Single_grid_with_pilot_is_eligible() =>
        Assert.Null(Sample([Grid("A"), Person("P")], []).RigidRejection("P", 0));

    [Fact]
    public void Locked_shared_motion_assembly_is_eligible() =>
        Assert.Null(Sample([Grid("A"), Grid("B"), Grid("C"), Person("P")],
            [new("A", "B", LinkKind.SharedMotion), new("B", "C", LinkKind.Fixed)]).RigidRejection("P", 0));

    [Theory]
    [InlineData("static", "static object")]
    [InlineData("toStatic", "static object")]
    [InlineData("attaching", "attaching")]
    [InlineData("hinge", "articulated ship (Hinge)")]
    [InlineData("lockedHinge", "articulated ship (Hinge)")]
    [InlineData("split", "not rigidly joined")]
    [InlineData("npc", "another character")]
    [InlineData("stray", "another character")]
    [InlineData("other", "unsupported object")]
    [InlineData("noPilot", "pilot not part")]
    [InlineData("noGrid", "no ship")]
    public void Unsupported_assemblies_are_refused(string kind, string expected)
    {
        var members = new List<CensusMember> { Grid("A", kind == "static"), Grid("B"), Person(kind == "noPilot" ? "Q" : "P") };
        var links = new List<CensusLink> { new("A", "B", kind switch
        {
            "attaching" => LinkKind.SharedMotion | LinkKind.SixDof,
            "hinge" => LinkKind.Hinge,
            "lockedHinge" => LinkKind.SharedMotion | LinkKind.Hinge,
            "split" => LinkKind.None,
            _ => LinkKind.SharedMotion,
        }) };
        if (kind == "npc") members.Add(Person("N"));
        if (kind == "other") members.Add(new("O", MemberKind.Other, false));
        if (kind == "noGrid") members.RemoveAll(m => m.Kind == MemberKind.Grid);
        var why = Sample([.. members], [.. links], toStatic: kind == "toStatic").RigidRejection("P", kind == "stray" ? 1 : 0);
        Assert.NotNull(why);
        Assert.Contains(expected, why);
    }

    // Phase 6B parking brakes: internal docking is allowed, anything external, unresolved or static is refused.
    private static string? Parking(BrakeState[] brakes) =>
        ParkingRules.Rejection(brakes, new HashSet<string> { "A", "B" });

    [Fact]
    public void Single_grid_without_a_parked_brake_is_eligible() => Assert.Null(Parking([]));

    [Fact]
    public void Brake_parked_on_another_member_is_an_internal_docking() =>
        Assert.Null(Parking([new("blk1", true, true, "B")]));

    [Fact]
    public void Brake_with_parking_control_off_or_not_parked_is_ignored() =>
        Assert.Null(Parking([new("blk1", false, true, "Z"), new("blk2", true, false, null)]));

    [Fact]
    public void Brake_parked_outside_the_ship_names_block_and_target() =>
        Assert.Equal("parking brake blk1 is attached outside the ship (to Z)", Parking([new("blk1", true, true, "Z")]));

    [Fact]
    public void Brake_with_unresolved_target_is_refused() =>
        Assert.Contains("unresolved", Parking([new("w1", true, true, null)]));

    [Fact]
    public void One_external_brake_among_internal_ones_refuses() =>
        Assert.Contains("blk2", Parking([new("blk1", true, true, "A"), new("blk2", true, true, "Z")]));
}
