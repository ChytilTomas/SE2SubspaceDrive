using System.Diagnostics;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.Data;
using Keen.VRage.Render.EngineComponents;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Undertow lens: the native night-vision colour ramp recoloured per warp level, switched under an exposure dip
/// (the ramp has no blend), plus a charging desaturation. Restores only what it wrote and only if nobody changed it since.
/// Game thread only (the same contract <c>CharacterHitEffectsComponent</c> writes from).
/// </summary>
internal static class SubspaceLens
{
    private readonly record struct Palette(ColorSRGB Shadow, ColorSRGB Light, ColorSRGB Highlight, float Bleed, float Vignette);

    private static readonly Palette[] Levels =
    [
        new(new(6, 16, 22), new(196, 242, 255), new(255, 255, 255), 0.30f, 0.16f),   // I: subtle cyan
        new(new(2, 7, 30), new(118, 168, 255), new(225, 238, 255), 0.36f, 0.20f),    // II: deep blue
        new(new(14, 4, 32), new(204, 168, 255), new(255, 255, 255), 0.55f, 0.26f),   // III: violet / white
    ];
    private static readonly Palette RedShift = new(new(28, 5, 8), new(255, 176, 112), new(255, 236, 214), 0.40f, 0.24f);

    private static bool _active;          // originals saved
    private static PostProcessSettings _savedPost;
    private static NightVisionSettings _savedNight;
    private static PostProcessSettings _wrotePost;
    private static NightVisionSettings _wroteNight;
    private static bool _on;              // ramp enabled by us
    private static long _dipStart;        // Stopwatch time of the current dip; 0 = none
    private static double _dipLength;
    private static bool _dipTarget;
    private static Palette _palette = Levels[0];
    private static bool _failed;
    private static readonly object Gate = new();     // the engine pump may restore while a client frame updates

    /// <param name="lensOn">desired ramp state</param>
    /// <param name="level">0..2</param>
    /// <param name="charge">0..1 while charging, else 0</param>
    /// <param name="dip">dip length in seconds used for a state change (shorter for a hard stop)</param>
    public static void Update(bool lensOn, int level, bool emergency, double charge, double dip, float intensity)
    {
        lock (Gate)
            UpdateLocked(lensOn, level, emergency, charge, dip, intensity);
    }

    private static void UpdateLocked(bool lensOn, int level, bool emergency, double charge, double dip, float intensity)
    {
        if (_failed)
            return;
        try
        {
            var settings = RenderEngineComponent.Instance?.RenderContracts.GetSettings();
            if (settings == null)
                return;
            if (!_active)
            {
                if (!lensOn && charge <= 0)
                    return;
                if (settings.NightVisionSettings.Enabled || intensity <= 0)
                    lensOn = false;     // the pilot's own night vision wins; overlay and sound still play
                if (!lensOn && charge <= 0)
                    return;
                _savedPost = _wrotePost = settings.PostProcessSettings;
                _savedNight = _wroteNight = settings.NightVisionSettings;
                _active = true;
                _palette = Levels[Math.Clamp(level, 0, 2)];
            }
            if (lensOn && (_savedNight.Enabled || intensity <= 0))
                lensOn = false;

            double ev = 0;
            if (lensOn != _on && _dipStart == 0 || _dipStart != 0 && lensOn != _dipTarget)
            {
                _dipStart = Stopwatch.GetTimestamp();
                _dipLength = dip;
                _dipTarget = lensOn;
            }
            if (_dipStart != 0)
            {
                // Down for 30%, switch at the darkest frame, recover for 70%: a dimming, never a flash.
                double t = Stopwatch.GetElapsedTime(_dipStart).TotalSeconds / _dipLength;
                ev = -2.0 * (t < 0.3 ? Smooth(t / 0.3) : 1 - Smooth((t - 0.3) / 0.7));
                if (t >= 0.3)
                    _on = _dipTarget;
                if (t >= 1)
                    _dipStart = 0;
            }

            var target = emergency ? RedShift : Levels[Math.Clamp(level, 0, 2)];
            _palette = Lerp(_palette, target, 0.06f);     // per-frame ease: level changes and red-shift blend over ~1 s

            var post = _savedPost;
            post.LuminanceExposure = _savedPost.LuminanceExposure + (float)ev * intensity;
            post.Saturation = _savedPost.Saturation * (1 - 0.18f * (float)Math.Clamp(charge, 0, 1) * intensity);
            if (_on)
                post.BloomMult = _savedPost.BloomMult * (1 + 0.12f * level * intensity);
            if (!Same(post, _wrotePost))
            {
                if (!Same(settings.PostProcessSettings, _wrotePost))
                {
                    Release(settings);      // someone else (native hit effect, debug) changed it: hand control back
                    return;
                }
                settings.PostProcessSettings = _wrotePost = post;
            }

            var night = _savedNight;
            if (_on)
            {
                night.Enabled = true;
                night.LuminanceExposureOffset = 0;
                night.MinEyeAdaptationLogBrightness = night.MaxEyeAdaptationLogBrightness = null;
                night.EyeAdaptationSpeedUp = night.EyeAdaptationSpeedDown = null;
                night.ShadowColor = _palette.Shadow;
                night.PhosphorColor = _palette.Light;
                night.HighlightColor = _palette.Highlight;
                night.HighlightBleed = _palette.Bleed;
                night.Vignette = _palette.Vignette * intensity;
                night.Gamma = 1f;
                night.BlackLevel = 0.07f;   // lifted shadows keep the cockpit and the environment readable
                night.Grain = 0.02f;
                night.DisableRaytracedGI = false;
            }
            if (!Same(night, _wroteNight))
            {
                if (!Same(settings.NightVisionSettings, _wroteNight))
                {
                    Release(settings);      // the pilot toggled night vision: theirs now
                    return;
                }
                settings.NightVisionSettings = _wroteNight = night;
            }

            if (!lensOn && !_on && _dipStart == 0 && charge <= 0)
                Release(settings);
        }
        catch (Exception ex)
        {
            _failed = true;
            Log.Write($"Subspace lens disabled: {ex.Message}");
            RestoreLocked();
        }
    }

    /// <summary>Immediate restore: world unload, plugin stop, session change, faults.</summary>
    public static void Restore()
    {
        lock (Gate)
            RestoreLocked();
    }

    private static void RestoreLocked()
    {
        if (!_active)
            return;
        try
        {
            if (RenderEngineComponent.Instance?.RenderContracts.GetSettings() is { } settings)
                Release(settings);
        }
        catch (Exception ex)
        {
            Log.Write($"Subspace lens restore failed: {ex.Message}");
        }
        _active = _on = false;
        _dipStart = 0;
    }

    public static bool Active => _active;

    private static void Release(Keen.VRage.Render.Contracts.RenderSettings settings)
    {
        if (Same(settings.NightVisionSettings, _wroteNight))
            settings.NightVisionSettings = _savedNight;
        var post = settings.PostProcessSettings;
        if (Same(post, _wrotePost))
            settings.PostProcessSettings = _savedPost;
        _active = _on = false;
        _dipStart = 0;
    }

    private static bool Same(in PostProcessSettings a, in PostProcessSettings b) =>
        a.LuminanceExposure == b.LuminanceExposure && a.Saturation == b.Saturation && a.BloomMult == b.BloomMult &&
        a.Contrast == b.Contrast;

    private static bool Same(in NightVisionSettings a, in NightVisionSettings b) =>
        a.Enabled == b.Enabled && a.PhosphorColor.Equals(b.PhosphorColor) && a.ShadowColor.Equals(b.ShadowColor) &&
        a.Vignette == b.Vignette && a.HighlightBleed == b.HighlightBleed;

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static Palette Lerp(Palette a, Palette b, float k) => new(Mix(a.Shadow, b.Shadow, k), Mix(a.Light, b.Light, k),
        Mix(a.Highlight, b.Highlight, k), a.Bleed + (b.Bleed - a.Bleed) * k, a.Vignette + (b.Vignette - a.Vignette) * k);

    private static ColorSRGB Mix(ColorSRGB a, ColorSRGB b, float k) => new(
        (int)Math.Round(a.R + (b.R - a.R) * k + Math.Sign(b.R - a.R) * 0.49f),
        (int)Math.Round(a.G + (b.G - a.G) * k + Math.Sign(b.G - a.G) * 0.49f),
        (int)Math.Round(a.B + (b.B - a.B) * k + Math.Sign(b.B - a.B) * 0.49f));
}
