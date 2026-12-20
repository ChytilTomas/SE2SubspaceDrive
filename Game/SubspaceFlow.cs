using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Render.EngineComponents;
using SE2Core;
using Matrix = Avalonia.Matrix;
using Vector3D = Keen.VRage.Library.Mathematics.Vector3D;

namespace SE2SubspaceDrive.Game;

internal sealed class SubspaceFlow : Control
{
    private const int TextureWidth = 256;
    private const int TextureHeight = 32;
    // Per-level identity: (streaks, ribbons, length, edge colour). I cyan, II deep blue, III violet/white, red-shift amber.
    private static readonly (int Streaks, int Ribbons, double Length)[] Style = [(18, 0, 0.8), (30, 6, 1.0), (44, 6, 1.15)];
    private static readonly WriteableBitmap[] Glows =
        [CreateGlow(70, 220, 255), CreateGlow(40, 96, 255), CreateGlow(176, 96, 255), CreateGlow(255, 140, 56)];
    private WriteableBitmap _glow = Glows[0];
    private int _level;
    private bool _emergency;
    private double _charge = -1;
    private readonly Action<TimeSpan> _animate;
    private TopLevel? _host;
    private long _run;
    private long _sampleTime;
    private bool _framePending;
    private bool _failed;
    private Vector3D _direction;
    private double _phase;
    private double _phaseRate;
    private double _strength;

    public SubspaceFlow() => _animate = Animate;

    public void Show(TopLevel host, long run, Vector3D direction, double phase, double speed, double strength, bool paused,
        int level, bool emergency, double charge)
    {
        _level = Math.Clamp(level, 0, 2);
        _emergency = emergency;
        _charge = charge;
        _glow = Glows[emergency ? 3 : _level];
        if (_failed)
            return;
        if (_run != run || _phase != phase)
        {
            _run = run;
            _phase = phase;
            _sampleTime = Stopwatch.GetTimestamp();
        }
        _host = host;
        _direction = direction;
        _phaseRate = paused ? 0 : speed * 0.00016 + 0.45;
        _strength = strength;
        IsVisible = true;
        InvalidateVisual();
        RequestFrame();
    }

    public void Hide()
    {
        _host = null;
        IsVisible = false;
    }

    private void RequestFrame()
    {
        if (_host == null || _framePending)
            return;
        _framePending = true;
        _host.RequestAnimationFrame(_animate);
    }

    private void Animate(TimeSpan _)
    {
        _framePending = false;
        if (_host == null || !WarpEffects.IsCurrentRun(_run))
            return;
        InvalidateVisual();
        RequestFrame();
    }

    public override void Render(DrawingContext context)
    {
        if (_failed || _host == null || !WarpEffects.IsCurrentRun(_run))
            return;
        if (_charge >= 0)
        {
            try
            {
                DrawCharge(context);
            }
            catch (Exception ex)
            {
                _failed = true;
                Hide();
                Log.Write($"Subspace charge ring disabled: {ex.Message}");
            }
            return;
        }

        double width = Bounds.Width;
        double height = Bounds.Height;
        var settings = RenderEngineComponent.Instance?.RenderContracts.GetSettings();
        if (width <= 0 || height <= 0 || settings == null)
            return;
        var camera = settings.CameraTransform;
        if (!camera.IsValidAndRotationIsNormalized())
            return;

        // Project travel against the current render camera, with no world positions or spawned objects.
        var travel = Vector3.Transform((Vector3)_direction, Quaternion.Inverse(camera.Orientation));
        double facing = Math.Clamp(-travel.Z, -1, 1);
        double fov = Math.Clamp(settings.CameraFov, 0.4, 2.4);
        double focal = height * 0.5 / Math.Tan(fov * 0.5);
        double depth = Math.Max(0.55, Math.Abs(facing));
        double sign = facing < 0 ? -1 : 1;
        var center = new Point(width * 0.5 + Math.Clamp(focal * travel.X * sign / depth, -0.24 * width, 0.24 * width),
            height * 0.5 - Math.Clamp(focal * travel.Y * sign / depth, -0.24 * height, 0.24 * height));
        var drift = new Vector(-travel.X * width * 0.52, travel.Y * height * 0.52) * (1 - Math.Abs(facing));
        double phase = _phase + Math.Min(0.035, Stopwatch.GetElapsedTime(_sampleTime).TotalSeconds) * _phaseRate;
        var projection = new FlowProjection(center, drift, width, height, facing);

        try
        {
            var style = Style[_level];
            for (int i = 0; i < style.Streaks + style.Ribbons; i++)
                DrawStreak(context, projection, phase, i, i < style.Ribbons, style.Length);
            if (_level == 2 && !_emergency)
                DrawEdgePulse(context, width, height);
        }
        catch (Exception ex)
        {
            _failed = true;
            Hide();
            Log.Write($"Subspace sprites disabled: {ex.Message}");
        }
    }

    private void DrawStreak(DrawingContext context, FlowProjection projection, double phase, int index, bool haze, double scale)
    {
        double seed = Fraction(index * 0.61803398875);
        // Ribbons: wide, slow and swirling around the travel axis; streaks: thin and straight.
        double angle = index * 2.39996323 + 0.22 * Math.Sin(index * 4.7) + phase * (haze ? 0.11 : 0.025);
        double age = Fraction(seed + phase * (haze ? 0.12 : 0.32 + 0.08 * (index % 5)));
        double length = (0.20 + 0.26 * _strength) * (0.76 + 0.38 * seed) * scale * (_emergency ? 0.6 : 1) * (haze ? 1.5 : 1);
        var head = projection.At(angle, age, seed);
        var tail = projection.At(angle, age - length, seed);
        var line = new Vector(head.X - tail.X, head.Y - tail.Y);
        double span = line.Length;
        if (span < 3)
            return;

        double edge = projection.PeripheralMask(tail, head);
        double fade = Smooth(0, 0.15, age) * (1 - Smooth(0.72, 1, age));
        double alpha = _strength * edge * fade * (haze ? 0.16 : _level == 0 ? 0.7 : 0.93);
        if (alpha < 0.01)
            return;

        double thickness = (haze ? 30 + 40 * _strength : (_level == 0 ? 4 : 5) + 9 * _strength) *
            (0.72 + 0.55 * seed) * projection.Height / 1080.0;
        double angleOnScreen = Math.Atan2(line.Y, line.X);
        using (context.PushOpacity(alpha))
        using (context.PushTransform(Matrix.CreateRotation(angleOnScreen) * Matrix.CreateTranslation(tail.X, tail.Y)))
            context.DrawImage(_glow, new Rect(0, -thickness * 0.5, span, thickness));
    }

    // Warp III: soft violet energy breathing along the screen edges (0.5 Hz, never above ~25% alpha: no flashing).
    private void DrawEdgePulse(DrawingContext context, double width, double height)
    {
        double breathe = 0.5 + 0.5 * Math.Sin(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency * Math.PI);
        double alpha = _strength * (0.10 + 0.14 * breathe);
        double thick = height * 0.20;
        using (context.PushOpacity(alpha))
        {
            context.DrawImage(_glow, new Rect(0, -thick * 0.5, width, thick));
            context.DrawImage(_glow, new Rect(0, height - thick * 0.5, width, thick));
            using (context.PushTransform(Matrix.CreateRotation(Math.PI / 2)))
            {
                context.DrawImage(_glow, new Rect(0, -thick * 0.5, height, thick));
                context.DrawImage(_glow, new Rect(0, -width - thick * 0.5, height, thick));
            }
        }
    }

    // Charging: a ring of short glow segments tightening toward the HUD centre with the 3-2-1 countdown.
    private void DrawCharge(DrawingContext context)
    {
        const int Segments = 28;
        double c = Math.Clamp(_charge, 0, 1);
        double w = Bounds.Width, h = Bounds.Height;
        double radius = Math.Min(w, h) * (0.46 - 0.18 * Smooth(0, 1, c));
        double alpha = _strength * (0.18 + 0.42 * c);
        double spin = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency * 0.25;
        double span = 2 * Math.PI * radius / Segments * 0.55;
        double thick = (4 + 5 * c) * h / 1080.0;
        using (context.PushOpacity(alpha))
            for (int i = 0; i < Segments; i++)
            {
                double a = spin + i * 2 * Math.PI / Segments;
                var at = new Point(w * 0.5 + Math.Cos(a) * radius, h * 0.5 + Math.Sin(a) * radius);
                using (context.PushTransform(Matrix.CreateTranslation(-span * 0.5, 0) * Matrix.CreateRotation(a + Math.PI / 2) *
                    Matrix.CreateTranslation(at.X, at.Y)))
                    context.DrawImage(_glow, new Rect(0, -thick * 0.5, span, thick));
            }
    }

    private static double Fraction(double value) => value - Math.Floor(value);

    private static double Smooth(double from, double to, double value)
    {
        double t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private readonly record struct FlowProjection(Point Center, Vector Drift, double Width, double Height, double Facing)
    {
        public Point At(double angle, double time, double seed)
        {
            double depth = 0.5 + (time - 0.5) * Facing;
            double radius = (0.25 + 0.80 * depth * Math.Abs(depth)) * (0.85 + 0.52 * seed);
            return Center + new Vector(Math.Cos(angle) * Width * 0.73, Math.Sin(angle) * Height * 0.76) * radius +
                Drift * (time - 0.5);
        }

        public double PeripheralMask(Point from, Point to)
        {
            var start = new Vector(2 * from.X / Width - 1, 2 * from.Y / Height - 1);
            var span = new Vector(2 * (to.X - from.X) / Width, 2 * (to.Y - from.Y) / Height);
            double dot = start.X * span.X + start.Y * span.Y;
            double scale = span.SquaredLength > 0 ? Math.Clamp(-dot / span.SquaredLength, 0, 1) : 0;
            return Smooth(0.27, 0.67, (start + span * scale).Length);
        }
    }

    private static WriteableBitmap CreateGlow(int r, int g, int b)
    {
        // Fill once before the game uploads it. Subsequent frames only transform and fade the same texture.
        byte[] pixels = new byte[TextureWidth * TextureHeight * 4];
        for (int y = 0; y < TextureHeight; y++)
        {
            double across = Math.Abs(2.0 * y / (TextureHeight - 1) - 1);
            for (int x = 0; x < TextureWidth; x++)
            {
                double along = (double)x / (TextureWidth - 1);
                double taper = Smooth(0, 0.88, along) * (1 - Smooth(0.88, 1, along));
                double spread = across / (0.54 + 0.46 * along);
                double soft = Math.Exp(-5 * spread * spread) * (1 - Smooth(0.65, 1, across));
                double core = Math.Exp(-55 * spread * spread) * (0.35 + 0.65 * along);
                double white = Math.Clamp(core * 1.15, 0, 1);
                int pixel = 4 * (y * TextureWidth + x);
                pixels[pixel] = (byte)(r + (252 - r) * white);
                pixels[pixel + 1] = (byte)(g + (249 - g) * white);
                pixels[pixel + 2] = (byte)(b + (255 - b) * white);
                pixels[pixel + 3] = (byte)(255 * taper * Math.Min(1, 0.40 * soft + 0.75 * core));
            }
        }

        var bitmap = new WriteableBitmap(new PixelSize(TextureWidth, TextureHeight), new Vector(96, 96),
            PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var buffer = bitmap.Lock();
        Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
        return bitmap;
    }
}
