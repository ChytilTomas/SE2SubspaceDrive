using System.Reflection;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Client.GameSystems.PlayerControl.PlayerInput.InputHandlers;
using Keen.Game2.Client.WorldObjects.CubeBlocks.Cockpit;
using Keen.Game2.Simulation.Utils;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Input;
using Keen.VRage.Library.Utils;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Heading-lock fix, autotest only: real mouse look for the mouse cases. Every client frame it calls the delegate the
/// local cockpit's <c>CockpitInputHandlerComponent</c> registered for its <c>YawPitchAnalog</c> action (the same one the
/// input system calls for a mouse move), so input settings, <c>UpdateControlData</c>, the reticle job, the client-to-server
/// sync and the gyros all run natively. Only the device read is replaced. Sends zero once when the case's window ends.
/// Client thread (the client Scene.Tick postfix); the driver sets the value from the server tick.
/// </summary>
internal static class AutotestMouse
{
    private sealed record Value(float Yaw, float Pitch);

    private static Value _value = new(0, 0);
    private static bool _active;
    private static long _frames;
    private static (Entity Cockpit, Action<Vector2, ControlActivation> Handler, Action<float, ControlActivation>? Forward)? _bound;
    private static float _thrust, _thrustSent;   // 6.5-8: forward thrust key (0..1) through the cockpit's own MoveForward handler
    private static string? _why;

    /// <summary>Client frames that delivered a non-zero mouse value this case.</summary>
    public static long Frames => Interlocked.Read(ref _frames);
    public static string? Why => _why;

    public static void Set((double Yaw, double Pitch) v) => Volatile.Write(ref _value, new Value((float)v.Yaw, (float)v.Pitch));

    /// <summary>6.5-8 engagement cases: hold the cockpit's forward thrust key (0 releases it).</summary>
    public static void SetThrust(double forward) => Volatile.Write(ref _thrust, (float)forward);

    public static void Reset()
    {
        Set((0, 0));
        SetThrust(0);
        Interlocked.Exchange(ref _frames, 0);
    }

    public static void ClientTick(Session client)
    {
        AutotestCharacter.ClientTick(client);   // 6D-2/3: the standing pilot's own movement input, same client frame
        ClientDriving.ClientTick(client);       // 6D-2/3: client driven bodies teleport, not drive, during a transit
        ClientMotionProbe.ClientTick(client);   // 6D-2/3: client-side member lag during a transit (measurement only)
        var v = Volatile.Read(ref _value);
        bool on = v.Yaw != 0 || v.Pitch != 0;
        float thrust = Volatile.Read(ref _thrust);
        if (thrust != _thrustSent)
        {
            try
            {
                if (Handler(client) is { } && _bound?.Forward is { } forward)
                {
                    // a key: pressed (Start), held at a new value (ValueChange) or released (End), as the input system reports it
                    forward(thrust, thrust == 0 ? ControlActivation.End : _thrustSent == 0 ? ControlActivation.Start : ControlActivation.ValueChange);
                    _thrustSent = thrust;
                }
                else if (_why == null)
                    _why = "MoveForward handler not found";
            }
            catch (Exception ex)
            {
                _why = $"{ex.GetType().Name}: {ex.Message}";
                Log.Write($"Autotest thrust input failed: {_why}");
            }
        }
        if (!on && !_active)
            return;
        try
        {
            if (Handler(client) is not { } handler)
                return;
            handler(on ? new Vector2(v.Yaw, v.Pitch) : Vector2.Zero, ControlActivation.ValueChange);
            _active = on;
            if (on)
                Interlocked.Increment(ref _frames);
        }
        catch (Exception ex)
        {
            _active = false;
            _why = $"{ex.GetType().Name}: {ex.Message}";
            Log.Write($"Autotest mouse input failed: {_why}");
        }
    }

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    /// <summary>Offline game host: the private members the injector reads exist with the expected types. Null when met.</summary>
    internal static string? Bindings() =>
        typeof(CockpitInputHandlerComponent).GetField("_observedCockpit", Any)?.FieldType != typeof(CockpitControllableComponent) ? "CockpitInputHandlerComponent._observedCockpit"
        : typeof(InputHandlerBaseComponent).GetField("_inputContexts", Any)?.FieldType != typeof(Dictionary<StringId, InputContext>) ? "InputHandlerBaseComponent._inputContexts"
        : typeof(InputContext).GetField("_handlers", Any)?.FieldType != typeof(Dictionary<InputActionDefinition, (Delegate, ControlActivationFlags)>) ? "InputContext._handlers"
        : typeof(CockpitInputHandlerComponent).GetMethod("ComputeReticlePositioning", Any) == null ? "CockpitInputHandlerComponent.ComputeReticlePositioning"
        : null;

    // The local pilot's cockpit, then its input handler's movement context and the YawPitchAnalog delegate in it.
    private static Action<Vector2, ControlActivation>? Handler(Session client)
    {
        var cockpit = client.Get<ClientPlayersSessionComponent>()?.LocalPlayerController?.GetTopControllable<CockpitControllableComponent>()?.Entity;
        if (cockpit == null)
        {
            _why = "no local cockpit";
            return null;
        }
        if (_bound is { } b && ReferenceEquals(b.Cockpit, cockpit))
            return b.Handler;
        foreach (var e in client.GetEntitiesOfType<CockpitInputHandlerComponent>())
            foreach (var h in e.Components.OfType<CockpitInputHandlerComponent>())
            {
                if (typeof(CockpitInputHandlerComponent).GetField("_observedCockpit", Any)?.GetValue(h) is not CockpitControllableComponent observed ||
                    !ReferenceEquals(observed.Entity, cockpit))
                    continue;
                var contexts = typeof(InputHandlerBaseComponent).GetField("_inputContexts", Any)?.GetValue(h) as Dictionary<StringId, InputContext>;
                var handlers = contexts != null && contexts.TryGetValue(InputKinds.Movement, out var movement)
                    ? typeof(InputContext).GetField("_handlers", Any)?.GetValue(movement) as System.Collections.IDictionary : null;
                if (h.Definition.YawPitchAnalog is not { } action || handlers?[action] is not ValueTuple<Delegate, ControlActivationFlags> entry ||
                    entry.Item1 is not Action<Vector2, ControlActivation> handler)
                {
                    _why = "YawPitchAnalog handler not found";
                    return null;
                }
                var forward = h.Definition.MoveForward is { } move && handlers[move] is ValueTuple<Delegate, ControlActivationFlags> f
                    ? f.Item1 as Action<float, ControlActivation> : null;
                _bound = (cockpit, handler, forward);
                _why = null;
                return handler;
            }
        _why = "no input handler observes the local cockpit";
        return null;
    }
}
