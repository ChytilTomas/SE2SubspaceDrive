using System.Globalization;
using System.Reflection;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Physics;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// 6D-2/3 fix, client side only. The client plays the server's poses back onto its entities, and for a kinematic,
/// transform-driven body (the articulated grids: rotor, hinge and piston tops) the client Havok session does not place
/// the body there: <c>HknpWorld.DriveBodyTo</c> pushes it toward the pose with velocity and teleports it only past
/// <c>SceneSettings.MinDrivingTeleportDistance</c> (5.5 m). After the step the body pose is copied back into the
/// entity's transform, so during a transit those grids trailed the ship by up to about 5 m, on screen and in collision.
/// While a transit is active this sets the client session's driving teleport distance to zero, so every driven body is
/// teleported to the played-back pose; at Idle the original settings are written back unchanged. The server session,
/// the server physics and the relocation write path are untouched. One <c>client.driving</c> event per change.
/// </summary>
internal static class ClientDriving
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static FieldInfo? _settings, _distance;
    private static object? _session, _saved;   // session the override is on, and its original settings (boxed copy)
    private static bool _failed;

    public static void ClientTick(Session client)
    {
        try
        {
            bool want = SubspaceTransit.State != TransitState.Idle;
            var physics = client.Get<IPhysics>();
            if (_session != null && (!want || !ReferenceEquals(_session, physics)))
                Restore("idle");
            if (want && _session == null && !_failed && physics != null)
                Apply(physics);
        }
        catch (Exception ex)
        {
            _failed = true;   // once per game process: the original settings stay or are already back
            DiagLog.Event("client.driving", $"error={ex.GetType().Name} {ex.Message}");
            _session = null;
            _saved = null;
        }
    }

    private static void Apply(object physics)
    {
        _settings ??= physics.GetType().GetField("_bodyDrivingSettings", Any)
            ?? throw new MissingFieldException(physics.GetType().Name, "_bodyDrivingSettings");
        var saved = _settings.GetValue(physics)!;   // a boxed copy of the struct
        _distance ??= saved.GetType().GetField("m_minTeleportDistanceSquared", Any)
            ?? throw new MissingFieldException(saved.GetType().Name, "m_minTeleportDistanceSquared");
        if (_distance.FieldType != typeof(float))
            throw new MissingFieldException(saved.GetType().Name, "m_minTeleportDistanceSquared (float)");
        var changed = _settings.GetValue(physics)!;
        _distance.SetValue(changed, 0f);
        _settings.SetValue(physics, changed);
        _session = physics;
        _saved = saved;
        DiagLog.Event("client.driving", string.Format(CultureInfo.InvariantCulture,
            "applied minTeleportDistance={0:F2}->0", Math.Sqrt((float)_distance.GetValue(saved)!)));
    }

    private static void Restore(string why)
    {
        _settings!.SetValue(_session, _saved);
        DiagLog.Event("client.driving", string.Format(CultureInfo.InvariantCulture,
            "restored why={0} minTeleportDistance={1:F2}", why, Math.Sqrt((float)_distance!.GetValue(_settings.GetValue(_session)!)!)));
        _session = null;
        _saved = null;
    }
}
