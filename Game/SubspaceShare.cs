using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel;
using Keen.Game2.Client.UI.TerminalScreen.ControlPanel.Views;
using Keen.Game2.Game.SessionComponents;
using Keen.Game2.Simulation.GameSystems.Identities;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.StreamedUI.Terminal.ControlPanel;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Localization;
using Keen.VRage.Multiplayer.SecureIds;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6.5-5: the per-generator Share Subspace Charge permission (research §15 decision 1). Off by default. A generator on
/// any grid of the travelling assembly other than the pilot's anchor grid joins the charge pool only while it is on (and
/// authorized). Set in the generator's terminal; kept in plugin memory and persisted in the world save as a marker on the
/// block's display name (the LPT mechanism): written only by the world save and grid splitting, stripped again on load, so
/// blueprints, the clipboard and copies start with sharing off. Single-player only (the in-process terminal path).
/// </summary>
[FeatureDeclarations]
internal static class SubspaceShare
{
    private const string Marker = ChargePersistence.ShareMarker;
    private static readonly ConditionalWeakTable<FunctionalBlockComponent, object> Shared = new();
    private static readonly ConcurrentQueue<Request> Requests = new();
    private static Feature _feature = null!;

    private sealed record State(bool Generator, bool Shared, bool Owned, ChargeReading? Charge = null);
    private sealed class Mailbox
    {
        public State? State;
        public Action? Answered;   // UI thread: show the answer now instead of on the next poll
    }
    private sealed record Request(Session Server, EntityId Block, bool? Set, Mailbox Reply);

    public static void Declare()
    {
        _feature = Feature.Define("Subspace charge sharing (Phase 6.5-5)", f =>
        {
            f.NeedField(typeof(FunctionalBlockComponent), "_displayName");
            f.NeedProperty(typeof(ControlPanelViewModel), "BlockTerminalSelection");
            f.NeedProperty(typeof(ControlPanelEntityViewModel), "Model");
            f.NeedMethod(typeof(SinglePlayerSecureEntityIdsSessionComponent), "TryGetContextForEntityId");
            f.NeedMethod(typeof(SinglePlayerSecureEntityIdsSessionComponent), "TryGetEntity");
            f.Postfix(typeof(FunctionalBlockComponent), "Init", typeof(SubspaceShare), nameof(AfterInit), args: [typeof(FunctionalBlockObjectBuilder)]);
            f.Postfix(typeof(FunctionalBlockComponent), "Serialize", typeof(SubspaceShare), nameof(AfterSerialize), args: [typeof(FunctionalBlockObjectBuilder)]);
            // The world snapshot and grid splitting keep the permission. Marked by our own hooks: a stack walk cannot see a
            // method another patch has replaced (the 6.5-6 save guard and split guard patch exactly these two).
            f.Prefix(typeof(WorldSessionComponent), "Serialize", typeof(SubspaceShare), nameof(EnterKeep), pick: m => m.GetParameters().Length == 0);
            f.Postfix(typeof(WorldSessionComponent), "Serialize", typeof(SubspaceShare), nameof(ExitKeep), pick: m => m.GetParameters().Length == 0);
            f.Prefix(typeof(CubeGridSplitterComponent), "BeforeSplitGrid", typeof(SubspaceShare), nameof(EnterKeep));
            f.Postfix(typeof(CubeGridSplitterComponent), "BeforeSplitGrid", typeof(SubspaceShare), nameof(ExitKeep));
            f.Postfix(typeof(BlockControlsScreen), "InitializeComponent", typeof(SubspaceShare), nameof(AddControls), args: [typeof(bool)]);
            // Release polish: the generator's figures in SC under the native battery readout of the right panel (the LPT info panel).
            f.Postfix(typeof(ControlPanelRightScreen), "InitializeComponent", typeof(SubspaceShare), nameof(AddInfo), args: [typeof(bool)]);
            f.NeedProperty(typeof(ResourceContainerComponent), "CurrentChargeFlowRate");
        });
    }

    /// <summary>Server read: the block's Share Subspace Charge permission (off when the feature is off).</summary>
    public static bool IsShared(Entity block) =>
        _feature?.On == true && block.TryGet<FunctionalBlockComponent>() is { } f && Shared.TryGetValue(f, out _);

    private static bool IsGenerator(FunctionalBlockComponent block) => SubspaceGenerator.IsGenerator(block.Definition.Guid);

    // ---- persistence: the display-name marker ---------------------------------------------------------------------

    private static void AfterInit(FunctionalBlockComponent __instance, FunctionalBlockObjectBuilder ob, ref LocalizableText ____displayName)
    {
        try
        {
            // Every plugin marker is stripped (the charge format marker too, in any order): the same clean name Lifecycle sets.
            var markers = ChargePersistence.Parse(ob.DisplayName.RawText);
            if (!markers.Any)
                return;
            ____displayName = string.IsNullOrWhiteSpace(markers.Name) ? __instance.Definition.LocalizableBlockTypeDisplayName : new LocalizableText(markers.Name);
            if (markers.Shared && IsGenerator(__instance))
                Shared.AddOrUpdate(__instance, true);
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.share load error {ex.GetType().Name}: {ex.Message}");
        }
    }

    [ThreadStatic] private static bool _keep;
    // Set, not counted: a save that throws cannot leave a later blueprint copy marked past the next save or split.
    private static void EnterKeep() => _keep = true;
    private static void ExitKeep() => _keep = false;

    private static void AfterSerialize(FunctionalBlockComponent __instance, FunctionalBlockObjectBuilder objectBuilder)
    {
        try
        {
            if (!Shared.TryGetValue(__instance, out _) || !IsGenerator(__instance))
                return;
            // Only the world snapshot and grid splitting (which clones the block) keep the permission; blueprints,
            // the clipboard and replication keep the plain name, so a copy starts with sharing off.
            if (!_keep)
                return;
            objectBuilder.DisplayName = new LocalizableText((objectBuilder.DisplayName.RawText ?? "") + Marker);
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.share save error {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ---- server: terminal requests ------------------------------------------------------------------------------------

    /// <summary>Server tick (DCS thread): answer the terminal and apply a change from the block's owner.</summary>
    public static void ServerTick(Session server)
    {
        if (Requests.IsEmpty)
            return;
        var secureIds = server.TryGet<ISecureEntityIds>() as SinglePlayerSecureEntityIdsSessionComponent;
        var local = server.TryGet<IdentitiesSessionComponent>()?.LocalIdentity ?? default;
        while (Requests.TryDequeue(out var request))
        {
            if (!ReferenceEquals(server, request.Server) || secureIds?.TryGetContextForEntityId(request.Block) is not ControlPanelListModel context ||
                secureIds.TryGetEntity(request.Block, context) is not { } entity ||
                entity.TryGet<FunctionalBlockComponent>() is not { } block || !IsGenerator(block))
            {
                Answer(request.Reply, new State(false, false, false));
                continue;
            }
            var owner = entity.TryGet<OwnershipComponent>()?.Owner;
            bool owned = owner is not { } o || o.Equals(default(IdentityId)) || o.Equals(local);
            if (request.Set is { } set && owned && set != Shared.TryGetValue(block, out _))
            {
                if (set)
                    Shared.AddOrUpdate(block, true);
                else
                    Shared.Remove(block);
                Log.Write($"subspace.share block={entity.DEntity} shared={set}");
                DiagLog.Event("subspace.share", $"block={entity.DEntity} shared={set}");
            }
            bool shared = Shared.TryGetValue(block, out _);
            Answer(request.Reply, new State(true, shared, owned, Reading(server, entity, block, shared)));
        }
    }

    /// <summary>Server: the generator's charge in SC, or null while its data cannot be read (being built or removed).</summary>
    private static ChargeReading? Reading(Session server, Entity entity, FunctionalBlockComponent block, bool shared)
    {
        if (entity.TryGet<ResourceContainerComponent>() is not { } c || !SubspaceGenerator.Readable(server, c))
            return null;
        const double k = SubspaceSettings.KilowattSecondsPerSC;
        double max = (double)c.ResourceEntity.GetReadPtr<ResourceContainerComponent.ResourceContainerData>().Definition.Value.MaxChargingRate / k;
        return new ChargeReading((double)c.CurrentChargeValue / k, (double)c.MaxChargeValue / k, Math.Max(0, (double)c.CurrentChargeFlowRate) / k, max,
            block.Functional, block.Working, SubspaceEnergy.Suspended(c), shared);
    }

    private static void Answer(Mailbox reply, State state)
    {
        var old = Volatile.Read(ref reply.State);
        Volatile.Write(ref reply.State, state);
        if (old != state && reply.Answered is { } answered)
            Dispatcher.UIThread.Post(answered);
    }

    private static readonly TimeSpan FastPoll = TimeSpan.FromMilliseconds(100), SlowPoll = TimeSpan.FromMilliseconds(400);

    /// <summary>Refresh the moment the terminal selection changes instead of waiting for the next poll (the LPT fix).</summary>
    private static Action WatchSelection(Control view, Action refresh)
    {
        var vm = view.DataContext as ControlPanelViewModel;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "BlockTerminalSelection")
                refresh();
        }
        if (vm is not null)
            vm.PropertyChanged += Changed;
        return () => { if (vm is not null) vm.PropertyChanged -= Changed; };
    }

    // ---- client: the terminal switch ----------------------------------------------------------------------------------

    private static readonly Type? SwitchType =
        typeof(BlockControlsScreen).Assembly.GetType("Keen.Game2.Client.UI.Library.Controls.ContentControls.Switch");

    /// <summary>The native terminal switch when available (internal type), a plain CheckBox otherwise (the LPT pattern).</summary>
    private sealed class Toggle
    {
        public readonly Control Control;
        private readonly System.Reflection.PropertyInfo? _checked;
        public event Action? Changed;

        public Toggle()
        {
            if (SwitchType?.GetProperty("IsChecked") is { } property && Activator.CreateInstance(SwitchType) is Control native)
            {
                Control = native;
                _checked = property;
                native.PropertyChanged += (_, e) => { if (e.Property.Name == "IsChecked") Changed?.Invoke(); };
            }
            else
            {
                var box = new CheckBox();
                Control = box;
                box.IsCheckedChanged += (_, _) => Changed?.Invoke();
            }
        }

        public bool Checked
        {
            get => _checked is null ? ((CheckBox)Control).IsChecked == true : (bool)_checked.GetValue(Control)!;
            set
            {
                if (_checked is null)
                    ((CheckBox)Control).IsChecked = value;
                else
                    _checked.SetValue(Control, value);
            }
        }
    }

    private static EntityId SelectedBlock(Control view) =>
        view.DataContext is ControlPanelViewModel vm && vm.BlockTerminalSelection.Count == 1 &&
        vm.BlockTerminalSelection[0] is ControlPanelEntityViewModel row ? row.Model.EntityId : default;

    private static void AddControls(BlockControlsScreen __instance, bool loadXaml)
    {
        try
        {
            if (!loadXaml || __instance.Content is not Grid grid || grid.Children.OfType<ScrollViewer>().FirstOrDefault() is not { Content: Control controls } scroll)
                return;
            var muted = new SolidColorBrush(Color.Parse("#8C9AA6"));
            var caption = new TextBlock { Text = "SUBSPACE DRIVE", FontWeight = FontWeight.SemiBold, Foreground = muted };
            var toggle = new Toggle();
            toggle.Control.VerticalAlignment = VerticalAlignment.Center;
            toggle.Control.MinHeight = 34;
            var label = new TextBlock { Text = "Share Subspace Charge", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            Grid.SetColumn(label, 1);
            row.Children.Add(toggle.Control);
            row.Children.Add(label);
            var hint = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Foreground = muted,
                Text = "Lets a docked or attached ship's Subspace Drive draw this generator's charge. Generators on the pilot's own grid are always used.",
            };
            var panel = new StackPanel { IsVisible = false, Spacing = 6, Margin = new Thickness(0, 4, 10, 16), Children = { caption, row, hint } };
            scroll.Content = null;
            scroll.Content = new StackPanel { Children = { panel, controls } };

            EntityId selected = default;
            Session? server = null;
            var reply = new Mailbox();
            bool syncing = false;
            var timer = new DispatcherTimer { Interval = FastPoll };
            timer.Tick += (_, _) => Refresh(null);
            toggle.Changed += () => { if (!syncing) Refresh(toggle.Checked); };
            Action? unwatch = null;
            void Begin()
            {
                unwatch?.Invoke();
                unwatch = WatchSelection(__instance, () => Refresh(null));
                if (controls.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.FontSize > 0) is { } native)
                {
                    label.FontSize = native.FontSize;
                    hint.FontSize = caption.FontSize = native.FontSize * 0.8;
                }
                Refresh(null);
                timer.Start();
                InjectInfoLate(__instance);
            }
            __instance.AttachedToVisualTree += (_, _) => Begin();
            __instance.DetachedFromVisualTree += (_, _) => { unwatch?.Invoke(); unwatch = null; timer.Stop(); panel.IsVisible = false; };
            if (__instance.GetVisualRoot() is not null)
                Begin();

            void Refresh(bool? set)
            {
                var nextServer = Sessions.Server;
                var next = SelectedBlock(__instance);
                if (server != nextServer || selected != next)
                {
                    (server, selected, reply) = (nextServer, next, new Mailbox());
                    reply.Answered = () => Show(null);
                }
                Show(set);
                if (server != null && selected != default)
                    Requests.Enqueue(new Request(server, selected, set, reply));
            }

            void Show(bool? set)
            {
                var state = Volatile.Read(ref reply.State);
                var pace = state is null ? FastPoll : SlowPoll;   // poll quickly until the first answer
                if (timer.Interval != pace)
                    timer.Interval = pace;
                panel.IsVisible = state is { Generator: true };
                if (state is { Generator: true } && set == null)
                {
                    row.IsEnabled = state.Owned;
                    if (toggle.Checked != state.Shared)
                    {
                        syncing = true;
                        try { toggle.Checked = state.Shared; }
                        finally { syncing = false; }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.share terminal error {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ---- client: the Subspace Charge section of the right panel -------------------------------------------------------

    private static readonly ConditionalWeakTable<ControlPanelRightScreen, object> InfoAdded = new();

    private static IBrush? ToneBrush(ChargeTone tone) => tone switch
    {
        ChargeTone.Good => new SolidColorBrush(Color.Parse("#7CD992")),
        ChargeTone.Warn => new SolidColorBrush(Color.Parse("#E8B04A")),
        ChargeTone.Bad => new SolidColorBrush(Color.Parse("#E5534B")),
        ChargeTone.Muted => new SolidColorBrush(Color.Parse("#8C9AA6")),
        _ => null,
    };

    /// <summary>
    /// The native right panel scrolls only its item list; the icon and description above it stay fixed, so a long description
    /// leaves a sliver for the items. Move the icon, the description and the native list into one outer ScrollViewer.
    /// Native layout: grid (Auto: icon, *: inner) and inner grid (Auto: description, 24 px, *: list).
    /// </summary>
    private static void ScrollWhole(ScrollViewer list)
    {
        if (list.Parent is not Grid inner || inner.Parent is not Grid outer ||
            inner.Children.OfType<TextBlock>().FirstOrDefault(t => Grid.GetRow(t) == 0) is not { } description ||
            outer.Children.OfType<Image>().FirstOrDefault() is not { } icon)
        {
            Log.Write("subspace.share info: right panel layout not recognised; icon and description stay fixed.");
            return;
        }
        outer.Children.Remove(icon);
        inner.Children.Remove(description);
        inner.Children.Remove(list);
        // The list sits in a StackPanel now: measured at full height, so only the outer viewer scrolls.
        list.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        var whole = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel { Children = { icon, description, new Border { Height = 24 }, list } },
        };
        Grid.SetRow(whole, 0);
        Grid.SetRowSpan(whole, 3);
        inner.Children.Add(whole);
        Log.Write("subspace.share info: right panel scrolls as a whole.");
    }

    // The right panel is built once at game start, before the plugin's hooks exist (B10: the postfix never ran). Find it from the
    // block controls screen, which is built per terminal, and add the section then (the LPT fix).
    private static void InjectInfoLate(Control from)
    {
        if (from.GetVisualRoot() is not Visual root)
            return;
        foreach (var right in root.GetVisualDescendants().OfType<ControlPanelRightScreen>())
            if (!InfoAdded.TryGetValue(right, out _))
            {
                Log.Write("subspace.share info: right panel found from the block controls (built before the hook).");
                AddInfo(right, true);
            }
    }

    private static void AddInfo(ControlPanelRightScreen __instance, bool loadXaml)
    {
        try
        {
            if (!loadXaml || InfoAdded.TryGetValue(__instance, out _))
                return;
            InfoAdded.Add(__instance, new object());
            if (__instance.GetLogicalDescendants().OfType<ScrollViewer>().FirstOrDefault(v => v.Content is ItemsControl) is not { Content: ItemsControl items } scroll)
            {
                Log.Write("subspace.share info: no ScrollViewer with an ItemsControl in the right panel; Subspace Charge section not added.");
                return;
            }
            var muted = ToneBrush(ChargeTone.Muted);
            var heading = new TextBlock { Text = "SUBSPACE CHARGE", FontWeight = FontWeight.SemiBold, Foreground = muted, LetterSpacing = 1 };
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, ShowProgressText = false, Margin = new Thickness(0, 6, 0, 2) };
            var rows = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 4, 0, 0) };
            var panel = new StackPanel { IsVisible = false, Margin = new Thickness(0, 12, 18, 16), Children = { heading, bar, rows } };
            scroll.Content = null;
            scroll.Content = new StackPanel { Children = { items, panel } };
            ScrollWhole(scroll);

            double fontSize = 0;
            IReadOnlyList<ChargeRow>? shown = null;
            EntityId selected = default;
            Session? server = null;
            var reply = new Mailbox();
            var timer = new DispatcherTimer { Interval = FastPoll };
            timer.Tick += (_, _) => Refresh();
            Action? unwatch = null;
            void Begin()
            {
                unwatch?.Invoke();
                unwatch = WatchSelection(__instance, Refresh);
                if (items.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault(t => t.FontSize > 0) is { } native)
                    heading.FontSize = (fontSize = native.FontSize) * 0.8;
                Refresh();
                timer.Start();
            }
            __instance.AttachedToVisualTree += (_, _) => Begin();
            __instance.DetachedFromVisualTree += (_, _) => { unwatch?.Invoke(); unwatch = null; timer.Stop(); panel.IsVisible = false; };
            if (__instance.GetVisualRoot() is not null)
                Begin();

            void Refresh()
            {
                var nextServer = Sessions.Server;
                var next = SelectedBlock(__instance);
                if (server != nextServer || selected != next)
                {
                    (server, selected, reply, shown) = (nextServer, next, new Mailbox(), null);
                    reply.Answered = Show;
                }
                Show();
                if (server != null && selected != default)
                    Requests.Enqueue(new Request(server, selected, null, reply));
            }

            void Show()
            {
                var state = Volatile.Read(ref reply.State);
                var pace = state is null ? FastPoll : SlowPoll;
                if (timer.Interval != pace)
                    timer.Interval = pace;
                panel.IsVisible = state is { Generator: true, Charge: not null };
                if (state?.Charge is not { } charge)
                    return;
                bar.Value = ChargePanelModel.Fraction(charge) * 100;
                var next = ChargePanelModel.Rows(charge);
                if (shown is not null && shown.SequenceEqual(next))
                    return;
                shown = next;
                rows.Children.Clear();
                rows.RowDefinitions.Clear();
                for (int r = 0; r < next.Count; r++)
                {
                    rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    var label = new TextBlock { Text = next[r].Label, Foreground = muted, Margin = new Thickness(0, 2, 12, 2) };
                    var value = new TextBlock { Text = next[r].Value, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2) };
                    if (ToneBrush(next[r].Tone) is { } brush)
                        value.Foreground = brush;
                    if (fontSize > 0)
                        label.FontSize = value.FontSize = fontSize;
                    Grid.SetRow(label, r);
                    Grid.SetRow(value, r);
                    Grid.SetColumn(value, 1);
                    rows.Children.Add(label);
                    rows.Children.Add(value);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"subspace.share info error {ex.GetType().Name}: {ex.Message}");
        }
    }
}
