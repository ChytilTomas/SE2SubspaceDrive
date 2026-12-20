using System.Reflection;
using Keen.Game2.Client.GameSystems.CameraSystems.Modes;
using Keen.VRage.Core;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Components;
using Keen.VRage.Input;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Mouse camera control during a warp. While the heading is locked (<see cref="HeadingLock.Active"/>) the mouse would only
/// ask the gyros for a turn they refuse, so the view would sit dead. Instead each local camera controller is put into its own
/// native free-look state, the one the Alt key puts it in: the registered handler of the camera's free-look modifier action is
/// called with true (and with false at the end), so the native code activates its free-look input context (the mouse delta then
/// goes to the camera, not to the cockpit), applies the player's input options (sensitivity, inversion) and, in third person,
/// orbits the ship. No key is simulated, no input device is touched, nothing is written to the ship: orientation, heading, route
/// and safety are not read or changed here.
/// <list type="bullet">
/// <item>First person (<c>FirstPersonCameraWithInputComponent</c>, the cockpit view) and third person
/// (<c>ThirdPersonCameraComponent</c>, the external view) are both covered; a camera created later (a view switch) is picked up
/// on its first input update.</item>
/// <item>Only a state this class set is ended by it: a free-look the player holds with Alt is left alone and ends as usual.
/// If the player releases Alt during the warp it is set again on the next update.</item>
/// <item>Ended the moment the lock is released (normal exit, emergency braking, power loss, abort, session change, plugin stop);
/// a world unload disposes the camera (its contexts are deactivated natively; the camera is forgotten here).</item>
/// <item>No jump: starting adds a mouse-driven offset to the current view; ending leaves the view where the native Alt release
/// leaves it (nothing is reset), and the mouse steers the ship again.</item>
/// <item>Runs after the native input update (outside its dispatch), the thread the native free-look toggle itself runs on.</item>
/// </list>
/// </summary>
internal static class WarpFreeLook
{
    private const string FirstPersonType = "Keen.Game2.Client.GameSystems.CameraSystems.Modes.FirstPersonCameraWithInputComponent";
    private const string ThirdPersonType = "Keen.Game2.Client.GameSystems.CameraSystems.Modes.ThirdPersonCameraComponent";

    private sealed class Camera(object instance, string kind)
    {
        public readonly object Instance = instance;
        public readonly string Kind = kind;
        public bool Forced;     // this class put the camera into free-look (and so ends it)
    }

    private static Feature _feature = null!;
    private static readonly List<Camera> Cameras = [];
    private static readonly object Gate = new();
    private static FieldInfo? _handlers;
    private static readonly Dictionary<Type, (FieldInfo Context, FieldInfo Held, FieldInfo Definition, PropertyInfo Modifier)?> Layouts = [];
    private static bool _wasLocked, _menu;
    public static bool Enabled => _feature.On;
    public static long Started, Ended, Failures;

    /// <summary>Counters and live state, for the autotest and the diagnostics: cameras tracked, cameras held in free-look by this class.</summary>
    public static (long Started, long Ended, long Failures, int Tracked, int Forced) Snapshot()
    {
        lock (Gate)
            return (Started, Ended, Failures, Cameras.Count, Cameras.Count(c => c.Forced));
    }

    public static void Declare(Feature warp)
    {
        _feature = Feature.Define("Warp free-look camera", f =>
        {
            _handlers = f.NeedField(typeof(InputContext), "_handlers");
            foreach (var type in new[] { FirstPersonType, ThirdPersonType })
            {
                var t = f.NeedType(type);
                f.NeedField(t, "_inputContext");
                f.NeedField(t, "_freeLook");
                var definition = f.NeedField(t, "_definition");
                f.NeedProperty(definition?.FieldType, "FreeLookModifier");
            }
            f.Postfix(FirstPersonType, "OnAddedToScene", typeof(WarpFreeLook), nameof(AddedFirstPerson));
            f.Prefix(FirstPersonType, "OnBeforeRemovedFromScene", typeof(WarpFreeLook), nameof(RemovedFirstPerson));
            f.Postfix(ThirdPersonType, "OnAddedToScene", typeof(WarpFreeLook), nameof(AddedThirdPerson));
            f.Prefix(ThirdPersonType, "OnBeforeRemovedFromScene", typeof(WarpFreeLook), nameof(RemovedThirdPerson));
            f.Postfix("Keen.VRage.Input.EngineComponents.ActionInputProcessorBaseComponent", "Update", typeof(WarpFreeLook), nameof(InputUpdated),
                pick: m => m.GetParameters().Length == 2);
        }, warp);
    }

    private static void AddedFirstPerson(object __instance) => Track(__instance, "first person");
    private static void AddedThirdPerson(object __instance) => Track(__instance, "third person");
    private static void RemovedFirstPerson(object __instance) => Forget(__instance);
    private static void RemovedThirdPerson(object __instance) => Forget(__instance);

    private static void Track(object instance, string kind)
    {
        lock (Gate)
            if (!Cameras.Any(c => ReferenceEquals(c.Instance, instance)))
                Cameras.Add(new Camera(instance, kind));
    }

    // The native removal deactivates both input contexts itself; nothing is left to end here.
    private static void Forget(object instance)
    {
        lock (Gate)
            Cameras.RemoveAll(c => ReferenceEquals(c.Instance, instance));
    }

    /// <summary>
    /// After every native input update: bring each tracked camera in line with the heading lock. While a cursor screen (terminal,
    /// inventory, any interactive menu) is open the free-look is ended: its input layer ranks above the UI layers and would take
    /// the pointer from them. It is set again once the screen closes, while the lock still holds.
    /// </summary>
    private static void InputUpdated()
    {
        if (!_feature.On)
            return;
        bool menu = HeadingLock.Active && MenuOpen();
        bool locked = HeadingLock.Active && !menu;
        if (menu != _menu)
        {
            _menu = menu;
            DiagLog.Event("freelook.menu", menu ? "suspended: cursor screen open" : "resumed: cursor screen closed");
        }
        if (!locked && !_wasLocked)
            return;
        _wasLocked = locked;
        Camera[] cameras;
        lock (Gate)
            cameras = [.. Cameras];
        foreach (var camera in cameras)
        {
            try
            {
                Apply(camera, locked);
            }
            catch (Exception ex)
            {
                Failures++;
                camera.Forced = false;
                Log.Write($"Warp free-look ({camera.Kind}): {ex.Message}");
            }
        }
    }

    /// <summary>The native UI shows the cursor exactly while a cursor screen is open (SharedUIComponent.UpdateCursorVisibility).</summary>
    private static bool MenuOpen()
    {
        try
        {
            return Singleton<VRageCore>.Instance.Engine.Single<IPlatformWindows>().Window.ShowCursor;
        }
        catch (Exception)
        {
            return false;       // window not available: keep the accepted behaviour
        }
    }

    private static void Apply(Camera camera, bool locked)
    {
        var layout = LayoutOf(camera.Instance.GetType());
        if (layout == null)
            return;
        bool held = (bool)layout.Value.Held.GetValue(camera.Instance)!;
        if (locked && !held)
        {
            if (Invoke(camera, layout.Value, true))
            {
                if (!camera.Forced)
                {
                    Started++;
                    DiagLog.Event("freelook.on", camera.Kind, "");
                }
                camera.Forced = true;
            }
        }
        else if (!locked && camera.Forced)
        {
            camera.Forced = false;
            if (held && Invoke(camera, layout.Value, false))
            {
                Ended++;
                DiagLog.Event("freelook.off", camera.Kind, "");
            }
        }
    }

    private static bool Invoke(Camera camera, (FieldInfo Context, FieldInfo Held, FieldInfo Definition, PropertyInfo Modifier) layout, bool on)
    {
        if (_handlers == null || layout.Context.GetValue(camera.Instance) is not InputContext context)
            return false;       // the camera is shutting down
        if (layout.Modifier.GetValue(layout.Definition.GetValue(camera.Instance)) is not InputActionDefinition action)
            return false;
        var handlers = (Dictionary<InputActionDefinition, (Delegate Handler, ControlActivationFlags Flags)>)_handlers.GetValue(context)!;
        if (!handlers.TryGetValue(action, out var entry) || entry.Handler is not Action<bool, ControlActivation> toggle)
            return false;
        toggle(on, on ? ControlActivation.Start : ControlActivation.End);
        return true;
    }

    private static (FieldInfo Context, FieldInfo Held, FieldInfo Definition, PropertyInfo Modifier)? LayoutOf(Type type)
    {
        lock (Gate)
        {
            if (Layouts.TryGetValue(type, out var known))
                return known;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var definition = type.GetField("_definition", flags);
            var layout = type.GetField("_inputContext", flags) is { } context && type.GetField("_freeLook", flags) is { } held &&
                definition?.FieldType.GetProperty("FreeLookModifier", flags) is { } modifier
                ? ((FieldInfo, FieldInfo, FieldInfo, PropertyInfo)?)(context, held, definition, modifier)
                : null;
            Layouts[type] = layout;
            return layout;
        }
    }

    /// <summary>Plugin stop and session change: end every free-look this class started (the lock is released first).</summary>
    public static void Stop()
    {
        Camera[] cameras;
        lock (Gate)
            cameras = [.. Cameras];
        foreach (var camera in cameras)
            if (camera.Forced)
                try { Apply(camera, false); } catch (Exception) { camera.Forced = false; }
        lock (Gate)
            Cameras.Clear();
        _wasLocked = false;
        _menu = false;
    }
}
