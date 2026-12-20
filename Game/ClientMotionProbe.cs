using System.Globalization;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Cockpit;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Game.Multiplayer;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Data;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// 6D-2/3 measurement only, client side: during a transit, how far each client grid near the ship moves relative to
/// the client copy of the cockpit's grid, frame by frame. The server keeps the assembly rigid (I5); a lag here is a
/// client playback effect. Writes nothing. One <c>client.members</c> event per transit.
/// </summary>
internal static class ClientMotionProbe
{
    private const double Radius = 200, Trail = 1.0;   // grids within this of the anchor; a frame off by more is a trailing frame

    private sealed class Member(Entity grid, Vector3D rel, bool driven)
    {
        public readonly Entity Grid = grid;
        public readonly Vector3D Rel = rel;
        public readonly bool Driven = driven;   // client transform-driven body (driven toward the pose, not placed)
        public double Max, Sum, SampleMax;   // SampleMax: the same offset in the last received server samples
        public int Frames, Trailing;
    }

    private static Entity? _anchor;
    private static List<Member>? _members;
    private static int _frames;

    public static void ClientTick(Session client)
    {
        try
        {
            var state = SubspaceTransit.State;
            if (state == TransitState.Idle)
            {
                Flush("idle");
                _anchor = null;
                return;
            }
            if (_anchor == null)   // latched while seated (the charge starts seated); kept when the pilot stands up
                _anchor = client.Get<ClientPlayersSessionComponent>()?.LocalPlayerController?.GetTopControllable<CockpitControllableComponent>()?.Entity?.GetRoot();
            if (_anchor == null || !client.IsEntityInScene(_anchor) || state != TransitState.Transit)
                return;
            var a = _anchor.Data.GetWorldTransform();
            if (_members == null)
            {
                _members = [];
                foreach (var g in client.GetEntitiesOfType<CubeGridComponent>())
                    if (g != _anchor && Vector3D.Distance(g.Data.GetWorldTransform().Position, a.Position) < Radius)
                        _members.Add(new Member(g, Local(g.Data.GetWorldTransform().Position, a), g.Data.TryGet<TransformDriven>(out _)));
                _frames = 0;
                return;
            }
            _frames++;
            EntityMotionState? sample = _anchor.Data.TryGet<EntityMotionState>(out var s0) ? s0 : null;
            foreach (var m in _members)
            {
                if (!client.IsEntityInScene(m.Grid))
                    continue;
                double d = Vector3D.Distance(Local(m.Grid.Data.GetWorldTransform().Position, a), m.Rel);
                m.Frames++;
                m.Sum += d;
                m.Max = Math.Max(m.Max, d);
                if (d > Trail) m.Trailing++;
                if (sample is { } sa && m.Grid.Data.TryGet<EntityMotionState>(out var sm) && sm.ServerTime == sa.ServerTime)
                    m.SampleMax = Math.Max(m.SampleMax, Vector3D.Distance(Local(sm.Transform.Position, sa.Transform), m.Rel));
            }
        }
        catch (Exception ex)
        {
            DiagLog.Event("client.members", $"error={ex.GetType().Name} {ex.Message}");
            _members = null;
            _anchor = null;
        }
    }

    private static Vector3D Local(Vector3D p, in WorldTransform anchor) =>
        Vector3D.Transform(p - anchor.Position, Quaternion.Inverse(anchor.Orientation));

    private static void Flush(string why)
    {
        if (_members == null)
            return;
        var ic = CultureInfo.InvariantCulture;
        var worst = _members.Count == 0 ? 0 : _members.Max(m => m.Max);
        DiagLog.Event("client.members", string.Format(ic, "why={0} frames={1} grids={2} worst={3:F3} trailing={4} members=[{5}]",
            why, _frames, _members.Count, worst, _members.Count(m => m.Trailing > 0),
            string.Join(";", _members.Select(m => string.Format(ic, "{0} rel=({1:F1},{2:F1},{3:F1}) max={4:F3} mean={5:F3} trailingFrames={6}/{7} sampleMax={8:F3} driven={9}",
                m.Grid.DEntity, m.Rel.X, m.Rel.Y, m.Rel.Z, m.Max, m.Frames == 0 ? 0 : m.Sum / m.Frames, m.Trailing, m.Frames, m.SampleMax, m.Driven)))),
            _anchor?.DEntity.ToString() ?? "");
        _members = null;
    }
}
