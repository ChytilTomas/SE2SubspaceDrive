using System.Globalization;
using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.MechanicalBlocks;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6C: the rotors, hinges and pistons of a ship, through their native block components only. Reading uses public
/// getters (the block definition's maximum velocity by reflection); control uses the same native setters as the terminal
/// (<c>SetVelocity</c>, <c>SetLocked</c>). Server tick thread only.
/// </summary>
internal static class Mechanisms
{
    /// <summary>A live block: a <see cref="HingeComponent"/> (rotors too) or a <see cref="PistonComponent"/>.</summary>
    internal sealed record Block(MechanicalBlockComponent Component, JointKind Kind, string Id);

    /// <summary>Original control settings of one block, restored after an autotest.</summary>
    internal sealed record Settings(Block Block, bool Locked, float Velocity, double Position);

    private static readonly FieldInfo? HingeDefinition = typeof(HingeComponent).GetField("_definition", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? PistonDefinition = typeof(PistonComponent).GetField("_definition", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Connected rotor, hinge and piston blocks whose base is on one of <paramref name="grids"/>, in id order.</summary>
    public static List<Block> Discover(Session server, IEnumerable<Entity> grids)
    {
        var set = grids.ToHashSet();
        var found = new List<Block>();
        foreach (var e in server.GetEntitiesOfType<HingeComponent>())
            if (e.TryGet<HingeComponent>() is { IsConnected: true } h && set.Contains(h.RootEntity))
                found.Add(new Block(h, IsRotor(h) ? JointKind.Rotor : JointKind.Hinge, e.DEntity.ToString()));
        foreach (var e in server.GetEntitiesOfType<PistonComponent>())
            if (e.TryGet<PistonComponent>() is { IsConnected: true } p && set.Contains(p.RootEntity))
                found.Add(new Block(p, JointKind.Piston, e.DEntity.ToString()));
        return [.. found.OrderBy(b => b.Id, StringComparer.Ordinal)];
    }

    private static bool IsRotor(HingeComponent h) => HingeDefinition?.GetValue(h) is HingeDefinition d ? d.IsRotor : h.MinLimit == float.MinValue;

    private static double Limit(float v) => v <= -1e30f ? double.NegativeInfinity : v >= 1e30f ? double.PositiveInfinity : v;

    /// <summary>Current state; null when the block lost its head or left the scene.</summary>
    public static JointState? Read(Session server, Block b)
    {
        var c = b.Component;
        if (!server.IsEntityInScene(c.Entity) || !c.IsConnected || c.ConnectedEntity == null || !server.IsEntityInScene(c.ConnectedEntity))
            return null;
        var top = c.GetConnectedComponent();
        var pivot = c.WorldSpacePivotTransform;
        var local = WorldTransform.TransformInv(top.WorldSpacePivotTransform.Position, pivot);
        double[] p = [pivot.Position.X, pivot.Position.Y, pivot.Position.Z], l = [local.X, local.Y, local.Z];
        string baseId = c.RootEntity.DEntity.ToString(), topId = top.RootEntity.DEntity.ToString();
        return c switch
        {
            HingeComponent h => new JointState(b.Id, b.Kind, baseId, topId, h.Locked,
                c.Entity.Data.TryGet<HingeComponent.HingeData>(out var hd) ? hd.CurrentAngle : double.NaN,
                Limit(h.LocalMinLimit), Limit(h.LocalMaxLimit), h.Velocity,
                HingeDefinition?.GetValue(h) is HingeDefinition d ? d.VelocityMax : double.NaN, p, l),
            PistonComponent s => new JointState(b.Id, b.Kind, baseId, topId, s.Locked, s.CurrentPosition,
                s.LocalDistanceMin, s.LocalDistanceMax, s.Velocity,
                PistonDefinition?.GetValue(s) is PistonDefinition d ? d.VelocityMax : double.NaN, p, l),
            _ => null,
        };
    }

    /// <summary>Joint rate: relative angular speed of the two sides (rad/s) for rotors and hinges; NaN for pistons (from successive positions).</summary>
    public static double AngularRate(Block b)
    {
        var c = b.Component;
        if (c.Kind() == JointKind.Piston || c.ConnectedEntity == null)
            return double.NaN;
        var top = c.GetConnectedComponent().RootEntity;
        return c.RootEntity.Data.TryGet<RigidBodyData>(out var a) && top.Data.TryGet<RigidBodyData>(out var t)
            ? (t.AngularVelocity - a.AngularVelocity).Length() : double.NaN;
    }

    private static JointKind Kind(this MechanicalBlockComponent c) => c is PistonComponent ? JointKind.Piston : JointKind.Hinge;

    public static void SetVelocity(Block b, float v)
    {
        if (b.Component is HingeComponent h)
            h.SetVelocity(v);
        else if (b.Component is PistonComponent p)
            p.SetVelocity(v);
    }

    public static void SetLocked(Block b, bool locked)
    {
        if (b.Component is HingeComponent h && h.Locked != locked)
            h.SetLocked(locked);
        else if (b.Component is PistonComponent p && p.Locked != locked)
            p.SetLocked(locked);
    }

    public static float Velocity(Block b) => b.Component switch { HingeComponent h => h.Velocity, PistonComponent p => p.Velocity, _ => 0 };

    public static string Text(JointState j) => string.Create(CultureInfo.InvariantCulture,
        $"{j.Kind}:{j.Block} base={j.Base} top={j.Top} locked={j.Locked} pos={j.Position:F3} min={j.Min:F3} max={j.Max:F3} v={j.Velocity:F3} vMax={j.VelocityMax:F3} err={Articulation.Error(j):F3}");
}
