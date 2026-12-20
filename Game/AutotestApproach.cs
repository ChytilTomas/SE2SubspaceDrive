using Keen.Game2.Simulation.GameSystems.Movement;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.Game2.Simulation.Utils;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Accessors;
using SE2Core;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// 6.5-8 engagement regressions: the pilot's ship in native flight before the warp key (read only). Forward speed along the
/// cockpit heading, the native speed limit, and whether the space ahead is clear for the approach: the approach is native
/// flight driven by the cockpit's own thrust key, so it never flies into anything the near-field sweep can see.
/// </summary>
internal static class AutotestApproach
{
    public readonly record struct Flight(double Forward, double Lateral, double Limit, Vector3D Position, Vector3D Direction, ShipAssembly Ship);

    public static Flight? Read(Session server, Entity cockpit)
    {
        if (Hooks.ControlledAssembly(server, out _) is not { } ship || !server.IsEntityInScene(cockpit) ||
            !ship.Anchor.Data.TryGet<RigidBodyData>(out var body))
            return null;
        var pose = cockpit.Data.GetWorldTransform();
        var direction = ((Vector3D)pose.Orientation.GetForward()).GetNormalized();
        var velocity = (Vector3D)body.LinearVelocity;
        double forward = Vector3D.Dot(velocity, direction);
        double limit = server.TryGet<IVelocityLimitProvider>()?.LinearVelocityLimit ?? double.NaN;
        return new Flight(forward, (velocity - direction * forward).Length(), limit, ship.Anchor.Data.GetWorldTransform().Position, direction, ship);
    }

    public static double? Limit(Session server) => server.TryGet<IVelocityLimitProvider>()?.LinearVelocityLimit;

    /// <summary>Null when <paramref name="metres"/> ahead of the ship is clear (near-field sweep of every member's hull box).</summary>
    public static string? Blocked(Session server, in Flight f, double metres) =>
        f.Ship.IsPathClear(server.Get<IPhysics>(), f.Position, f.Position + f.Direction * metres, 250, out var hit) ? null : hit ?? "obstacle";
}
