using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Keen.Game2.Client.UI.HUD.Cockpit;
using Keen.Game2.Client.UI.Library.Controls;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.UI.Shared.Controls.BeveledBorder;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6.5-4: the Subspace Drive panel in the native cockpit HUD's bottom-right stack and the centre 3-2-1 countdown.
/// The server samples one immutable <see cref="HudView"/> (4 Hz idle with the ship looked up at most once a second, 10 Hz
/// in a run from the run's own assembly); the UI only copies it. The countdown changes step only on the engine's own
/// presentation events (<see cref="WarpPresentation"/>); its easing is visual only. Both live inside the native
/// <see cref="CockpitHUDScreen"/>, so they follow its visibility, camera rules and scaling. No overlay window.
/// </summary>
[FeatureDeclarations]
internal static class SubspaceHud
{
    private const string PanelName = "SubspaceDrivePanel", CapName = "SubspaceDriveCap", CountdownName = "SubspaceDriveCountdown", CollisionName = "SubspaceDriveCollision";
    private static Feature _feature = null!;

    /// <summary>UI thread, once per displayed step: Countdown 3/2/1, Waiting, Breach, Cancelled. Phase 7 sounds and the breach effect hook here.</summary>
    public static event Action<PresentationKind, int>? Cue;

    public static void Declare()
    {
        _feature = Feature.Define("Subspace HUD and countdown (Phase 6.5-4)", f =>
        {
            f.NeedMethod(typeof(CockpitHUDScreen), "InitializeComponent", [typeof(bool)]);
            f.NeedProperty(typeof(BeveledBorder), "Bevel");
            f.NeedProperty(typeof(ShadowedTextBlock), "Text");
            f.Postfix(typeof(CockpitHUDScreen), "InitializeComponent", typeof(SubspaceHud), nameof(AfterCockpitHud), args: [typeof(bool)]);
        });
        WarpPresentation.Raised += OnPresentation;
    }

    // ---- server: the HUD sample ------------------------------------------------------------------------------------

    private static HudView? _view, _logged;
    private static Session? _server;
    private static Hooks.HudShip? _ship;
    private static double _shipAt = double.NegativeInfinity;
    private static long _ticks;
    private static volatile bool _wake;
    private static HudView? _pushed;
    /// <summary>UI thread: a new sample is ready (panels update at once instead of on their next tick).</summary>
    private static event Action? Published;

    /// <summary>A panel just appeared (the pilot sat down): look the ship up and sample on the next server tick.</summary>
    private static void Wake() => _wake = true;
    private static bool _failed;

    public static HudView? View => Volatile.Read(ref _view);

    /// <summary>Server tick (DCS thread), after the warp step.</summary>
    public static void ServerTick(Session server, double now)
    {
        if (!_feature.On)
            return;
        try
        {
            if (_server != server || server.IsUnloading)
            {
                (_server, _ship, _shipAt, _logged) = (server, null, double.NegativeInfinity, null);
                Volatile.Write(ref _view, null);
                if (server.IsUnloading)
                    return;
            }
            var run = Hooks.HudRun;
            bool wake = _wake;
            if (wake)
                (_wake, _shipAt) = (false, double.NegativeInfinity);
            if (_ticks++ % (run != null ? 6 : 15) == 0 || wake)
                Publish(Sample(server, now, run));
        }
        catch (Exception ex)
        {
            if (!_failed)
                Log.Write($"Subspace HUD sample failed (logged once): {ex}");
            _failed = true;
        }
    }

    /// <summary>Null: hide the panel (no seated pilot, not Creative solo, or no Subspace Generator block installed on the grid).</summary>
    private static HudView? Sample(Session server, double now, Hooks.HudRunState? run)
    {
        var warp = run?.Settings ?? Hooks.CurrentWarpSettings;
        var (level, name, speed) = run is { } r ? (r.Level, r.Name, r.LevelSpeed) : Hooks.Selected;
        var phase = run is not { } q ? HudPhase.Idle : !q.Started ? HudPhase.Charging : q.Braking ? HudPhase.Braking : HudPhase.Transit;
        var assembly = run?.Assembly;
        var pilot = run?.Pilot;
        string? why = null;
        if (run == null)
        {
            // Ship discovery at most once a second (or when what it found left the scene), never per frame.
            if (now - _shipAt >= 1 || now < _shipAt || _ship is { } s && !Alive(server, s.Assembly, s.Pilot))
            {
                _shipAt = now;
                _ship = Hooks.HudShipFor(server);
            }
            if (_ship is not { HasGenerator: true } ship)
                return null;
            (assembly, pilot, why) = (ship.Assembly, ship.Pilot, ship.Why);
        }
        why ??= Hooks.Disabled;
        if (assembly == null || pilot == null || why != null || !Alive(server, assembly, pilot))
            return SubspaceHudModel.View(new(level, name, speed, phase, 0, false, why ?? "ship unavailable", EnergyMode.Unlimited, 0, 0, 0, false),
                SubspaceEnergy.Settings, warp);
        var e = SubspaceEnergy.Hud(server, assembly, pilot);
        return SubspaceHudModel.View(new(level, name, speed, phase, run?.Speed ?? 0, run?.BrakeReason == SubspaceEnergy.ReserveReached,
            e.Unavailable, e.Mode, e.Stored, e.Capacity, e.Mass, e.Shortfall, SubspaceEnergy.BillLevel), SubspaceEnergy.Settings, warp);
    }

    private static bool Alive(Session server, ShipAssembly? assembly, Entity pilot) =>
        server.IsEntityInScene(pilot) && (assembly == null || assembly.Grids.All(server.IsEntityInScene));

    private static void Publish(HudView? v)
    {
        Volatile.Write(ref _view, v);
        if (Published is { } published && !ReferenceEquals(v, _pushed))
        {
            _pushed = v;
            Dispatcher.UIThread.Post(published, DispatcherPriority.Background);
        }
        if (v == null)
        {
            if (_logged != null)
                DiagLog.Event("hud.view", "hidden (no seated Creative pilot or no Subspace Generator block on the grid)");
            _logged = null;
            return;
        }
        lock (Gate)
            _trail?.Views.Add(v);
        if (_logged is not { } l || l.Level != v.Level || l.Phase != v.Phase || l.Tone != v.Tone || l.Unlimited != v.Unlimited || l.Status != v.Status)
        {
            _logged = v;
            DiagLog.Event("hud.view", v.Text);
        }
    }

    // ---- presentation events (server thread) → the countdown (UI thread) ---------------------------------------------

    private static void OnPresentation(PresentationEvent e)
    {
        if (!_feature.On)
            return;
        int level = Hooks.HudRun?.Level ?? Hooks.Selected.Level;
        lock (Gate)
            if (_trail is { } t)
            {
                t.Charged |= e.Kind == PresentationKind.Charging;
                t.Breached |= e.Kind == PresentationKind.Breach;
            }
        long stamp = Stopwatch.GetTimestamp();
        Dispatcher.UIThread.Post(() => Countdown.Apply(e, level, stamp));
    }

    /// <summary>UI-thread countdown state; every live <see cref="CountdownView"/> renders it.</summary>
    private static class Countdown
    {
        private static bool _visible, _waiting;
        private static int _step, _level;
        private static long _stepAt;
        private static DispatcherTimer? _timer;
        public static readonly List<CountdownView> Views = [];

        public static void Apply(PresentationEvent e, int level, long stamp)
        {
            try
            {
                bool cue = true;
                switch (e.Kind)
                {
                    case PresentationKind.Charging:
                        (_visible, _waiting, _step, _level) = (true, false, 0, level);
                        cue = false;
                        break;
                    case PresentationKind.Countdown:
                        (_visible, _waiting, _step, _level, _stepAt) = (true, false, e.Value, level, Stopwatch.GetTimestamp());
                        Record(t => t.Shown.Add(e.Value));
                        break;
                    case PresentationKind.Waiting when _visible:
                        (_waiting, _stepAt) = (true, Stopwatch.GetTimestamp());
                        Record(t => t.Shown.Add(0));
                        break;
                    case PresentationKind.Breach or PresentationKind.Cancelled or PresentationKind.Exit when _visible || e.Kind == PresentationKind.Breach:
                        _visible = false;
                        double ms = (Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency;
                        Record(t => (t.MaxHideMs, t.HiddenBy) = (Math.Max(t.MaxHideMs, ms), e.Kind.ToString()));
                        cue = e.Kind != PresentationKind.Exit;
                        break;
                    default:
                        return;
                }
                _countdownVisible = _visible;
                if (cue)
                {
                    Record(t =>
                    {
                        if (e.Kind == PresentationKind.Breach) t.BreachCues++;
                        else if (e.Kind != PresentationKind.Cancelled) t.Cues.Add(e.Kind == PresentationKind.Waiting ? 0 : e.Value);
                    });
                    DiagLog.Event("hud.cue", string.Create(CultureInfo.InvariantCulture, $"kind={e.Kind} value={e.Value} level={_level + 1} hosts={Views.Count}"));
                    Cue?.Invoke(e.Kind, e.Value);
                }
                Render();
                if (_visible && _timer == null)
                {
                    _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Render());
                    _timer.Start();
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Subspace countdown error {ex.GetType().Name}: {ex.Message}");
            }
        }

        public static void Render()
        {
            double age = (Stopwatch.GetTimestamp() - _stepAt) / (double)Stopwatch.Frequency;
            foreach (var view in Views)
                view.Render(_visible, _step, _waiting, _level, age);
            if (!_visible && _timer != null)
            {
                _timer.Stop();
                _timer = null;
            }
        }
    }

    // ---- client: injection into the native cockpit HUD -------------------------------------------------------------

    private static void AfterCockpitHud(CockpitHUDScreen __instance, bool loadXaml)
    {
        if (!loadXaml)
            return;
        try
        {
            bool panel = false, countdown = false;
            if (__instance.FindControl<StackPanel>("BottomRight") is { } right && !right.Children.Any(c => c.Name == PanelName))
            {
                // Between the toggles and the resource row: the bottom-anchored stack grows upwards, as in the mockup.
                var hud = new HudPanel();
                right.Children.Insert(Math.Min(1, right.Children.Count), hud.Host);
                panel = true;
            }
            if ((__instance.FindControl<Control>("StallWarning")?.Parent ?? __instance.Content) is Grid grid && !grid.Children.Any(c => c.Name == CountdownName))
            {
                var view = new CountdownView();
                Grid.SetRowSpan(view.Root, Math.Max(1, grid.RowDefinitions.Count));
                Grid.SetColumnSpan(view.Root, Math.Max(1, grid.ColumnDefinitions.Count));
                grid.Children.Add(view.Root);
                countdown = true;
            }
            bool collision = false;
            if ((__instance.FindControl<Control>("StallWarning")?.Parent ?? __instance.Content) is Grid host && !host.Children.Any(c => c.Name == CollisionName))
            {
                var warning = new CollisionView();
                Grid.SetRowSpan(warning.Root, Math.Max(1, host.RowDefinitions.Count));
                Grid.SetColumnSpan(warning.Root, Math.Max(1, host.ColumnDefinitions.Count));
                host.Children.Add(warning.Root);
                collision = true;
            }
            DiagLog.Event("hud.inject", $"panel={panel} countdown={countdown} collision={collision}");
        }
        catch (Exception ex)
        {
            Log.Write($"Subspace HUD injection error {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static IBrush Brush(Control c, string key, uint fallback) =>
        c.TryFindResource(key, out var v) ? v switch { IBrush b => b, Color k => new SolidColorBrush(k), _ => new SolidColorBrush(Color.FromUInt32(fallback)) }
            : new SolidColorBrush(Color.FromUInt32(fallback));

    private static double Number(Control c, string key, double fallback) =>
        c.TryFindResource(key, out var v) && v is double d && double.IsFinite(d) ? d : fallback;

    private static Thickness Thick(Control c, string key, double fallback) =>
        c.TryFindResource(key, out var v) ? v switch { Thickness t => t, double d => new Thickness(d), _ => new Thickness(fallback) } : new Thickness(fallback);

    /// <summary>
    /// The bottom-right panel, three compact rows (mockup r2): vortex icon, SC, bar and percentage; selected warp level and
    /// endurance; estimated range. An alert line appears only for an abnormal state (low, auto-brake, depleted, unavailable).
    /// The development transit cap is a separate dim line above it, shown while it is the limit that binds. The whole panel is
    /// hidden while there is no sample (no Subspace Generator block on the pilot's grid). No speed row: the native SPD tile has it. Native border, outlined angular bar
    /// and shadowed text; it copies <see cref="View"/> at 10 Hz.
    /// </summary>
    private sealed class HudPanel
    {
        /// <summary>Layout-neutral host: the bordered panel plus the dev-cap and alert lines drawn as overlays in the stack's own 20 px gaps, so the panel's height never changes and nothing native around it moves.</summary>
        public readonly Grid Host;
        private readonly BeveledBorder Root;
        private readonly ShadowedTextBlock Cap, _alert;
        private readonly ShadowedTextBlock _sc, _percent, _level, _endLabel, _endurance, _rangeLabel, _range;
        private readonly Border _meter, _fill;
        private readonly ColumnDefinition _fillColumn = new(new GridLength(0.01, GridUnitType.Star)), _restColumn = new(new GridLength(99.99, GridUnitType.Star));
        private readonly SolidColorBrush _accent = new(Colors.White), _tone = new(Colors.White);
        private readonly Rectangle[] _rules = [new Rectangle { Height = 1 }, new Rectangle { Height = 1 }];
        private readonly DispatcherTimer _timer;
        private HudView? _applied;

        public HudPanel()
        {
            _sc = Text(HorizontalAlignment.Left, "SC");
            _percent = Text(HorizontalAlignment.Right);
            _level = Text(HorizontalAlignment.Left);
            _endLabel = Text(HorizontalAlignment.Right, "ENDURANCE");
            _endurance = Text(HorizontalAlignment.Right);
            _rangeLabel = Text(HorizontalAlignment.Left, "EST. RANGE");
            _range = Text(HorizontalAlignment.Right);
            Cap = Text(HorizontalAlignment.Right);
            Cap.Name = CapName;
            Cap.IsVisible = false;
            Cap.VerticalAlignment = VerticalAlignment.Top;
            _alert = Text(HorizontalAlignment.Right);
            _alert.IsVisible = false;
            _alert.VerticalAlignment = VerticalAlignment.Bottom;
            _alert.MaxWidth = 294;

            // Vortex: a four-turn spiral (stroked arcs), centred in a 24 x 24 cell.
            var spiral = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M12.5,11 A1.5,1.5 0 0 1 15.5,11 A3.5,3.5 0 0 1 8.5,11 A5.5,5.5 0 0 1 19.5,11 A7.5,7.5 0 0 1 4.5,11"),
                Stroke = _accent, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Flat,
            };
            var icon = new Canvas { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center, Children = { spiral } };

            // Bar: a thin outlined angular box with an inner fill, like the native resource bars.
            _fill = new Border { Background = _tone };
            var fillGrid = new Grid { ColumnDefinitions = { _fillColumn, _restColumn }, Children = { _fill } };
            _meter = new Border { Height = 14, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2), Child = fillGrid };
            var percentCell = new Grid { MinWidth = 46, Margin = new Thickness(8, 0, 0, 0), Children = { _percent } };
            _sc.Margin = new Thickness(8, 0, 10, 0);
            var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(0, 3, 0, 3) };
            Place(bar, icon, 0);
            Place(bar, _sc, 1);
            Place(bar, _meter, 2);
            Place(bar, percentCell, 3);

            var level = Row(_level, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Children = { _endLabel, _endurance } });
            var range = Row(_rangeLabel, _range);
            var stack = new StackPanel
            {
                Margin = new Thickness(12, 5, 12, 5),
                Children = { bar, _rules[0], level, _rules[1], range },
            };
            Root = new BeveledBorder
            {
                Child = stack,
                HorizontalAlignment = HorizontalAlignment.Right,
                IsHitTestVisible = false,
                Bevel = new CornerRadius(15, 0, 0, 0),
            };
            Host = new Grid { Name = PanelName, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false, Children = { Root, Cap, _alert } };
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Update());
            Root.AttachedToVisualTree += (_, _) =>
            {
                Interlocked.Increment(ref _livePanels);
                Style();
                Published += Update;
                Wake();
                Update();
                _timer.Start();
            };
            Root.DetachedFromVisualTree += (_, _) =>
            {
                Interlocked.Decrement(ref _livePanels);
                _panelUp = false;
                Published -= Update;
                _timer.Stop();
            };
        }

        private static ShadowedTextBlock Text(HorizontalAlignment align, string text = "") =>
            new() { Text = text, HorizontalAlignment = align, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };

        private static void Place(Grid grid, Control c, int column)
        {
            Grid.SetColumn(c, column);
            grid.Children.Add(c);
        }

        private static Grid Row(Control left, Control right)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 3, 0, 3) };
            Place(row, left, 0);
            Place(row, right, 1);
            return row;
        }

        /// <summary>The native status box's resources (CockpitHUDStatus): black translucent body, Primary edge, bevel, text sizes.</summary>
        private void Style()
        {
            Root.Background = Brush(Root, "Black", 0xFF000000);
            var primary = Brush(Root, "Primary", 0xFF94AFB6);
            Root.BorderBrush = primary;
            Root.BorderThickness = Thick(Root, "Thickness-Extra-Small", 1);
            Root.Width = Number(Root, "HUDStatusBoxWidth", 294);
            Root.Margin = new Thickness(0, 0, 0, Number(Root, "Spacing-Small", 8));
            _meter.BorderBrush = primary;
            _meter.BorderThickness = Thick(Root, "Thickness-Extra-Small", 1);
            var contrast = Brush(Root, "HighContrast", 0xFFFFFFFF);
            double size = Number(Root, "Text-Size-Small", 16);
            foreach (var rule in _rules)
                (rule.Fill, rule.Opacity) = (primary, 0.45);
            foreach (var label in new[] { _endLabel, _rangeLabel })
                (label.Foreground, label.FontSize, label.FontWeight) = (primary, size * 0.85, FontWeight.SemiLight);
            foreach (var value in new[] { _sc, _percent, _endurance, _range })
                (value.Foreground, value.FontSize, value.FontWeight) = (contrast, size, FontWeight.SemiBold);
            (_level.Foreground, _level.FontSize, _level.FontWeight) = (_accent, size, FontWeight.Bold);
            (_alert.Foreground, _alert.FontSize, _alert.FontWeight) = (_tone, size * 0.8, FontWeight.SemiBold);
            Cap.Foreground = primary;
            Cap.FontSize = size * 0.75;
            Cap.FontWeight = FontWeight.SemiLight;
            Cap.Opacity = 0.8;
            Cap.Margin = new Thickness(0, -18, 2, 0);       // above the panel, inside the stack's 20 px spacing
            _alert.Margin = new Thickness(0, 0, 2, -15);    // below the panel, in the 8 px margin plus the stack's 20 px spacing
            _applied = null;
        }

        private void Update()
        {
            try
            {
                // On screen whenever the pilot is seated in a ship with a Subspace Generator (idle included).
                var v = View;
                Host.IsVisible = v != null;
                _panelUp = v != null;
                if (v == null)
                {
                    Cap.IsVisible = false;
                    _alert.IsVisible = false;
                    _applied = null;
                    return;
                }
                Host.Opacity = Number(Root, "HUDOpacity", 1);
                if (ReferenceEquals(v, _applied))
                    return;
                _applied = v;
                _accent.Color = Color.FromUInt32(v.Tone == HudTone.Unavailable ? SubspaceHudModel.Grey : SubspaceHudModel.Accent[v.Level]);
                _tone.Color = Color.FromUInt32(SubspaceHudModel.Colour(v.Tone, v.Level));
                double bar = Math.Clamp(v.BarPercent, 0, 100);
                _fillColumn.Width = new GridLength(bar, GridUnitType.Star);
                _restColumn.Width = new GridLength(100 - bar, GridUnitType.Star);
                _fill.IsVisible = bar > 0;
                _percent.Text = v.Percent;
                _level.Text = $"WARP {v.LevelName}";
                _endurance.Text = v.Endurance;
                _range.Text = v.Range;
                _alert.Text = v.Alert ?? "";
                _alert.IsVisible = v.Alert != null;
                Cap.Text = v.Limit;
                Cap.IsVisible = v.CapBinding;
                Record(t => t.Panels++);
            }
            catch (Exception ex)
            {
                _timer.Stop();
                Log.Write($"Subspace HUD panel stopped after an error {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// The centre countdown (mockup r2): one large thin angular numeral (about 15 % of the viewport height) in near-white with a
    /// restrained glow in the level colour, and a small caption directly beneath. No disc, no gauge, no background.
    /// </summary>
    private sealed class CountdownView
    {
        // Angular, geometric numerals on a 60 x 100 grid, drawn as stroked polylines.
        private static readonly Geometry[] Digits =
        [
            Geometry.Parse("M6,4 L46,4 L54,12 L54,42 L46,50 L22,50 M46,50 L54,58 L54,88 L46,96 L6,96"),
            Geometry.Parse("M6,12 L14,4 L46,4 L54,12 L54,42 L46,50 L14,50 L6,58 L6,96 L54,96"),
            Geometry.Parse("M10,20 L34,4 L34,96"),
        ];
        private const double HeightFraction = 0.15, CaptionFraction = 0.0175;

        public readonly Grid Root;
        private readonly Viewbox _box;
        private readonly Avalonia.Controls.Shapes.Path _core, _glow1, _glow2;
        private readonly TextBlock _caption;
        private readonly ScaleTransform _scale = new(1, 1);
        private readonly SolidColorBrush _accent = new(Colors.White), _captionBrush = new(Colors.White);
        private int _digit;

        public CountdownView()
        {
            Avalonia.Controls.Shapes.Path Stroke(IBrush brush, double thickness) => new()
            {
                Stroke = brush, StrokeThickness = thickness, StrokeLineCap = PenLineCap.Flat, StrokeJoin = PenLineJoin.Miter,
                Opacity = 0,
            };
            _glow2 = Stroke(_accent, 22);
            _glow1 = Stroke(_accent, 11);
            _core = Stroke(new SolidColorBrush(Color.FromUInt32(0xFFF4FCFF)), 6.5);
            _box = new Viewbox
            {
                Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = _scale, Child = new Grid { Width = 60, Height = 100, Children = { _glow2, _glow1, _core } },
            };
            _caption = new TextBlock
            {
                FontWeight = FontWeight.Light, Foreground = _captionBrush, Opacity = 0.8, TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            };
            Root = new Grid { Name = CountdownName, IsVisible = false, IsHitTestVisible = false, Children = { _box, _caption } };
            Root.SizeChanged += (_, e) => Layout(e.NewSize.Height);
            Root.AttachedToVisualTree += (_, _) =>
            {
                Countdown.Views.Add(this);
                Interlocked.Increment(ref _liveCountdowns);
                Layout(Root.Bounds.Height);
                Countdown.Render();
            };
            Root.DetachedFromVisualTree += (_, _) =>
            {
                Countdown.Views.Remove(this);
                Interlocked.Decrement(ref _liveCountdowns);
            };
        }

        /// <summary>Sizes follow the actual game viewport (this host spans the whole HUD screen): numeral centred, caption beneath.</summary>
        private void Layout(double viewportHeight)
        {
            if (!(viewportHeight > 0))
                return;
            double h = viewportHeight * HeightFraction;
            _box.Height = h;
            _caption.FontSize = Math.Max(11, viewportHeight * CaptionFraction);
            _caption.Margin = new Thickness(0, viewportHeight / 2 + h / 2 + viewportHeight * 0.012, 0, 0);
        }

        public void Render(bool visible, int step, bool waiting, int level, double age)
        {
            Root.IsVisible = visible;
            if (!visible)
                return;
            var accent = Color.FromUInt32(SubspaceHudModel.Accent[Math.Clamp(level, 0, 2)]);
            _accent.Color = accent;
            // Caption: near-white with a hint of the level colour.
            _captionBrush.Color = Color.FromRgb((byte)(235 + (accent.R - 235) * 0.2), (byte)(245 + (accent.G - 245) * 0.2), (byte)(250 + (accent.B - 250) * 0.2));
            int digit = Math.Clamp(step, 1, 3);
            // Waiting (after 1, route not clear yet): the 1 stays and breathes slowly; before the first step nothing shows.
            var (scale, opacity, glow) = waiting ? (1.0, 0.6 + 0.3 * Math.Sin(age * Math.PI * 1.5), 0.5)
                : step > 0 ? SubspaceHudModel.Pulse(step, age) : (1.0, 0.0, 0.0);
            if (digit != _digit && (step > 0 || waiting))
            {
                _digit = digit;
                _core.Data = _glow1.Data = _glow2.Data = Digits[3 - digit];   // Digits holds 3, 2, 1
            }
            _scale.ScaleX = _scale.ScaleY = scale;
            _core.Opacity = opacity;
            _glow1.Opacity = opacity * glow * 0.5;
            _glow2.Opacity = opacity * glow * 0.22;
            _caption.Text = waiting ? SubspaceHudModel.WaitingText : SubspaceHudModel.Initiating;
        }
    }

    /// <summary>
    /// The central collision warning (approved reference): a warning triangle, COLLISION THREAT in letter-spaced orange caps between
    /// two hairlines, and "Emergency braking" beneath, above the crosshair. Shown only while the active run brakes because of a
    /// confirmed route obstruction (<see cref="Hooks.HudThreat"/>), not for energy brakes or normal exits. A brake for a route the
    /// probe could not verify (<see cref="Hooks.HudUnverified"/>) shows the same layout reading ROUTE UNVERIFIED. Native shadowed text,
    /// sizes follow the viewport height, a slow breathing pulse; polled at 20 Hz only while attached.
    /// </summary>
    private sealed class CollisionView
    {
        private const uint Title = 0xFFF07638, Sub = 0xFFF48E5C;
        public readonly Grid Root;
        private readonly StackPanel _stack;
        private readonly Viewbox _icon;
        private readonly ShadowedTextBlock _title, _subtitle;
        private readonly Rectangle _ruleL, _ruleR;
        private readonly DispatcherTimer _timer;
        private long _since;

        public CollisionView()
        {
            var brush = new SolidColorBrush(Color.FromUInt32(Title));
            var stroke = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M12,2.5 L22.2,20.5 L1.8,20.5 Z M12,9 L12,14.5 M12,17.2 L12,17.8"),
                Stroke = brush, StrokeThickness = 1.7, StrokeJoin = PenLineJoin.Miter, StrokeLineCap = PenLineCap.Round,
            };
            _icon = new Viewbox { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, Child = new Grid { Width = 24, Height = 24, Children = { stroke } } };
            _title = new ShadowedTextBlock { Text = "COLLISION THREAT", FontWeight = FontWeight.SemiBold, Foreground = brush, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            _subtitle = new ShadowedTextBlock { Text = "Emergency braking", Foreground = new SolidColorBrush(Color.FromUInt32(Sub)), HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
            _ruleL = new Rectangle { Height = 1.5, Fill = brush, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center };
            _ruleR = new Rectangle { Height = 1.5, Fill = brush, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center };
            var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { _ruleL, _title, _ruleR } };
            _stack = new StackPanel { VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Children = { _icon, line, _subtitle } };
            Root = new Grid { Name = CollisionName, IsVisible = false, IsHitTestVisible = false, Opacity = 0, Children = { _stack } };
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => Tick());
            Root.SizeChanged += (_, e) => Layout(e.NewSize.Height);
            Root.AttachedToVisualTree += (_, _) => { Layout(Root.Bounds.Height); _timer.Start(); };
            Root.DetachedFromVisualTree += (_, _) => _timer.Stop();
        }

        private void Layout(double h)
        {
            if (!(h > 0))
                return;
            _stack.Margin = new Thickness(0, h * 0.31, 0, 0);          // triangle above the crosshair, text just above the centre
            _icon.Height = h * 0.042;
            _title.FontSize = h * 0.03;
            _title.LetterSpacing = h * 0.0042;
            _title.Margin = new Thickness(h * 0.022, h * 0.006, h * 0.022, 0);
            _ruleL.Width = _ruleR.Width = h * 0.09;
            _subtitle.FontSize = h * 0.021;
            _subtitle.LetterSpacing = h * 0.0007;
            _subtitle.Margin = new Thickness(0, h * 0.004, 0, 0);
        }

        private void Tick()
        {
            try
            {
                bool threat = Hooks.HudThreat, on = _feature.On && (threat || Hooks.HudUnverified);
                if (on)
                {
                    string title = threat ? "COLLISION THREAT" : "ROUTE UNVERIFIED", sub = threat ? "Emergency braking" : "Precautionary braking";
                    if (_title.Text != title)
                    {
                        _title.Text = title;
                        _subtitle.Text = sub;
                        if (Root.IsVisible)
                            DiagLog.Event("hud.collision", "shown kind=" + (threat ? "threat" : "unverified"));
                    }
                }
                if (on && !Root.IsVisible)
                {
                    Root.IsVisible = true;
                    _since = Stopwatch.GetTimestamp();
                    DiagLog.Event("hud.collision", "shown kind=" + (threat ? "threat" : "unverified"));
                }
                else if (!on && Root.IsVisible)
                {
                    Root.IsVisible = false;
                    Root.Opacity = 0;
                    DiagLog.Event("hud.collision", "hidden");
                }
                if (Root.IsVisible)
                {
                    double age = (Stopwatch.GetTimestamp() - _since) / (double)Stopwatch.Frequency;
                    Root.Opacity = Math.Min(1, age / 0.15) * (0.88 + 0.12 * Math.Sin(age * Math.PI * 2 * 0.9));
                }
            }
            catch (Exception ex)
            {
                _timer.Stop();
                Log.Write($"Subspace HUD collision warning stopped after an error {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    // ---- autotest: what the HUD showed in one case --------------------------------------------------------------------

    private static readonly object Gate = new();

    private sealed class Trail
    {
        public readonly List<HudView> Views = [];
        public readonly List<int> Shown = [], Cues = [];
        public bool Charged, Breached;
        public int BreachCues, Panels;
        public double MaxHideMs;
        public string? HiddenBy;
    }

    private static Trail? _trail;
    private static volatile bool _countdownVisible;
    private static int _livePanels, _liveCountdowns;
    private static volatile bool _panelUp;   // the panel is on screen with a sample (cases shorter than the 100 ms UI tick still see it)

    private static void Record(Action<Trail> change)
    {
        lock (Gate)
            if (_trail != null)
                change(_trail);
    }

    /// <summary>Autotest case start (server thread, level selected, charge prepared): a fresh trail and an immediate sample.</summary>
    public static void BeginCase(Session server, double now)
    {
        lock (Gate)
            _trail = new Trail();
        if (!_feature.On)
            return;
        _shipAt = double.NegativeInfinity;
        try { Publish(Sample(server, now, Hooks.HudRun)); }
        catch (Exception ex) { Log.Write($"Subspace HUD case sample failed: {ex.Message}"); }
    }

    public static void EndSuite()
    {
        lock (Gate)
            _trail = null;
    }

    /// <summary>The HUD verdict of one case: (failure, unverified, detail).</summary>
    public static (string? Failure, string? Unverified, string Detail) Judge(AutotestCase c, bool started, AutotestMark marks)
    {
        List<HudView> views;
        List<int> shown, cues;
        bool charged, breached;
        int breachCues, panels;
        double hideMs;
        lock (Gate)
        {
            if (_trail is not { } t)
                return (null, "no HUD trail", "hud=[none]");
            (views, shown, cues, charged, breached, breachCues, panels, hideMs) = ([.. t.Views], [.. t.Shown], [.. t.Cues], t.Charged, t.Breached, t.BreachCues, t.Panels, t.MaxHideMs);
        }
        var tones = views.Select(v => v.Tone).Distinct().ToList();
        string detail = string.Create(CultureInfo.InvariantCulture,
            $"hud=[views={views.Count} levels={string.Join("/", views.Select(v => v.LevelName).Distinct())} phases={string.Join("/", views.Select(v => v.Phase).Distinct())} " +
            $"tones={string.Join("/", tones)} unlimited={views.Count(v => v.Unlimited)} shown={string.Join(",", shown)} cues={string.Join(",", cues)} breachCues={breachCues} " +
            $"panels={panels} hosts={Volatile.Read(ref _liveCountdowns)} hideMs={hideMs:F0} first=({views.FirstOrDefault()?.Text}) last=({views.LastOrDefault()?.Text})]");
        if (!_feature.On || views.Count == 0)
            return (null, "no HUD sample (Subspace HUD feature off)", detail);
        string? F(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
        string? failure = Values(c, started, views, tones);
        if (failure != null)
            return (failure, null, detail);
        if (Volatile.Read(ref _liveCountdowns) == 0)
            return (null, "no cockpit HUD countdown host (cockpit HUD not shown)", detail);
        if (SubspaceHudModel.JudgeCountdown(shown, charged, started && breached, marks.HasFlag(AutotestMark.Waited)) is { } countdown)
            return (countdown, null, detail);
        if (!cues.SequenceEqual(shown))
            return (F($"cues {string.Join(",", cues)} differ from the displayed steps {string.Join(",", shown)}"), null, detail);
        if (breachCues != (started && breached ? 1 : 0))
            return (F($"breach cue raised {breachCues} times"), null, detail);
        if (hideMs > 250)
            return (F($"countdown hidden {hideMs:F0} ms after the engine event"), null, detail);
        return (null, panels == 0 && !_panelUp ? "HUD panel never displayed (cockpit HUD not shown)" : null, detail);
    }

    private static string? Values(AutotestCase c, bool started, List<HudView> views, List<HudTone> tones)
    {
        string F(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
        // 6.5-9: a case with scripted level changes shows the levels it changes to as well
        var allowed = (c.Energy?.Shifts?.Select(s => s.To) ?? []).Append(c.Level).ToHashSet();
        if (views.FirstOrDefault(v => !allowed.Contains(v.Level)) is { } wrong)
            return F($"HUD showed Warp {wrong.LevelName} in a level {c.Level + 1} case");
        if (views.FirstOrDefault(v => v.Tone == HudTone.Unavailable && (v.Unlimited || v.Percent == SubspaceHudModel.Infinity ||
            v.Endurance == SubspaceHudModel.Infinity || v.Range == SubspaceHudModel.Infinity)) is { } grey)
            return $"unavailable generator shown as infinite ({grey.Text})";
        if (views.FirstOrDefault(v => !v.Unlimited && v.Tone != HudTone.Unavailable && v.Percent != F($"{Math.Floor(v.BarPercent):0}%")) is { } bad)
            return $"percentage text does not match the bar ({bad.Text})";
        var plan = c.Energy;
        var fault = plan?.Fault ?? GeneratorFault.None;
        // An empty pool (every generator faulted, or the only one an unshared docked block) is shown as unavailable (grey).
        bool emptyPool = (fault != GeneratorFault.None && plan!.FaultMember < 0) || (plan is { OnlyMember: >= 0 } && plan.ShareInjected == false);
        if (emptyPool)
        {
            if (!tones.Contains(HudTone.Unavailable))
                return $"{(fault != GeneratorFault.None ? fault.ToString() : "Unshared docked")} generator not shown as unavailable (grey)";
        }
        else if (plan?.Accounting == true)
        {
            if (views.Any(v => v.Unlimited))
                return "infinity shown under Survival accounting";
            if (!views.Any(v => v.Tone != HudTone.Unavailable && double.IsFinite(v.EnduranceSeconds) && double.IsFinite(v.RangeMetres)))
                return "no finite charge, endurance and range shown under accounting";
        }
        else if (views.FirstOrDefault(v => v.Tone != HudTone.Unavailable && !v.Unlimited) is { } finite)
            return $"finite values shown in unlimited Creative ({finite.Text})";
        if (plan != null)
        {
            // a leg charged for more than it flies ends at its cap (orange); an injected depletion ends on an empty pool, shown red (checked below)
            if (c.Expect == AutotestPlan.Reserve && double.IsNaN(plan.DepleteAfter) && !tones.Contains(HudTone.AutoBrake))
                return "automatic braking not shown (orange)";
            if ((!double.IsNaN(plan.DepleteAfter) && plan.DepleteMember < 0 || !double.IsNaN(plan.RequiredFraction)) && !tones.Contains(HudTone.Depleted))
                return "depletion or insufficient charge not shown (red)";
            if (plan.Accounting && fault == GeneratorFault.None && plan.ChargeFraction < SubspaceHudModel.LowFraction && !tones.Contains(HudTone.Low))
                return "low charge not shown (amber)";
            if (!double.IsNaN(plan.GeneratorLostAfter) && plan.LoseMember < 0 && !tones.Contains(HudTone.Unavailable))
                return "generator loss not shown (grey)";
        }
        if (started && !views.Any(v => v.Phase == HudPhase.Transit))
            return "transit never shown";
        return null;
    }

    /// <summary>Gap cleanup (after the run settled): nothing of the activation left on screen, one panel and one host.</summary>
    public static IEnumerable<string> CleanupViolations()
    {
        if (!_feature.On)
            yield break;
        if (_countdownVisible)
            yield return "countdown still visible after the case";
        if (View is { Phase: not HudPhase.Idle } v)
            yield return $"HUD still shows {v.Phase}";
        if (Volatile.Read(ref _livePanels) > 1)
            yield return $"{_livePanels} subspace HUD panels attached";
        if (Volatile.Read(ref _liveCountdowns) > 1)
            yield return $"{_liveCountdowns} countdown hosts attached";
    }
}
