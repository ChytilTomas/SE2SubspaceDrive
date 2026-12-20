using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Keen.Game2.Simulation.WorldObjects.Characters;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.Shared;
using Keen.VRage.Core;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Data;
using Keen.VRage.Core.Game.GameSystems.GameTimes;
using Keen.VRage.Core.Game.GameSystems.Gravity;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.DCS.Scenes;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics.Character;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6D-0: read-only passenger diagnostics. Never writes game state, never changes input, scheduling or the
/// transit. Logs what the native game does with characters around the controlled ship:
/// <list type="bullet">
/// <item><c>pax.census</c>: each character's native evidence and its <see cref="PassengerClass"/> (periodic on change,
/// and at the charge, the commit and the settle).</item>
/// <item><c>pax.track</c>: once a second, the anchor-frame movement of every unseated character aboard (native carry
/// by the deck, walking, jumping, jetpack). <c>pax.carry</c>: per run, the seated characters' anchor-frame movement in
/// transit and what C4/C5 would have said about any unseated one.</item>
/// <item><c>pax.seat</c>: seat entry and exit order (tick, job group), the pending unseat and its placement against
/// the seat's pose at the end of that tick. <c>pax.death</c>: the death signal, where and when.</item>
/// <item><c>pax.slot</c>: whether the shared-motion slot also satisfies the character jobs (6D single-grid late slot).</item>
/// <item><c>pax.rest-contact</c>: an unseated character moved aboard while an I6 window or a rest baseline was open.</item>
/// </list>
/// </summary>
internal static class PassengerProbe
{
    private const int CensusEvery = 60;          // ticks
    private const int ShipRefreshEvery = 300;    // ticks: the native assembly search (as the rest observer)
    private const double Moved = 0.001;          // m per tick: anchor-frame movement that counts as moving

    private sealed class Track
    {
        public RigidPose? LastLocal, LastWorld;
        public PassengerClass? Class;
        public string? CensusKey;
        public double LastMemberSupport = double.NegativeInfinity;
        public bool InsideSinceSupport;
        public bool InsideAtCharge;
        // one-second track window
        public int Ticks, MovingTicks, StateChanges;
        public double MaxMove, MaxSpeed, Path;
        public string States = "";
        public CharacterState? LastState;
        // run (charge to settle)
        public double RunSeatedMax, RunFreeMax;
        public int RunTicks, RunStranded, RunLeft;
    }

    private sealed record PendingUnseat(long Tick, int Group, DEntity Seat, Vector3D StoredSeat, string Phase);
    private sealed record UnseatPlacement(DEntity Character, long Tick, int Group, Vector3D Placed, PendingUnseat? Pending);

    private static readonly Dictionary<Entity, Track> Tracks = new();
    private static readonly ConcurrentDictionary<DEntity, PendingUnseat> Pending = new();
    private static readonly ConcurrentQueue<UnseatPlacement> Placed = new();
    private static Session? _server;
    private static Entity[]? _grids;
    private static string _phase = "idle";
    private static bool _faulted, _restLogged;
    private static int _runs;
    private static FieldInfo? _group, _names;

    // ------------------------------------------------------------------------------- read-only native hooks

    public static void Declare() =>
        Feature.Define("Passenger observer (Phase 6D-0)", f =>
        {
            f.Postfix(typeof(SeatableComponent), nameof(SeatableComponent.StartUnseating), typeof(PassengerProbe), nameof(AfterStartUnseating));
            f.Postfix(typeof(SeatableComponent), "OnUnseating", typeof(PassengerProbe), nameof(AfterUnseating));
            f.Postfix(typeof(SeatableComponent), nameof(SeatableComponent.SittingStarted), typeof(PassengerProbe), nameof(AfterSittingStarted));
            f.Postfix(typeof(SeatableComponent), nameof(SeatableComponent.SittingEnded), typeof(PassengerProbe), nameof(AfterSittingEnded));
            f.Postfix(typeof(CharacterDeathServerComponent), "OnCharacterDeathSignal", typeof(PassengerProbe), nameof(AfterDeath));
        });

    /// <summary>Scene-independent prerequisites (offline game host): every type and member the probe reads. Null when met.</summary>
    internal static string? Bindings()
    {
        try
        {
            foreach (var (type, name) in CharacterJobs)
                if (JobType(type, name) == null)
                    return $"job group {type.Name}+{name} not found";
            if (typeof(Scene).GetField("_currentJobGroupIndex", BindingFlags.NonPublic | BindingFlags.Instance)?.FieldType != typeof(int))
                return "Scene._currentJobGroupIndex not readable";
            if (typeof(Scene).GetField("_jobGroupNames", BindingFlags.NonPublic | BindingFlags.Instance)?.FieldType != typeof(string[]))
                return "Scene._jobGroupNames not readable";
            if (typeof(SeatableComponent).GetMethod("OnUnseating", BindingFlags.NonPublic | BindingFlags.Instance) == null)
                return "SeatableComponent.OnUnseating not found";
            if (typeof(CharacterDeathServerComponent).GetMethod("OnCharacterDeathSignal", BindingFlags.NonPublic | BindingFlags.Instance) == null)
                return "CharacterDeathServerComponent.OnCharacterDeathSignal not found";
            return null;
        }
        catch (Exception ex) { return $"{ex.GetType().Name}: {ex.Message}"; }
    }

    private static int Group()
    {
        try { return Sessions.Server?.Scene is { } s && Field(ref _group, "_currentJobGroupIndex")?.GetValue(s) is int g ? g : -1; }
        catch (Exception) { return -1; }
    }

    /// <summary>
    /// 6D-1: the hooks fire for the client replicas too; only the authoritative server entity counts. Compares the entity's
    /// DCS scene: <c>Session.IsEntityInScene</c> asserts ("Unknown entity") on another session's entity, it never filters.
    /// </summary>
    private static bool Server(Entity e) => Sessions.Server is { } s && ReferenceEquals(e.Data.Scene, s.Scene);

    private static FieldInfo? Field(ref FieldInfo? f, string name) =>
        f ??= typeof(Scene).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);

    private static void AfterStartUnseating(SeatableComponent __instance, WorldTransform seatTransform)
    {
        try
        {
            var who = __instance.Entity;
            if (!Server(who))
                return;
            bool pending = __instance.OriginalCollider != null;   // the native branch: null places at once, otherwise OnUnseating does
            int group = Group();
            var seat = __instance.CurrentSeat?.Entity.DEntity ?? default;
            if (pending)
                Pending[who.DEntity] = new(DiagLog.Tick, group, seat, seatTransform.Position, _phase);
            DiagLog.Event("pax.seat", string.Create(CultureInfo.InvariantCulture,
                $"step=start-unseat tick={DiagLog.Tick} group={group} dcs={Sessions.Server?.Scene.IsCurrentThreadDCS()} pending={pending} seat={seat} phase={_phase}"),
                who.DEntity.ToString());
        }
        catch (Exception) { }
    }

    private static void AfterUnseating(SeatableComponent __instance)
    {
        try
        {
            var who = __instance.Entity;
            if (!Server(who))
                return;
            Pending.TryRemove(who.DEntity, out var p);
            Placed.Enqueue(new(who.DEntity, DiagLog.Tick, Group(), who.Data.GetWorldTransform().Position, p));
        }
        catch (Exception) { }
    }

    private static void AfterSittingStarted(SeatableComponent __instance, ISeat seat) => SeatEvent(__instance, seat, "seated");

    private static void AfterSittingEnded(SeatableComponent __instance, ISeat seat) => SeatEvent(__instance, seat, "unseated");

    private static void SeatEvent(SeatableComponent who, ISeat seat, string step)
    {
        try
        {
            if (!Server(who.Entity))
                return;
            bool member = _grids is { } g && seat.Parent is { } p && g.Contains(p);
            DiagLog.Event("pax.seat", string.Create(CultureInfo.InvariantCulture,
                $"step={step} tick={DiagLog.Tick} group={Group()} seat={seat.Entity.DEntity} seatGrid={seat.Parent?.DEntity.ToString() ?? "none"} memberSeat={member} phase={_phase}"),
                who.Entity.DEntity.ToString());
        }
        catch (Exception) { }
    }

    private static void AfterDeath(CharacterDeathServerComponent __instance)
    {
        try
        {
            var who = __instance.Entity;
            if (!Server(who))
                return;
            string cls = "unknown";
            lock (Tracks)
                if (Tracks.TryGetValue(who, out var t) && t.Class is { } c)
                    cls = c.ToString();
            var pos = who.Data.GetWorldTransform().Position;
            // native order (CharacterDeathServerComponent): collider off, backpack dropped at this pose, then motion stopped
            DiagLog.Event("pax.death", string.Create(CultureInfo.InvariantCulture,
                $"tick={DiagLog.Tick} group={Group()} lastClass={cls} phase={_phase} pos=({pos.X:F1},{pos.Y:F1},{pos.Z:F1}) backpack=at-pose"),
                who.DEntity.ToString());
        }
        catch (Exception) { }
    }

    // ------------------------------------------------------------------------------------- server tick

    /// <summary>Every server Scene.Tick postfix. Reads only.</summary>
    /// <param name="phase">idle, charging, committing, transit, braking, holding or settling.</param>
    /// <param name="runGrids">The running warp's assembly (anchor first), or null.</param>
    /// <param name="controlled">The controlled assembly's grids now (needs a seated pilot), or null.</param>
    /// <param name="idleWindow">An I6 post-exit idle window is open.</param>
    public static void Tick(Session server, string phase, Entity[]? runGrids, Func<Entity[]?> controlled, bool idleWindow)
    {
        if (_faulted)
            return;
        try
        {
            if (_server != server)
            {
                lock (Tracks)
                    Tracks.Clear();
                Pending.Clear();
                (_server, _grids, _phase) = (server, null, "idle");
                Slot(server);
            }
            if (server.IsUnloading)
                return;
            long tick = DiagLog.Tick;
            string was = _phase;
            _phase = phase;

            // ship context: the running assembly, else the controlled one, kept while its grids exist (a pilot walking aboard)
            if (runGrids != null)
                _grids = runGrids;
            else if (tick % ShipRefreshEvery == 0 || _grids?.All(server.IsEntityInScene) == false)   // never a search every tick
                _grids = controlled() ?? (_grids?.All(server.IsEntityInScene) == true ? _grids : null);

            string? reason = was == phase ? null
                : phase == "charging" ? "charge"
                : was == "charging" && phase is "committing" or "transit" ? "commit"
                : phase == "settling" ? "settle" : null;
            bool runEnded = was is "committing" or "transit" or "braking" or "holding" && phase is "settling" or "idle";
            Sample(server, tick, reason, idleWindow);
            if (runEnded)
                RunSummary();
            while (Placed.TryDequeue(out var p))
                Placement(server, p);
            foreach (var (who, p) in Pending)
                if (tick - p.Tick == Passengers.SeatPauseTicks + 1)
                    DiagLog.Event("pax.seat", $"step=pause-exceeded tick={tick} since={p.Tick} phase={phase} c8={SeatPause.Decide((int)(tick - p.Tick))}", who.ToString());
        }
        catch (Exception ex)
        {
            _faulted = true;
            Log.Write($"Passenger probe disabled after an error: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static void Stop()
    {
        _faulted = true;
        lock (Tracks)
            Tracks.Clear();
        Pending.Clear();
    }

    private static RigidPose Pose(in WorldTransform t) =>
        new(t.Position.X, t.Position.Y, t.Position.Z, t.Orientation.X, t.Orientation.Y, t.Orientation.Z, t.Orientation.W);

    private static void Sample(Session server, long tick, string? reason, bool idleWindow)
    {
        var grids = _grids;
        var members = grids?.Select(g => g.DEntity).ToHashSet();
        var anchor = grids != null ? Pose(grids[0].Data.GetWorldTransform()) : (RigidPose?)null;
        double now = server.Get<IGameTime>().FrameTime.TotalSeconds;
        bool census = reason != null || tick % CensusEvery == 0;
        bool inRun = _phase is "committing" or "transit" or "braking" or "holding";
        bool restOpen = idleWindow || _phase == "idle";
        if (!restOpen)
            _restLogged = false;
        lock (Tracks)
        {
            if (census)
            {
                var alive = server.GetEntitiesOfType<CharacterComponent>().ToHashSet();
                foreach (var gone in Tracks.Keys.Where(k => !alive.Contains(k)).ToList())
                    Tracks.Remove(gone);
                foreach (var c in alive)
                    Tracks.TryAdd(c, new Track());
            }
            bool seatedAboard = Tracks.Values.Any(t => t.Class == PassengerClass.Seated);
            foreach (var (who, t) in Tracks)
            {
                if (!server.IsEntityInScene(who) || !who.Data.TryGet<WorldTransform>(out var wt))
                    continue;
                var world = Pose(wt);
                var seatable = who.Components.OfType<SeatableComponent>().FirstOrDefault();
                var seat = seatable?.CurrentSeat;
                bool seatedOnMember = seat?.Parent is { } sp && members?.Contains(sp.DEntity) == true;
                var state = who.Data.TryGet<CharacterPhysicsState>(out var ps) ? ps.State : (CharacterState?)null;
                int memberContacts = 0, otherContacts = 0;
                var contactIds = new List<string>();
                if (who.Data.TryGet<CharacterSupportData>(out var support))
                    for (int i = 0; i < support.CharacterContacts.Count; i++)
                    {
                        ref var s = ref support.CharacterContacts[i];
                        if (!s.IsSupportContact)
                            continue;
                        if (members?.Contains(s.Entity) == true) memberContacts++; else otherContacts++;
                        contactIds.Add(s.Entity.ToString());
                    }
                double outsideBy = double.PositiveInfinity;
                RigidPose? local = null;
                if (grids != null && anchor is { } a)
                {
                    local = world.In(a);
                    foreach (var g in grids)
                        if (g.Data.TryGet<BoundingBoxData>(out var bounds))
                        {
                            var l = WorldTransform.TransformInv(wt.Position, g.Data.GetWorldTransform());
                            var b = bounds.BoundingBox;
                            outsideBy = Math.Min(outsideBy, Passengers.OutsideBy([([b.Min.X, b.Min.Y, b.Min.Z], [b.Max.X, b.Max.Y, b.Max.Z])], l.X, l.Y, l.Z));
                        }
                }
                bool inside = outsideBy <= Passengers.HullMargin;
                if (memberContacts > 0)
                    (t.LastMemberSupport, t.InsideSinceSupport) = (now, true);
                else if (!inside)
                    t.InsideSinceSupport = false;
                if (reason == "charge")
                    t.InsideAtCharge = inside;
                var dampener = who.Data.TryGet<RelativeDampeningData>(out var rd) ? rd.Target : default;
                bool dampenerOnMember = members?.Contains(dampener) == true;
                var evidence = new PassengerEvidence(
                    who.Components.OfType<CharacterLifeComponent>().FirstOrDefault()?.IsAlive ?? true,
                    seatedOnMember, seat != null && !seatedOnMember, Pending.ContainsKey(who.DEntity),
                    memberContacts > 0, otherContacts > 0, dampenerOnMember,
                    t.InsideSinceSupport && now - t.LastMemberSupport <= Passengers.RecentSupportSeconds,
                    inRun || _phase == "charging" ? t.InsideAtCharge : inside, inside);
                var cls = grids == null ? PassengerClass.Unrelated : Passengers.Classify(evidence);
                t.Class = cls;

                // per-tick movement in the anchor frame (legitimate movement plus any carry error) and world speed
                double move = local is { } lc && t.LastLocal is { } ll ? RigidPose.Distance(lc, ll) : double.NaN;
                double speed = t.LastWorld is { } lw ? RigidPose.Distance(world, lw) * 60 : double.NaN;
                (t.LastLocal, t.LastWorld) = (local, world);
                bool aboard = cls is not (PassengerClass.Unrelated or PassengerClass.Dead);
                if (inRun && double.IsFinite(move))
                {
                    t.RunTicks++;
                    if (cls == PassengerClass.Seated)
                        t.RunSeatedMax = Math.Max(t.RunSeatedMax, move);
                    else if (aboard || t.InsideAtCharge)
                    {
                        t.RunFreeMax = Math.Max(t.RunFreeMax, move);
                        t.RunStranded += Passengers.Stranded(move) ? 1 : 0;
                        t.RunLeft += Passengers.Left(outsideBy) ? 1 : 0;
                    }
                }
                if (aboard && cls != PassengerClass.Seated && double.IsFinite(move))
                {
                    t.Ticks++;
                    t.MaxMove = Math.Max(t.MaxMove, move);
                    t.Path += move;
                    if (double.IsFinite(speed))
                        t.MaxSpeed = Math.Max(t.MaxSpeed, speed);
                    if (move > Moved)
                    {
                        t.MovingTicks++;
                        if (restOpen && !_restLogged && !inRun && (idleWindow || seatedAboard))
                        {
                            _restLogged = true;
                            DiagLog.Event("pax.rest-contact", string.Create(CultureInfo.InvariantCulture,
                                $"window={(idleWindow ? "i6" : "rest")} class={cls} move={move:F4} phase={_phase} effect=6D-1 would end the window Incomplete"), who.DEntity.ToString());
                        }
                    }
                    if (state != t.LastState)
                    {
                        t.StateChanges++;
                        if (t.States.Length < 80)
                            t.States += (t.States.Length > 0 ? ">" : "") + state;
                    }
                }
                t.LastState = state;
                if (t.Ticks >= 60)
                {
                    if (t.MovingTicks > 0 || t.StateChanges > 0)
                        DiagLog.Event("pax.track", string.Create(CultureInfo.InvariantCulture,
                            $"class={cls} ticks={t.Ticks} moving={t.MovingTicks} maxMove={t.MaxMove:F4} path={t.Path:F3} maxSpeed={t.MaxSpeed:F2} states={t.States} outsideBy={Fmt(outsideBy)} phase={_phase}"),
                            who.DEntity.ToString());
                    (t.Ticks, t.MovingTicks, t.StateChanges, t.MaxMove, t.MaxSpeed, t.Path, t.States) = (0, 0, 0, 0, 0, 0, "");
                }

                if (!census)
                    continue;
                var gravity = who.Data.TryGet<GravityEffectData>(out var gd) ? gd.GravitySum.Length() : 0;
                string key = $"{cls}|{seat?.Entity.DEntity}|{state}|{memberContacts}|{otherContacts}|{dampener}|{who.Data.Has<CharacterMovementComponent.JetpackModeData>()}|{evidence.Alive}|{inside}";
                if (reason == null && key == t.CensusKey)
                    continue;
                t.CensusKey = key;
                string pos = local is { } p ? string.Create(CultureInfo.InvariantCulture, $"({p.X:F2},{p.Y:F2},{p.Z:F2})") : "none";
                DiagLog.Event("pax.census", string.Create(CultureInfo.InvariantCulture,
                    $"reason={reason ?? "change"} class={cls} alive={evidence.Alive} seat={seat?.Entity.DEntity.ToString() ?? "none"} seatMember={seatedOnMember} " +
                    $"pending={evidence.UnseatPending} state={state?.ToString() ?? "none"} supported={(who.Data.TryGet<CharacterPhysicsState>(out var ps2) && ps2.Supported)} " +
                    $"contacts={memberContacts}/{otherContacts} ids=[{string.Join(",", contactIds.Distinct())}] dampener={(dampener == default ? "none" : dampener.ToString())} dampenerMember={dampenerOnMember} " +
                    $"recentSupport={evidence.RecentMemberSupport} jetpack={who.Data.Has<CharacterMovementComponent.JetpackModeData>()} g={gravity:F2} insideAtCharge={t.InsideAtCharge} inside={inside} " +
                    $"outsideBy={Fmt(outsideBy)} local={pos} speed={Fmt(speed)} ship={(grids == null ? "none" : $"{grids[0].DEntity}/{grids.Length}")} phase={_phase}"),
                    who.DEntity.ToString());
            }
        }
    }

    private static string Fmt(double v) => double.IsFinite(v) ? v.ToString("F2", CultureInfo.InvariantCulture) : "na";

    private static void RunSummary()
    {
        _runs++;
        lock (Tracks)
            foreach (var (who, t) in Tracks)
            {
                if (t.RunTicks > 0)
                    DiagLog.Event("pax.carry", string.Create(CultureInfo.InvariantCulture,
                        $"run={_runs} class={t.Class} ticks={t.RunTicks} seatedMaxMove={t.RunSeatedMax:F4} freeMaxMove={t.RunFreeMax:F4} c4Stranded={t.RunStranded} c5Left={t.RunLeft}"),
                        who.DEntity.ToString());
                (t.RunTicks, t.RunSeatedMax, t.RunFreeMax, t.RunStranded, t.RunLeft) = (0, 0, 0, 0, 0);
            }
    }

    private static void Placement(Session server, UnseatPlacement p)
    {
        // the seat's pose at the end of the placement tick: a ship that moved between StartUnseating and the placement
        // shows up here as the distance from the seat (H3: one tick of travel at warp)
        string fromSeat = "na", fromStored = "na";
        if (p.Pending is { } pend)
        {
            fromStored = Vector3D.Distance(p.Placed, pend.StoredSeat).ToString("F2", CultureInfo.InvariantCulture);
            if (Entity.TryGetFromDataEntity(new DEntityContext(server.Scene, pend.Seat)) is { } seat && server.IsEntityInScene(seat))
                fromSeat = Vector3D.Distance(p.Placed, seat.Data.GetWorldTransform().Position).ToString("F2", CultureInfo.InvariantCulture);
        }
        DiagLog.Event("pax.seat", string.Create(CultureInfo.InvariantCulture,
            $"step=placed tick={p.Tick} group={p.Group} latency={(p.Pending is { } q ? (p.Tick - q.Tick).ToString(CultureInfo.InvariantCulture) : "na")} " +
            $"startGroup={p.Pending?.Group ?? -1} fromStoredSeat={fromStored} fromSeatNow={fromSeat} startPhase={p.Pending?.Phase ?? "na"} phase={_phase}"),
            p.Character.ToString());
    }

    // ------------------------------------------------------------------------------------- job order

    // Character jobs that read or write the character's transform: all must run before the slot (so a carry write at the
    // slot follows them), and the controller input collection must start after it (so Havok gets the carried pose).
    private static readonly (Type Type, string Name)[] CharacterJobs =
    [
        (typeof(CharacterMovementComponent), "OnApplyControlData"),
        (typeof(CharacterMovementComponent), "OnUpdatePhysicsActivity"),
        (typeof(CharacterMovementComponent), "AfterUpdatePhysicsActivity"),
        (typeof(CharacterMovementComponent), "RotationUpdate"),
        (typeof(CharacterMovementComponent), "RigidBodyUpdate"),
        (typeof(Keen.VRage.Physics.Components.CharacterPhysicsComponent), "UpdateTargetOrientationJob"),
        (typeof(Keen.VRage.Physics.IPhysics).Assembly.GetType("Keen.VRage.Physics.Havok.PhysicsUpdate", throwOnError: true)!, "OnCollectCharacterInput"),
    ];
    private const int AfterFrom = 5;   // CharacterJobs[5..] must begin after the slot

    private static Type? JobType(Type owner, string name) => owner.GetNestedType(name, BindingFlags.Public | BindingFlags.NonPublic);

    private static void Slot(Session server)
    {
        try
        {
            var scene = server.Scene;
            var names = Field(ref _names, "_jobGroupNames")?.GetValue(scene) as string[] ?? [];
            var shared = typeof(Keen.VRage.Physics.IPhysics).Assembly.GetType("Keen.VRage.Physics.Havok.PhysicsUpdate+OnProcessSharedMotionChanges", throwOnError: true)!;
            var jobs = CharacterJobs.Select(j => (Name: $"{j.Type.Name}+{j.Name}", Range: scene.GetSequenceIndicesOf(JobType(j.Type, j.Name)!))).ToArray();
            var (slot, why) = RelocationSlot.Choose(scene.GetSequenceIndicesOf(shared).End,
                jobs[..AfterFrom].Select(j => (j.Name, j.Range.End)), jobs[AfterFrom..].Select(j => (j.Name, j.Range.Begin)), names.Length);
            var teleport = scene.GetSequenceIndicesOf<Keen.Game2.Simulation.GameSystems.FastTravel.FastTravelUpdate.Teleport>();
            DiagLog.Event("pax.slot", string.Create(CultureInfo.InvariantCulture,
                $"usable={why == null} slot={slot} group={(slot >= 0 && slot < names.Length ? names[slot] : "none")} teleport={teleport.Begin}-{teleport.End} reason={why ?? "none"} " +
                $"jobs=[{string.Join(";", jobs.Select(j => $"{j.Name}:{j.Range.Begin}-{j.Range.End}"))}]"));
            Log.Write(why == null
                ? $"Passenger probe: the shared-motion slot {slot} also satisfies the character jobs (diagnostic only)."
                : $"Passenger probe: the shared-motion slot does not satisfy the character jobs: {why} (diagnostic only).");
        }
        catch (Exception ex) { DiagLog.Event("pax.slot", $"usable=False reason={ex.GetType().Name}: {ex.Message}"); }
    }
}
