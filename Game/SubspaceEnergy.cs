using System.Globalization;
using System.Text.Json;
using Keen.Game2.Simulation.GameSystems.Ownership;
using Keen.Game2.Simulation.GameSystems.Player;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.Game2.Simulation.WorldObjects.CubeGrids;
using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Resources;
using Keen.VRage.Core.Game.Components;
using Keen.VRage.Core.Game.Systems;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6.5-2: warp energy budget and engagement gating (research §14.4). Native generator storage is the only SC store:
/// the plugin keeps no ledger, it debits the native charge (engagement cost once at the breach, consumption per simulation
/// tick) and, while in transit, reverts any native charging gain, so charging is suspended until the exit.
/// Phase 6.5-5: every eligible generator of the travelling assembly forms one pool (<see cref="SubspacePool"/>): sums of
/// the blocks' own charge, capacity and recharge rate; each debit is split highest-charge-first into per-block debits written
/// back to each block. Generators on the anchor grid need ownership; any other assembly generator also needs its Share
/// Subspace Charge permission (<see cref="SubspaceShare"/>). Safe termination never depends on charge: a stop only ever
/// starts braking, never prevents it.
/// </summary>
internal static partial class SubspaceEnergy
{
    private static readonly string ArmPath = Path.Combine(PluginFiles.BesideDll, "dev-subspace.txt");
    public static readonly SubspaceSettings Settings = Load();
    private const double K = SubspaceSettings.KilowattSecondsPerSC;
    public const string ReserveReached = "subspace charge reserve reached";

    /// <summary>Development arming (research §14.10): the file beside the DLL; release packages never ship it.</summary>
    public static bool DevArmed => File.Exists(ArmPath);

    /// <summary>One generator block of the assembly in one engagement. Index: its position among the assembly's generators in id order.</summary>
    internal sealed class Member(ResourceContainerComponent container, string id, int index, bool onAnchor, bool shared)
    {
        public readonly ResourceContainerComponent Container = container;
        public readonly string Id = id;
        public readonly int Index = index;
        public readonly bool OnAnchor = onAnchor, Shared = shared;
        public double Held;                                        // kW·s held while in transit (charging suspended)
        public double AtBreach, Paid, Injected, AtDrop = double.NaN, Exit = double.NaN;   // SC
        public string? Dropped;                                    // why it left the pool in transit: no more debits, still held
        public string Text => string.Create(CultureInfo.InvariantCulture,
            $"{Id}#{Index}{(OnAnchor ? "" : Shared ? "/docked-shared" : "/docked")}:{AtBreach:F3}-{Paid:F3}{(Injected > 0 ? $"-inj{Injected:F3}" : "")}={Exit:F3}{(Dropped != null ? $"(dropped {Dropped})" : "")}");
    }

    /// <summary>One engagement's energy record; kept after the run for the autotest judge.</summary>
    internal sealed class Record
    {
        public EnergyMode Mode;
        public int Engagement;
        /// <summary>Phase 6.5-9: the selected level and the engagement credit; level changes go through it (atomic).</summary>
        public readonly EnergyLedger Ledger = new(0);
        public int Level { get => Ledger.Level; set => Ledger.SetInitial(value); }
        public int BillLevel = -1;                                 // the level the last tick was billed at
        public readonly double[] LevelSeconds = new double[3];     // accounted seconds per billed level
        public double ShiftDebit;                                  // extra engagement cost paid by upshifts in transit
        // Phase 6.5-9: native charging suspension (no grid draw): members frozen, ticks verified, failures (the gain revert still holds)
        public int Frozen, FrozenTicks, FreezeFailed, Thawed;
        public string Generator = "none", Reason = "";
        public List<Member> Pool = [];
        public List<Member> Others = [];                           // assembly generators outside the pool: never debited or held
        public double CapacitySC, RechargeSCps;
        public double ChargeAtStart, ChargeAtBreach, ExitCharge = double.NaN;   // SC, pool sums
        public double EngageDebit, EngageExpected, Consumed, Expected, Shortfall, Suppressed, Seconds, Accounted, MassMin = double.MaxValue, MassMax;
        public int EngageCount, Orphan;
        public bool Breached, Ended;
        public string? Lost, Brake;
        // Phase 6.5-6: the suite's restore ran in transit (no debit or test charge after it), and the injected save-guard check.
        public bool Released;
        public Dictionary<string, double> RestoredTo = [];
        public double GuardSaw = double.NaN, GuardOriginal = double.NaN;
        public bool? GuardRestored;
        public IEnumerable<Member> Active => Pool.Where(m => m.Dropped == null);
        public string Text => string.Create(CultureInfo.InvariantCulture,
            $"mode={Mode} gen={Generator} pool={Pool.Count} level={Level + 1} start={ChargeAtStart:F3} breach={ChargeAtBreach:F3} engage={EngageDebit:F3}x{EngageCount} expectedEngage={EngageExpected:F3} " +
            $"consumed={Consumed:F3} expected={Expected:F3} shortfall={Shortfall:F3} suppressed={Suppressed / K:F3} exit={ExitCharge:F3} seconds={Seconds:F3} " +
            $"accounted={Accounted:F3} mass={(Breached ? MassMin : 0):F0}-{MassMax:F0} capacity={CapacitySC:F0} recharge={RechargeSCps:F1} brake={Brake ?? "none"} lost={Lost ?? "none"} " +
            $"shifts={Ledger.Shifts}/refused={Ledger.Refused} shiftPaid={ShiftDebit:F3} engagePaid={Ledger.EngagePaid:F3} levelSeconds=[{string.Join("/", LevelSeconds.Select(x => x.ToString("F3", CultureInfo.InvariantCulture)))}] " +
            $"frozen={Frozen}/ticks={FrozenTicks}/failed={FreezeFailed}/thawed={Thawed} " +
            $"members=[{string.Join(" ", Pool.Select(m => m.Text))}] others=[{string.Join(" ", Others.Select(m => m.Text))}]") +
            (Released ? " released=True" : "") + (double.IsNaN(GuardSaw) ? "" : string.Create(CultureInfo.InvariantCulture, $" saveGuard=saw:{GuardSaw:F3}/original:{GuardOriginal:F3}/restored:{GuardRestored}"));
    }

    private static Record? _run;
    private static Session? _server;
    public static Record? Last { get; private set; }

    /// <summary>Server thread: charging is suspended on this generator (an engaged warp holds every generator of the ship's assembly).</summary>
    public static bool Suspended(string id) =>
        _run is { Breached: true, Ended: false } run && (run.Pool.Any(m => m.Id == id) || run.Others.Any(m => m.Id == id));
    public static SubspaceSnapshot? Snapshot { get; private set; }
    private static long _snapLogged;

    // ---- settings ----------------------------------------------------------------------------------------------------

    private static SubspaceSettings Load()
    {
        var d = new SubspaceSettings();
        string path = PluginFiles.Config("subspace.json");
        try
        {
            if (!File.Exists(path))
                return d;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            double N(string name, double fallback) => r.TryGetProperty(name, out var v) && v.TryGetDouble(out double x) && x >= 0 && double.IsFinite(x) ? x : fallback;
            double[] A(string name, double[] fallback) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 3 &&
                v.EnumerateArray().All(e => e.TryGetDouble(out double x) && x >= 0) ? [.. v.EnumerateArray().Select(e => e.GetDouble())] : fallback;
            var s = d with
            {
                CompactCapacity = N("compactCapacitySC", d.CompactCapacity), CompactRecharge = N("compactRechargeSCps", d.CompactRecharge),
                StandardCapacity = N("standardCapacitySC", d.StandardCapacity), StandardRecharge = N("standardRechargeSCps", d.StandardRecharge),
                CapitalCapacity = N("capitalCapacitySC", d.CapitalCapacity), CapitalRecharge = N("capitalRechargeSCps", d.CapitalRecharge),
                ReferenceMassTonnes = Math.Max(1, N("referenceMassTonnes", d.ReferenceMassTonnes)),
                BaselineTonnes = N("baselineTonnes", d.BaselineTonnes),
                ReserveMarginSeconds = N("reserveMarginSeconds", d.ReserveMarginSeconds),
                Rate = A("rateSCps", d.Rate), EngageCost = A("engageCostSC", d.EngageCost),
            };
            Log.Write(string.Create(CultureInfo.InvariantCulture,
                $"subspace.energy settings rate=[{string.Join(",", s.Rate)}] engage=[{string.Join(",", s.EngageCost)}] referenceMass={s.ReferenceMassTonnes}t baseline={s.BaselineTonnes}t margin={s.ReserveMarginSeconds}s"));
            return s;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Write($"subspace.energy: subspace.json unreadable ({ex.Message}); using the approved defaults.");
            return d;
        }
    }

    // ---- mode, mass and the generators --------------------------------------------------------------------------------

    private static bool Creative(Session server) => server.SessionComponents.TryGet<GameModeSessionComponent>() is { CreativeGlobal: true };

    public static EnergyMode Mode(Session server) =>
        SubspaceBudget.Mode(Creative(server), DevArmed, AutotestDriver.Energy?.Accounting == true);

    private static double Mass(ShipAssembly assembly)
    {
        double total = 0;
        foreach (var grid in assembly.Grids)
            if (grid.Data.TryGet<Keen.VRage.Physics.Data.RigidBodyMassProperties>(out var m) && m.InvMass > 0)
                total += 1.0 / m.InvMass;
        return total * (AutotestDriver.Energy?.MassScale ?? 1);
    }

    private static double Stored(ResourceContainerComponent c) => (double)c.CurrentChargeValue / K;
    private static double Capacity(ResourceContainerComponent c) => (double)c.MaxChargeValue / K;
    private static double Recharge(ResourceContainerComponent c) =>
        (double)c.ResourceEntity.GetReadPtr<ResourceContainerComponent.ResourceContainerData>().Definition.Value.MaxChargingRate / K;

    /// <summary>Every Subspace Generator block on the assembly's grids, in id order (the index the harness refers to).</summary>
    private static List<(ResourceContainerComponent Container, CubeBlockComponent Block, string Id, bool OnAnchor)> Generators(Session server, ShipAssembly assembly) => Generators(server, assembly.Grids);

    // the anchor grid first
    private static List<(ResourceContainerComponent Container, CubeBlockComponent Block, string Id, bool OnAnchor)> Generators(Session server, IReadOnlyList<Entity> grids)
    {
        var found = new List<(ResourceContainerComponent Container, CubeBlockComponent Block, string Id, bool OnAnchor)>();
        foreach (var grid in grids)
        {
            if (grid.TryGet<CubeGridComponent>() is not { } cube)
                continue;
            foreach (var block in cube.CubeBlockStorage.GetAllCubeBlocks())
                if (block != null && SubspaceGenerator.IsGenerator(block.Definition.Guid) &&
                    block.Entity.TryGet<ResourceContainerComponent>() is { } c && SubspaceGenerator.Readable(server, c))   // in scene, not one being removed
                    found.Add((c, block, block.Entity.DEntity.ToString(), grid == grids[0]));
        }
        return [.. found.OrderBy(g => g.Id, StringComparer.Ordinal)];
    }

    private static bool Authorized(Entity block, Entity pilot)
    {
        var owner = block.TryGet<OwnershipComponent>()?.Owner;
        var pilotOwner = pilot.TryGet<OwnershipComponent>()?.Owner;
        return owner is not { } o || o.Equals(default(IdentityId)) || pilotOwner is { } p && o.Equals(p);
    }

    /// <summary>One generator's eligibility now (null: eligible), with the development faults of the running case applied.</summary>
    private static string? Ineligible(Entity block, Entity pilot, int index, bool onAnchor, out bool shared, bool inTransit)
    {
        var plan = AutotestDriver.Energy;
        var fault = plan?.Fault ?? GeneratorFault.None;
        bool hit = plan == null || plan.FaultMember < 0 || plan.FaultMember == index;
        onAnchor &= plan?.DockedMember != index;
        // An injected share setting belongs to the injected docked member only; other blocks keep their real setting.
        shared = (plan is { DockedMember: >= 0 } && plan.DockedMember != index ? null : plan?.ShareInjected) ?? SubspaceShare.IsShared(block);
        bool authorized = !(fault == GeneratorFault.Unauthorized && hit) && Authorized(block, pilot);
        // At the gate the block must be Working (on, built, powered). In transit charging is suspended, so only switching it
        // off or losing function removes it; a power flicker does not.
        bool working = !(fault == GeneratorFault.Disabled && hit) && (inTransit
            ? block.TryGet<FunctionalBlockComponent>() is { Functional: true } && block.TryGet<PowerableBlockComponent>() is not { Enabled: false }
            : block.TryGet<FunctionalBlockComponent>() is { Working: true });
        return SubspacePool.Ineligible(authorized, onAnchor, shared, working);
    }

    /// <summary>The warp keys' question: do these grids (the pilot's first) hold a generator the pool would accept now?</summary>
    public static bool HasEligible(Session server, IReadOnlyList<Entity> grids, Entity pilot, bool inTransit) =>
        Generators(server, grids).Where((g, i) => Ineligible(g.Block.Entity, pilot, i, g.OnAnchor, out _, inTransit) == null).Any();

    /// <summary>The eligible pool (id order) and the assembly's other generators; why the drive cannot use it otherwise.</summary>
    private static (List<Member> Pool, List<Member> Others) Discover(Session server, ShipAssembly assembly, Entity pilot, out string? why)
    {
        var plan = AutotestDriver.Energy;
        var pool = new List<Member>();
        var others = new List<Member>();
        var rejected = new List<(string, string, bool)>();
        var all = plan?.Fault == GeneratorFault.Missing ? [] : Generators(server, assembly);
        for (int i = 0; i < all.Count; i++)
        {
            if (plan is { OnlyMember: >= 0 } && plan.OnlyMember != i)
                continue;   // injected: the other generators read as missing
            var (c, block, id, anchor) = all[i];
            string? reason = Ineligible(block.Entity, pilot, i, anchor, out bool shared, inTransit: false);
            var member = new Member(c, id, i, anchor && plan?.DockedMember != i, shared);
            if (reason == null)
                pool.Add(member);
            else
            {
                rejected.Add((id, reason, member.OnAnchor));
                others.Add(member);
            }
        }
        why = pool.Count == 0 ? SubspacePool.Refusal(rejected) : null;
        if (pool.Count > 0)
        {
            // Fail closed: one member with an untrustworthy stored value refuses the whole pool.
            why = plan?.Fault == GeneratorFault.InvalidState ? "invalid subspace charge state (injected)"
                : pool.Select(m => SubspaceBudget.InvalidState(Stored(m.Container), Capacity(m.Container))).FirstOrDefault(b => b != null) is { } bad
                    ? $"invalid subspace charge state ({bad})" : null;
            if (why != null)
                return ([], others);
        }
        return (pool, others);
    }

    private static List<PoolCell> Cells(IEnumerable<Member> members, Func<Member, double> stored) =>
        [.. members.Select(m => new PoolCell(m.Id, stored(m), Capacity(m.Container), Recharge(m.Container)))];

    /// <summary>
    /// Phase 6.5-4 HUD read (server, read-only): the run's own pool while in transit, otherwise the pool the gate would use
    /// now. (why unusable or null, mode, stored SC, capacity SC, mass kg, shortfall in this run).
    /// </summary>
    public static (string? Unavailable, EnergyMode Mode, double Stored, double Capacity, double Mass, bool Shortfall) Hud(
        Session server, ShipAssembly assembly, Entity pilot)
    {
        double mass = Mass(assembly);
        if (_run is { Breached: true, Ended: false } run && _server == server)
        {
            var active = run.Active.Where(m => SubspaceGenerator.Readable(server, m.Container)).ToList();
            return (run.Lost != null ? "Subspace Generator lost" : null, run.Mode,
                active.Sum(m => Stored(m.Container)), active.Sum(m => Capacity(m.Container)), mass, run.Shortfall > 0);
        }
        var (pool, _) = Discover(server, assembly, pilot, out string? why);
        if (pool.Count == 0)
            return (why ?? SubspacePool.Required, Mode(server), 0, 0, mass, false);
        var (stored, capacity, _) = SubspacePool.Totals(Cells(pool, m => Stored(m.Container)));
        return (null, Mode(server), stored, capacity, mass, false);
    }

    // ---- engagement ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// E8 gate, at activation (<paramref name="start"/>: a new record) and again right before the commit. Every mode needs at
    /// least one eligible generator; accounting also needs the pool to hold the cost, the reserve and acceleration plus one
    /// second of cruise.
    /// </summary>
    public static string? Refusal(Session server, ShipAssembly assembly, Entity pilot, int level, WarpSettings warp, bool start)
    {
        if (start || _run == null || _server != server)
        {
            _run = new Record { Mode = Mode(server), Level = level };
            _server = server;
        }
        var run = _run;
        if (!run.Breached)
            run.Level = level;
        var (pool, others) = Discover(server, assembly, pilot, out string? why);
        string? refusal = why;
        if (pool.Count > 0)
        {
            var (stored, capacity, recharge) = SubspacePool.Totals(Cells(pool, m => Stored(m.Container)));
            (run.Pool, run.Others) = (pool, others);
            run.Generator = string.Join("+", pool.Select(m => m.Id));
            (run.CapacitySC, run.RechargeSCps) = (capacity, recharge);
            if (start)
            {
                run.ChargeAtStart = stored;
                DiagLog.Event("energy.pool", string.Create(CultureInfo.InvariantCulture,
                    $"members={pool.Count} stored={stored:F3} capacity={capacity:F3} recharge={recharge:F3} pool=[{string.Join(" ", pool.Select(m => $"{m.Id}#{m.Index}{(m.OnAnchor ? "" : "/docked")}:{Stored(m.Container):F3}"))}] excluded={others.Count}"));
            }
            if (run.Mode == EnergyMode.Accounting)
            {
                double need = SubspaceBudget.Required(Settings, level, Mass(assembly), warp.AccelerationSeconds, warp.DecelerationSeconds);
                if (stored < need)
                    refusal = string.Create(CultureInfo.InvariantCulture, $"insufficient subspace charge ({stored:F1} of {need:F1} SC)");
            }
        }
        if (refusal != null)
        {
            run.Reason = refusal;
            DiagLog.Event("energy.refused", $"reason={refusal} {run.Text}");
            End(refusal);
        }
        return refusal;
    }

    /// <summary>At the breach: the engagement cost, debited once across the pool; charging is suspended from here to the exit.</summary>
    public static string? Breach(Session server, ShipAssembly assembly, Entity pilot, int engagement, WarpSettings warp)
    {
        if (_run is not { } run || run.Ended || _server != server)
            return "no subspace charge record";
        if (run.Breached)
        {
            DiagLog.Violation("energy-double-breach", $"engagement {engagement}: a second breach was not charged");
            return null;
        }
        // The pool the commit gate passed must still be the pool now, member for member.
        var (pool, others) = Discover(server, assembly, pilot, out string? why);
        if (pool.Count == 0 || !pool.Select(m => m.Id).SequenceEqual(run.Pool.Select(m => m.Id)))
            return why ?? "Subspace Generator lost";
        (run.Pool, run.Others) = (pool, others);
        _pilot = pilot;
        foreach (var m in pool.Concat(others))
            m.AtBreach = Stored(m.Container);
        var cells = Cells(pool, m => m.AtBreach);
        double stored = SubspacePool.Totals(cells).Stored, mass = Mass(assembly);
        run.Engagement = engagement;
        run.ChargeAtBreach = stored;
        run.MassMin = run.MassMax = mass;
        if (run.Mode == EnergyMode.Accounting)
        {
            double cost = SubspaceBudget.EngageCost(Settings, run.Level, mass);
            if (stored < cost)
                return string.Create(CultureInfo.InvariantCulture, $"insufficient subspace charge ({stored:F1} of {cost:F1} SC)");
            var (paid, _) = SubspacePool.Debit(cells, cost);
            for (int i = 0; i < pool.Count; i++)
            {
                pool[i].Paid += paid[i];
                if (paid[i] > 0)
                    Write(server, pool[i].Container, pool[i].AtBreach - paid[i]);
            }
            run.EngageExpected = cost;
            run.EngageDebit = paid.Sum();
            run.EngageCount++;
        }
        run.Ledger.Engage(Settings, mass);
        foreach (var m in pool)
            m.Held = (double)m.Container.CurrentChargeValue;
        run.Breached = true;
        Freeze(server, run);
        DiagLog.Event("energy.breach", string.Create(CultureInfo.InvariantCulture,
            $"mode={run.Mode} gen={run.Generator} level={run.Level + 1} mass={mass:F0} billed={SubspaceBudget.BilledMass(Settings, mass):F0} before={run.ChargeAtBreach:F3} engage={run.EngageDebit:F3} after={pool.Sum(m => m.Held) / K:F3} engagement={engagement} split=[{string.Join(" ", pool.Select(m => $"{m.Id}:{m.Paid:F3}"))}]"));
        return null;
    }

    /// <summary>The level the energy of the running transit is billed at now (HUD read); -1 outside a transit.</summary>
    public static int BillLevel => Volatile.Read(ref _billLevel);
    private static int _billLevel = -1;

    /// <summary>
    /// Phase 6.5-9: one warp-level change, atomic with its energy. Null: the change may proceed (an upshift in transit has paid its
    /// extra engagement cost across the pool; a downshift refunds nothing). Otherwise the refusal text and nothing changed. Runs on
    /// the server tick, so no consumption tick can fall between the check and the debit. Without a record there is nothing to account.
    /// </summary>
    public static string? Shift(Session server, ShipAssembly assembly, int level, double speed, WarpSettings warp)
    {
        if (_run is not { Ended: false } run || _server != server || level < 0 || level > 2)
            return null;
        bool transit = run.Breached;
        var members = (transit ? run.Active : run.Pool).Where(m => SubspaceGenerator.Readable(server, m.Container)).ToList();
        if (run.Mode == EnergyMode.Accounting && members.Count == 0)
            return "Subspace Generator lost";
        double mass = Mass(assembly), stored = members.Sum(m => Stored(m.Container));
        int from = run.Level;
        var (ok, debit, need) = run.Ledger.TryShift(Settings, level, transit, run.Mode == EnergyMode.Accounting, speed, mass, stored,
            warp.AccelerationSeconds, warp.DecelerationSeconds);
        if (!ok)
        {
            string refusal = string.Create(CultureInfo.InvariantCulture, $"insufficient subspace charge ({stored:F1} of {need:F1} SC)");
            DiagLog.Event("energy.shift", string.Create(CultureInfo.InvariantCulture,
                $"refused from={from + 1} to={level + 1} transit={transit} speed={speed:F0} stored={stored:F3} need={need:F3} refused={run.Ledger.Refused}"));
            return refusal;
        }
        double paid = 0;
        if (debit > 0)
        {
            var cells = Cells(members, m => Stored(m.Container));
            var (parts, _) = SubspacePool.Debit(cells, debit);
            for (int i = 0; i < members.Count; i++)
            {
                members[i].Paid += parts[i];
                if (parts[i] > 0)
                    Write(server, members[i].Container, Stored(members[i].Container) - parts[i]);
                members[i].Held = (double)members[i].Container.CurrentChargeValue;
            }
            paid = parts.Sum();
            run.ShiftDebit += paid;
        }
        DiagLog.Event("energy.shift", string.Create(CultureInfo.InvariantCulture,
            $"ok from={from + 1} to={level + 1} transit={transit} speed={speed:F0} billing={SubspaceBudget.BillingLevel(level, speed) + 1} extra={debit:F3} paid={paid:F3} " +
            $"credit={run.Ledger.EngagePaid:F3} stored={stored:F3} after={members.Sum(m => Stored(m.Container)):F3} need={need:F3} shifts={run.Ledger.Shifts}"));
        return null;
    }

    // ---- charging suspension without grid draw (Phase 6.5-9) -------------------------------------------------------------

    // The native pattern for a switched-off container (Container_OnDisabled): the resource entity loses its ResourceNode (so the grid
    // no longer supplies it) and gets DisabledTag (so ResourceEntity_AdjustCharge skips it). Only the resource entity is touched: the
    // block stays enabled and working, its own enabled state is never written. The gain revert in Consume stays as the backstop.
    private static readonly List<ResourceContainerComponent> Frozen = [];

    /// <summary>Server read: charging is suspended by the current transit (terminal Subspace Charge section).</summary>
    internal static bool Suspended(ResourceContainerComponent c) => Frozen.Contains(c);
    private static long _thawLogged;

    private static void Freeze(Session server, Record run)
    {
        foreach (var m in run.Pool.Concat(run.Others).Where(m => SubspaceGenerator.Readable(server, m.Container)))
        {
            try
            {
                var res = m.Container.ResourceEntity;
                if (res.Has<DisabledTag>())
                {
                    run.FrozenTicks++;           // verified: already without a node and without charging (ours, or the block is off)
                    continue;
                }
                res.TryRemove<ResourceNode>();
                res.GetWritePtr<DisabledTag>();
                if (!Frozen.Contains(m.Container))
                    Frozen.Add(m.Container);
                run.Frozen++;
            }
            catch (Exception ex)
            {
                if (run.FreezeFailed++ == 0)
                    Log.Write($"subspace.energy: charging suspension failed on {m.Id} ({ex.GetType().Name}: {ex.Message}); the charge is held by reverting the gain.");
            }
        }
    }

    /// <summary>Charging back on every container this module suspended (a block the player switched off stays off).</summary>
    private static void Thaw(Session? server, Record? run)
    {
        foreach (var c in Frozen.ToList())
        {
            try
            {
                if (server == null || server.IsUnloading || !SubspaceGenerator.Readable(server, c))
                {
                    // gone, unloading or its resource data closed (B7: block being removed): nothing of ours is left to restore;
                    // a resource entity the block gets again is created natively, without our suspension
                    Frozen.Remove(c);
                    continue;
                }
                var res = c.ResourceEntity;
                if (new DEntityContext(server.Scene, c.Entity.DEntity).Has<DisabledTag>())
                {
                    Frozen.Remove(c);       // the block itself was switched off during the transit: the native enable path restores it
                    continue;
                }
                res.TryRemove<DisabledTag>();
                ref var data = ref res.GetWritePtr<ResourceContainerComponent.ResourceContainerData>();
                if (data.Mode == ContainerMode.Charge && !res.Has<ResourceNode>())
                {
                    var limit = data.Definition.Value.MaxChargingRate;
                    var rate = data.MaxCapacity == 0 ? (FixedPoint)0
                        : FixedPoint.Clamp(ResourceUnit.FrameValueToFlowValue(data.MaxCapacity - data.CurrentChargeValue), 0, limit);
                    res.Set(ResourceNode.CreateConsumer(c.ResourceType.Name, rate, 0, ResourceFlowType.Adaptive));
                }
                Frozen.Remove(c);
                if (run != null)
                    run.Thawed++;
            }
            catch (Exception ex)
            {
                if (Environment.TickCount64 - _thawLogged > 5000)
                {
                    _thawLogged = Environment.TickCount64;
                    Log.Write($"subspace.energy: charging restore failed ({ex.GetType().Name}: {ex.Message}); retrying every tick.");
                }
            }
        }
    }

    private static Entity? _pilot;

    /// <summary>
    /// Every transit tick from the breach: drop members that became ineligible, revert native charging on every member,
    /// debit consumption for <paramref name="seconds"/> of simulation time across the active members, and return why braking
    /// must start (reserve reached, every generator lost); null to continue.
    /// </summary>
    public static string? Consume(Session server, ShipAssembly assembly, WarpSettings warp, double seconds, double speed, bool braking)
    {
        if (_run is not { Breached: true, Ended: false } run || _server != server || !(seconds > 0))
            return null;
        var plan = AutotestDriver.Energy;
        run.Seconds += seconds;
        if (plan != null && !run.Released && plan.RestoreAfter <= run.Seconds)
            RestoreSuite("injected restore in transit");
        if (plan != null && double.IsNaN(run.GuardSaw) && plan.SaveGuardAfter <= run.Seconds)
            InjectSaveGuard(run);
        if (plan != null && plan.SplitAfter <= run.Seconds && ShipAssembly.TopologyChange == null)
        {
            DiagLog.Event("assembly.split", $"injected=True grid={assembly.Anchor.DEntity} t={run.Seconds.ToString("F3", CultureInfo.InvariantCulture)}");
            ShipAssembly.OnSplit(assembly.Anchor.DEntity);   // the native signal's path; the transit tick stops right after this
        }
        var pilot = _pilot is { } p && server.IsEntityInScene(p) ? p : null;
        foreach (var m in run.Active.ToList())
        {
            string? drop = !double.IsNaN(plan?.GeneratorLostAfter ?? double.NaN) && run.Seconds >= plan!.GeneratorLostAfter && (plan.LoseMember < 0 || plan.LoseMember == m.Index)
                ? "injected"
                : SubspaceGenerator.Unavailable(server, m.Container) is { } unavailable
                    ? unavailable == "out of scene" ? "gone" : $"generator data unavailable ({unavailable})"   // B7: never counted as charge
                : pilot != null && Ineligible(m.Container.Entity, pilot, m.Index, m.OnAnchor, out _, inTransit: true) is { } why ? why
                : SubspaceBudget.InvalidState(Stored(m.Container), Capacity(m.Container)) is { } bad ? $"invalid state ({bad})" : null;
            if (drop == null)
                continue;
            m.Dropped = drop;
            m.AtDrop = SubspaceGenerator.Readable(server, m.Container) ? Math.Min((double)m.Container.CurrentChargeValue, m.Held) / K : double.NaN;
            DiagLog.Event("energy.dropped", string.Create(CultureInfo.InvariantCulture,
                $"gen={m.Id}#{m.Index} why={drop} t={run.Seconds:F3} charge={m.AtDrop:F3} left={run.Active.Count()}"));
        }
        if (run.Lost == null && !run.Active.Any())
        {
            run.Lost = string.Join(", ", run.Pool.Select(m => m.Dropped).Distinct());
            DiagLog.Event("energy.lost", $"gen={run.Generator} why={run.Lost} t={run.Seconds.ToString("F3", CultureInfo.InvariantCulture)}");
        }

        // E3: a native charging gain in transit is reverted on every member, the dropped ones included (held, never debited).
        var now = new Dictionary<Member, double>();
        foreach (var m in run.Pool.Where(m => SubspaceGenerator.Readable(server, m.Container)))
        {
            double raw = (double)m.Container.CurrentChargeValue;
            if (raw > m.Held)
                run.Suppressed += raw - m.Held;
            now[m] = Math.Min(raw, m.Held) / K;
        }
        var active = run.Active.Where(now.ContainsKey).ToList();
        if (!double.IsNaN(plan?.DepleteAfter ?? double.NaN) && run.Seconds >= plan!.DepleteAfter)
            foreach (var m in active.Where(m => (plan.DepleteMember < 0 || plan.DepleteMember == m.Index) && now[m] > 0))
            {
                DiagLog.Event("charge.dev deplete", string.Create(CultureInfo.InvariantCulture, $"gen={m.Id}#{m.Index} from={now[m]:F3} to=0 (injected)"));
                m.Injected += now[m];
                now[m] = 0;
            }

        double mass = Mass(assembly);
        run.MassMin = Math.Min(run.MassMin, mass);
        run.MassMax = Math.Max(run.MassMax, mass);
        // Phase 6.5-9: billed at the selected level or, while a faster speed is still travelled (a downshift's ramp, braking), the
        // level of that speed. Reserve and rate follow the same level, so the debit, the auto-brake and the HUD agree.
        int bill = run.BillLevel = run.Ledger.Billing(speed);
        Volatile.Write(ref _billLevel, bill);
        double rate = SubspaceBudget.Rate(Settings, bill, mass);
        double reserve = SubspaceBudget.Reserve(Settings, bill, mass, warp.DecelerationSeconds);
        Freeze(server, run);           // 6.5-9: no grid draw in transit (re-applied if a native enable removed it)
        if (run.Mode == EnergyMode.Accounting && run.Lost == null && !run.Released)
        {
            double due = rate * seconds;
            run.Accounted += seconds;       // seconds charged; none once every generator is lost
            run.LevelSeconds[bill] += seconds;
            var (paid, shortfall) = SubspacePool.Debit(Cells(active, m => now[m]), due);
            for (int i = 0; i < active.Count; i++)
            {
                active[i].Paid += paid[i];
                now[active[i]] -= paid[i];
            }
            run.Expected += due;
            run.Consumed += paid.Sum();
            if (shortfall > 0 && run.Shortfall == 0)
                DiagLog.Event("energy.shortfall", string.Create(CultureInfo.InvariantCulture, $"gen={run.Generator} t={run.Seconds:F3} braking={braking}"));
            run.Shortfall += shortfall;
        }
        foreach (var (m, stored) in now)
        {
            if (Math.Abs((double)m.Container.CurrentChargeValue - stored * K) > 1e-9)
                Write(server, m.Container, stored);
            m.Held = (double)m.Container.CurrentChargeValue;
        }
        double total = active.Sum(m => m.Held) / K;
        Publish(run, total, rate, reserve, speed, braking, warp.DecelerationSeconds, bill);
        if (run.Lost != null)
            return run.Brake ??= "Subspace Generator lost";
        if (run.Mode == EnergyMode.Accounting && !braking && SubspaceBudget.ShouldBrake(total, rate, reserve, seconds))
            return run.Brake ??= ReserveReached;
        return null;
    }

    /// <summary>Every run end (Finish): consumption stops, charging resumes natively on every member (nothing reverts it any more).</summary>
    public static void End(string reason)
    {
        if (_run is not { } run || run.Ended)
            return;
        run.Ended = true;
        run.Reason = reason;
        if (_server is { IsUnloading: false } s)
        {
            foreach (var m in run.Pool.Concat(run.Others).Where(m => SubspaceGenerator.Readable(s, m.Container)))
                m.Exit = Stored(m.Container);
            var present = run.Active.Where(m => !double.IsNaN(m.Exit)).ToList();
            if (present.Count > 0)
                run.ExitCharge = present.Sum(m => m.Exit);
        }
        Thaw(_server, run);        // 6.5-9: charging back on every generator this transit suspended
        Last = run;
        _run = null;
        _pilot = null;
        Snapshot = null;
        Volatile.Write(ref _billLevel, -1);
        if (run.Breached || run.EngageCount > 0)
            DiagLog.Event("energy.end", $"reason={reason} {run.Text}");
    }

    /// <summary>Server tick (DCS thread): cleanup when the run or the session is gone.</summary>
    public static void ServerTick(Session server)
    {
        if (_run is { } run)
        {
            run.Orphan = Hooks.RunActive ? 0 : run.Orphan + 1;
            if (_server != server || run.Orphan > 2)
                End(_server != server ? "session changed" : "run gone");
        }
        if (_server != null && _server != server)
            (_server, Last, _suite) = (null, null, null);
        if (_run == null && Frozen.Count > 0)
            Thaw(server, null);        // 6.5-9: a restore that failed or an orphaned suspension is retried every tick
    }

    /// <summary>Plugin stop: the transit ends and every suspended generator charges again.</summary>
    public static void Shutdown()
    {
        End("plugin stopped");
        Thaw(_server, null);
    }

    private static void Write(Session server, ResourceContainerComponent c, double storedSC) =>
        WriteRaw(server, c, (FixedPoint)(Math.Max(0, storedSC) * K));

    private static void WriteRaw(Session server, ResourceContainerComponent c, FixedPoint charge)
    {
        var res = c.ResourceEntity;
        ref var data = ref res.GetWritePtr<ResourceContainerComponent.ResourceContainerData>();
        data.CurrentChargeValue = FixedPoint.Clamp(charge, 0, data.MaxCapacity);   // never above capacity
        var (mode, max, current, limit) = (data.Mode, data.MaxCapacity, data.CurrentChargeValue, data.Definition.Value.MaxChargingRate);
        // A Charge-mode container recomputes its power demand (ResourceEntity_AdjustCharge) only while it has a flow. A full
        // one has none, so after a debit it would never ask for power again: raise the demand as the native code would.
        // Never lower it here (6.5-6 defect D3): this frame's flow was already granted at the old demand, and the native code
        // clamps an overshoot to capacity only when it sees the demand change. Lowering it first left a block above capacity.
        if (mode == ContainerMode.Charge && res.Has<ResourceNode>())
        {
            var rate = max == 0 ? (FixedPoint)0 : FixedPoint.Clamp(ResourceUnit.FrameValueToFlowValue(max - current), 0, limit);
            ref var node = ref res.GetWritePtr<ResourceNode>();
            if (rate > node.MaxResourcesIn)
                node.MaxResourcesIn = rate;
        }
        SubspaceGenerator.Wrote(server, c);
    }

    private static void Publish(Record run, double stored, double rate, double reserve, double speed, bool braking, double brakeSeconds, int bill)
    {
        bool unlimited = run.Mode == EnergyMode.Unlimited;
        double toBrake = unlimited || braking ? (unlimited ? double.PositiveInfinity : 0) : SubspaceBudget.SecondsToBrake(stored, rate, reserve);
        double range = unlimited ? double.PositiveInfinity
            : SubspaceBudget.Estimate(stored, rate, 0, reserve, speed, 0, brakeSeconds).Metres;
        Snapshot = new SubspaceSnapshot(new[] { "I", "II", "III" }[bill], run.Mode, stored, run.Active.Sum(m => Capacity(m.Container)),
            unlimited ? 0 : rate, 0, toBrake, range, braking ? "braking" : "transit");
        if (run.Seconds - _snapLogged >= 1 || run.Seconds < _snapLogged)
        {
            _snapLogged = (long)run.Seconds;
            DiagLog.Event("energy.tick", string.Create(CultureInfo.InvariantCulture,
                $"t={run.Seconds:F2} stored={stored:F3} members={run.Active.Count()} rate={rate:F4} reserve={reserve:F3} toBrake={toBrake:F1} range={range:F0} braking={braking}"));
        }
    }

    // ---- development tests (armed only) -------------------------------------------------------------------------------

    private sealed record Suite(Session Server, List<(ResourceContainerComponent Container, string Id, bool OnAnchor, double Original)> Generators);
    private static Suite? _suite;

    private static IEnumerable<(ResourceContainerComponent Container, string Id, bool OnAnchor, double Original)> Live(Suite s) =>
        s.Generators.Where(g => SubspaceGenerator.Readable(s.Server, g.Container));

    /// <summary>Suite start: needs the arm file and an eligible generator; remembers every assembly generator's charge.</summary>
    public static string? BeginSuite(Session server, ShipAssembly assembly, Entity pilot)
    {
        if (!DevArmed)
            return "dev-subspace.txt missing beside the plugin (development arming)";
        if (Discover(server, assembly, pilot, out string? why).Pool.Count == 0)
            return why;
        _suite = new Suite(server, [.. Generators(server, assembly).Select(g => (g.Container, g.Id, g.OnAnchor, Stored(g.Container)))]);
        DiagLog.Event("charge.dev suite", string.Create(CultureInfo.InvariantCulture,
            $"generators={_suite.Generators.Count} [{string.Join(" ", _suite.Generators.Select(g => $"{g.Id}{(g.OnAnchor ? "" : "/docked")}:{g.Original:F3}/{Capacity(g.Container):F0}"))}]"));
        return null;
    }

    /// <summary>
    /// Suite end or abort: every original charge goes back; tests never leave energy behind. <paramref name="e10"/>: the E10 case
    /// passed, so its real debit stays and the suite pauses for the user's save and reload (<see cref="E10Pause"/>).
    /// </summary>
    public static void EndSuite(bool e10 = false)
    {
        if (_suite is not { } s)
            return;
        if (e10 && !s.Server.IsUnloading)
            E10Pause(s);
        else
            RestoreSuite("suite end");
        _suite = null;
        DiagLog.Event("charge.dev isolation", $"testAccounting={AutotestDriver.Energy?.Accounting == true} armed={DevArmed} e10Pending={E10Pending}");
    }

    /// <summary>
    /// Every suite generator back to its original charge. Phase 6.5-6 (defect D1): a transit still running holds the restored
    /// charge from now on and debits nothing more; before, its next tick clamped the restore back to the test charge, so an
    /// aborted suite left test charge (more or less than the original) in ordinary play.
    /// </summary>
    private static void RestoreSuite(string why)
    {
        if (_suite is not { } s || s.Server.IsUnloading)
            return;
        var live = _run is { Ended: false } r && _server == s.Server ? r : null;
        foreach (var g in Live(s))
        {
            Write(s.Server, g.Container, g.Original);
            DiagLog.Event("charge.dev restore", string.Create(CultureInfo.InvariantCulture, $"gen={g.Id} to={g.Original:F3} why={why}"));
            if (live?.Pool.FirstOrDefault(x => x.Container == g.Container) is { } m)
            {
                m.Held = (double)g.Container.CurrentChargeValue;
                live.RestoredTo[m.Id] = g.Original;
            }
        }
        if (live != null && !live.Released)
        {
            live.Released = true;
            DiagLog.Event("energy.released", string.Create(CultureInfo.InvariantCulture, $"why={why} t={live.Seconds:F3} members={live.RestoredTo.Count}"));
        }
    }

    /// <summary>Case start: deterministic charge preparation on every assembly generator. Null when ready; otherwise why the case is skipped.</summary>
    public static string? PrepareCase(EnergyPlan plan, ShipAssembly? assembly, Entity? pilot, int level, WarpSettings warp)
    {
        if (_suite is not { } s || !Live(s).Any())
            return "suite generators gone";
        if (assembly == null)
            return "no controlled assembly";
        var gens = Live(s).ToList();
        if (gens.Count < plan.MinGenerators)
            return $"needs {plan.MinGenerators} Subspace Generators on the ship, {gens.Count} found (setup in STATUS.md)";
        if (plan.RequireDocked && gens.All(g => g.OnAnchor))
            return "needs a docked ship with a Subspace Generator (Share Subspace Charge on)";
        if (plan.MixedCapacity && gens.Select(g => Capacity(g.Container)).Distinct().Count() < 2)
            return "needs generators of different capacities (the capital generator is deferred to Phase 7)";
        if (plan.RealCharge)
        {
            // E10: the charge actually stored (the suite's originals), never test charge; the pool must cover the engagement.
            foreach (var g in gens)
                Write(s.Server, g.Container, g.Original);
            double real = pilot == null ? 0 : Discover(s.Server, assembly, pilot, out _).Pool.Sum(m => Stored(m.Container));
            double needed = SubspaceBudget.Required(Settings, level, Mass(assembly), warp.AccelerationSeconds, warp.DecelerationSeconds);
            DiagLog.Event("charge.dev set", string.Create(CultureInfo.InvariantCulture,
                $"real=True to=[{string.Join(" ", gens.Select(g => $"{g.Id}:{g.Original:F3}"))}] pool={real:F3} need={needed:F3} level={level + 1}"));
            return real >= needed ? null : string.Create(CultureInfo.InvariantCulture,
                $"E10 needs {needed:F1} SC actually stored in the usable generators, {real:F1} found: let them charge, then rerun");
        }
        var cells = gens.Select(g => new PoolCell(g.Id, 0, Capacity(g.Container), 0)).ToList();
        // A target total goes only into generators the pool can use now (before the case's own faults apply); an unshared
        // docked generator would otherwise hold the charge the drive cannot reach.
        var usable = pilot == null ? null : Discover(s.Server, assembly, pilot, out _).Pool.Select(m => m.Id).ToHashSet();
        // Live pool cases, and injected ones that address members by number, assume every generator is eligible; a docked one
        // without Share Subspace Charge would shift the members, so they are SKIPPED (setup), never judged on the wrong blocks.
        bool byMember = plan.PoolAll || plan.MinGenerators >= 2;
        if (byMember && plan.ShareInjected == null && plan.DockedMember < 0 && usable != null && gens.Any(g => !usable.Contains(g.Id)))
            return $"needs every generator eligible; {string.Join(" ", gens.Where(g => !usable.Contains(g.Id)).Select(g => g.Id))} is not (switch Share Subspace Charge on for a docked one)";
        if (plan.RequireDocked && usable != null && !gens.Any(g => !g.OnAnchor && usable.Contains(g.Id)))
            return "needs a docked generator in the pool (switch Share Subspace Charge on for it)";
        var fillable = usable is { Count: > 0 } ? cells.Select(c => usable.Contains(c.Id) ? c : c with { Capacity = 0 }).ToList() : cells;
        double cap = cells.Sum(c => c.Capacity), mass = Mass(assembly);
        double need = SubspaceBudget.Required(Settings, level, mass, warp.AccelerationSeconds, warp.DecelerationSeconds);
        double[]? to = plan.Split is { } split ? [.. cells.Select((c, i) => i < split.Length ? split[i] * c.Capacity : 0)]
            : !double.IsNaN(plan.ChargeFraction) ? [.. cells.Select(c => plan.ChargeFraction * c.Capacity)]
            : !double.IsNaN(plan.CruiseSeconds) ? SubspacePool.Fill(fillable, need + SubspaceBudget.Rate(Settings, level, mass) * plan.CruiseSeconds)
            : !double.IsNaN(plan.RequiredFraction) ? SubspacePool.Fill(fillable, need * plan.RequiredFraction)
            : null;
        if (to == null)
            return null;
        if (to.Sum() > cap + 1e-6 || to.Zip(cells).Any(x => x.First > x.Second.Capacity + 1e-6))
            return string.Create(CultureInfo.InvariantCulture, $"needs {to.Sum():F1} SC, the generators hold at most {cap:F1}");
        for (int i = 0; i < gens.Count; i++)
            Write(s.Server, gens[i].Container, to[i]);
        DiagLog.Event("charge.dev set", string.Create(CultureInfo.InvariantCulture,
            $"to=[{string.Join(" ", gens.Select((g, i) => $"{g.Id}:{to[i]:F3}"))}] total={to.Sum():F3} need={need:F3} mass={mass:F0} level={level + 1}"));
        return null;
    }

    public static double SuiteStored => _suite is { } s && Live(s).Any() ? Live(s).Sum(g => Stored(g.Container)) : double.NaN;
    public static bool SuiteWorking => _suite is { } s && Live(s).Any(g => g.Container.Entity.TryGet<FunctionalBlockComponent>() is { Working: true });
    private static double SuiteRecharge => _suite is { } s ? Live(s).Sum(g => Recharge(g.Container)) : 0;

    /// <summary>The autotest verdict of one engagement: (failure, unverified, detail).</summary>
    public static (string? Failure, string? Unverified, string Detail) Judge(AutotestCase c, bool started)
    {
        var plan = c.Energy!;
        var r = Last;
        if (r == null)
            return (started ? "no energy record" : null, null, "energy=[none]");
        string F(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
        string detail = $"energy=[{r.Text}]";
        const double Tol = 0.01;   // SC: FixedPoint rounding over a transit
        if (r.Pool.Concat(r.Others).FirstOrDefault(m => m.Exit < 0) is { } negative)
            return (F($"negative charge {negative.Exit:F3} on {negative.Id}"), null, detail);
        if (r.Pool.FirstOrDefault(m => !m.OnAnchor && !m.Shared) is { } unshared)
            return ($"docked generator {unshared.Id} pooled without Share Subspace Charge", null, detail);
        if (!started)
            return (r.EngageCount != 0 || r.Consumed != 0 || r.Pool.Any(m => m.Paid != 0) ? F($"refused or cancelled engagement debited {r.EngageDebit + r.Consumed:F3} SC") : null, null, detail);
        if (r.EngageCount > 1)
            return (F($"engagement debited {r.EngageCount} times"), null, detail);
        if (!double.IsNaN(plan.RestoreAfter))
        {
            // D1: after the suite's restore in transit every member ends exactly at its original charge.
            if (!r.Released)
                return (null, "transit ended before the injected restore", detail);
            foreach (var m in r.Pool.Where(m => !double.IsNaN(m.Exit) && r.RestoredTo.ContainsKey(m.Id)))
                if (Math.Abs(m.Exit - r.RestoredTo[m.Id]) > Tol)
                    return (F($"{m.Id} left at {m.Exit:F3} SC after the suite restored {r.RestoredTo[m.Id]:F3} (test charge kept)"), null, detail);
            return (null, null, detail);
        }
        if (plan.PoolAll && r.Others.Count > 0)
            return ($"{r.Others.Count} generators left out of the pool: {string.Join(" ", r.Others.Select(m => m.Id))}", null, detail);
        if (plan.Excluded >= 0 && r.Pool.Any(m => m.Index == plan.Excluded))
            return ($"generator #{plan.Excluded} pooled although it is not eligible", null, detail);
        if (plan.Excluded >= 0 && r.Others.All(m => m.Index != plan.Excluded))
            return ($"generator #{plan.Excluded} not found among the excluded generators", null, detail);
        // No unintended transfer: a generator outside the pool is never debited (it may only charge natively).
        if (r.Others.FirstOrDefault(m => !double.IsNaN(m.Exit) && m.Exit < m.AtBreach - Tol) is { } drained)
            return (F($"excluded generator {drained.Id} lost charge {drained.AtBreach:F3} -> {drained.Exit:F3}"), null, detail);
        double paidTotal = r.Pool.Sum(m => m.Paid);
        if (Math.Abs(paidTotal - r.EngageDebit - r.ShiftDebit - r.Consumed) > 1e-6)
            return (F($"member debits {paidTotal:F3} != engage {r.EngageDebit:F3} + shifts {r.ShiftDebit:F3} + consumed {r.Consumed:F3}"), null, detail);
        if (r.Mode == EnergyMode.Unlimited)
        {
            if (r.EngageCount != 0 || r.Consumed != 0 || paidTotal != 0)
                return (F($"unlimited Creative debited {r.EngageDebit + r.Consumed:F3} SC"), null, detail);
            if (r.Pool.FirstOrDefault(m => !double.IsNaN(m.Exit) && m.Dropped == null && Math.Abs(m.Exit - m.AtBreach) > Tol) is { } changed)
                return (F($"charge changed in unlimited transit on {changed.Id}: {changed.AtBreach:F3} -> {changed.Exit:F3}"), null, detail);
            return (null, null, detail);
        }
        if (r.EngageCount != 1 || Math.Abs(r.EngageDebit - r.EngageExpected) > 1e-9)
            return (F($"engagement cost {r.EngageDebit:F3} x{r.EngageCount}, expected {r.EngageExpected:F3} once"), null, detail);
        if (Math.Abs(r.Consumed + r.Shortfall - r.Expected) > 1e-6)
            return (F($"consumption {r.Consumed:F3} + shortfall {r.Shortfall:F3} != due {r.Expected:F3}"), null, detail);
        // Seconds are accounted per billed level (6.5-9); without a level change that is the whole transit at the one level.
        double dueRate = 0, spread = 0;
        for (int l = 0; l < r.LevelSeconds.Length; l++)
        {
            dueRate += SubspaceBudget.Rate(Settings, l, (r.MassMin + r.MassMax) / 2) * r.LevelSeconds[l];
            spread += (SubspaceBudget.Rate(Settings, l, r.MassMax) - SubspaceBudget.Rate(Settings, l, r.MassMin)) * r.LevelSeconds[l];
        }
        if (Math.Abs(r.LevelSeconds.Sum() - r.Accounted) > 1e-9)
            return (F($"seconds billed per level {r.LevelSeconds.Sum():F3} != accounted {r.Accounted:F3}"), null, detail);
        if (Math.Abs(r.Expected - dueRate) > spread + 1e-6)
            return (F($"due {r.Expected:F3} SC is not the billed rates x seconds {dueRate:F3} (levels [{string.Join("/", r.LevelSeconds.Select(x => x.ToString("F2", CultureInfo.InvariantCulture)))}] s)"), null, detail);
        if (r.Lost == null && Math.Abs(r.Accounted - r.Seconds) > 1e-9)
            return (F($"accounted {r.Accounted:F3} s of {r.Seconds:F3} s in transit"), null, detail);
        // Energy conservation, per block: each active member ends at its breach charge less its own debits (and any injected
        // depletion); a dropped member keeps what it held when it left; nothing moves between blocks.
        foreach (var m in r.Pool.Where(m => !double.IsNaN(m.Exit)))
        {
            double expected = m.Dropped == null ? m.AtBreach - m.Paid - m.Injected : m.AtDrop;
            if (!double.IsNaN(expected) && Math.Abs(m.Exit - expected) > Tol)
                return (F($"{m.Id} exit {m.Exit:F3} != {(m.Dropped == null ? $"breach {m.AtBreach:F3} - paid {m.Paid:F3} - injected {m.Injected:F3}" : $"held at drop {m.AtDrop:F3}")}"), null, detail);
        }
        if (plan.Unpaid >= 0 && r.Pool.FirstOrDefault(m => m.Index == plan.Unpaid) is { } spared && spared.Paid > 0)
            return (F($"generator #{plan.Unpaid} paid {spared.Paid:F3} SC although another held more charge"), null, detail);
        if (plan.Unpaid >= 0 && r.Pool.All(m => m.Index != plan.Unpaid))
            return ($"generator #{plan.Unpaid} not in the pool", null, detail);
        bool partial = plan.DepleteMember >= 0 || plan.LoseMember >= 0;
        if (!double.IsNaN(plan.DepleteAfter) && !partial && (r.Shortfall <= 0 || r.ExitCharge > Tol))
            return ("injected depletion did not end at zero with a shortfall", null, detail);
        if (!double.IsNaN(plan.DepleteAfter) && partial && (r.Shortfall > 0 || r.Pool.All(m => m.Injected == 0)))
            return ("partial depletion: the pool should continue on the other generators without a shortfall", null, detail);
        if (plan.Shifts is { } shifts)
        {
            // 6.5-9: every scripted change happened (or the transit ended first), the refusals are the expected ones, and the engagement
            // cost paid in total is that of the highest level accepted, however many times the level changed.
            int made = r.Ledger.Shifts + r.Ledger.Refused;
            if (made < shifts.Length)
                return (null, F($"transit ended before {shifts.Length - made} of the {shifts.Length} scripted level changes"), detail);
            if (r.Ledger.Refused != plan.ExpectRefused)
                return (F($"{r.Ledger.Refused} level changes refused, expected {plan.ExpectRefused}"), null, detail);
            if (plan.ExpectEngageLevel >= 0)
            {
                double want = SubspaceBudget.EngageCost(Settings, plan.ExpectEngageLevel, (r.MassMin + r.MassMax) / 2);
                double tol = SubspaceBudget.EngageCost(Settings, plan.ExpectEngageLevel, r.MassMax) - SubspaceBudget.EngageCost(Settings, plan.ExpectEngageLevel, r.MassMin) + 1e-6;
                if (Math.Abs(r.Ledger.EngagePaid - want) > tol)
                    return (F($"engagement cost paid {r.Ledger.EngagePaid:F3} SC is not Warp {plan.ExpectEngageLevel + 1}'s {want:F3} SC"), null, detail);
                if (Math.Abs(r.EngageDebit + r.ShiftDebit - r.Ledger.EngagePaid) > tol)
                    return (F($"engagement debits {r.EngageDebit:F3} + shifts {r.ShiftDebit:F3} SC differ from the credit {r.Ledger.EngagePaid:F3} SC"), null, detail);
            }
        }
        if (!double.IsNaN(plan.CruiseSeconds) && !(r.ExitCharge > 0))
            return ("auto-brake left no unused reserve", null, detail);
        if (!double.IsNaN(c.RepressAfterBreach) && !(r.ExitCharge > 0))
            return ("manual exit retained no charge", null, detail);
        if (!double.IsNaN(plan.GeneratorLostAfter) && !partial && r.Lost == null)
            return ("generator loss not detected", null, detail);
        if (!double.IsNaN(plan.GeneratorLostAfter) && partial && (r.Lost != null || r.Pool.All(m => m.Dropped == null)))
            return ("partial loss: one generator should drop and the pool continue", null, detail);
        if (!double.IsNaN(plan.SaveGuardAfter))
        {
            if (double.IsNaN(r.GuardSaw))
                return (null, "transit ended before the injected save", detail);
            if (Math.Abs(r.GuardSaw - r.GuardOriginal) > Tol)
                return (F($"a save would have held {r.GuardSaw:F3} SC, not the original {r.GuardOriginal:F3}"), null, detail);
            if (r.GuardRestored != true)
                return ("test charge not put back exactly after the save", null, detail);
        }
        // 6.5-9: the suspension is the native one (no node, no draw, no gain). The gain revert is only the backstop.
        if (r.FreezeFailed > 0)
            return ("native charging suspension failed (the gain revert held the charge)", null, detail);
        if (r.Pool.Concat(r.Others).Any(m => Frozen.Contains(m.Container)))
            return ("a generator is still suspended after the transit ended", null, detail);
        string? unverified = r.Suppressed > 0 || r.FrozenTicks > 0 || r.Frozen > 0 || plan.RealCharge ? null : "no charging to suspend in transit (generators full or unpowered)";
        return (null, unverified, detail);
    }

    /// <summary>A no-warp recharge case: native charging resumed on the pool. (failure, unverified, detail).</summary>
    public static (string? Failure, string? Unverified, string Detail) JudgeRecharge(double before, double after, double seconds)
    {
        double limit = SuiteRecharge;
        string detail = string.Create(CultureInfo.InvariantCulture,
            $"recharge before={before:F3} after={after:F3} seconds={seconds:F2} rate={(after - before) / seconds:F3}SC/s limit={limit:F3} working={SuiteWorking}");
        if (double.IsNaN(before) || double.IsNaN(after))
            return ("generators gone", null, detail);
        if (after < before - 1e-6)
            return ("charge fell while idle", null, detail);
        if ((after - before) / seconds > limit * 1.01)
            return ("charge rose faster than the generators charge", null, detail);
        return (null, after > before ? null : "no native charging (generators not working or unpowered)", detail);
    }
}
