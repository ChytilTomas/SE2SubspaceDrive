using System.Diagnostics;
using System.Reflection;
using Keen.VRage.Core;
using Keen.Game2.Client.GameSystems.CameraSystems;
using Keen.Game2.Client.GameSystems.PlayerControl;
using Keen.Game2.Simulation.Utils;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// What the warp does to the player's view, after the wormhole technique: the charging drive makes the camera tremble, the
/// engage wave kicks the field of view wider for a moment and shakes it; at warp speed the view stays a little wider
/// (speed is felt at the edges) and the ship drums faintly. Driven by the field's look (WarpBubble.Look), so it follows the same
/// timeline as the lens. Only the field of view this class set is ever reset; another setter (the map, aiming) wins.
/// no-camera-fx.txt beside the DLL turns it off. Client game thread only.
/// </summary>
internal static class WarpCamera
{
    private static readonly bool On = !File.Exists(Path.Combine(PluginFiles.BesideDll, "no-camera-fx.txt"));
    private static readonly FieldInfo? CustomFovField = typeof(CameraComponent).GetField("_customFov", BindingFlags.Instance | BindingFlags.NonPublic);

    private const float Wide = 0.35f;          // share of the widest kick held at full warp
    private const float Widest = 0.14f;        // the widest kick: this share of the field of view
    private const float EngagePower = 3.5f, ChargePower = 1.2f, RushPower = 0.7f;   // camera shake (the game's 0..15 scale)

    private static CameraComponent? _stretched;
    private static float? _ourFov;
    private static float _kick, _stretch;
    private static bool _shocking, _failed;
    private static long _last;

    public static void Frame(Session client, WarpBubble.Look? look, bool paused)
    {
        if (!On || _failed)
            return;
        try
        {
            if (look == null)
            {
                Release();
                return;
            }
            var camera = client.Get<ClientPlayersSessionComponent>()?.LocalPlayerController?.CameraSystem.RenderCameraEntity;
            if (camera == null)
                return;
            long now = Stopwatch.GetTimestamp();
            float dt = _last == 0 ? 0 : (float)Math.Min(0.1, (now - _last) / (double)Stopwatch.Frequency);
            _last = now;
            if (paused)
                return;
            var l = look.Value;
            var shake = camera.TryGet<CameraShakeComponent>();
            // The engage (or hard stop) wave: one kick and one blow as it starts.
            if (l.Shock > 0 && !_shocking)
            {
                _kick = Math.Max(_kick, 1);
                shake?.Shake(new CameraShakeArgs { Power = EngagePower });
            }
            _shocking = l.Shock > 0;
            // The machine gathering energy: a tremor growing with each count (and dying away with a cancel).
            if (l.Charge > 0.3f)
                shake?.Shake(new CameraShakeArgs { Power = ChargePower * l.Charge * l.Charge });
            // At warp speed: a faint, uneven drumming.
            float rush = l.Style is WarpBubble.Style.Form or WarpBubble.Style.Emergency ? 0 : Math.Clamp(l.Motion, 0, 1) * Math.Clamp(l.Depth / 3, 0, 1);
            double t = now / (double)Stopwatch.Frequency;
            float swell = (float)(0.65 + 0.35 * Math.Sin(t * 2.3) * Math.Sin(t * 3.7 + 1));
            if (rush * swell > 0.2f)
                shake?.Shake(new CameraShakeArgs { Power = RushPower * rush * swell });

            _kick *= MathF.Exp(-dt / 0.9f);
            _stretch += (Math.Max(_kick, Wide * rush) - _stretch) * (1 - MathF.Exp(-dt / 0.22f));
            var view = camera.TryGet<CameraComponent>();
            if (view == null)
                return;
            float? current = CustomFovField?.GetValue(view) as float?;
            bool ours = CustomFovField != null && (current == null || current == _ourFov);
            if (_stretch > 0.004f && ours)
            {
                _ourFov = view.FieldOfView * (1 + Widest * _stretch);
                view.SetCustomFOV(_ourFov.Value);
                _stretched = view;
            }
            else if (_stretched != null && (_stretch <= 0.004f || !ours))
                Reset();
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Write($"Warp camera effects disabled: {ex.Message}");
            try { Reset(); } catch (Exception) { }
        }
    }

    /// <summary>The run is over, or the session goes: our field of view goes back, nothing else is touched.</summary>
    public static void Release()
    {
        _kick = _stretch = 0;
        _shocking = false;
        _last = 0;
        try { Reset(); } catch (Exception) { }
    }

    /// <summary>The session is going (any thread): forget the camera without touching it.</summary>
    public static void Forget()
    {
        _stretched = null;
        _ourFov = null;
        _kick = _stretch = 0;
        _shocking = false;
        _last = 0;
    }

    private static void Reset()
    {
        var view = _stretched;
        _stretched = null;
        if (view != null && CustomFovField?.GetValue(view) as float? == _ourFov)
            view.ResetCustomFOV();
        _ourFov = null;
    }
}
