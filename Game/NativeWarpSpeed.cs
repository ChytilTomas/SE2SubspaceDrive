using System.Runtime.CompilerServices;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.UI.HUD.Cockpit;
using Keen.Game2.Client.UI.HUD.Movement;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Cockpit;
using Keen.Game2.Client.WorldObjects.Spectators;
using Keen.Game2.Simulation.Utils;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// The native speedometer (SPD) reads the physics velocity, which the transit holds at rest while it relocates the ship.
/// During a transit every local movement HUD (the cockpit's, or the pilot's own while standing) shows the warp velocity
/// plus that entity's own native velocity, as vectors: walking against the direction of travel reads a little less.
/// Display only; nothing physical is changed.
/// </summary>
internal static class NativeWarpSpeed
{
    private sealed record HudBinding(Entity Target, Session OwningSession);
    private sealed record Reading(Vector3D Direction, double Speed);

    private static readonly ConditionalWeakTable<MovementHUDScreenViewModel, HudBinding> Bindings = new();
    private static Feature _feature = null!;
    private static Entity? _localCockpit;
    private static Reading? _reading;

    public static void Declare(Feature movement)
    {
        _feature = Feature.Define("Warp cockpit speed readout", feature =>
        {
            feature.Postfix(typeof(MovementHUDScreenViewModel), ".ctor", typeof(NativeWarpSpeed), nameof(CaptureHud),
                allOverloads: true);
            feature.Prefix(typeof(MovementHUDScreenViewModel), "set_Speed", typeof(NativeWarpSpeed), nameof(OverrideSpeed),
                args: [typeof(float)]);
        }, movement);
    }

    public static Entity? ObserveCockpit(Session client, bool activating)
    {
        if (!_feature.On || (!activating && Volatile.Read(ref _reading) == null))
            return null;

        Entity? cockpit = null;
        _feature.Run(() =>
        {
            var players = client.Get<ClientPlayersSessionComponent>();
            cockpit = players?.LocalPlayerController?.GetTopControllable<CockpitControllableComponent>()?.Entity;
        });
        Volatile.Write(ref _localCockpit, cockpit);
        return cockpit;
    }

    /// <summary>Client: the local player controls a cockpit now, not a spectator camera opened from it.</summary>
    public static bool Piloting(Session client) =>
        client.SessionComponents.TryGet<ClientPlayersSessionComponent>()?.LocalPlayerController is { } controller &&
        controller.GetTopControllable<CockpitControllableComponent>() != null && controller.GetTopControllable() is not SpectatorComponent;

    /// <summary>Every transit step (server): the commanded warp speed along the route direction.</summary>
    public static void Publish(Vector3D direction, double speed)
    {
        if (_feature.On)
            Volatile.Write(ref _reading, new Reading(direction, speed));
    }

    public static void Clear()
    {
        Volatile.Write(ref _reading, null);
        Volatile.Write(ref _localCockpit, null);
    }

    private static void CaptureHud(MovementHUDScreenViewModel __instance, Entity target, Session owningSession) =>
        Bindings.AddOrUpdate(__instance, new HudBinding(target, owningSession));

    // Transit runs only in single-player Creative, so every movement HUD of the local client is the pilot's: the cockpit's
    // (its grid) or the pilot's own while standing, and both travel with the assembly.
    private static void OverrideSpeed(MovementHUDScreenViewModel __instance, ref float value)
    {
        if (Volatile.Read(ref _reading) is not { } reading || !Bindings.TryGetValue(__instance, out var binding) ||
            !ReferenceEquals(binding.OwningSession, Sessions.Client))
            return;
        var own = binding.Target.Data.TryGet<RigidBodyData>(out var body) ? (Vector3D)body.LinearVelocity : Vector3D.Zero;
        value = (float)(reading.Direction * reading.Speed + own).Length();
    }
}
