using System.Reflection;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.WorldObjects.Character;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Physics.Character;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// 6D-2/3 autotest only: the standing pilot's own movement. Every client frame it calls the delegates the local
/// character's <c>CharacterMovementInputHandlerComponent</c> registered for its movement, mouse-look, jump and jetpack
/// actions (the same ones the input system calls for a key or a mouse move), so input settings, the character's
/// <c>RequestMovementChange</c>/<c>RequestJump</c>/<c>RequestStateToggle</c>, the client-to-server sync and the native
/// controller all run as in play. Only the device read is replaced. Nothing positions the character, and no setting is
/// written. The handler exists only while the character is controlled (standing), so nothing reaches a seated pilot.
/// Client thread (the client Scene.Tick postfix); the driver sets the values from the server tick.
/// </summary>
internal static class AutotestCharacter
{
    private sealed record Held(float Forward, float Right, float Up, float Yaw);

    private sealed record Bound(CharacterMovementInputHandlerComponent Handler, Entity Entity,
        Action<float, ControlActivation> Forward, Action<float, ControlActivation> Backward,
        Action<float, ControlActivation> Left, Action<float, ControlActivation> Right,
        Action<float, ControlActivation> Up, Action<float, ControlActivation> Down,
        Action<Vector2, ControlActivation> Look, Action<bool, ControlActivation> Jump, Action<bool, ControlActivation> Jetpack);

    private static Held _held = new(0, 0, 0, 0);
    private static Held _sent = new(0, 0, 0, 0);
    private static int _jumps, _jumpsSent, _toggles, _togglesSent;
    private static long _frames;
    private static Bound? _bound;
    private static string? _why;

    /// <summary>Client frames that delivered input this case.</summary>
    public static long Frames => Interlocked.Read(ref _frames);
    public static string? Why => _why;

    public static void Set(float forward, float right, float up, float yaw) => Volatile.Write(ref _held, new Held(forward, right, up, yaw));
    public static void Jump() => Interlocked.Increment(ref _jumps);
    public static void ToggleJetpack() => Interlocked.Increment(ref _toggles);

    /// <summary>Release every key, drop pending presses (the next client frame sends the releases).</summary>
    public static void Stop()
    {
        Set(0, 0, 0, 0);
        Volatile.Write(ref _jumpsSent, Volatile.Read(ref _jumps));
        Volatile.Write(ref _togglesSent, Volatile.Read(ref _toggles));
        Volatile.Write(ref _bound, null);   // rebound on the next input; no client entity is kept after a case or an unload
    }

    public static void Reset()
    {
        Stop();
        Interlocked.Exchange(ref _frames, 0);
    }

    public static void ClientTick(Session client)
    {
        var v = Volatile.Read(ref _held);
        bool pending = Volatile.Read(ref _jumps) != Volatile.Read(ref _jumpsSent) || Volatile.Read(ref _toggles) != Volatile.Read(ref _togglesSent);
        if (v == _sent && v.Yaw == 0 && !pending)
            return;
        try
        {
            if (Handler(client) is not { } b)
            {
                _sent = new(0, 0, 0, 0);   // no controlled character (seated or gone): nothing is held there
                return;
            }
            Key(b.Forward, Math.Max(v.Forward, 0), Math.Max(_sent.Forward, 0));
            Key(b.Backward, Math.Max(-v.Forward, 0), Math.Max(-_sent.Forward, 0));
            Key(b.Right, Math.Max(v.Right, 0), Math.Max(_sent.Right, 0));
            Key(b.Left, Math.Max(-v.Right, 0), Math.Max(-_sent.Right, 0));
            Key(b.Up, Math.Max(v.Up, 0), Math.Max(_sent.Up, 0));
            Key(b.Down, Math.Max(-v.Up, 0), Math.Max(-_sent.Up, 0));
            if (v.Yaw != 0 || _sent.Yaw != 0)
                b.Look(new Vector2(v.Yaw, 0), ControlActivation.ValueChange);   // a mouse delta per frame; zero once after
            _sent = v;
            if (Volatile.Read(ref _jumps) != _jumpsSent)
            {
                _jumpsSent = Volatile.Read(ref _jumps);
                b.Jump(true, ControlActivation.Start);
            }
            if (Volatile.Read(ref _toggles) != _togglesSent)
            {
                _togglesSent = Volatile.Read(ref _toggles);
                b.Jetpack(true, ControlActivation.Start);
            }
            Interlocked.Increment(ref _frames);
        }
        catch (Exception ex)
        {
            _bound = null;
            _why = $"{ex.GetType().Name}: {ex.Message}";
            Log.Write($"Autotest character input failed: {_why}");
        }
    }

    // A key: pressed (Start), held at a new value (ValueChange) or released (End), as the input system reports it.
    private static void Key(Action<float, ControlActivation> handler, float now, float before)
    {
        if (now == before)
            return;
        handler(now, now == 0 ? ControlActivation.End : before == 0 ? ControlActivation.Start : ControlActivation.ValueChange);
    }

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>Offline game host: the private members the injector reads exist with the expected types. Null when met.</summary>
    internal static string? Bindings() =>
        typeof(InputHandlerBaseComponent).GetField("_inputContexts", Any)?.FieldType != typeof(Dictionary<StringId, InputContext>) ? "InputHandlerBaseComponent._inputContexts"
        : typeof(InputHandlerBaseComponent).GetField("_isActive", Any)?.FieldType != typeof(bool) ? "InputHandlerBaseComponent._isActive"
        : typeof(InputContext).GetField("_handlers", Any)?.FieldType != typeof(Dictionary<InputActionDefinition, (Delegate, ControlActivationFlags)>) ? "InputContext._handlers"
        : typeof(CharacterMovementInputHandlerComponent).GetField("_definition", Any)?.FieldType != typeof(CharacterMovementInputHandlerDefinition) ? "CharacterMovementInputHandlerComponent._definition"
        : null;

    // The active character movement handler (the controlled, standing local character) and its delegates.
    private static Bound? Handler(Session client)
    {
        if (_bound is { } b && client.IsEntityInScene(b.Entity) && typeof(InputHandlerBaseComponent).GetField("_isActive", Any)?.GetValue(b.Handler) is true)
            return b;
        _bound = null;
        foreach (var e in client.GetEntitiesOfType<CharacterMovementInputHandlerComponent>())
            foreach (var h in e.Components.OfType<CharacterMovementInputHandlerComponent>())
            {
                if (typeof(InputHandlerBaseComponent).GetField("_isActive", Any)?.GetValue(h) is not true ||
                    typeof(CharacterMovementInputHandlerComponent).GetField("_definition", Any)?.GetValue(h) is not CharacterMovementInputHandlerDefinition d ||
                    typeof(InputHandlerBaseComponent).GetField("_inputContexts", Any)?.GetValue(h) is not Dictionary<StringId, InputContext> contexts)
                    continue;
                T? Get<T>(StringId kind, InputActionDefinition? action) where T : Delegate =>
                    action != null && contexts.TryGetValue(kind, out var context) &&
                    typeof(InputContext).GetField("_handlers", Any)?.GetValue(context) is System.Collections.IDictionary handlers &&
                    handlers[action] is ValueTuple<Delegate, ControlActivationFlags> entry ? entry.Item1 as T : null;
                var bound = new Bound(h, e,
                    Get<Action<float, ControlActivation>>(InputKinds.Movement, d.MoveForward)!, Get<Action<float, ControlActivation>>(InputKinds.Movement, d.MoveBackward)!,
                    Get<Action<float, ControlActivation>>(InputKinds.Movement, d.MoveLeft)!, Get<Action<float, ControlActivation>>(InputKinds.Movement, d.MoveRight)!,
                    Get<Action<float, ControlActivation>>(InputKinds.Movement, d.MoveUp)!, Get<Action<float, ControlActivation>>(InputKinds.Movement, d.MoveDown)!,
                    Get<Action<Vector2, ControlActivation>>(InputKinds.Rotation, d.MouseLook)!, Get<Action<bool, ControlActivation>>(InputKinds.Movement, d.Jump)!,
                    Get<Action<bool, ControlActivation>>(InputKinds.Utility, d.Jetpack)!);
                if (bound.Forward == null || bound.Backward == null || bound.Left == null || bound.Right == null || bound.Up == null ||
                    bound.Down == null || bound.Look == null || bound.Jump == null || bound.Jetpack == null)
                {
                    _why = "character movement handlers not found";
                    return null;
                }
                _why = null;
                return _bound = bound;
            }
        _why = "no active character movement input handler (pilot seated or not controlled)";
        return null;
    }

    // ------------------------------------------------------------------ server side: what the pilot did (read-only)

    /// <summary>The standing pilot now, in the cockpit's frame (rigid with its grid). Null while seated or gone.</summary>
    public static MoveSample? Sample(Session server, Entity pilot, Entity cockpit)
    {
        if (!server.IsEntityInScene(pilot) || !server.IsEntityInScene(cockpit) || AutotestSeat.Seated(pilot))
            return null;
        var data = pilot.Data;
        var local = WorldTransform.TransformInv(data.GetWorldTransform().Position, cockpit.Data.GetWorldTransform());
        var state = data.TryGet<CharacterPhysicsState>(out var ps) ? ps.State : (CharacterState?)null;
        double g = data.TryGet<GravityEffectData>(out var gd) ? gd.GravitySum.Length() : 0;
        return new MoveSample(local.X, local.Y, local.Z, state == CharacterState.OnGround, state == CharacterState.Jumping,
            state == CharacterState.Falling, state == CharacterState.Floating, JetpackOn(pilot), ps.Supported, g);
    }

    public static bool JetpackOn(Entity pilot) => pilot.Data.Has<CharacterMovementComponent.JetpackModeData>();
}
