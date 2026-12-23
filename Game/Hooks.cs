using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Threading;
using Keen.Game2.Client.UI.HUD.Notification;
using Keen.Game2.Client.UI.HUD.Notifications;
using Keen.Game2.Client.UI.Shared.SystemNotification;
using Keen.Game2.Simulation.GameSystems.Movement;
using Keen.Game2.Simulation.GameSystems.Physicss;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Atmosphere;
using Keen.Game2.Simulation.GameSystems.RangedAffectGenerators.Gravity;
using Keen.Game2.Simulation.Utils;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.Physicss;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.Core.Platform;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Input.EngineComponents;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Memory;
using Keen.VRage.Library.Utils;
using Keen.VRage.Multiplayer.SecureIds;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Colliders;
using Keen.VRage.Physics.Data;
using Keen.VRage.Physics.Queries;
using Keen.VRage.Voxels.Components;
using SE2Core;

namespace SE2SubspaceDrive.Game;

[FeatureDeclarations]
internal static class Hooks
{
    private const string ToggleKey = "Keyboard::Numpad0";
    private const string CycleKey = "Keyboard::NumpadDecimal";
    private const double MaxSweepDistance = 250;
    private static readonly WarpLevel[] Levels = [new("I", (int)SubspaceBudget.LevelSpeeds[0]), new("II", (int)SubspaceBudget.LevelSpeeds[1]), new("III", (int)SubspaceBudget.LevelSpeeds[2])];
    private static readonly Lazy<WarpSettings> Settings = new(ReadSettings);
    private static readonly TimeSpan MaxStepTime = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SpoolTimeout = TimeSpan.FromSeconds(5);   // wait for preparation after the charge
    private const double ReaimInterval = 0.5;
    private const double MaxDeviation = 2;
    private static Feature _warp = null!;
    private static HUDNotificationCollectionViewModel? _notifications;
    private static InGameNotificationsScreenViewModel? _toastScreen;
    private static Feature _toasts = null!;
    private static IObservableDisposable? _toast;          // UI thread: the one warp toast on screen (a new one replaces it)
    private static (string Key, long At) _lastToast;       // UI thread: the same message within 3 s is not repeated
    private static volatile bool _enabled;
    private static volatile bool _stopped;
    private static bool _keyDown = true;
    private static volatile bool _keyHeld;       // client: toggle key down and input accepted (Phase 4C hold)
    private static long _releaseSeq;             // client: counts physical key releases
    private static bool _cycleKeyDown = true;
    private static bool _armKeyDown = true;
    private static Session? _autotestFor;        // client: the autotest arm key was pressed (Phase 5)
    private static bool _faulted;
    private static int _selectedLevel;
    private static Session? _readyFor;
    private static ToggleRequest? _toggleFor;
    private static Session? _cycleFor;
    private static WarpRun? _run;
    private static WarpRun? _verifyExit;
    private static Settling? _settle;
    private static readonly PresentationTracker Presentation = new(OnPresentation);
    private static WarpLevel _presentLevel;
    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(2);
    private const double MaxMemberDrift = CleanupSnapshot.MaxMemberDrift;   // m: larger means the assembly is no longer rigid
    private static (int Members, int Missing, double Drift, double Speed) _exitCheck;   // Phase 6B: last verified exit
    // Phase 6B invariants (AssemblyInvariants): the post-exit idle window (I6), its last result, repeated engagements (I7).
    private static Idle? _idle;
    private static (Verdict Verdict, string Why)? _idleResult;
    private static int _engagements;                    // transits begun this launch
    private static double _lastSettle = double.NaN;     // simulation time of the last released settle, this session

    private sealed record Idle(Session Session, Entity[] Grids, IdleWindow Window, int Engagement);

    private sealed record ToggleRequest(Session Server, Entity? ClientCockpit);

    private readonly record struct WarpLevel(string Name, int Speed)
    {
        public string Display(string state) => $"WARP {Name} {state} · {Speed:N0} m/s";
    }

    private sealed class WarpRun(Session session, Entity character, ShipAssembly assembly, DEntity[] registry, Entity cockpit,
        Entity? clientCockpit, WorldTransform origin, Vector3D direction, TimeSpan start, WarpLevel level, WarpSettings settings, long releaseSeq)
    {
        public readonly Session Session = session;
        public readonly Entity Character = character;
        public readonly ShipAssembly Assembly = assembly;   // Phase 6B: rigid assembly, membership fixed for the run
        public readonly DEntity[] Registry = registry;      // every travelling entity: grids, seats, pilot
        public readonly Entity Grid = assembly.Anchor;      // anchor: the pilot's seat grid
        public readonly Entity Cockpit = cockpit;
        public readonly Entity? ClientCockpit = clientCockpit;
        public readonly Session? EffectSession = Sessions.Client;
        public readonly long EffectRun = WarpEffects.NextRun();
        public readonly WarpSettings Settings = settings;
        public WorldTransform Origin = origin;      // route frame: the pose and heading the corridor was probed from
        public Vector3D Direction = direction;
        public readonly ActivationHold Hold = new(start.TotalSeconds, releaseSeq);
        public bool Charged;            // Phase 4C: the key was held for the full charge
        public bool Waited;
        public double ChargedAt;
        public double ReaimAt = double.NegativeInfinity;
        public WarpLevel Level = level;
        public WarpMotion Motion = new(level.Speed, settings);
        public bool ManualExit;
        public readonly TimeSpan Start = start;
        public TimeSpan LastTick = start;
        public Vector3D LastTarget = origin.Position;
        public bool Moved;
        public bool Started;            // handover done: the transit owns the ship (spool over)
        public bool Committing;         // charged and route cleared: transit begun, input locked, handover next tick
        public double EngageForward;    // 6.5-8: forward speed at commit; the commit tick zeroes velocity, the profile starts here
        public bool Committed => Committing || Started;
        public long StagedTick = -1;    // transit tick of the last staged relocation
        public string? BrakeReason;
        public bool Threatened;          // a confirmed route obstruction caused the braking: the threat highlight follows it
        public bool RouteUnverified;     // an obstruction the precise query could not confirm or clear caused the braking (no threat claimed)
        public double MaxDeviation;
        public int CheckedTicks;
        public double NativeLimit;
        public Vector3D Base;           // transit line start: the observed handover position (Phase 4A)
        public double RouteOffset;      // route distance of Base from Origin along Direction
        public int RotationTicks;       // ticks of pilot rotation input ignored during committed transit
        public int MovementTicks;       // ticks of pilot translational input ignored during committed transit
        public bool StopShort;          // Phase 4B: releasing at the current pose instead of the planned exit
        public bool Holding;            // held in transit at least once for exit verification
        public bool Retried;            // the stop-short gate was retried at least once
        public double MaxDrift;         // Phase 6B: largest member offset change from the commit, m
        public int Engagement;          // Phase 6B I7: transit number this launch
        public double LastSpeed = double.NaN;   // Phase 6B I4: assembly speed after the last relocation tick, m/s
        public readonly I4Monitor I4 = new();
        public long I4Migrations;               // migration count at the tolerated excursion
        public double MaxSpeed;
        public int SpeedTicks;          // relocation ticks measured for I4
        public bool SpeedFailed;
        public double MaxJointError;    // Phase 6C: largest joint error growth over its rest value in transit, m
        public int JointTicks;          // Phase 6C: transit ticks with every joint checked
    }

    // Phase 5: the autotest replaces the pilot's activation key while it runs; a physical press stops it.
    private static bool KeyHeld => AutotestDriver.Running ? AutotestDriver.KeyHeld : _keyHeld;
    private static long Releases => AutotestDriver.Running ? AutotestDriver.Releases : Interlocked.Read(ref _releaseSeq);
    internal static bool RunActive => _run != null;
    internal static IReadOnlyList<double> LevelSpeeds => [.. Levels.Select(l => l.Speed)];   // Phase 6.5-7: m/s per level
    internal static WarpSettings CurrentWarpSettings => Settings.Value;   // Phase 6.5-2: dev charge preparation
    internal static bool RunStarted => _run?.Started == true;
    internal static bool Busy => _run != null || _settle != null || _verifyExit != null || SubspaceTransit.State != TransitState.Idle;
    internal static string? Disabled => _faulted ? "warp disabled after an error this launch" : !_enabled || _stopped ? "experimental test disabled" : null;
    internal static void SelectLevel(int level) => _selectedLevel = level;
    // Phase 6.5-4 HUD (server tick, read-only): the selected level, the active run and the controlled ship.
    internal static (int Level, string Name, double Speed) Selected => (_selectedLevel, Levels[_selectedLevel].Name, Levels[_selectedLevel].Speed);
    internal readonly record struct HudRunState(ShipAssembly Assembly, Entity Pilot, int Level, string Name, double LevelSpeed, bool Started,
        bool Braking, double Speed, string? BrakeReason, WarpSettings Settings);
    /// <summary>HUD (read-only, any thread): a confirmed route obstruction is the reason the active run is braking (the central collision warning).</summary>
    internal static bool HudThreat => _run is { Threatened: true };
    /// <summary>HUD (read-only, any thread): the active run brakes for a route it could not verify (no collision claimed).</summary>
    internal static bool HudUnverified => _run is { RouteUnverified: true, Threatened: false };
    internal static HudRunState? HudRun => _run is { } r
        ? new(r.Assembly, r.Character, Array.IndexOf(Levels, r.Level), r.Level.Name, r.Level.Speed, r.Started, r.Motion.Braking, r.Motion.Speed, r.BrakeReason, r.Settings)
        : null;
    /// <summary>
    /// Phase 6.5-4 HUD context (server, read-only): the seated pilot in a warp world (<see cref="IsWarpWorld"/>) and whether the pilot's grid carries a
    /// Subspace Generator block at all. Null: nothing to show. <see cref="Assembly"/> is null with <see cref="Why"/> when the
    /// ship cannot travel.
    /// </summary>
    internal readonly record struct HudShip(ShipAssembly? Assembly, Entity Pilot, bool HasGenerator, string? Why);

    internal static HudShip? HudShipFor(Session server)
    {
        if (!IsWarpWorld(server))
            return null;
        var characters = new List<Entity>();
        if (!server.TryFillAliveCharacters(characters) || characters.Count != 1)
            return null;
        var character = characters[0];
        var seat = character.Components.OfType<SeatableComponent>().FirstOrDefault()?.CurrentSeat as SeatComponent;
        if (seat?.Pilot != character || !seat.Entity.Components.OfType<CockpitComponent>().Any() ||
            !character.Data.TryGet<EntityParentData>(out var parent))
            return null;
        var grid = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, parent.ParentEntity));
        if (grid == null || grid != seat.Parent)
            return null;
        var assembly = ShipAssembly.Find(server, server.Get<IPhysics>(), character, grid, out string? why);
        // Phase 6.5-5: a generator anywhere in the travelling assembly (a docked one too) shows the panel.
        bool has = false;
        foreach (var member in assembly?.Grids ?? [grid])
            if (member.TryGet<CubeGridComponent>() is { } cubeGrid)
                foreach (var block in cubeGrid.CubeBlockStorage.GetAllCubeBlocks())
                    if (block != null && SubspaceGenerator.IsGenerator(block.Definition.Guid))
                    {
                        has = true;
                        break;
                    }
        return new HudShip(assembly, character, has, why ?? (assembly == null ? "ship cannot travel" : null));
    }

    internal static CleanupSnapshot Cleanup() => new(SubspaceTransit.State, SubspaceTransit.Tx.Registered,
        SubspaceTransit.RegistryHeld, SubspaceTransit.Tx.Armed, RouteProbe.Route != null, RouteProbe.Held,
        RouteProbe.Arrival != null, RouteProbe.PendingOrphans, HeadingLock.Active, _run != null, _settle != null,
        _verifyExit != null, Presentation.Live, _exitCheck.Members, _exitCheck.Missing, _exitCheck.Drift, _exitCheck.Speed,
        _idleResult?.Verdict, _idleResult?.Why, FreePilot.Active);

    /// <summary>Phase 6B: the post-exit idle window (I6) is still running.</summary>
    internal static bool IdlePending => _idle != null;
    internal static bool IdleMeasured => _idleResult != null;

    private sealed class Settling(Session session, ShipAssembly assembly, DEntity[] registry, TimeSpan since, string reason, int engagement)
    {
        public readonly Session Session = session;
        public readonly int Engagement = engagement;
        public readonly Entity Grid = assembly.Anchor;
        public readonly Entity[] Grids = assembly.Grids;
        public readonly int CoreCount = assembly.CoreCount;   // Phase 6C: the anchor's rigid group, a prefix of Grids
        public Entity[] Core => Grids[..CoreCount];
        public readonly DEntity[] Registry = registry;
        public float LastSpeed, MaxSpeed;           // Phase 6B audit: largest member speed before the settle zero write
        public string LastFastest = "";
        public readonly TimeSpan Since = since;
        public readonly string Reason = reason;
        public int Ticks;
    }

    public static void Declare()
    {
        _warp = Feature.Define("Experimental Warp", feature =>
        {
            feature.Postfix(typeof(Scene), nameof(Scene.Tick), typeof(Hooks), nameof(SceneTick), args: [typeof(bool)]);
            feature.Postfix(typeof(HUDNotificationCollectionViewModel), ".ctor", typeof(Hooks), nameof(CaptureHud),
                allOverloads: true);
        });
        // Routine messages: the native toast stack (top right). Missing: they fall back to the native text notification.
        _toasts = Feature.Define("Warp notifications (native toasts)", feature =>
        {
            feature.NeedMethod(typeof(InGameNotificationsScreenViewModel), nameof(InGameNotificationsScreenViewModel.DisplayNotification), [typeof(NotificationViewModel)]);
            feature.Postfix(typeof(InGameNotificationsScreenViewModel), ".ctor", typeof(Hooks), nameof(CaptureToasts), allOverloads: true);
        }, _warp);
        NativeWarpSpeed.Declare(_warp);
        WarpEffects.Declare(_warp);
        HeadingLock.Declare(_warp);
        WarpFreeLook.Declare(_warp);
        // Phase 5: read-only record of what a save captures. WorldSessionComponent.Serialize is the save's
        // session snapshot, called on the DCS thread between server ticks (after Scene.MoveToDCS()).
        Feature.Define("Save observer (Phase 5)", feature =>
            feature.Prefix("Keen.Game2.Game.SessionComponents.WorldSessionComponent", "Serialize", typeof(Hooks), nameof(SaveCapture),
                pick: m => m.GetParameters().Length == 0));
        PassengerProbe.Declare();
    }

    private static string RunPhase() => _run is not { } run ? (_settle != null ? "settling" : "idle")
        : run.Started ? (run.Holding ? "holding" : run.Motion.Braking ? "braking" : "transit")
        : run.Committing ? "committing" : "charging";

    private static void SaveCapture()
    {
        try
        {
            var run = _run;
            string phase = RunPhase();
            DiagLog.Event("save.capture", string.Create(CultureInfo.InvariantCulture,
                $"phase={phase} transit={SubspaceTransit.State} registry={SubspaceTransit.RegistryHeld} preloads={RouteProbe.Held} " +
                $"progress={(run == null ? 0 : run.RouteOffset + run.Motion.Distance):F1} speed={(run?.Started == true ? run.Motion.Speed : 0):F0} inputLocked={HeadingLock.Active}"),
                run?.Grid.DEntity.ToString() ?? "");
            if (run?.Committed == true || _settle != null)
                Log.Write($"Save captured during warp ({phase}): the ship is saved at rest at its current route pose; transit state is not saved.");
        }
        catch (Exception) { }   // never disturb the save
    }

    // Called by the engine pump. File I/O stays off the server simulation path.
    public static void Tick() => _warp.Run(() =>
    {
        _ = Settings.Value;
        _enabled = true;
        AutotestDriver.Poll();
        WarpEffects.CheckSession(Sessions.Client);
        GeneratorAudio.CheckSession(Sessions.Client);
    });

    public static void Stop()
    {
        _stopped = true;
        SubspaceTransit.Abort("plugin stopped", writes: false);
        RouteProbe.Drop("plugin stopped");
        _settle = null;
        _idle = null;
        ReleaseProbe.Stop();
        PassengerProbe.Stop();
        HeadingLock.Release("plugin stopped");
        WarpFreeLook.Stop();            // the camera leaves its warp free-look with the lock
        FreePilot.End("plugin stopped");
        NativeWarpSpeed.Clear();
        WarpEffects.Clear();
        GeneratorAudio.Stop("plugin stopped");
        GeneratorSingularity.Stop();
        SubspaceEnergy.Shutdown();      // 6.5-9: no generator stays suspended
    }

    private static void CaptureHud(HUDNotificationCollectionViewModel __instance) =>
        Volatile.Write(ref _notifications, __instance);

    private static void CaptureToasts(InGameNotificationsScreenViewModel __instance) =>
        Volatile.Write(ref _toastScreen, __instance);

    private static void SceneTick(Scene __instance)
    {
        if (Sessions.Client is { } client && client.Scene == __instance)
        {
            PollKeyboard(client);
            AutotestMouse.ClientTick(client);   // heading-lock fix autotest: real mouse look, client side
            return;
        }

        var server = Sessions.Server;
        if (server?.Scene != __instance)
            return;

        if (_run is { } previous && previous.Session != server)
        {
            _run = null;
            Presentation.End("server session changed");
            SubspaceTransit.Abort("server session changed", writes: false);
            RouteProbe.Drop("server session changed");
            _settle = null;
            HeadingLock.Release("server session changed");
            FreePilot.End("server session changed");
            NativeWarpSpeed.Clear();
            WarpEffects.Clear();
        }

        var toggle = Interlocked.Exchange(ref _toggleFor, null);
        if (toggle?.Server != server)
            toggle = null;
        bool cycle = Interlocked.Exchange(ref _cycleFor, null) == server;
        bool arm = Interlocked.Exchange(ref _autotestFor, null) == server;
        try
        {
            SubspaceTransit.BeginTick(server);
            AssemblyProbe.TickTail(server.IsEntityInScene, _settle != null, server.Get<IPhysics>);   // Phase 6B: post-exit samples, before the settle zeroing
            VerifyExit(server);
            IdleTick(server);
            // 6D-1: a moving unseated passenger disturbs a rest-reference window like pilot input (rejected, never a baseline)
            bool passengerActivity = FreePilot.Activity(server);
            ReleaseProbe.Tick(server, Busy || _idle != null, () => FindRestGrids(server), d => passengerActivity || FlightInputActive(d));   // Phase 6B: read-only release diagnostics
            PassengerProbe.Tick(server, RunPhase(), _run?.Assembly.Grids, () => ControlledAssembly(server, out _)?.Grids, _idle != null);   // Phase 6D-0: read-only
            // A key press without a ship to warp is dropped here, silently. Braking and the other safety functions never pass this gate.
            if (toggle != null || cycle)
            {
                var seat = SeatedPilot(server);
                bool Eligible() => HasEligible(server, seat!.Value);
                if (!WarpKeyGate.Toggle(seat != null, _run != null, Eligible))
                    toggle = null;
                cycle = cycle && WarpKeyGate.Cycle(seat != null, Eligible);
            }
            // Phase 5: a physical warp key press always wins over the autotest, which stops.
            if (toggle != null)
                AutotestDriver.Abort("warp key pressed by the pilot");
            double now = server.Get<IGameTime>().FrameTime.TotalSeconds;
            if (arm)
                AutotestDriver.Toggle(server, now, idle: !Busy && _enabled && !_faulted && IsCreativeSolo(server));
            if (AutotestDriver.Tick(server, now))
                toggle ??= new ToggleRequest(server, null);
            Advance(server, toggle, cycle);
            Settle(server);
            if (!server.IsUnloading)
                RouteProbe.Tick(server, _run != null || _settle != null, server.Get<IGameTime>().FrameTime.TotalSeconds);
            AssemblyCensus.Tick(server, now, _run is { Committed: true } || SubspaceTransit.State != TransitState.Idle);
            SubspaceHud.ServerTick(server, now);   // Phase 6.5-4: HUD sample, read-only
        }
        catch (Exception ex)
        {
            _faulted = true;
            Log.Write($"Warp disabled for this launch after a simulation error: {ex}");
            if (_run != null)
                Finish("simulation error");
            else
                Notify(Notices.Refused("simulation error"), "WARP ACTIVATION REJECTED · simulation error");
        }
        finally
        {
            // Outside Scene.Tick: arms at most one continuation, for the next tick's Teleport phase or shared-motion slot.
            SubspaceTransit.EndTick(server, _run != null);
        }
    }

    private static void PollKeyboard(Session client)
    {
        var engine = Singleton<VRageCore>.Instance.Engine;
        var window = engine.Single<IPlatformWindows>().Window;
        var keyboard = engine.Get<InputEngineComponent>().DeviceManager.Keyboard;
        bool held = keyboard?.GetDigitalState(Keyboard.Toggle) == true;
        bool cycleHeld = keyboard?.GetDigitalState(Keyboard.Cycle) == true;
        bool armHeld = keyboard?.GetDigitalState(Keyboard.Autotest) == true;
        bool acceptsInput = window.IsActive && !window.ShowCursor && !_stopped;
        // Only from the control seat: the cockpit is among what the local player controls, and no spectator camera is above it.
        bool piloting = (held || cycleHeld) && NativeWarpSpeed.Piloting(client);
        bool toggle = WarpKeyGate.Pressed(held, _keyDown, acceptsInput, piloting);
        if (_keyDown && !held)
            Interlocked.Increment(ref _releaseSeq);
        _keyHeld = acceptsInput && held && piloting;
        var cockpit = NativeWarpSpeed.ObserveCockpit(client, toggle);
        if (toggle && Sessions.Server is { } server)
            Interlocked.Exchange(ref _toggleFor, new ToggleRequest(server, cockpit));
        else if (WarpKeyGate.Pressed(cycleHeld, _cycleKeyDown, acceptsInput, piloting))
            Interlocked.Exchange(ref _cycleFor, Sessions.Server);
        if (acceptsInput && armHeld && !_armKeyDown)
            Interlocked.Exchange(ref _autotestFor, Sessions.Server);
        _keyDown = held;
        _cycleKeyDown = cycleHeld;
        _armKeyDown = armHeld;
        WarpEffects.UpdateClient(client, acceptsInput);
    }

    /// <summary>The character that pilots a ship from a cockpit now, and that ship's grid.</summary>
    private static (Entity Pilot, Entity Grid)? SeatedPilot(Session server)
    {
        var characters = new List<Entity>();
        server.TryFillAliveCharacters(characters);
        foreach (var character in characters)
            if (character.Components.OfType<SeatableComponent>().FirstOrDefault()?.CurrentSeat is SeatComponent { Parent: { } grid } seat &&
                seat.Pilot == character && seat.Entity.Components.OfType<CockpitComponent>().Any())
                return (character, grid);
        return null;
    }

    /// <summary>A generator the charge pool accepts on the ship or what is attached to it (a running warp: on its own fixed assembly, by the
    /// in-transit rule). A ship that cannot travel now counts with its own grid, so its refusal is still shown.</summary>
    private static bool HasEligible(Session server, (Entity Pilot, Entity Grid) seat) =>
        _run is { } run ? SubspaceEnergy.HasEligible(server, run.Assembly.Grids, seat.Pilot, run.Started)
            : SubspaceEnergy.HasEligible(server, ShipAssembly.Find(server, server.Get<IPhysics>(), seat.Pilot, seat.Grid, out _)?.Grids ?? [seat.Grid], seat.Pilot, false);

    private static class Keyboard
    {
        public static readonly Keen.VRage.Core.Input.DigitalInput Toggle = PluginKeys.Get("toggle", ToggleKey);
        public static readonly Keen.VRage.Core.Input.DigitalInput Cycle = PluginKeys.Get("cycle", CycleKey);
        public static readonly Keen.VRage.Core.Input.DigitalInput Autotest = PluginKeys.Get("autotest", "Keyboard::NumpadMultiply");
    }

    private static void Advance(Session server, ToggleRequest? toggle, bool cycle)
    {
        if (server.IsUnloading)
        {
            // Native flight is still configured. A disappearing world needs no physics mutation.
            _run = null;
            Presentation.End("world unloading");
            AutotestDriver.Abort("world unloading");
            AssemblyCensus.Drop("world unloading");
            ShipAssembly.Unwatch();
            SubspaceTransit.Abort("world unloading", writes: false);
            RouteProbe.Drop("world unloading");
            _settle = null;
            HeadingLock.Release("world unloading");
            FreePilot.End("world unloading");
            NativeWarpSpeed.Clear();
            WarpEffects.Clear();
            return;
        }

        if (!_enabled || _stopped || _faulted)
        {
            _readyFor = null;
            if (_run != null)
                Finish("experimental test disabled");
            else if (toggle != null)
                Notify(Notices.Refused("experimental test is disabled"), "WARP ACTIVATION REJECTED · experimental test is disabled");
            return;
        }

        if (_readyFor != server && IsWarpWorld(server))
        {
            _readyFor = server;
            _lastSettle = double.NaN;   // I7 counts repeated engagements within one session only
            _selectedLevel = 0;
            bool survival = !IsCreativeSolo(server);
            Log.Write(survival ? "Warp world: single-player SURVIVAL (development arm present): finite energy accounting." : "Warp world: single-player Creative.");
            DiagLog.Event("warp.world", survival ? "survival armed" : "creative");
            Notify(Notices.Ready(Levels[_selectedLevel].Name, Levels[_selectedLevel].Speed), $"SUBSPACE DRIVE READY · {Levels[_selectedLevel].Display("SELECTED")}");
        }

        if (cycle && _run?.Motion.Braking != true && toggle == null && IsWarpWorld(server))
            ChangeLevel(server, (_selectedLevel + 1) % (Settings.Value.EnableWarpIII ? Levels.Length : 2));

        // A transit failure with no run left (session change, unload) was already handled; never pin it on the next charge.
        if (_run == null)
            SubspaceTransit.TakeFailure();
        if (_run == null && toggle == null)
            return;

        var clock = server.Get<IGameTime>();
        var physics = server.Get<IPhysics>();
        if (_run is not { } run)
        {
            if (clock.DeltaTime > TimeSpan.Zero)
                BeginCharge(server, physics, clock.FrameTime, toggle?.ClientCockpit);
            return;
        }

        if (SubspaceTransit.TakeFailure() is { } failure)
        {
            Finish(failure);
            return;
        }

        long releases = Releases;
        if (!run.Committed)
        {
            // Phase 4C: normal flight while charging. Releasing the key, even between two ticks, cancels.
            if (run.Hold.Update(clock.FrameTime.TotalSeconds, KeyHeld, releases) == HoldState.Cancelled)
            {
                Finish("activation key released");
                return;
            }
        }
        // A key that is still held from the charge never disengages: it takes a release and a new press.
        else if (toggle != null && !run.Hold.CanDisengage(releases))
            toggle = null;
        if (toggle != null && run.Committed && !run.Started)
        {
            Finish("pilot disengaged");
            return;
        }
        if (toggle != null && run.Committed && !run.Motion.Braking)
        {
            run.ManualExit = true;
            run.Motion.Brake();     // even a zero-speed stop is released through the arrival gate
            Log.Write("WARP DECELERATING");     // the exit sound and the end notice carry it
        }

        if (clock.DeltaTime <= TimeSpan.Zero || clock.FrameTime == run.LastTick)
            return;

        var stepTime = clock.FrameTime - run.LastTick;
        var faults = AutotestDriver.Faults;     // Phase 5 fault injection; null outside an autotest case
        if (faults?.Throw(clock.FrameTime.TotalSeconds) == true)
            throw new InvalidOperationException("autotest: injected simulation error");
        if (stepTime <= TimeSpan.Zero || stepTime > MaxStepTime || faults?.Discontinuity(clock.FrameTime.TotalSeconds) == true)
        {
            Finish("simulation time discontinuity");
            return;
        }
        // Phase 6.5-2: consumption per simulation tick from the breach; reserve or generator loss only ever starts braking.
        if (run.Started && SubspaceEnergy.Consume(server, run.Assembly, run.Settings, stepTime.TotalSeconds, run.Motion.Speed, run.Motion.Braking)
            is { } energyBrake && !run.Motion.Braking)
        {
            run.Motion.Brake();
            run.BrakeReason = energyBrake;
            DiagLog.Event("energy.brake", $"reason={energyBrake}", run.Grid.DEntity.ToString());
            Log.Write($"WARP DECELERATING · {energyBrake}");     // the HUD panel shows the auto-brake; the end notice says why
        }

        if (ShipAssembly.TopologyChange is { } topology)
        {
            Finish($"assembly topology changed ({Topology(server, physics, run)}: {topology})");
            return;
        }
        // 6D-1: from the commit, a pilot who stands up stays a member (fixed at the commit) and is carried; the seat and
        // assembly search below needs a seated pilot, so while free the fixed assembly, its drift and joint checks stand.
        bool free = false;
        if (run.Committed && FreePilot.Active)
        {
            var (action, paxWhy) = FreePilot.AfterTick(server);
            if (action is FreeAction.Exit or FreeAction.Violation || (action == FreeAction.StopShort && !run.Started))
            {
                Finish(paxWhy!);
                return;
            }
            if (action == FreeAction.StopShort && !run.StopShort)
            {
                StopShort(run, paxWhy, clock.FrameTime.TotalSeconds);
                Arrive(physics, run, clock.FrameTime.TotalSeconds, clock.FrameTime);
                return;
            }
            free = FreePilot.Free;
        }
        if (free)
        {
            if (!IsWarpWorld(server) || !run.Assembly.Grids.All(server.IsEntityInScene))
            {
                Finish("pilot or grid no longer eligible (ship not present)");
                return;
            }
        }
        else
        {
            string? why = null;
            ShipAssembly? assembly = null;
            if (!IsWarpWorld(server) ||
                FindControlledGrid(server, physics, out var character, out var cockpit, out assembly, out why) != run.Grid ||
                character != run.Character || cockpit != run.Cockpit)
            {
                Finish($"pilot or grid no longer eligible ({why ?? "pilot or seat changed"})");
                return;
            }
            if (assembly!.Key != run.Assembly.Key)
            {
                Finish($"assembly membership changed ({Topology(server, physics, run)})");
                return;
            }
        }

        var data = run.Grid.Data;
        var actual = data.GetWorldTransform();
        if (!actual.IsValidAndRotationIsNormalized())
        {
            Finish("invalid grid transform");
            return;
        }
        // Phase 4C: from the commit on, all pilot flight input is ignored natively (HeadingLock); it only counts.
        if (run.Committed && !free)
        {
            var (movement, rotation) = FlightInput(data);
            if (movement)
                run.MovementTicks++;
            if (rotation)
                run.RotationTicks++;
        }
        if (!run.Assembly.TryGetSweepRadius(physics, out float radius))
        {
            Finish("invalid ship collider bounds");
            return;
        }
        radius += (float)FreePilot.Margin;   // 6D-1: a free pilot may stand up to the C5 boundary outside the hull
        if (!run.Started)
        {
            run.LastTick = clock.FrameTime;
            if (!Spool(server, physics, run, data, actual, stepTime.TotalSeconds, clock.FrameTime, radius, releases))
                return;
        }
        // 6D-1 C8: the relocation was held for a pending unseat (the ship stayed where the stored seat pose is valid): stage
        // the same target again for the next tick, at the shared-motion slot. Nothing else advances this tick.
        if (run.Started && SubspaceTransit.HeldTick == SubspaceTransit.CurrentTick)
        {
            HoldOrStage(run, run.LastTarget, clock.FrameTime);
            return;
        }
        // Ordering check: a relocation staged last tick must have been applied in this tick's relocation phase
        // (Teleport before Simulation; Phase 6B shared-motion slot before the physics step), before this postfix.
        // Then the observed position is the commanded one.
        if (run.StagedTick >= 0 && run.StagedTick == SubspaceTransit.CurrentTick - 1 && SubspaceTransit.AppliedTick != SubspaceTransit.CurrentTick)
        {
            DiagLog.Violation("transit-invariant", $"relocation staged in tick {run.StagedTick} not applied before tick {SubspaceTransit.CurrentTick} postfix");
            Finish("staged relocation not applied");
            return;
        }
        double deviation = (actual.Position - run.LastTarget).Length() + (faults?.ExtraDeviation(clock.FrameTime.TotalSeconds) ?? 0);
        run.MaxDeviation = Math.Max(run.MaxDeviation, deviation);
        if (run.Started)
        {
            // Phase 6B diagnostics: the postfix of a sampled relocation, and each 0.5 m step of the deviation (before the guard).
            bool matched = SubspaceTransit.AppliedTick == SubspaceTransit.CurrentTick && AssemblyProbe.SampledTick == SubspaceTransit.CurrentTick;
            bool step = AssemblyProbe.DeviationStep(deviation);
            bool burst = AssemblyProbe.TakeBurst();
            if (matched || step || burst)
            {
                string phase = matched ? "tick" : step ? "deviation" : "migrate";
                string extra = string.Create(CultureInfo.InvariantCulture, $"tick={SubspaceTransit.CurrentTick} deviation={deviation:F3} speed={run.Motion.Speed:F0}");
                AssemblyProbe.Sample(phase, run.Assembly.Core, SubspaceTransit.Offsets, new WorldTransform(run.LastTarget, run.Origin.Orientation),
                    server.IsEntityInScene, extra, physics);
                // Phase 6C: I1-I3 of every other shared-motion group (articulated); err there is the distance from the anchor.
                foreach (var group in run.Assembly.SharedGroups.Where(g => g[0] != run.Grid))
                    AssemblyProbe.Sample(phase, group, [], new WorldTransform(run.LastTarget, run.Origin.Orientation), server.IsEntityInScene, extra + " group=articulated", physics);
            }
            // Phase 6B I4: after a zero-velocity relocation and the step, every member stays at rest; no growth.
            // Phase 6C: the anchor's rigid group; articulated grids move by design (joint invariant below).
            if (SubspaceTransit.AppliedTick == SubspaceTransit.CurrentTick)
            {
                var (speed, _, fastest) = AssemblySpeed(run.Assembly.Core, server.IsEntityInScene);
                SpeedHistory.Add(SubspaceTransit.CurrentTick, speed, fastest);
                var i4Outcome = run.I4.Step(speed, out string? i4);
                if (i4Outcome == I4Monitor.Outcome.Failed)
                {
                    run.SpeedFailed = true;
                    // Full-precision velocities of every core member and the recent history.
                    string detail = string.Create(CultureInfo.InvariantCulture,
                        $"tick {SubspaceTransit.CurrentTick}, member {fastest}: {i4}; speed {speed:R} (previous {run.LastSpeed:R}, margin over floor {speed - AssemblyInvariants.GrowthFloor:E3}, tolerated excursions {run.I4.Tolerated}, peak {run.I4.Peak:R}, migrations {TransitDiagnostics.MigrationCount} (at the excursion {run.I4Migrations})); members {VelocityDump(run.Assembly.Core, server.IsEntityInScene)}; history {SpeedHistory.Dump()}");
                    DiagLog.Violation("invariant-I4", detail);
                    Log.Write("I4 diagnostics: " + detail);
                    Finish($"assembly velocity invariant broken ({i4})");
                    return;
                }
                if (i4Outcome != I4Monitor.Outcome.Ok)
                {
                    // Tolerated excursion and its recovery: what, where, and the migrations around it (the suspected cause).
                    if (i4Outcome == I4Monitor.Outcome.Tolerated)
                        run.I4Migrations = TransitDiagnostics.MigrationCount;
                    string note = string.Create(CultureInfo.InvariantCulture,
                        $"{i4Outcome} tick {SubspaceTransit.CurrentTick}, fastest {fastest}: speed {speed:R} (previous {run.LastSpeed:R}, floor {AssemblyInvariants.GrowthFloor}, excursion {run.I4.Tolerated}/{I4Monitor.MaxTolerated}, peak {run.I4.Peak:R}); migrations {TransitDiagnostics.MigrationCount} (at the excursion {run.I4Migrations}); members {VelocityDump(run.Assembly.Core, server.IsEntityInScene)}");
                    DiagLog.Event("i4.excursion", note);
                    if (i4Outcome == I4Monitor.Outcome.Tolerated)
                        Log.Write("I4 residual tolerated: " + note);
                }
                run.LastSpeed = speed;
                run.MaxSpeed = Math.Max(run.MaxSpeed, speed);
                run.SpeedTicks++;
            }
        }
        run.CheckedTicks++;
        if (deviation > MaxDeviation)
        {
            Finish(string.Create(CultureInfo.InvariantCulture, $"grid position deviation {deviation:F2} m"));
            return;
        }
        // Phase 6B: relative transforms are preserved by construction; a drift means the assembly is no longer rigid.
        if (SubspaceTransit.Offsets is { } offsets && offsets.Length == run.Assembly.Grids.Length && offsets.Length > 1)
        {
            double drift = run.Assembly.Drift(offsets);
            run.MaxDrift = Math.Max(run.MaxDrift, drift);
            if (drift > MaxMemberDrift)
            {
                Finish(string.Create(CultureInfo.InvariantCulture, $"assembly integrity lost (member drift {drift:F3} m)"));
                return;
            }
        }
        // Phase 6C: every unlocked joint holds together and moves within its block's capability.
        if (run.Started && run.Assembly.Articulated)
        {
            if (run.Assembly.CheckJoints(clock.FrameTime.TotalSeconds, out double growth) is { } joint)
            {
                DiagLog.Violation("invariant-joint", $"tick {SubspaceTransit.CurrentTick}: {joint}");
                Finish($"joint integrity lost ({joint})");
                return;
            }
            run.MaxJointError = Math.Max(run.MaxJointError, growth);
            run.JointTicks++;
        }

        // Phase 3: every step must leave its braking distance plus margin inside the natively cleared corridor.
        // Route distances count from the engage pose; the profile counts from the handover (RouteOffset).
        double cleared = RouteProbe.Update(server, actual.Position, run.RouteOffset, run.Motion, run.Level.Speed,
            run.Settings.DecelerationSeconds, clock.FrameTime.TotalSeconds, (from, to) => GetSpaceRejection(server, data, from, to, radius));
        var decision = RouteClearance.Plan(run.Motion, stepTime.TotalSeconds, cleared - run.RouteOffset,
            RouteProbe.Route?.Margin ?? double.PositiveInfinity, out var proposed);
        // Phase 4B: the ship is released only into a verified exit pose (ArrivalGate). Until then it holds in transit.
        double now = clock.FrameTime.TotalSeconds;
        if (run.StopShort)
        {
            Arrive(physics, run, now, clock.FrameTime);
            return;
        }
        if (decision == ClearanceDecision.Stop)
        {
            RouteProbe.Stops++;
            DiagLog.Event("route.brake", string.Create(CultureInfo.InvariantCulture,
                $"progress={run.Motion.Distance:F0} speed={run.Motion.Speed:F0} cleared={cleared:F0} limit={RouteProbe.Route?.LimitRefine ?? RefineState.None} remaining={cleared - run.RouteOffset - run.Motion.Distance:F0} required={RouteClearance.StopDistance(run.Motion) + (RouteProbe.Route?.Margin ?? 0):F0} decision=stop"), run.Grid.DEntity.ToString());
            run.BrakeReason = "route clearance lost: emergency stop";
            StopShort(run, null, now);
            Arrive(physics, run, now, clock.FrameTime);
            return;
        }
        if (decision == ClearanceDecision.Brake)
        {
            RouteProbe.Brakes++;
            var limit = RouteProbe.Route?.LimitRefine ?? RefineState.None;
            bool unverified = limit is RefineState.Pending or RefineState.Unverified;
            run.BrakeReason = unverified ? UnverifiedBrake : "route obstruction ahead";
            double at = run.RouteOffset + run.Motion.Distance;
            DiagLog.Event("route.brake", string.Create(CultureInfo.InvariantCulture,
                $"progress={run.Motion.Distance:F0} speed={run.Motion.Speed:F0} cleared={cleared:F0} limit={limit} remaining={cleared - at:F0} required={RouteClearance.StopDistance(run.Motion) + (RouteProbe.Route?.Margin ?? 0):F0} decision=brake"), run.Grid.DEntity.ToString());
            if (unverified)
            {
                Log.Write("WARP DECELERATING · route not verified ahead");   // the central warning says ROUTE UNVERIFIED, no collision claimed
                run.RouteUnverified = true;
            }
            else
            {
                Log.Write("WARP DECELERATING · route obstruction ahead");     // the central collision warning carries it
                run.Threatened = true;
                DiagLog.Event("threat.armed", string.Create(CultureInfo.InvariantCulture, $"visible={RouteProbe.TryThreat(out _)}"), run.Grid.DEntity.ToString());
            }
        }
        // An unverified brake whose block the refinement later confirms becomes a collision threat (highlight and warning).
        if (run.RouteUnverified && !run.Threatened && RouteProbe.TryThreat(out _))
        {
            run.Threatened = true;
            DiagLog.Event("threat.armed", "visible=True confirmed after an unverified brake", run.Grid.DEntity.ToString());
        }
        // Visual only: where the route probe found the obstruction (a moving one is followed). Never affects the braking.
        if (run.Threatened && RouteProbe.TryThreat(out var threat))
            WarpEffects.Threat(run.EffectSession, threat);
        if (proposed.Braking && RouteProbe.Arrival == null)
            RouteProbe.StartArrival(run.RouteOffset + RouteClearance.RouteEnd(proposed), now);
        if (RouteProbe.Arrival is { } gate)
        {
            CheckArrival(physics, run, gate, now);
            switch (gate.Decide(run.RouteOffset + proposed.Distance, proposed.Complete, now))
            {
                case ArrivalDecision.Blocked:
                    StopShort(run, gate.Blocked(now), now);
                    Arrive(physics, run, now, clock.FrameTime);
                    return;
                case ArrivalDecision.Hold:
                    Hold(run, "verifying destination", clock.FrameTime);
                    return;
            }
        }

        if (proposed.Complete && proposed.Distance == run.Motion.Distance)
        {
            Finish(EndReason(run));
            return;
        }
        var target = run.Base + run.Direction * proposed.Distance;
        // Phase 4B: a refused step stops short; the ship is released only once its current pose is verified.
        if (GetSpaceRejection(server, data, actual.Position, target, radius) is { } rejection)
        {
            StopShort(run, rejection, now);
            Arrive(physics, run, now, clock.FrameTime);
            return;
        }

        // Secondary near-field safeguard, kept until native probe coverage is validated. Phase 6B: each member's own
        // hull box, not a sphere around the anchor origin (that origin can lie far outside the hull).
        if (!run.Assembly.IsPathClear(physics, actual.Position, target, MaxSweepDistance, out var hit, FreePilot.Margin))
        {
            DiagLog.Event("route.nearfield", $"progress={run.Motion.Distance:F1} {hit}", run.Grid.DEntity.ToString());
            StopShort(run, "obstacle detected", now);
            Arrive(physics, run, now, clock.FrameTime);
            return;
        }

        if (!HoldOrStage(run, target, clock.FrameTime))
            return;
        run.Moved = true;
        bool autoBraking = proposed.Braking && !run.Motion.Braking && decision == ClearanceDecision.Proceed;
        run.Motion = proposed;
        if (proposed.Complete)
            Finish(EndReason(run));
        else
        {
            NativeWarpSpeed.Publish(run.Direction, proposed.Speed);
            WarpEffects.Publish(run.EffectRun, run.EffectSession, run.Direction, proposed, run.Settings, run.Level.Speed, run.BrakeReason);
            Presentation.Motion(proposed.Braking, proposed.Speed, run.Level.Speed);
            if (autoBraking)
                Log.Write("WARP DECELERATING · activation limit approaching");
        }
    }

    private static string EndReason(WarpRun run) =>
        run.BrakeReason ?? (run.ManualExit ? "pilot disengaged" : "maximum activation duration reached");

    /// <summary>Phase 4B: give up the planned exit; verify and release at the ship's current pose instead.</summary>
    private static void StopShort(WarpRun run, string? why, double now)
    {
        run.StopShort = true;
        double at = run.RouteOffset + run.Motion.Distance;
        if (why != null)
            run.BrakeReason = (run.BrakeReason ?? (run.ManualExit ? "pilot disengaged" : null)) is { } earlier
                ? $"{earlier}; stopped short ({why})" : $"stopped short ({why})";
        RouteProbe.StartArrival(at, now);
        DiagLog.Event("arrival.stop-short", string.Create(CultureInfo.InvariantCulture,
            $"reason={why ?? run.BrakeReason} at={at:F1} speed={run.Motion.Speed:F0}"), run.Grid.DEntity.ToString());
        Log.Write($"WARP STOPPING · {why ?? run.BrakeReason} · verifying exit space");
    }

    /// <summary>Stop-short: release at the current pose once verified; otherwise hold and retry, never release unverified.</summary>
    private static void Arrive(IPhysics physics, WarpRun run, double now, TimeSpan frame)
    {
        if (RouteProbe.Arrival is not { } gate)
        {
            Finish("arrival gate unavailable");
            return;
        }
        CheckArrival(physics, run, gate, now);
        switch (gate.Decide(gate.Target, completes: true, now))
        {
            case ArrivalDecision.Proceed:
                Finish(EndReason(run));
                return;
            case ArrivalDecision.Blocked:
                // Fail closed: stay in transit and verify again with a fresh preload.
                DiagLog.Event("arrival.retry", $"reason={gate.Blocked(now)}", run.Grid.DEntity.ToString());
                run.Retried = true;
                RouteProbe.StartArrival(gate.Target, now);
                break;
        }
        Hold(run, "exit space not verified", frame);
    }

    private static void Hold(WarpRun run, string why, TimeSpan frame)
    {
        if (!run.Holding)
        {
            run.Holding = true;
            DiagLog.Event("arrival.hold", $"reason={why}", run.Grid.DEntity.ToString());
            Notify(Notices.Holding, $"WARP HOLD · {why}");
        }
        HoldOrStage(run, run.LastTarget, frame);
    }

    /// <summary>
    /// Every 0.1 s: a self-excluded occupancy query of the exit pose, and the native free-space test while the ship's
    /// bounds are clear of it (<c>IFindFreeSpace.IsSpaceFree</c> cannot exclude the ship itself).
    /// </summary>
    private static void CheckArrival(IPhysics physics, WarpRun run, ArrivalGate gate, double now)
    {
        if (!gate.DueForCheck(now))
            return;
        var anchorTarget = new WorldTransform(run.Base + run.Direction * (gate.Target - run.RouteOffset), run.Origin.Orientation);
        var anchorNow = run.Grid.Data.GetWorldTransform();
        double ship = run.RouteOffset + run.Motion.Distance;
        bool? free = gate.Target - ship >= (RouteProbe.Route?.Offset ?? double.PositiveInfinity) ? true : null;
        bool occupied = false;
        // Phase 6B: every member's own collider at its exit pose (relative transform kept), ignoring all members.
        foreach (var grid in run.Assembly.Grids)
        {
            var pose = ShipAssembly.PoseAt(grid.Data.GetWorldTransform(), anchorNow, anchorTarget);
            var collider = physics.GetBodyCollider(grid.DEntity);
            if (free == true)
                free = FindFreeSpace(run.Session)!.IsSpaceFree(pose, collider);
            occupied |= IsOccupied(physics, run.Registry, pose, collider);
        }
        // Phase 6C: each articulated part's reach sphere at the exit pose; an unreadable reach is occupied (fail closed).
        if (run.Assembly.Envelope(physics) is not { } reach)
            occupied = true;
        else
            foreach (var r in reach)
            {
                var center = WorldTransform.Transform(WorldTransform.TransformInv(new Vector3D(r.Center[0], r.Center[1], r.Center[2]), anchorNow), in anchorTarget);
                var pose = new WorldTransform(center, Quaternion.Identity);
                using var sphere = physics.Colliders.AllocateCollider(new SphereColliderArgs((float)r.Radius));
                if (free == true)
                    free = FindFreeSpace(run.Session)!.IsSpaceFree(pose, sphere);
                occupied |= IsOccupied(physics, run.Registry, pose, sphere);
            }
        if (AutotestDriver.Faults is { } faults)
        {
            int index = faults.Gate(gate);
            free = faults.FreeSpace(index, free);
            occupied |= faults.Occupied(index, gate.RequestedAt, gate.HoldSince, now);
        }
        bool changed = double.IsNegativeInfinity(gate.CheckedAt) || occupied != gate.Occupied ||
            (free is { } f && (!gate.FreeSpaceChecked || f != gate.FreeSpaceOk));
        gate.Record(free, occupied, now);
        if (changed)
            DiagLog.Event("arrival.check", string.Create(CultureInfo.InvariantCulture,
                $"target={gate.Target:F1} ship={ship:F1} freeSpace={(free?.ToString() ?? "skipped")} occupied={occupied}"), run.Grid.DEntity.ToString());
    }

    private static IFindFreeSpace? FindFreeSpace(Session server) =>
        server.SessionComponents.Components.OfType<IFindFreeSpace>().FirstOrDefault();

    // Native Havok overlap of a member collider at a pose, ignoring every travelling entity (grids, seats, pilot).
    private static bool IsOccupied(IPhysics physics, DEntity[] ignore, in WorldTransform pose, IPhysicsCollider collider)
    {
        using Buffer<NearestQueryHit> hits = default;
        var args = new ColliderQueryArgs(pose, collider, 0f) { Transform = pose, Collider = collider };
        try
        {
            foreach (var entity in ignore)
                args.IgnoredEntities.Add(entity);
            physics.QueryCollider(hits, in args, CollisionPreset.Any);
            return hits.Count > 0;
        }
        finally
        {
            args.Dispose();
        }
    }

    /// <summary>
    /// Phase 4B: after the exit write, keep the ship still and its heading locked until the native re-entry is verified
    /// (transit Idle), the body is present and the released pose is clear. Then flight control returns.
    /// </summary>
    private static void Settle(Session server)
    {
        if (_settle is not { } s)
            return;
        if (s.Session != server || server.IsUnloading || !s.Grids.All(server.IsEntityInScene))
        {
            EndSettle("ship or session gone", violation: null);
            return;
        }
        var clock = server.Get<IGameTime>();
        if (clock.DeltaTime <= TimeSpan.Zero)
            return;
        s.Ticks++;
        // Phase 6B audit: member speed as physics left it, before this tick's zero write (a shared-motion zero is an impulse).
        s.LastSpeed = 0;
        foreach (var grid in s.Core)
            if (grid.Data.TryGet<RigidBodyData>(out var rb) && rb.LinearVelocity.Length() is var v && v >= s.LastSpeed)
                (s.LastSpeed, s.LastFastest) = (v, grid.DEntity.ToString());
        s.MaxSpeed = Math.Max(s.MaxSpeed, s.LastSpeed);
        // Phase 6C: the core is held at rest; articulated grids keep their motion relative to it.
        var hold = SubspaceTransit.HoldMotion(s.Grids, s.CoreCount, Quaternion.Identity);
        for (int i = 0; i < s.Grids.Length; i++)
            if (s.Grids[i].Data.Has<RigidBodyData>())
                s.Grids[i].Data.Set(hold[i]);
        if (SubspaceTransit.State != TransitState.Idle)
            return;
        var physics = server.Get<IPhysics>();
        bool ready = s.Grids.All(g => physics.HasBody(g.DEntity) && g.Data.GetWorldTransform().IsValidAndRotationIsNormalized());
        bool occupied = ready && s.Grids.Any(g => IsOccupied(physics, s.Registry, g.Data.GetWorldTransform(), physics.GetBodyCollider(g.DEntity)));
        if (ready && !occupied)
            EndSettle("ready", violation: null);
        else if (clock.FrameTime - s.Since > SettleTimeout)
            EndSettle(ready ? "occupied" : "physics not ready",
                violation: ready ? "released pose occupied after native re-entry" : "ship physics not ready after native re-entry");
    }

    private static void EndSettle(string outcome, string? violation)
    {
        if (Interlocked.Exchange(ref _settle, null) is not { } s)
            return;
        if (violation != null)
        {
            DiagLog.Violation("arrival", violation);
            Notify(Notices.SafetyCheck, $"WARP · {violation}");
        }
        // Phase 6B I5: the release reading; a settle that did not release has no valid reading.
        string? i5 = outcome == "ready" ? AssemblyInvariants.Exit(s.LastSpeed) : $"settle {outcome}";
        DiagLog.Event("warp.settle", string.Create(CultureInfo.InvariantCulture,
            $"outcome={outcome} ticks={s.Ticks} reason={s.Reason} lastSpeed={s.LastSpeed:F3} lastFastest={s.LastFastest} maxSpeed={s.MaxSpeed:F3} " +
            $"engagement={s.Engagement} i5={(i5 == null ? "pass" : "fail")}"), s.Grid.DEntity.ToString());
        // Readiness is occupancy and physics only (unchanged). A release with members still moving is recorded, not hidden.
        if (outcome == "ready" && i5 != null)
            DiagLog.Violation("settle-speed", string.Create(CultureInfo.InvariantCulture,
                $"I5: released with member {s.LastFastest} at {s.LastSpeed:F3} m/s before the last zero write (max {s.MaxSpeed:F3}): {i5}"));
        HeadingLock.Release(s.Reason);
        ReleaseProbe.Released(outcome);
        if (outcome == "ready" && s.Session.IsEntityInScene(s.Grid))
        {
            // Phase 6B I6: from the release on, the assembly must stay at rest with no correction from the plugin.
            double now = s.Session.Get<IGameTime>().FrameTime.TotalSeconds;
            var (baseline, baselineWhy, stop) = ReleaseProbe.TakeBaseline(s.Core);
            _idle = new Idle(s.Session, s.Core, new IdleWindow(now, baseline, baselineWhy, stop), s.Engagement);
            _idleResult = null;
            _lastSettle = now;
            AssemblyProbe.BeginIdle();
        }
    }

    /// <summary>Phase 6B I4-I6: largest member linear (m/s) and angular (rad/s) speed; NaN when a member is gone or has no body.</summary>
    /// <summary>The last few I4 ticks (speed in m/s, fastest member), for the violation report.</summary>
    private static class SpeedHistory
    {
        private const int Size = 24;
        private static readonly (long Tick, double Speed, string Fastest)[] Ring = new (long, double, string)[Size];
        private static long _count;

        public static void Add(long tick, double speed, string fastest) => Ring[_count++ % Size] = (tick, speed, fastest);

        public static string Dump()
        {
            var text = new System.Text.StringBuilder();
            for (long i = Math.Max(0, _count - Size); i < _count; i++)
            {
                var (tick, speed, fastest) = Ring[i % Size];
                text.Append(CultureInfo.InvariantCulture, $"[{tick}:{speed:R}@{fastest}]");
            }
            return text.ToString();
        }
    }

    private static string VelocityDump(Entity[] grids, Func<Entity, bool> inScene)
    {
        var text = new System.Text.StringBuilder();
        foreach (var grid in grids)
        {
            text.Append(CultureInfo.InvariantCulture, $"[{grid.DEntity}");
            if (inScene(grid) && grid.Data.TryGet<RigidBodyData>(out var rb))
                text.Append(CultureInfo.InvariantCulture, $" v=({rb.LinearVelocity.X:R},{rb.LinearVelocity.Y:R},{rb.LinearVelocity.Z:R}) |v|={rb.LinearVelocity.Length():R} w={rb.AngularVelocity.Length():R}]");
            else
                text.Append(" not in scene]");
        }
        return text.ToString();
    }

    private static (double Speed, double Spin, string Fastest) AssemblySpeed(Entity[] grids, Func<Entity, bool> inScene)
    {
        double speed = 0, spin = 0;
        string fastest = "none";
        foreach (var grid in grids)
        {
            if (!inScene(grid) || !grid.Data.TryGet<RigidBodyData>(out var rb))
                return (double.NaN, double.NaN, grid.DEntity.ToString());
            if (rb.LinearVelocity.Length() is var v && v >= speed)
                (speed, fastest) = (v, grid.DEntity.ToString());
            spin = Math.Max(spin, rb.AngularVelocity.Length());
        }
        return (speed, spin, fastest);
    }

    /// <summary>Phase 6B I6, start of each server postfix: the released assembly stays at rest for the idle window.</summary>
    private static void IdleTick(Session server)
    {
        if (_idle is not { } idle)
            return;
        if (idle.Session != server || server.IsUnloading)
        {
            EndIdle(idle, idle.Window.Cancel("session changed"));
            return;
        }
        var clock = server.Get<IGameTime>();
        if (clock.DeltaTime <= TimeSpan.Zero)
            return;
        var (speed, spin, fastest) = AssemblySpeed(idle.Grids, server.IsEntityInScene);
        var rigid = ReleaseProbe.Measure(idle.Grids, server.IsEntityInScene);   // I6: the non-rigid residual and spread, NaN when unmeasurable
        bool present = idle.Grids.All(server.IsEntityInScene);
        // 6D-1: a moving unseated passenger ends the window unmeasured (it never fails I6 or feeds a baseline)
        if (FreePilot.Activity(server))
        {
            EndIdle(idle, idle.Window.Cancel(CleanupSnapshot.PassengerActivity));
            return;
        }
        var (movement, rotation) = present ? FlightInput(idle.Grids[0].Data) : (false, false);
        var verdict = idle.Window.Add(clock.FrameTime.TotalSeconds, speed, spin, rigid?.Residual ?? double.NaN, rigid?.Spread ?? double.NaN, movement || rotation, present);
        if (present)
            AssemblyProbe.IdleSample(idle.Grids, server.IsEntityInScene, server.Get<IPhysics>(), idle.Window.Samples, verdict != Verdict.Pending,
                string.Create(CultureInfo.InvariantCulture, $"engagement={idle.Engagement} t={clock.FrameTime.TotalSeconds - idle.Window.Start:F2} speed={speed:F4} spin={spin:F5} fastest={fastest}"));
        if (verdict != Verdict.Pending)
            EndIdle(idle, verdict);
    }

    private static void EndIdle(Idle idle, Verdict verdict)
    {
        _idle = null;
        var w = idle.Window;
        _idleResult = (verdict, w.Why ?? "");
        var l = w.Limits;
        string baseline = w.Baseline is { } b
            ? string.Create(CultureInfo.InvariantCulture, $"baseline=ok baseSpeed={b.Speed:F4} baseSpin={b.Spin:F5} baseResidual={b.Residual:F5} baseSpread={b.Spread:F6} limitSpeed={l.Speed:F4} limitSpin={l.Spin:F5} limitResidual={l.Residual:F5} limitSpread={l.Spread:F6}")
            : "baseline=missing";
        if (w.Stop is { } st && w.TransientLimits is { } tl)
        {
            var late = w.Sustained;
            baseline += string.Create(CultureInfo.InvariantCulture,
                $" stop=kept stopSpeed={st.Speed:F4} stopSpin={st.Spin:F5} stopResidual={st.Residual:F5} startLimitSpeed={tl.Speed:F4} startLimitSpin={tl.Spin:F5} startLimitResidual={tl.Residual:F5} " +
                $"sustainedSpeed={late.Speed:F4} sustainedSpin={late.Spin:F5} sustainedResidual={late.Residual:F5} sustainedSpread={late.Spread:F6}");
        }
        else if (w.Baseline != null)
            baseline += " stop=none";
        DiagLog.Event("assembly.idle", string.Create(CultureInfo.InvariantCulture,
            $"verdict={verdict} engagement={idle.Engagement} grids={idle.Grids.Length} samples={w.Samples} maxSpeed={w.MaxSpeed:F4} maxSpin={w.MaxSpin:F5} maxResidual={w.MaxResidual:F5} maxSpread={w.MaxSpread:F6} {baseline} margin={AssemblyInvariants.BaselineMargin} spinScale={w.SpinScale:F2} why={w.Why ?? w.BaselineWhy ?? "none"}"),
            idle.Grids[0].DEntity.ToString());
        if (verdict == Verdict.Fail)
            DiagLog.Violation("invariant-I6", $"after engagement {idle.Engagement}: {w.Why}");
    }

    /// <summary>
    /// Phase 4A spool. Native flight continues, heading locked, while the route clears from the engage pose.
    /// Once a first step from the observed pose and forward speed is cleared, the transit begins; one tick later,
    /// after its commit, it takes over at the then observed pose and speed. True when the handover happened now.
    /// </summary>
    private static bool Spool(Session server, IPhysics physics, WarpRun run, DEntityContext data, in WorldTransform actual,
        double stepSeconds, TimeSpan now, float radius, long releases)
    {
        double t = now.TotalSeconds;
        var offset = actual.Position - run.Origin.Position;
        double progress = Vector3D.Dot(offset, run.Direction);
        double lateral = (offset - run.Direction * progress).Length();
        var q = actual.Orientation;
        var o = run.Origin.Orientation;
        double heading = FlightControl.AngleDegrees(q.X, q.Y, q.Z, q.W, o.X, o.Y, o.Z, o.W);
        var body = data.TryGet<RigidBodyData>(out var rigid) ? rigid : default;
        var velocity = (Vector3D)body.LinearVelocity;
        double forward = Vector3D.Dot(velocity, run.Direction);
        if (!double.IsFinite(forward))
        {
            Finish("invalid ship velocity");
            return false;
        }
        var motion = new WarpMotion(run.Level.Speed, run.Settings, FlightControl.InitialSpeed(forward, run.NativeLimit));

        if (run.Committing)
        {
            if (FlightControl.HandoverRejection(lateral, heading) is { } drift)
            {
                Finish(drift);
                return false;
            }
            if (SubspaceTransit.State != TransitState.Transit)
            {
                Finish($"transit not in progress ({SubspaceTransit.State})");
                return false;
            }
            // Phase 6.5-2: the engagement cost, once, at the successful breach; charging is suspended until the exit.
            if (SubspaceEnergy.Breach(server, run.Assembly, run.Character, run.Engagement, run.Settings) is { } breachRefusal)
            {
                Finish(breachRefusal);
                return false;
            }
            run.Started = true;
            run.Base = run.LastTarget = actual.Position;
            run.RouteOffset = progress;
            run.Motion = motion = new WarpMotion(run.Level.Speed, run.Settings, FlightControl.InitialSpeed(run.EngageForward, run.NativeLimit));   // 6.5-8: the commit tick zeroed velocity
            DiagLog.Event("route.handover", string.Create(CultureInfo.InvariantCulture,
                $"waited={(now - run.Start).TotalMilliseconds:F0}ms progress={progress:F1} lateral={lateral:F3} heading={heading:F3} speed={motion.Speed:F1} forward={forward:F1} engageForward={run.EngageForward:F1}"),
                run.Grid.DEntity.ToString());
            Presentation.Breach();
            return true;
        }

        // Pre-commit: normal flight. The route is prepared concurrently with the charge; nothing engages until
        // both the charge is complete and every safety condition holds.
        if (GetSpaceRejection(server, data, actual.Position, actual.Position, radius) is { } space)
        {
            Finish(space);
            return false;
        }
        bool onRoute = FlightControl.HandoverRejection(lateral, heading) == null;
        if (!run.Charged)
        {
            if (onRoute)
                RouteProbe.Update(server, actual.Position, progress, motion, run.Level.Speed, run.Settings.DecelerationSeconds,
                    t, (from, to) => GetSpaceRejection(server, data, from, to, radius));
            if (run.Hold.Update(t, KeyHeld, releases) == HoldState.Charged)
            {
                run.Charged = true;
                run.ChargedAt = t;
                DiagLog.Event("charge.complete", string.Create(CultureInfo.InvariantCulture,
                    $"held={t - run.Hold.Start:F2}s onRoute={onRoute}"), run.Grid.DEntity.ToString());
            }
            else
            {
                Presentation.Count(run.Hold.Countdown(t));
                return false;
            }
        }

        if (t - run.ChargedAt > SpoolTimeout.TotalSeconds)
        {
            Finish("route clearance not ready");
            return false;
        }
        if (!onRoute)
        {
            // The pilot flew off the probed line during the charge: probe again from the current pose and heading.
            if (t - run.ReaimAt >= ReaimInterval)
                Reaim(server, physics, run, actual, t);
            Waiting(run, "re-aiming route");
            return false;
        }
        if (FlightControl.EngageRejection(forward, (velocity - run.Direction * forward).Length(), body.AngularVelocity.Length(), run.NativeLimit) is { } flight)
        {
            RouteProbe.Update(server, actual.Position, progress, motion, run.Level.Speed, run.Settings.DecelerationSeconds,
                t, (from, to) => GetSpaceRejection(server, data, from, to, radius));
            Waiting(run, flight);
            return false;
        }
        double cleared = RouteProbe.Update(server, actual.Position, progress, motion, run.Level.Speed, run.Settings.DecelerationSeconds,
            t, (from, to) => GetSpaceRejection(server, data, from, to, radius));
        // The commit tick still flies natively (one more step at the forward speed); the margin covers it.
        // 6.5-8: and the first CommitHorizon of the ramp must stay clear, so a route that is still loading (a re-aim at the
        // end of the charge) is waited for instead of engaging into an immediate brake.
        if (RouteClearance.Plan(motion, stepSeconds, cleared - progress, RouteProbe.Route?.Margin ?? double.PositiveInfinity, out _)
            != ClearanceDecision.Proceed ||
            !RouteClearance.ClearsAhead(motion, RouteClearance.CommitHorizon, cleared - progress, RouteProbe.Route?.Margin ?? double.PositiveInfinity))
        {
            Waiting(run, "route clearance");
            return false;
        }
        // Phase 6.5-2: the gate again right before the commit (charge or generator may have changed during the countdown); costs nothing.
        if (SubspaceEnergy.Refusal(server, run.Assembly, run.Character, Array.IndexOf(Levels, run.Level), run.Settings, start: false) is { } energy)
        {
            Finish(energy);
            return false;
        }
        if (SubspaceTransit.Begin(server, run.Assembly.Grids, run.Registry, run.Assembly.CoreCount) is { } refusal)
        {
            Finish(refusal);
            return false;
        }
        run.Engagement = ++_engagements;
        Commit(run, motion, forward, lateral, body, now, cleared, progress);
        return false;
    }

    private static void Waiting(WarpRun run, string why)
    {
        Presentation.Waiting(why);
        if (!run.Waited)
        {
            run.Waited = true;
            DiagLog.Event("charge.waiting", $"reason={why}", run.Grid.DEntity.ToString());
        }
    }

    /// <summary>Charged and cleared: from here the pilot's flight input is locked natively until the exit settles.</summary>
    /// <summary>6.5-8: forward speed of the last commit (the engage regression suite judges it).</summary>
    internal static double EngagedForward = double.NaN;

    private static void Commit(WarpRun run, in WarpMotion motion, double forward, double lateral, in RigidBodyData body,
        TimeSpan now, double cleared, double progress)
    {
        run.Committing = true;
        run.EngageForward = EngagedForward = forward;
        run.Motion = motion;
        HeadingLock.Engage(run.Grid.DEntity, run.Origin.Orientation, [.. run.Assembly.Grids.Select(g => g.DEntity)]);   // 6.5-8: thrust held on every member
        FreePilot.Begin(run.Session, run.Character, run.Cockpit, run.Assembly.Grids, SubspaceTransit.LateSlotWhy);   // 6D-1: membership fixed
        NativeWarpSpeed.Publish(run.Direction, motion.Speed);
        WarpEffects.Publish(run.EffectRun, run.EffectSession, run.Direction, run.Motion, run.Settings, run.Level.Speed, run.BrakeReason);
        DiagLog.Event("route.spool", string.Create(CultureInfo.InvariantCulture,
            $"waited={(now - run.Start).TotalMilliseconds:F0}ms cleared={cleared:F0} progress={progress:F1} forward={forward:F1}"),
            run.Grid.DEntity.ToString());
        DiagLog.Event("warp.engage", string.Create(CultureInfo.InvariantCulture,
            $"level={run.Level.Name} forward={forward:F1} limit={run.NativeLimit:F0} lateral={(((Vector3D)body.LinearVelocity) - run.Direction * forward).Length():F2} " +
            $"angular={body.AngularVelocity.Length():F3} charged={run.Hold.Start:F2}->{run.ChargedAt:F2} waited={(now.TotalSeconds - run.ChargedAt) * 1000:F0}ms accel={run.Settings.AccelerationSeconds:F1} " +
            $"grids={run.Assembly.Grids.Length} phase={SubspaceTransit.Phase} engagement={run.Engagement} sinceSettle={now.TotalSeconds - _lastSettle:F1}"),
            run.Grid.DEntity.ToString());
        Log.Write($"Warp {run.Level.Name} committed on grid {run.Grid.DEntity}, cockpit {run.Cockpit.DEntity}.");
    }

    private static void Reaim(Session server, IPhysics physics, WarpRun run, in WorldTransform actual, double t)
    {
        run.ReaimAt = t;
        var direction = ((Vector3D)run.Cockpit.Data.GetWorldTransform().Orientation.GetForward()).GetNormalized();
        RouteProbe.Release("re-aim");
        if (run.Assembly.Envelope(physics) is not { } reach)
        {
            Finish("articulated reach unavailable");
            return;
        }
        if (RouteProbe.Start(server, physics, run.Assembly.Grids, run.Character, actual, direction, reach) is { } refusal)
        {
            Finish(refusal);
            return;
        }
        run.Origin = actual;
        run.Direction = direction;
        run.Base = run.LastTarget = actual.Position;
        run.RouteOffset = 0;
        DiagLog.Event("route.reaim", "", run.Grid.DEntity.ToString());
    }


    // Relocation happens in the next tick's FastTravelUpdate.Teleport phase, before Simulation.
    private static bool HoldOrStage(WarpRun run, Vector3D target, TimeSpan now)
    {
        if (!SubspaceTransit.Stage(new WorldTransform(target, run.Origin.Orientation)))
        {
            Finish($"transit not in progress ({SubspaceTransit.State})");
            return false;
        }
        run.StagedTick = SubspaceTransit.CurrentTick;
        run.LastTarget = target;
        run.LastTick = now;
        return true;
    }

    /// <summary>Autotest: the same level change the cycle key makes (never while braking), to a level the plan names.</summary>
    internal static void RequestLevel(Session server, int target)
    {
        if (_run?.Motion.Braking != true && IsWarpWorld(server) && target >= 0 && target < Levels.Length)
            ChangeLevel(server, target);
    }

    /// <summary>
    /// Selects a warp level: before a charge it only selects; during one (or a transit) the change and its energy are one atomic step
    /// (Phase 6.5-9). An upshift pays its extra engagement cost now or is refused and the level stays; a downshift refunds nothing.
    /// </summary>
    private static void ChangeLevel(Session server, int target)
    {
        int previousLevel = _selectedLevel;
        _selectedLevel = target;
        var level = Levels[_selectedLevel];
        if (_run is { } changing &&
            // Phase 6.5-9: the level change and its energy are one atomic step. An upshift pays its extra engagement cost
            // now or is refused (the level stays); a downshift refunds nothing and is billed at the speed still travelled.
            SubspaceEnergy.Shift(server, changing.Assembly, _selectedLevel, changing.Started ? changing.Motion.Speed : 0, changing.Settings) is { } shiftRefusal)
        {
            _selectedLevel = previousLevel;
            Notify(Notices.Refused(shiftRefusal), $"WARP LEVEL CHANGE REFUSED · {shiftRefusal}");
            if (shiftRefusal.StartsWith("insufficient subspace charge", StringComparison.Ordinal))
                WarpEffects.Say(VoiceLine.Insufficient, Settings.Value);
        }
        else if (_run is { } shifted)
        {
            shifted.Level = level;
            _presentLevel = level;
            bool down = level.Speed < shifted.Motion.Speed;
            shifted.Motion.ChangeSpeed(level.Speed);
            if (shifted.Started)
                Notify(Notices.Shifting(level.Name, level.Speed, down), level.Display("TARGET"));
            else
                Notify(Notices.Selected(level.Name, level.Speed), level.Display("TARGET"));
        }
        else
        {
            Notify(Notices.Selected(level.Name, level.Speed), level.Display("SELECTED"));
        }
    }

    private static void BeginCharge(Session server, IPhysics physics, TimeSpan now, Entity? clientCockpit)
    {
        ReleaseProbe.Charge(now.TotalSeconds);   // Phase 6B: rest baseline of the assembly before this charge, closes any release watch
        // Phase 6B I6: a new charge ends the post-exit idle window (not a pass unless already complete).
        if (_idle is { } idle)
            EndIdle(idle, idle.Window.Cancel("warp charge started"));
        _idleResult = null;
        // Phase 6A: describe the assembly at every press, even one that is about to be refused. Diagnostics only.
        AssemblyCensus.Begin(server, physics, now.TotalSeconds);
        long releases = Releases;
        if (!KeyHeld)
        {
            Notify(Notices.HoldKey, $"WARP · hold the key for {ActivationHold.Duration:F0} seconds to engage");
            return;
        }
        _exitCheck = default;
        ShipAssembly? assembly = null;
        string? why = null;
        if (!IsWarpWorld(server) ||
            FindControlledGrid(server, physics, out var character, out var cockpit, out assembly, out why) is not { } grid)
        {
            if (why != null)
                DiagLog.Event("assembly.reject", $"reason={why}");
            why ??= WorldRefusal(server);
            Notify(Notices.Refused(why), $"WARP ACTIVATION REJECTED · {why}");
            return;
        }

        var data = grid.Data;
        var origin = data.GetWorldTransform();
        var cockpitPose = cockpit!.Data.GetWorldTransform();
        var motion = data.Get<RigidBodyData>();
        if (!origin.IsValidAndRotationIsNormalized() || !cockpitPose.IsValidAndRotationIsNormalized() ||
            !assembly!.TryGetSweepRadius(physics, out float radius))
        {
            Notify(Notices.Refused("invalid grid transform"), "WARP ACTIVATION REJECTED · invalid grid transform or collider bounds");
            return;
        }
        if (GetSpaceRejection(server, data, origin.Position, origin.Position, radius) is { } rejection)
        {
            Notify(Notices.Refused(rejection), $"WARP ACTIVATION REJECTED · {rejection}");
            return;
        }
        // The cockpit may be mounted sideways relative to the grid's local axes.
        var direction = ((Vector3D)cockpitPose.Orientation.GetForward()).GetNormalized();
        // Phase 4A: engage from forward flight up to the native speed limit; flight input is allowed.
        var velocity = (Vector3D)motion.LinearVelocity;
        double forward = Vector3D.Dot(velocity, direction);
        double limit = server.TryGet<IVelocityLimitProvider>()?.LinearVelocityLimit ?? double.NaN;
        if (FlightControl.EngageRejection(forward, (velocity - direction * forward).Length(), motion.AngularVelocity.Length(), limit) is { } flight)
        {
            Notify(Notices.Refused(flight), $"WARP ACTIVATION REJECTED · {flight}");
            return;
        }
        if (!HeadingLock.On)
        {
            Notify(Notices.Refused("heading lock unavailable"), "WARP ACTIVATION REJECTED · heading lock unavailable");
            return;
        }
        // Phase 6.5-2: a working, authorized Subspace Generator, and with energy accounting enough charge (E8).
        if (SubspaceEnergy.Refusal(server, assembly!, character!, _selectedLevel, Settings.Value, start: true) is { } energy)
        {
            Notify(Notices.Refused(energy), $"WARP ACTIVATION REJECTED · {energy}");
            if (energy.StartsWith("insufficient subspace charge", StringComparison.Ordinal))
                WarpEffects.Say(VoiceLine.Insufficient, Settings.Value);
            AutotestDriver.OnRefused(energy);
            return;
        }
        if (SubspaceTransit.State != TransitState.Idle || _settle != null)
        {
            Notify(Notices.Refused("previous transit still settling"), $"WARP ACTIVATION REJECTED · previous transit still {(_settle != null ? "settling" : SubspaceTransit.State.ToString().ToLowerInvariant())}");
            return;
        }
        if (FindFreeSpace(server) == null)
        {
            Notify(Notices.Refused("native free-space search unavailable"), "WARP ACTIVATION REJECTED · native free-space search unavailable");
            return;
        }
        if (assembly.Envelope(physics) is not { } reach)
        {
            Notify(Notices.Refused("articulated reach unavailable"), "WARP ACTIVATION REJECTED · articulated reach unavailable");
            return;
        }
        if (RouteProbe.Start(server, physics, assembly.Grids, character!, origin, direction, reach) is { } probeRefusal)
        {
            Notify(Notices.Refused(probeRefusal), $"WARP ACTIVATION REJECTED · {probeRefusal}");
            return;
        }
        var registry = assembly.Registry(server, cockpit);
        var (masses, totalMass) = assembly.Mass();
        DiagLog.Event("assembly.start", string.Create(CultureInfo.InvariantCulture,
            $"anchor={grid.DEntity} grids={assembly.Grids.Length} links={assembly.Sample.Links.Count} registered={string.Join(",", registry)} " +
            $"sweepRadius={radius:F1} mass=[{masses}] totalMass={totalMass:F0} core={assembly.CoreCount} articulated={assembly.Articulated} " +
            $"reach=[{string.Join(",", reach.Select(r => $"{r.Joint}:{r.Radius:F1}"))}] joints=[{string.Join("; ", assembly.Blocks.Select(b => Mechanisms.Read(server, b) is { } j ? Mechanisms.Text(j) : $"{b.Id} unreadable"))}]"),
            grid.DEntity.ToString());
        assembly.Watch(physics);
        // Phase 4C: normal flight continues. The route is prepared while the key is held; the transit begins in
        // Spool, only after the full charge and every clearance and flight check.
        var level = Levels[_selectedLevel];
        var settings = AutotestDriver.MaxActivationSeconds is int max ? Settings.Value with { MaxActivationSeconds = max } : Settings.Value;
        var run = new WarpRun(server, character!, assembly, registry, cockpit, clientCockpit, origin, direction, now, level, settings, releases)
        {
            NativeLimit = limit,
            Base = origin.Position,
        };
        run.Motion = new WarpMotion(level.Speed, run.Settings, FlightControl.InitialSpeed(forward, limit));
        _run = run;
        _presentLevel = level;
        DiagLog.Event("charge.start", string.Create(CultureInfo.InvariantCulture,
            $"level={level.Name} forward={forward:F1} limit={limit:F0}"), grid.DEntity.ToString());
        AssemblyProbe.ChargeSample(assembly.Core, server.IsEntityInScene, physics, $"level={level.Name} forward={forward:F1}");
        Presentation.Charge();
        WarpEffects.Charging(run.EffectRun, run.EffectSession, run.Settings, level.Speed, run.Direction, run.ClientCockpit,
            WarpBubble.Measure(assembly.Anchor, assembly.Grids));
        Presentation.Count(run.Hold.Countdown(now.TotalSeconds));
    }

    private static WarpSettings ReadSettings()
    {
        var defaults = WarpSettings.Gameplay;   // 6.5-8: no transit-duration limit in normal play
        try
        {
            var path = PluginFiles.Config("warp.json");
            if (File.Exists(path))
            {
                using var settings = JsonDocument.Parse(File.ReadAllText(path));
                var root = settings.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                    return new WarpSettings(DevLimit(root),
                        ReadAcceleration(root, "accelerationSeconds", defaults.AccelerationSeconds),
                        ReadSeconds(root, "decelerationSeconds", defaults.DecelerationSeconds))
                    {
                        VisualIntensity = ReadEffectScale(root, "visualIntensity", defaults.VisualIntensity),
                        AudioVolume = ReadEffectScale(root, "audioVolume", defaults.AudioVolume),
                        VoiceVolume = ReadEffectScale(root, "voiceVolume", defaults.VoiceVolume),
                        GeneratorVolume = ReadEffectScale(root, "generatorVolume", defaults.GeneratorVolume),
                        EnableWarpIII = root.TryGetProperty("enableWarpIII", out var warpIII) ? warpIII.ValueKind == JsonValueKind.True : defaults.EnableWarpIII
                    };
                Log.Write("Expected a JSON object in warp.json. Using default settings.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write($"Could not read warp.json. Using default settings. {ex.Message}");
        }
        return defaults;
    }

    // Phase 4C: fractional seconds; anything faster than the validated minimum is clamped to it.
    private static double ReadAcceleration(JsonElement root, string name, double fallback)
    {
        if (!root.TryGetProperty(name, out var value))
            return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double seconds) && double.IsFinite(seconds) && seconds > 0)
        {
            double used = WarpSettings.ValidatedAcceleration(seconds, out bool clamped);
            if (clamped)
                Log.Write(string.Create(CultureInfo.InvariantCulture,
                    $"{name} {seconds} s is faster than the validated {WarpSettings.MinValidatedAcceleration} s. Using {used} s."));
            return used;
        }
        Log.Write(string.Create(CultureInfo.InvariantCulture, $"Invalid {name} in warp.json. Using {fallback} seconds."));
        return fallback;
    }

    private static int ReadSeconds(JsonElement root, string name, int fallback)
    {
        if (!root.TryGetProperty(name, out var value))
            return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int seconds) && seconds > 0)
            return seconds;
        Log.Write($"Invalid {name} in warp.json. Using {fallback} seconds.");
        return fallback;
    }

    // Phase 6.5-8: a transit-duration limit is a development setting only. maxActivationSeconds applies with development
    // arming (dev-subspace.txt beside the plugin); without it normal Creative and Survival play has no limit.
    private static int DevLimit(JsonElement root)
    {
        if (!root.TryGetProperty("maxActivationSeconds", out _))
            return WarpSettings.Unlimited;
        if (!SubspaceEnergy.DevArmed)
        {
            Log.Write("maxActivationSeconds in warp.json is a development limit (needs dev-subspace.txt). No duration limit.");
            return WarpSettings.Unlimited;
        }
        return StageLimit(ReadSeconds(root, "maxActivationSeconds", WarpSettings.Default.MaxActivationSeconds));
    }

    // Phase 6.5-7: the transit cap is one of the development stages (Endurance.Stages); anything else snaps down to one.
    private static int StageLimit(int seconds)
    {
        int used = Endurance.Snap(seconds, out string? note);
        if (note != null)
            Log.Write(note);
        return used;
    }

    private static float ReadEffectScale(JsonElement root, string name, float fallback)
    {
        if (!root.TryGetProperty(name, out var value))
            return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out float scale) && scale >= 0 && scale <= 1)
            return scale;
        Log.Write($"Invalid {name} in warp.json. Using {fallback}.");
        return fallback;
    }

    private static string WorldRefusal(Session server) =>
        !IsSinglePlayer(server) ? "warp works only in single-player" : "pilot one unattached ship";

    private static bool IsSinglePlayer(Session server) =>
        server.SessionComponents.Components.OfType<SinglePlayerSecureEntityIdsSessionComponent>().Any();

    /// <summary>Single-player Creative: the autotest and the diagnostics probes run only here.</summary>
    private static bool IsCreativeSolo(Session server) =>
        IsSinglePlayer(server) && server.SessionComponents.TryGet<GameModeSessionComponent>() is { CreativeGlobal: true };

    /// <summary>
    /// Where the player may warp: single-player Creative and Survival (multiplayer is out of scope; Survival always accounts
    /// charge). Activation, readiness, level changes, the transit tick and the HUD use this.
    /// </summary>
    private static bool IsWarpWorld(Session server) => IsSinglePlayer(server);

    /// <summary>
    /// Phase 6B: the seated pilot's grid (the anchor) and its fully rigid assembly, or null. <paramref name="why"/> is the
    /// assembly rejection when the pilot is seated but the ship cannot travel; null for a pilot or seat problem.
    /// </summary>
    private static Entity? FindControlledGrid(Session server, IPhysics physics, out Entity? character, out Entity? cockpit,
        out ShipAssembly? assembly, out string? why)
    {
        character = null;
        cockpit = null;
        assembly = null;
        why = null;
        var characters = new List<Entity>();
        if (!server.TryFillAliveCharacters(characters) || characters.Count != 1)
            return null;
        character = characters[0];
        var seat = character.Components.OfType<SeatableComponent>().FirstOrDefault()?.CurrentSeat as SeatComponent;
        if (seat?.Pilot != character || !seat.Entity.Components.OfType<CockpitComponent>().Any() ||
            !character.Data.TryGet<EntityParentData>(out var parent))
            return null;

        var grid = Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, parent.ParentEntity));
        if (grid == null || grid != seat.Parent)
            return null;
        assembly = ShipAssembly.Find(server, physics, character, grid, out why);
        if (assembly == null)
            return null;
        cockpit = seat.Entity;
        return grid;
    }

    private static string? GetSpaceRejection(Session server, DEntityContext data,
        Vector3D start, Vector3D target, float shipRadius)
    {
        if (data.TryGet<GravityEffectData>(out var gravity) && gravity.GravitySum.LengthSquared() > 0)
            return "ship is affected by gravity";

        var displacement = target - start;
        double lengthSquared = displacement.LengthSquared();
        foreach (var planet in server.GetEntitiesOfType<VoxelPlanetComponent>())
        {
            var component = planet.Get<VoxelPlanetComponent>();
            var center = planet.Data.GetWorldTransform().Position;
            var gravityGenerator = planet.Components.OfType<GravityGeneratorComponent>().FirstOrDefault();
            var atmosphereGenerator = planet.Components.OfType<AtmosphereGeneratorComponent>().FirstOrDefault();
            double terrainRange = component.RadiusWithMaxHills;
            double gravityRange = gravityGenerator?.AffectDistance ?? 0;
            double atmosphereRange = atmosphereGenerator?.AffectDistance ?? 0;
            if (!double.IsFinite(terrainRange) || terrainRange <= 0 || !double.IsFinite(gravityRange) ||
                gravityRange < 0 || !double.IsFinite(atmosphereRange) || atmosphereRange < 0)
                return "planetary radius unavailable";

            var toCenter = center - start;
            double fraction = lengthSquared > 0 ? Math.Clamp(Vector3D.Dot(toCenter, displacement) / lengthSquared, 0, 1) : 0;
            double closest = (toCenter - displacement * fraction).Length();
            if (closest <= terrainRange + shipRadius)
                return "path enters planetary terrain bounds";
            if (gravityRange > 0 && closest <= gravityRange + shipRadius)
                return "path enters planetary gravity range";
            if (atmosphereRange > 0 && closest <= atmosphereRange + shipRadius)
                return "path enters planetary atmosphere range";
        }
        return null;
    }

    private static bool FlightInputActive(DEntityContext data) => FlightInput(data) is (true, _) or (_, true);

    /// <summary>Phase 6C autotest: the pilot's assembly now (Creative solo, eligible), or null with the reason.</summary>
    internal static ShipAssembly? ControlledAssembly(Session server, out string? why)
    {
        why = "pilot one unattached ship in single-player Creative";
        if (!IsCreativeSolo(server))
            return null;
        if (FindControlledGrid(server, server.Get<IPhysics>(), out _, out _, out var assembly, out var reason) == null)
        {
            why = reason ?? why;
            return null;
        }
        return assembly;
    }

    /// <summary>6D-1 autotest: the seated pilot and its cockpit now (Creative solo, eligible ship), or null.</summary>
    internal static (Entity Pilot, Entity Cockpit)? ControlledSeat(Session server) =>
        IsCreativeSolo(server) && FindControlledGrid(server, server.Get<IPhysics>(), out var pilot, out var cockpit, out _, out _) != null
            ? (pilot!, cockpit!) : null;

    /// <summary>Phase 6C autotest: largest linear and angular speed of the pilot's core grids now; NaN when unavailable.</summary>
    internal static (double Speed, double Spin) CoreMotion(Session server)
    {
        if (ControlledAssembly(server, out _) is not { } assembly)
            return (double.NaN, double.NaN);
        var (speed, spin, _) = AssemblySpeed(assembly.Core, server.IsEntityInScene);
        return (speed, spin);
    }

    // Phase 6B diagnostics: the controlled assembly's grids while no warp runs (null unless one pilot sits in a rigid ship, Creative solo).
    private static Entity[]? FindRestGrids(Session server) =>
        IsCreativeSolo(server) && FindControlledGrid(server, server.Get<IPhysics>(), out _, out _, out var assembly, out _) != null ? assembly!.Core : null;

    private static (bool Movement, bool Rotation) FlightInput(DEntityContext data) =>
        data.TryGet<ControlData>(out var input)
            ? (input.Movement.LengthSquared() > 0.0001f, input.Rotation.LengthSquared() > 0.0001f)
            : (false, false);

    /// <summary>
    /// Phase 6C: what a topology or membership change was (<see cref="Articulation.Classify"/>). Normal joint motion never
    /// changes either: <c>SetVelocity</c> keeps the native constraint.
    /// </summary>
    private static string Topology(Session server, IPhysics physics, WarpRun run)
    {
        int gone = run.Assembly.Grids.Count(g => ShipAssembly.Gone(server, g));
        var now = gone == 0 && server.IsEntityInScene(run.Character) ? ShipAssembly.Census(server, physics, run.Character, run.Grid) : null;
        return Articulation.Classify(run.Assembly.Sample, now, gone);
    }

    private static void Finish(string reason)
    {
        var run = _run!;
        _run = null;
        SubspaceEnergy.End(reason);              // Phase 6.5-2: consumption stops, native charging resumes
        AssemblyCensus.Drop("run finished");     // Phase 6A: the census window never outlives its run
        ShipAssembly.Unwatch();
        Presentation.End(reason);
        NativeWarpSpeed.Clear();
        WarpEffects.End(reason);
        // Unregister, final transform and the stock zero-motion write run in the next relocation phase.
        bool cleared = SubspaceTransit.Exit(reason);
        if (cleared)
        {
            _verifyExit = run;
            // Phase 4B: flight control returns only after the native re-entry (Settle).
            _settle = new Settling(run.Session, run.Assembly, run.Registry, run.Session.Get<IGameTime>().FrameTime, reason, run.Engagement);
            ReleaseProbe.Begin(run.Session, run.Assembly.Core, run.Engagement);
        }
        else
            HeadingLock.Release(reason);

        double displacement = (run.LastTarget - run.Origin.Position).Length();
        // Phase 6A: pilot to cockpit distance when the run ends. Metres if seated; large if the pilot left the seat mid-transit.
        // (Not to the grid origin: that can lie far from the hull.)
        double pilotDistance = double.NaN;
        // The cockpit block holds a transform relative to its grid, not WorldTransform data: compose it through the hierarchy.
        if (run.Session.IsEntityInScene(run.Character) && run.Session.IsEntityInScene(run.Cockpit))
            pilotDistance = (run.Character.Data.GetWorldTransform().Position - run.Cockpit.Data.GetWorldTransform().Position).Length();
        Log.Write($"Grid {run.Grid.DEntity}, Warp {run.Level.Name}, {run.Motion.Elapsed:F3}s simulation, {displacement:F1} m commanded, " +
            $"native physics retained, exit velocity {(cleared ? "cleared" : "untouched")}");
        DiagLog.Event("warp.finish", string.Create(CultureInfo.InvariantCulture,
            $"reason={reason} commanded={displacement:F1} elapsed={run.Motion.Elapsed:F3} maxDeviation={run.MaxDeviation:F4} checkedTicks={run.CheckedTicks} started={run.Started} rotationTicks={run.RotationTicks} movementTicks={run.MovementTicks} charged={run.Charged} pilotDistance={pilotDistance:F1} grids={run.Assembly.Grids.Length} maxDrift={run.MaxDrift:F4} " +
            $"core={run.Assembly.CoreCount} jointError={run.MaxJointError:F4} jointTicks={run.JointTicks} " +
            $"engagement={run.Engagement} phase={SubspaceTransit.Phase} transitSpeed={run.MaxSpeed:F4} speedTicks={run.SpeedTicks} i4={(run.SpeedFailed ? "fail" : run.SpeedTicks > 0 ? "pass" : run.Started ? "unmeasured" : "none")}"),
            run.Grid.DEntity.ToString());
        var marks = (run.Waited ? AutotestMark.Waited : 0) | (run.Holding ? AutotestMark.Held : 0) |
            (run.StopShort ? AutotestMark.StopShort : 0) | (run.Retried ? AutotestMark.Retried : 0);
        AutotestDriver.OnFinish(reason, run.Started, marks, string.Create(CultureInfo.InvariantCulture,
            $"level={run.Level.Name} commanded={displacement:F1} elapsed={run.Motion.Elapsed:F3}"), run.RotationTicks, run.Assembly.Grids.Length > 1);
    }

    /// <summary>Brake reason when the route ahead could not be verified (an unconfirmed, uncleared Low-precision obstruction).</summary>
    internal const string UnverifiedBrake = "route not verified ahead";

    /// <summary>A stop caused by a physics safety check says so; obstacle braking keeps its own "route obstruction ahead" wording.</summary>
    private static string Classified(string? detail) =>
        detail is null ? "" : detail.StartsWith("assembly ", StringComparison.Ordinal) || detail.StartsWith("grid position deviation", StringComparison.Ordinal) ||
        detail.StartsWith("joint integrity", StringComparison.Ordinal) || detail.StartsWith("staged relocation", StringComparison.Ordinal) ||
        detail.StartsWith("invalid ship collider", StringComparison.Ordinal)
            ? "PHYSICS SAFETY STOP (not an obstacle) · " + detail : detail;

    private static void OnPresentation(PresentationEvent e)
    {
        DiagLog.Event($"presentation.{e.Kind.ToString().ToLowerInvariant()}", string.Create(CultureInfo.InvariantCulture,
            $"value={e.Value} detail={e.Detail}"));
        WarpPresentation.Publish(e);
        // Text HUD only; elaborate audiovisual effects are Phase 7 and subscribe to WarpPresentation.Raised.
        switch (e.Kind)
        {
            // The centre countdown (SubspaceHud) shows 3, 2, 1 and the route-clearance wait: no duplicate left-side notice (log only).
            case PresentationKind.Countdown:
                Log.Write($"WARP {_presentLevel.Name} CHARGING · {e.Value}");
                break;
            case PresentationKind.Waiting:
                Log.Write($"WARP {_presentLevel.Name} WAITING · {e.Detail}");
                break;
            case PresentationKind.Cancelled:
                Notify(Notices.Cancelled(e.Detail), $"WARP CHARGE CANCELLED · {e.Detail}");
                break;
            case PresentationKind.Breach:
                Notify(Notices.Engaged(_presentLevel.Name, _presentLevel.Speed), _presentLevel.Display("ACTIVE"));
                break;
            case PresentationKind.Exit:
                Notify(Notices.Disengaged(e.Detail), $"WARP DISENGAGED · {Classified(e.Detail)}");
                break;
        }
    }

    private static void VerifyExit(Session server)
    {
        if (_verifyExit is not { } run)
            return;
        if (run.Session == server && !server.IsUnloading && server.Get<IGameTime>().DeltaTime <= TimeSpan.Zero)
            return;

        _verifyExit = null;
        if (run.Session != server || server.IsUnloading || !server.IsEntityInScene(run.Grid) ||
            !run.Grid.Data.TryGet<RigidBodyData>(out _))
            return;

        // Phase 6B: every member must be present, at rest and at its retained offset from the anchor.
        float speed = 0;
        int missing = 0;
        string fastest = "none";
        for (int i = 0; i < run.Assembly.Grids.Length; i++)
        {
            var grid = run.Assembly.Grids[i];
            if (server.IsEntityInScene(grid) && grid.Data.TryGet<RigidBodyData>(out var member))
            {
                if (i < run.Assembly.CoreCount && member.LinearVelocity.Length() is var v && v >= speed)   // Phase 6C: I5 on the core
                    (speed, fastest) = (v, grid.DEntity.ToString());
            }
            else
                missing++;
        }
        var offsets = SubspaceTransit.Offsets;
        double drift = missing == 0 && offsets.Length == run.Assembly.Grids.Length ? run.Assembly.Drift(offsets) : double.NaN;
        _exitCheck = (run.Assembly.Grids.Length, missing, drift, speed);
        double displacement = (run.Grid.Data.GetWorldTransform().Position - run.Origin.Position).Length();
        Log.Write($"Grid {run.Grid.DEntity}, observed exit displacement {displacement:F1} m, speed {speed:F1} m/s.");
        string? i5 = missing > 0 ? $"{missing} members missing" : AssemblyInvariants.Exit(speed);
        DiagLog.Event("assembly.exit", string.Create(CultureInfo.InvariantCulture,
            $"grids={run.Assembly.Grids.Length} missing={missing} drift={drift:F4} maxSpeed={speed:F3} fastest={fastest} engagement={run.Engagement} i5={(i5 == null ? "pass" : "fail")}"), run.Grid.DEntity.ToString());
        if (i5 != null)
            DiagLog.Violation("invariant-I5", $"engagement {run.Engagement}, member {fastest} one tick after the exit write: {i5}");
        if (!float.IsFinite(speed) || speed > 100)
        {
            _faulted = true;
            DiagLog.Violation("exit-speed", string.Create(CultureInfo.InvariantCulture, $"member {fastest} at {speed:F1} m/s one tick after the exit write; warp disabled for this launch"));
            Notify(Notices.Disabled, "WARP DISABLED · native exit speed exceeded 100 m/s");
        }
    }

    /// <summary>
    /// A routine message: the technical text to the log, the short player wording to the native toast stack (top right, auto-
    /// dismissed). One warp toast at a time (a new one replaces it); the same message within 3 s is dropped. Toasts off in the
    /// game options or unavailable: the native text notification with the short wording.
    /// </summary>
    internal static void Notify(Notice notice, string log)
    {
        Log.Write(log);
        DiagLog.Event("hud.notice", $"{notice.Title} | {notice.Content}");
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                string key = $"{notice.Title}|{notice.Content}";
                long now = Stopwatch.GetTimestamp();
                if (_lastToast.Key == key && Stopwatch.GetElapsedTime(_lastToast.At, now).TotalSeconds < 3)
                    return;
                _lastToast = (key, now);
                _toast?.Dispose();
                _toast = null;
                var screen = _toasts.On ? Volatile.Read(ref _toastScreen) : null;
                if (screen?.DisplayNotification(new NotificationViewModel(notice.Title, notice.Content, TimeSpan.FromSeconds(4.5))) is { } shown)
                {
                    _toast = shown;
                    shown.OnDisposed += d => { if (ReferenceEquals(_toast, d)) _toast = null; };
                    return;
                }
                if (screen == null && _toasts.On)
                    return;     // in-game UI not built yet (world loading): the log has it
                Volatile.Read(ref _notifications)?.AddOrUpdate(HudNotification.CreateTextNotification(default,
                    LocKey.FromString(notice.Content is { } c ? $"{notice.Title} · {c}" : notice.Title)));
            }
            catch (Exception ex)
            {
                Log.Write($"HUD notification failed: {ex.Message}");
            }
        });
    }

    internal static void Feedback(string text)
    {
        Log.Write(text);
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                Volatile.Read(ref _notifications)?.AddOrUpdate(
                    HudNotification.CreateTextNotification(default, LocKey.FromString(text)));
            }
            catch (Exception ex)
            {
                Log.Write($"HUD notification failed: {ex.Message}");
            }
        });
    }
}
