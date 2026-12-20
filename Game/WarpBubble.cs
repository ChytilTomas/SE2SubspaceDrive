using System.Diagnostics;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Utils;
using Keen.VRage.Render.Contracts;
using Keen.VRage.Render.Data;
using Keen.VRage.Render.EngineComponents;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// The warp field, two render-only parts (mod content from tools/make-bubble-mod.py, mod pixel shaders on the native
/// SafeZoneField template, mod/SubspaceDrive/Shaders/subspace):
/// <list type="bullet">
/// <item>Field: a translucent ellipsoid around the travelling assembly; scrolling emissive energy and rim, adds light only
/// (no scene sampling, so no ghost copies of the ship).</item>
/// <item>Lens: a sphere centred on the camera, larger than the assembly, that rebuilds the whole background from the lit scene
/// buffer: radial smear along the travel axis, rippling wavefronts. Depth tested, and every tap rejects nearer geometry, so
/// the ship, cockpit and HUD stay sharp; it works from the cockpit and from an external camera.</item>
/// </list>
/// Both are children of the anchor grid's render root (they ride the ship, no lag); no physics, no simulation entity. Client
/// game thread only.
/// </summary>
internal static class WarpBubble
{
    public enum Style { Form, Warp1, Warp2, Warp3, Emergency }

    /// <summary>
    /// One frame of the field. Size: multiple of the fitted size; Glow 0..1 scales the colour; Opacity 0..1 (dithered);
    /// Lens 0..1: background refraction strength (ripple, waves, convergence). Motion 0..1: smear, flow and streaks, independent
    /// of Lens; Pulse -1..1: space squeezed round the ship (+) and let go (-); Depth 0..3: subspace depth (0 normal space,
    /// 1-3 Warp I-III; the sky grade and the streaks follow it); Alert 0..1: emergency grade (emergency lens only);
    /// Tone 0..2: the level the hull lights take their colours from (continuous in a level change; negative: use Color, as the
    /// emergency amber and crimson do); Ripple 0..1: progress of an upshift (the speed gained), carried to the lens as a soft swell
    /// travelling bow -> stern (0: none; downshifts keep the plain smooth deceleration).
    /// </summary>
    public readonly record struct Look(Style Style, float Size, float Glow, float Opacity, Vector3 Color, float Light, float Lens,
        float Motion = 1, float Pulse = 0, float Depth = 0, float Alert = 0, float Tone = -1, float Ripple = 0);

    /// <summary>The fitted ellipsoid in anchor-grid space: model +Z along the travel axis.</summary>
    public readonly record struct Fit(Vector3 Center, Quaternion Orientation, float Scale, int Aspect, Vector3 Axis, float Half);

    private static Feature _feature = null!;
    private static ModelEntity[]? _shells;
    private static ModelEntity[]? _lenses;
    private static int _lensShown = -1;
    // The aurora (warplenspixel.hlsl) is on unless no-aurora.txt lies beside the DLL (A/B comparison without a rebuild).
    private static readonly bool AuroraOn = !File.Exists(Path.Combine(PluginFiles.BesideDll, "no-aurora.txt"));
    // Likewise no-field.txt hides the field shells (lens and lights stay): tells the shells' light from the lens's refraction.
    private static readonly bool FieldOn = !File.Exists(Path.Combine(PluginFiles.BesideDll, "no-field.txt"));
    private static double _alertSince = -1;   // when the emergency look began (the alert grade ramps in from there)
    private static bool _near;           // the camera is inside the assembly (first person)
    private static float _lensWeight;     // the lens's weight in the transparency blend (0: no lens); the field renormalises to it
    private static BoundingBox _box;
    private static PointLightEntity _bow, _stern;
    private static bool _lights;
    private static int _shown = -1;
    private static long _run;
    private static Entity? _grid;
    private static Fit _fit;
    private static Vector3 _axis;
    private static float _opacity = -1;
    private static bool _failed;
    private static readonly object Gate = new();

    public static void Declare(Feature effects) =>
        _feature = Feature.Define("Warp field (native refraction bubble)", _ => { }, effects);

    public static bool Available => _feature.On && !_failed;

    public static bool Active { get { lock (Gate) return _shells != null; } }

    /// <summary>Server thread, at the charge: the assembly bounds in the anchor grid's local space.</summary>
    public static BoundingBox Measure(Entity anchor, IEnumerable<Entity> grids) => _feature.Run(() =>
    {
        var box = BoundingBox.Invalid;
        var anchorPose = anchor.Data.GetWorldTransform();
        foreach (var grid in grids)
            if (grid.Data.TryGet<BoundingBoxData>(out var bounds) && grid.Data.TryGet<WorldTransform>(out var pose))
                box.Include(bounds.BoundingBox.Transform((Matrix)(RelativeTransform)WorldTransform.GetRelativeTransform(pose, anchorPose)));
        return box;
    }, BoundingBox.Invalid);

    /// <summary>
    /// Smallest model ellipsoid (aspect from <see cref="BubbleAssets.Aspects"/>) holding the box with margin: the cross radius
    /// covers the box cross-section diagonal by 20 % + 2 m, the length then covers the box corners.
    /// </summary>
    public static Fit FitTo(BoundingBox box, Vector3 axis)
    {
        axis = Vector3.Normalize(axis);
        var h = box.HalfExtents;
        float along = MathF.Abs(axis.X) * h.X + MathF.Abs(axis.Y) * h.Y + MathF.Abs(axis.Z) * h.Z;
        float cross = MathF.Sqrt(MathF.Max(0, h.LengthSquared() - along * along));
        float radius = 1.2f * cross + 2f;
        float length = along / MathF.Sqrt(1 - cross * cross / (radius * radius)) + 2f;
        int aspect = BubbleAssets.Aspects.Length - 1;
        for (int i = 0; i < BubbleAssets.Aspects.Length; i++)
            if (BubbleAssets.Aspects[i] >= length / radius) { aspect = i; break; }
        float scale = MathF.Max(length, BubbleAssets.Aspects[aspect] * radius);
        return new Fit(box.Center, Orientation(axis), scale, aspect, axis, along);
    }

    private static Quaternion Orientation(Vector3 axis) => Vector3.Dot(Vector3.UnitZ, axis) < -0.9999f
        ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI)
        : Quaternion.CreateFromTwoVectors(Vector3.UnitZ, axis);

    /// <summary>Client thread, every frame of a run. Null look: the field is gone.</summary>
    public static void Show(long run, Entity? clientCockpit, BoundingBox box, Vector3D direction, Look? look)
    {
        lock (Gate)
        {
            if (look == null || !Available)
            {
                ReleaseLocked();
                return;
            }
            Guarded(() => ShowLocked(run, clientCockpit, box, direction, look.Value));
        }
    }

    private static void Guarded(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _failed = true;
            try { ReleaseLocked(); } catch (Exception) { }
            Log.Write($"Warp field disabled: {ex.Message}");
        }
    }

    /// <summary>Client thread: keep the current field (an exit or collapse after the run ended) with a new look.</summary>
    public static void Hold(Look? look)
    {
        lock (Gate)
        {
            if (_shells == null)
                return;
            if (look == null || _grid == null || !Available)
            {
                ReleaseLocked();
                return;
            }
            Guarded(() => ShowLocked(_run, null, default, default, look.Value));
        }
    }

    public static void Release()
    {
        lock (Gate)
            if (_shells != null)
                Guarded(ReleaseLocked);
    }

    private static void ShowLocked(long run, Entity? clientCockpit, BoundingBox box, Vector3D direction, Look look)
    {
        if (_shells == null || _run != run)
        {
            ReleaseLocked();
            if (clientCockpit == null || !box.IsValid)
                return;
            var grid = clientCockpit.GetTopLevelParent();
            var root = grid.AsInterface<IRenderParent>()?.RenderRootEntity ?? default;
            if (!root.IsValid)
                return;
            _grid = grid;
            _run = run;
            Create(root, box, LocalAxis(grid, direction));
        }
        else if (direction != default)
        {
            var axis = LocalAxis(_grid!, direction);
            if (Vector3.Dot(axis, _axis) < 0.9998f)     // re-aimed: same aspect, new orientation
            {
                _axis = axis;
                _fit = _fit with { Orientation = Orientation(axis), Axis = axis };
                foreach (var shell in _shells!)
                    shell.UpdateTransform(new RelativeTransform(_fit.Center, _fit.Orientation));
                PlaceLights();
            }
        }

        int style = (int)look.Style;
        if (style != _shown)
        {
            if (_shown >= 0)
                _shells![_shown].SetRenderFlags(RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
            _shells![style].SetRenderFlags(RenderFlags.Visible | RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
            _shown = style;
            _opacity = -1;
        }
        PlaceLens(look);
        var shellNow = _shells![style];
        float glow = Math.Clamp(look.Glow, 0, 1);
        var c = look.Color * glow;
        // Whole model units only: the field shader reads a Scale fraction of .5 / .75 as the threat modes. A continuous size here
        // (it breathes every frame) crossed that fraction and flipped the ship field in and out of threat mode: the blinking.
        shellNow.SetEntityCustomData(new SafeZoneMeshData(MathF.Max(1f, MathF.Floor(_fit.Scale * look.Size / BubbleAssets.ModelUnit)),
            new ColorSRGB(c.X, c.Y, c.Z, _lensWeight)));
        float opacity = FieldOn ? Math.Clamp(look.Opacity, 0, 1) : 0;
        if (MathF.Abs(opacity - _opacity) > 0.02f || opacity is 0 or 1 && opacity != _opacity)
        {
            shellNow.SetOpacity(opacity);
            _opacity = opacity;
        }
        if (_lights)
        {
            // Softer than the hull-lighting prototype: in first person the light also washed the canopy glass with the colour.
            // The envelope (look.Light) is the approved one; the level's two light colours and a slow drift only vary it around
            // its mean: the stern lags the bow, so the variation flows with the aurora (bow -> stern).
            double now = Now;
            float envelope = look.Light * glow * opacity * (60 + 4 * _fit.Scale) * (_near ? LightFirstPerson : LightExternal);
            float vary = look.Tone >= 0 ? LightVariation : 0;
            _bow.SetParameters(HullLight(look, 0.5f + 0.5f * Shimmer(now, LightRate)) * (envelope * (1 + vary * Shimmer(now + 3.7, LightRate * 1.3))));
            _stern.SetParameters(HullLight(look, 0.5f + 0.5f * Shimmer(now - LightLag, LightRate)) *
                (envelope * (1 + vary * Shimmer(now + 3.7 - LightLag, LightRate * 1.3))));
            PlaceLights(now);
        }
    }

    // The lens follows the camera in grid space (render camera, so it also holds for an external camera). Reach: beyond every
    // corner of the assembly with a margin; geometry nearer is the ship and the shader leaves it alone. From outside the
    // assembly the sphere sits at the reach; with the camera inside it (first person) it sits 4 m round the camera, because
    // the transparency blend weighs layers by distance and a far lens lost against cockpit glass (the view went dark).
    private const float NearLensRadius = 4;
    private const float LightExternal = 0.75f, LightFirstPerson = 0.15f;    // share of the nominal hull light
    private const float LightVariation = 0.14f;      // intensity drift round the mean (never a flash)
    private const double LightRate = 0.7, LightLag = 1.1;   // rad/s of the slowest drift (the fastest part: about 0.5 Hz); stern delay, s
    private const float LightOrbit = 0.35f;          // the lights circle the axis at this share of the field's cross radius, 0.4 rad/s

    // Hull light colours per level: [0] the body colour, [1] its companion (the drift moves between them).
    private static readonly Vector3[] HullPrimary =
    [
        new(0.08f, 0.85f, 0.70f),   // Warp I: turquoise
        new(0.16f, 0.42f, 1.00f),   // Warp II: electric blue
        new(0.48f, 0.20f, 1.00f),   // Warp III: violet
    ];
    private static readonly Vector3[] HullCompanion =
    [
        new(0.30f, 0.95f, 0.88f),   // aqua
        new(0.20f, 0.85f, 1.00f),   // cyan
        new(0.72f, 0.62f, 1.00f),   // lavender
    ];

    /// <summary>Linear hull light colour: the level's colours blended by the drift (emergency and unknown tones: the look colour).</summary>
    private static ColorLinear HullLight(Look look, float drift)
    {
        var colour = look.Color;
        if (look.Tone >= 0)
        {
            float tone = Math.Clamp(look.Tone, 0, 2.0f);
            int i = Math.Min(1, (int)tone);
            float f = tone - i;
            colour = Vector3.Lerp(Vector3.Lerp(HullPrimary[i], HullPrimary[i + 1], f), Vector3.Lerp(HullCompanion[i], HullCompanion[i + 1], f), drift);
        }
        return new ColorSRGB(colour.X, colour.Y, colour.Z).ToLinear();
    }

    private static float Srgb(float linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        return linear <= 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
    }

    private static float OitWeight(float z) => Math.Clamp(MathF.Pow(1 / (1 + z / 200), 8), 0.01f, 1);

    private static void PlaceLens(Look look)
    {
        _lensWeight = 0;
        if (_lenses == null || _grid == null)
            return;
        int style = (int)look.Style;
        float strength = Math.Clamp(look.Lens, 0, 1);
        var settings = RenderEngineComponent.Instance?.RenderContracts.GetSettings();
        bool valid = settings != null && settings.CameraTransform.IsValidAndRotationIsNormalized();
        _near = valid && _box.GetInflated(3).Contains((Vector3)WorldTransform.GetRelativeTransform(settings!.CameraTransform,
            _grid.Data.GetWorldTransform()).Position);
        bool show = strength > 0.01f && valid;
        if (!show || style != _lensShown)
        {
            if (_lensShown >= 0)
                _lenses[_lensShown].SetRenderFlags(RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
            _lensShown = -1;
        }
        if (!show)
            return;
        var camera = (Vector3)WorldTransform.GetRelativeTransform(settings!.CameraTransform, _grid.Data.GetWorldTransform()).Position;
        float reach = 0;
        Span<Vector3> corners = stackalloc Vector3[8];
        _box.GetCorners(corners);
        foreach (var corner in corners)
            reach = MathF.Max(reach, Vector3.Distance(camera, corner));
        float radius = 1.4f * reach + 250;
        bool near = _near;
        var lens = _lenses[style];
        if (_lensShown < 0)
        {
            lens.SetRenderFlags(RenderFlags.Visible | RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
            _lensShown = style;
        }
        lens.UpdateTransform(new RelativeTransform(camera, _fit.Orientation));
        // Per-frame lens parameters ride in the entity colour (see warplenspixel.hlsl): r motion, g pulse (alert on the emergency
        // lens), b depth, a strength.
        // (see below)
        // Fraction of the reach: 0.5 aurora flag, plus 0.49 x the upshift ripple progress (the radius error is at most 0.12 m).
        float units = MathF.Round(radius / BubbleAssets.ModelUnit) + (AuroraOn ? 0.5f : 0) + 0.49f * Math.Clamp(look.Ripple, 0, 0.99f);
        lens.SetEntityCustomData(new SafeZoneMeshData(near ? -units : units,
            new ColorSRGB(Srgb(Math.Clamp(look.Motion, 0, 1)),
                Srgb(style == (int)Style.Emergency ? Math.Clamp(look.Alert, 0, 1) : Math.Clamp(look.Pulse, -1, 1) * 0.5f + 0.5f),
                Srgb(Math.Clamp(look.Depth, 0, 3) / 3), strength)));
        _lensWeight = OitWeight(near ? NearLensRadius : radius);
    }

    private static Vector3 LocalAxis(Entity grid, Vector3D direction)
    {
        var q = grid.Data.GetWorldTransform().Orientation;
        var local = Vector3.Transform((Vector3)direction, Quaternion.Inverse(q));
        return local.LengthSquared() > 1e-6f ? Vector3.Normalize(local) : Vector3.UnitZ;
    }

    private static void Create(RootEntity root, BoundingBox box, Vector3 axis)
    {
        var contracts = RenderEngineComponent.Instance.RenderContracts;
        _axis = axis;
        _fit = FitTo(box, axis);
        _box = box;
        var local = new RelativeTransform(_fit.Center, _fit.Orientation);
        var shells = new ModelEntity[BubbleAssets.Models.Length];
        for (int s = 0; s < shells.Length; s++)
        {
            // Hidden until shown; SkipCulling because the shader scales the unit model (the culling bounds do not know it).
            shells[s] = contracts.CreateModelEntity($"SubspaceField{(Style)s}", new ResourceHandle(BubbleAssets.Models[s][_fit.Aspect]),
                local, root, RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
        }
        _shells = shells;
        _shown = -1;
        var lenses = new ModelEntity[BubbleAssets.Lens.Length];
        for (int s = 0; s < lenses.Length; s++)
            lenses[s] = contracts.CreateModelEntity($"SubspaceLens{(Style)s}", new ResourceHandle(BubbleAssets.Lens[s]),
                local, root, RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
        _lenses = lenses;
        _lensShown = -1;
        _opacity = -1;
        try
        {
            // Field light on the hull: two shadowless lights on the travel axis, just past the bow and the stern.
            float falloff = Math.Clamp(_fit.Scale / 12, 1, 8);
            _bow = contracts.CreatePointLightEntity("SubspaceFieldBow", default, RelativeTransform.Identity, root,
                falloffMultiplier: falloff, castShadows: false);
            _stern = contracts.CreatePointLightEntity("SubspaceFieldStern", default, RelativeTransform.Identity, root,
                falloffMultiplier: falloff, castShadows: false);
            _lights = true;
            PlaceLights();
        }
        catch (Exception ex)
        {
            _lights = false;
            Log.Write($"Warp field lights unavailable: {ex.Message}");
        }
        Log.Write($"Warp field: aspect {BubbleAssets.Aspects[_fit.Aspect]}, major semi-axis {_fit.Scale:F1} m, centre {_fit.Center}");
    }

    private static void PlaceLights() => PlaceLights(Now);

    // Past the bow and the stern, circling the axis in opposite phase: the light slowly sweeps over the hull.
    private static void PlaceLights(double now)
    {
        if (!_lights)
            return;
        float reach = _fit.Half + 0.35f * MathF.Max(0, _fit.Scale - _fit.Half);
        float orbit = LightOrbit * _fit.Scale / BubbleAssets.Aspects[_fit.Aspect];
        float angle = (float)(now * 0.4 % (2 * Math.PI));
        var side = Vector3.Transform(Vector3.UnitX, _fit.Orientation) * MathF.Cos(angle) + Vector3.Transform(Vector3.UnitY, _fit.Orientation) * MathF.Sin(angle);
        _bow.UpdateTransform(new RelativeTransform(_fit.Center + _fit.Axis * reach + side * orbit));
        _stern.UpdateTransform(new RelativeTransform(_fit.Center - _fit.Axis * reach - side * orbit));
    }

    // ------------------------------------------------------------------ obstruction highlight
    // A world-space red contact field round the point where the route probe found the obstruction: the Emergency field model as a
    // sphere, in the field shader's threat mode (Scale fraction .5): nearly invisible in free space, glowing where it meets
    // geometry (depth-aware, so it follows any surface: asteroid, planet, ship, station; nothing is modified), expanding scan
    // rings on a steady cadence with brighter peaks and softer intervals, renormalised against the warp lens so it stays
    // visible through the collapsing field. Any failure here disables only this highlight.
    private static RootEntity _threatRoot;
    private static ModelEntity _threatModel, _threatBase;
    private static bool _threatOn, _threatFailed;

    public static bool ThreatActive { get { lock (Gate) return _threatOn; } }

    public static void ShowThreat(Vector3D point, double since, float fade)
    {
        lock (Gate)
        {
            if (!_feature.On || _threatFailed || fade <= 0.001f)
                return;
            try
            {
                var contracts = RenderEngineComponent.Instance.RenderContracts;
                if (!_threatOn)
                {
                    _threatRoot = contracts.CreateRootEntity("SubspaceThreat", new WorldTransform(point));
                    _threatModel = contracts.CreateModelEntity("SubspaceThreatField", new ResourceHandle(BubbleAssets.Models[(int)Style.Emergency][0]),
                        RelativeTransform.Identity, _threatRoot, RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
                    _threatModel.SetRenderFlags(RenderFlags.Visible | RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
                    _threatModel.SetOpacity(1f);
                    _threatBase = contracts.CreateModelEntity("SubspaceThreatBase", new ResourceHandle(BubbleAssets.Models[(int)Style.Emergency][0]),
                        RelativeTransform.Identity, _threatRoot, RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
                    _threatBase.SetRenderFlags(RenderFlags.Visible | RenderFlags.SkipCulling | RenderFlags.ForceHighestLOD);
                    _threatBase.SetOpacity(1f);
                    _threatOn = true;
                    Log.Write($"Threat highlight on at {point}, camera distance {(point - contracts.GetSettings().CameraTransform.Position).Length():F0} m");
                }
                _threatRoot.UpdateTransform(new WorldTransform(point));
                double distance = (point - contracts.GetSettings().CameraTransform.Position).Length();
                float radius = (float)Math.Clamp(distance * ThreatRadiusPerMetre, ThreatMinRadius, ThreatMaxRadius);
                // A rapid first scan, then one every 1.3 s: the ring sweeps out over the surface and fades; a steady trace remains.
                double cycle = since < 0.6 ? since / 0.6 : (since - 0.6) % 1.6 / 1.6;
                float ring = 0.2f + 0.8f * MathF.Pow((float)cycle, 0.7f);
                float peak = Smooth(cycle / 0.12) * MathF.Pow(1 - (float)cycle, 1.3f);
                float glow = (0.35f + 0.65f * peak) * Smooth(since / 0.15) * fade;
                float units = MathF.Floor(radius * ring / ModelUnitThreat) + 0.5f;      // fraction .5: the scan ring (narrow contact band)
                var colour = new Vector3(1.00f, 0.10f, 0.06f) * glow;
                _threatModel.SetEntityCustomData(new SafeZoneMeshData(MathF.Max(units, 1.5f), new ColorSRGB(colour.X, colour.Y, colour.Z, 1f)));
                // Fraction .75: the baseline, a fixed sphere with a band as wide as its radius: everything of the obstacle inside it
                // keeps a steady red glow between the pulses (stronger the nearer the surface is to the sphere's front).
                var steady = new Vector3(1.00f, 0.10f, 0.06f) * (ThreatBaseline * Smooth(since / 0.3) * fade);
                _threatBase.SetEntityCustomData(new SafeZoneMeshData(MathF.Floor(radius / ModelUnitThreat) + 0.75f, new ColorSRGB(steady.X, steady.Y, steady.Z, 1f)));
            }
            catch (Exception ex)
            {
                _threatFailed = true;
                try { ReleaseThreatLocked(); } catch (Exception) { }
                Log.Write($"Threat highlight disabled: {ex.Message}");
            }
        }
    }

    public static void ReleaseThreat()
    {
        lock (Gate)
            if (_threatOn)
                try { ReleaseThreatLocked(); } catch (Exception ex) { _threatFailed = true; Log.Write($"Threat highlight release: {ex.Message}"); }
    }

    private const float ThreatRadiusPerMetre = 0.015f, ThreatMinRadius = 60, ThreatMaxRadius = 350, ThreatBaseline = 0.45f, ModelUnitThreat = BubbleAssets.ModelUnit;

    private static void ReleaseThreatLocked()
    {
        _threatOn = false;
        if (_threatModel.IsValid)
            _threatModel.Dispose();
        if (_threatBase.IsValid)
            _threatBase.Dispose();
        if (_threatRoot.IsValid)
            _threatRoot.Dispose();
    }

    // Clears the state first, so a failing render call cannot leave it half released (a retry is a no-op).
    private static void ReleaseLocked()
    {
        var shells = _shells;
        var lenses = _lenses;
        bool lights = _lights;
        _shells = null;
        _lenses = null;
        _lensShown = -1;
        _lights = false;
        _grid = null;
        _shown = -1;
        _run = 0;
        foreach (var entity in (shells ?? []).Concat(lenses ?? []))
            if (entity.IsValid)
                entity.Dispose();
        if (lights)
        {
            _bow.Dispose();
            _stern.Dispose();
        }
    }

    // ------------------------------------------------------------------ looks (pure, per phase)

    private static readonly Vector3[] LevelColor =
    [
        new(0.38f, 0.84f, 1.00f),   // I: cyan (subtle: the field shows mostly through the lens)
        new(0.30f, 0.55f, 1.00f),   // II: electric blue
        new(0.48f, 0.20f, 1.00f),   // III: deep violet (the field shades it into electric blue, white only in peaks)
    ];
    private static readonly Vector3 Amber = new(1.00f, 0.62f, 0.16f), Red = new(1.00f, 0.18f, 0.10f);

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    private static float Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return (float)(t * t * (3 - 2 * t));
    }

    // Irregular, non-repeating shimmer: incommensurate sines.
    private static float Shimmer(double t, double rate) =>
        (float)(0.5 * Math.Sin(t * rate) + 0.3 * Math.Sin(t * rate * 2.718 + 1.3) + 0.2 * Math.Sin(t * rate * 5.13 + 0.4));

    /// <summary>
    /// Charging: no shell. A faint field gathers and the background builds up with the countdown (refraction, gravitational
    /// bulge, first streaks, first trace of the grade); the light stays off the hull.
    /// </summary>
    public static Look Charging(int level, double progress)
    {
        double t = Now;
        float p = Smooth(progress);
        return new Look(Style.Form, 1.10f - 0.10f * p, 0.03f + 0.20f * p + 0.02f * Shimmer(t, 9), 0.15f + 0.25f * p,
            LevelColor[Math.Clamp(level, 0, 2)], 0.16f * p * p, 0.15f + 0.55f * p * p, Motion: 0.35f + 0.65f * p,
            Depth: 0.30f * p + 0.50f * p * p, Tone: Math.Clamp(level, 0, 2));     // the last second brings faint aurora and the first delicate streaks
    }

    // Subspace depth from the actual speed: 0 at rest, 1 / 2 / 3 at the Warp I / II / III speeds, linear between.
    public static float DepthOf(double speed) =>
        speed <= 0 ? 0 : speed < 3000 ? (float)(speed / 3000) : speed < 10000 ? (float)(1 + (speed - 3000) / 7000)
        : speed < 30000 ? (float)(2 + (speed - 10000) / 20000) : 3;

    /// <summary>
    /// Travel. engaged: seconds since the first transit step (the engagement audio starts there); fraction: speed / level speed.
    /// Engagement: a rapid expansion overshoot and flash; then each level breathes at its own pace.
    /// </summary>
    public static Look Travel(int level, double engaged, float fraction, bool braking, bool emergency, float depth)
    {
        double t = Now;
        level = Math.Clamp(level, 0, 2);
        if (emergency)
        {
            // Unstable and collapsing: jittering, shrinking size, amber/crimson wisps, the sky turning dark amber and crimson.
            if (_alertSince < 0)
                _alertSince = t;
            float alert = Smooth((t - _alertSince) / 0.5);
            float flicker = 0.5f + 0.5f * Shimmer(t, 23);
            float collapsing = 1 - Math.Clamp(fraction, 0, 1);
            return new Look(Style.Emergency, (1 - 0.2f * collapsing) + 0.05f * Shimmer(t, 31), 0.3f + 0.35f * flicker,
                0.5f + 0.2f * Shimmer(t, 17), Vector3.Lerp(Amber, Red, 0.5f + 0.5f * Shimmer(t, 7)), 0.25f + 0.25f * flicker,
                0.7f + 0.3f * flicker, Depth: depth, Alert: alert);
        }
        _alertSince = -1;
        float pulse = engaged < 0.12 ? (float)(engaged / 0.12) : (float)Math.Exp(-(engaged - 0.12) / 0.45);
        float rate = 1.1f + 0.7f * level;
        float breathe = 0.012f * (1 + level) * Shimmer(t, rate);
        if (braking)
        {
            float f = Math.Clamp(fraction, 0, 1);
            return new Look(f > 0.25f ? (Style)(level + 1) : Style.Form, 0.9f + 0.1f * f + breathe, 0.35f + 0.6f * f,
                0.45f + 0.55f * f, LevelColor[level], 0.5f * f, 0.3f + 0.6f * f, Depth: depth, Tone: level);
        }
        return new Look((Style)(level + 1), 1 + 0.22f * pulse + breathe,
            0.72f + 0.18f * Math.Clamp(fraction, 0, 1) + 0.25f * pulse + 0.05f * Shimmer(t, 3 + 2 * level), 1,
            LevelColor[level], 0.6f + 0.6f * pulse, Math.Min(1, 0.8f + 0.2f * Math.Clamp(fraction, 0, 1) + 0.4f * pulse), Depth: depth, Tone: level);
    }

    /// <summary>
    /// A warp-level change in travel: the two levels' travel looks blend by mix (the actual speed's progress). Halfway (dip) the
    /// field contracts and dims like the start of an exit (down) or swells slightly (up); the style changes at the bottom of that
    /// dip, then the field re-forms at the new level. Never collapses, no emergency grade.
    /// </summary>
    public static Look Shift(int from, int to, double engaged, float fromFraction, float toFraction, float mix, float dip, bool down, float depth)
    {
        var a = Travel(from, engaged, fromFraction, false, false, depth);
        var b = Travel(to, engaged, toFraction, false, false, depth);
        float k = Math.Clamp(mix, 0, 1), dim = 1 - (down ? 0.45f : 0.3f) * dip;
        static float L(float x, float y, float k) => x + (y - x) * k;
        return new Look(k < 0.5f ? a.Style : b.Style, L(a.Size, b.Size, k) * (1 + (down ? -0.08f : 0.04f) * dip),
            L(a.Glow, b.Glow, k) * dim, L(a.Opacity, b.Opacity, k) * dim, Vector3.Lerp(a.Color, b.Color, k), L(a.Light, b.Light, k) * dim,
            L(a.Lens, b.Lens, k) * dim, L(a.Motion, b.Motion, k), L(a.Pulse, b.Pulse, k) + (down ? -0.25f : 0.15f) * dip, depth, Tone: L(from, to, k), Ripple: down ? 0 : k);
    }

    // ---- Exit sequence: one timeline for audio and visuals. te: seconds since the exit sound started (WarpEffects takes the
    // audio start as the clock). impact: the first bass impact in that sound, read from the audio file. The second beat
    // is the physical stop (the game's own sound at the stop lands SecondImpactLag after it, measured on a recording);
    // the collapse starts there. The sequence outlives the run: braking and control return are never delayed by it.
    public const double SecondImpactLag = 0.28, TailAfterCollapse = 1.5;

    /// <summary>When the final collapse starts (te). physicalEnd: te of the physical stop, null while still braking.</summary>
    public static double CollapseAt(double impact, double? physicalEnd, double te) =>
        physicalEnd is { } end ? Math.Max(end + SecondImpactLag, impact + 0.4) : Math.Max(impact + 0.95, te + 0.3);

    /// <summary>Total length of the sequence once the stop is known.</summary>
    public static double ExitLength(double impact, double physicalEnd) => CollapseAt(impact, physicalEnd, 0) + TailAfterCollapse;

    // A compression beat: squeezes at once on the impact, rebounds past neutral, settles (damped).
    private static float Beat(double dt, float amplitude)
    {
        if (dt < -0.03)
            return 0;
        float d = (float)Math.Max(0, dt);
        return amplitude * Smooth((dt + 0.03) / 0.03) * MathF.Exp(-d / 0.3f) * MathF.Cos(2 * MathF.PI * d / 0.9f);
    }

    /// <summary>
    /// A normal exit (Warp I-III keep their style throughout: no jump to a weaker one). Decompression: turbulence, flow and
    /// star smear ease out independently while the bubble contracts and destabilises; first impact: a refractive compression
    /// wave; stop: the field collapses and space rebounds; then refraction and the last wisps fade with the audio tail. Null: done.
    /// </summary>
    public static Look? Exit(int level, double te, double impact, double? physicalEnd)
    {
        level = Math.Clamp(level, 0, 2);
        double t = Now;
        impact = Math.Max(0.5, impact);
        double collapseAt = CollapseAt(impact, physicalEnd, te);
        double u = te - collapseAt;
        if (physicalEnd != null && u > TailAfterCollapse)
            return null;
        float e1 = Smooth(te / impact), e2 = Smooth((te - impact) / 0.9);
        float collapse = u <= 0 ? 0 : Smooth(u / 0.6);
        float tail = u <= 0 ? 1 : 1 - Smooth(u / TailAfterCollapse);
        float emission = (1 - 0.6f * e1 - 0.3f * e2) * (u <= 0 ? 1 : 1 - Smooth(u / 0.8));
        float squeeze = MathF.Max(0, Beat(te - impact, 1));
        float size = (1 - 0.08f * e1 - 0.05f * squeeze) * (1 - 0.35f * collapse) + 0.03f * e1 * (1 - collapse) * Shimmer(t, 19);
        return new Look((Style)(level + 1), size, 0.9f * emission, Math.Clamp(1 - 0.4f * e1 - 0.3f * e2, 0, 1) * (u <= 0 ? 1 : 1 - Smooth(u / 0.9)),
            LevelColor[level], 0.6f * (1 - 0.7f * e1) * tail, (1 - 0.25f * e1 - 0.35f * e2) * tail,
            Motion: Math.Max(0, 1 - 0.85f * e1 - 0.15f * e2), Pulse: Math.Clamp(Beat(te - impact, 0.85f) + Beat(u, 1), -1, 1),
            Depth: (level + 1) * Math.Max(0, 1 - 0.6f * e1 - 0.15f * e2) * tail, Tone: level);     // grade and aurora linger into the audio tail
    }

    /// <summary>After the run: an exit contracts and fades; a cancel dissolves; a hard stop collapses unstably. Null: done.</summary>
    public static Look? Ending(UndertowEnd kind, int level, bool emergency, double since)
    {
        double t = Now;
        level = Math.Clamp(level, 0, 2);
        if (kind == UndertowEnd.HardStop || emergency)
        {
            const double d = 1.5;    // the collapse takes its time: the wisps gutter out instead of vanishing
            if (since > d)
                return null;
            float k = (float)(since / d);
            float flicker = 0.5f + 0.5f * Shimmer(t, 29);
            return new Look(Style.Emergency, 1 - 0.45f * k * k + 0.04f * Shimmer(t, 37), (1 - k) * (0.3f + 0.3f * flicker), 1 - k * k,
                Vector3.Lerp(Amber, Red, 0.4f + 0.6f * k), (1 - k) * 0.4f * flicker, (1 - k) * (0.5f + 0.5f * flicker),
                Motion: 1 - k, Depth: (level + 1) * (1 - k), Alert: 1 - k * k);
        }
        double length = kind == UndertowEnd.Cancel ? 0.8 : 1.3;
        if (since > length)
            return null;
        float e = Smooth(since / length);
        return new Look(Style.Form, 1 - 0.25f * e, 0.2f * (1 - e), 1 - e, LevelColor[level], 0.1f * (1 - e),
            (kind == UndertowEnd.Cancel ? 0.3f : 0.8f) * (1 - e), Motion: 1 - e, Depth: 0.3f * (1 - e), Tone: level);
    }
}
