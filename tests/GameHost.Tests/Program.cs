// Offline Phase 2 filter-scope test against the retail game assemblies.
//   dotnet run --project tests\GameHost.Tests -- <Game2Dir> <plugin bin folder>
// Exit code 0 only if every check passes.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

string game = args.Length > 0 ? args[0] : throw new ArgumentException("Game2Dir required");
string plugin = args.Length > 1 ? args[1] : throw new ArgumentException("plugin folder required");
AssemblyLoadContext.Default.Resolving += (c, n) =>
{
    foreach (var d in new[] { plugin, game })
    {
        var p = Path.Combine(d, n.Name + ".dll");
        if (File.Exists(p))
            return c.LoadFromAssemblyPath(p);
    }
    return null;
};
// Optional third argument: only the generator sound test, writing its renders to that folder.
return Host.Run(game, plugin, args.Length > 2 ? args[2] : null);

static class Host
{
    const BindingFlags B = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static int _failed, _checks;

    static void Check(string what, bool ok)
    {
        _checks++;
        if (!ok) _failed++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
    }

    public static int Run(string game, string pluginDir, string audioDump)
    {
        var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(pluginDir, "SE2SubspaceDrive.dll"));
        foreach (var dll in "VRage.Library;VRage.DCS;VRage.Core;VRage.Core.Game;VRage.Game;VRage.Game.Client;VRage.Physics;VRage.Render;VRage.Audio;VRage.Multiplayer;VRage.Input;VRage.Voxels;VRage.UI;VRage.UI.Shared;Game2.Simulation;Game2.Game;Game2.Client;Avalonia.Base;Avalonia.Controls".Split(';'))
            AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(game, dll + ".dll"));

        if (audioDump != null)
        {
            GeneratorAudioRig.Run(asm, game, Path.Combine(pluginDir, "audio"), audioDump, Check);
            return Done();
        }

        // Phase 6B diagnostic builds only: every reflected member resolves and the native reader JIT-compiles (never called here).
        if (asm.GetType("SE2SubspaceDrive.Game.HavokMotionProbe") is { } probe)
        {
            var error = (string)probe.GetMethod("Resolve", B).Invoke(null, null);
            Check($"Havok motion probe resolves and JIT-compiles{(error == null ? "" : ": " + error)}", error == null);
        }

        // Phase 6B fix: the shared-motion relocation slot's job groups, native job bindings and scheduler field resolve.
        var slot = (string)asm.GetType("SE2SubspaceDrive.Game.SubspaceTransit").GetMethod("SlotBindings", B).Invoke(null, null);
        Check($"shared-motion slot job groups and job bindings resolve{(slot == null ? "" : ": " + slot)}", slot == null);

        // Heading-lock fix: the autotest mouse injector's private input members and the reticle job resolve.
        var mouse = (string)asm.GetType("SE2SubspaceDrive.Game.AutotestMouse").GetMethod("Bindings", B).Invoke(null, null);
        Check($"autotest mouse input path and reticle job resolve{(mouse == null ? "" : ": " + mouse)}", mouse == null);

        // Phase 6D-0: the read-only passenger probe's character job groups, hook targets and scene fields resolve.
        var pax = (string)asm.GetType("SE2SubspaceDrive.Game.PassengerProbe").GetMethod("Bindings", B).Invoke(null, null);
        Check($"passenger probe job groups and hook targets resolve{(pax == null ? "" : ": " + pax)}", pax == null);

        // Phase 6D-1: the free pilot's private unseat data, the native seat requests and the autosave state resolve.
        var free = (string)asm.GetType("SE2SubspaceDrive.Game.FreePilot").GetMethod("Bindings", B).Invoke(null, null);
        Check($"free-pilot unseat data and seat requests resolve{(free == null ? "" : ": " + free)}", free == null);
        var seat = (string)asm.GetType("SE2SubspaceDrive.Game.AutotestSeat").GetMethod("Bindings", B).Invoke(null, null);
        Check($"autotest seat autosave state resolves{(seat == null ? "" : ": " + seat)}", seat == null);
        // 6D-2/3: the autotest character input injector's private input members resolve.
        var move = (string)asm.GetType("SE2SubspaceDrive.Game.AutotestCharacter").GetMethod("Bindings", B).Invoke(null, null);
        Check($"autotest character input path resolves{(move == null ? "" : ": " + move)}", move == null);

        var feature = asm.GetType("SE2Core.Feature");
        var harmony = Activator.CreateInstance(AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(pluginDir, "0Harmony.dll")).GetType("HarmonyLib.Harmony"), "gamehost.tests");
        feature.GetMethod("InstallAll", B).Invoke(null, [harmony]);
        object transitFeature = null;
        bool paxFeature = false;
        foreach (var f in (System.Collections.IEnumerable)feature.GetProperty("All", B).GetValue(null))
        {
            string name = (string)feature.GetProperty("Name").GetValue(f);
            bool on = (bool)feature.GetProperty("On").GetValue(f);
            int hooks = ((System.Collections.ICollection)feature.GetField("_applied", B).GetValue(f)).Count;
            Console.WriteLine($"feature {name}: On={on} hooks={hooks} {feature.GetProperty("OffReason").GetValue(f)}");
            if (name == "Subspace transit (Phase 2)") { transitFeature = f; Check("transit feature ON with 1 hook", on && hooks == 1); }
            if (name == "Warp heading lock") Check("heading lock ON with 4 hooks (gyro, target, thrust, client reticle)", on && hooks == 4);
            if (name == "Passenger observer (Phase 6D-0)") { paxFeature = true; Check("passenger observer ON with 5 read-only postfixes", on && hooks == 5); }
        }
        Check("transit feature declared", transitFeature != null);
        Check("passenger observer declared", paxFeature);
        if (transitFeature == null || !(bool)feature.GetProperty("On").GetValue(transitFeature))
            return Done();

        Filter(asm.GetType("SE2SubspaceDrive.Game.SubspaceTransit"));
        FieldRelease(asm.GetType("SE2SubspaceDrive.Game.WarpBubble"));
        // the engine's cloners need its type metadata, which only a started game loads
        Assembly Game(string n) => AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(n));
        Keen.VRage.Library.Utils.Singleton<Keen.VRage.Library.Reflection.MetadataManager>.Instance.PushContext(Game("VRage.Library"), Game("VRage.DCS"), Game("Game2.Simulation"));
        foreach (var name in new[] { "SubspaceFieldGeneratorCompact", "SubspaceFieldGenerator", "SubspaceFieldGeneratorCapital" })
            foreach (var side in new[] { "Server", "Client" })
                Migration(Path.Combine(pluginDir, "..", "..", "mod", "SubspaceDrive", "Assets", "Generator", $"{name}_{side}Composition.partialdef"), $"{name} {side}");
        GeneratorAudioRig.Run(asm, game, Path.Combine(pluginDir, "audio"), null, Check);
        return Done();
    }

    // A block saved before the explosion part existed, taken through the game's own save migration with the shipped component keys: only the new
    // part is added, and the stored charge is the saved object itself, unchanged.
    static void Migration(string composition, string what)
    {
        const string ServerPart = "0c3f0524-f8c4-42ee-b468-e721f179d7ab", ClientPart = "b8d72b8c-a76a-4beb-8208-0ace5192750f";
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(composition));
            var keys = json.RootElement.GetProperty("$Value").GetProperty("Manipulator").GetProperty("Components").GetProperty("Keys").EnumerateArray().Select(k => k.GetGuid()).ToArray();
            var old = keys.Where(k => k != new Guid(ServerPart) && k != new Guid(ClientPart)).ToArray();
            var sim = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Game2.Simulation"));
            object Part(string type) => Activator.CreateInstance(sim.GetType("Keen.Game2.Simulation." + type, true));
            object Container(string level)
            {
                var ob = Part("WorldObjects.CubeBlocks.ResourceDistribution.Resources.ResourceContainerObjectBuilder");
                var f = ob.GetType().GetField("CurrentChargeLevel", B);
                f.SetValue(ob, f.FieldType.GetMethods(B).First(m => m.Name is "op_Implicit" or "op_Explicit" && m.ReturnType == f.FieldType && m.GetParameters()[0].ParameterType == typeof(double))
                    .Invoke(null, [double.Parse(level, System.Globalization.CultureInfo.InvariantCulture)]));
                return ob;
            }
            var charged = Container("0.5");
            var level = charged.GetType().GetField("CurrentChargeLevel", B);
            object before = level.GetValue(charged);

            var definition = (Keen.VRage.DCS.Definitions.EntityCompositeDefinition)RuntimeHelpers.GetUninitializedObject(typeof(Keen.VRage.DCS.Definitions.EntityCompositeDefinition));
            var id = Guid.NewGuid();
            void Set(string name, object value)
            {
                for (var t = definition.GetType(); t != null; t = t.BaseType)
                    if (t.GetProperty(name, B | BindingFlags.DeclaredOnly) is { } p) { p.GetSetMethod(true).Invoke(definition, [value]); return; }
            }
            Set("Guid", id);
            Set("Ids", System.Collections.Immutable.ImmutableArray.Create(keys));
            bool server = keys.Contains(new Guid(ServerPart));
            int container = server ? keys.Length - 2 : -1;
            var now = new Keen.VRage.DCS.ObjectBuilders.EntityObjectBuilder { Definition = definition, ObjectBuilders = new() };
            for (int i = 0; i < keys.Length; i++)
                now.ObjectBuilders.Insert(keys[i], i, i == container ? Container("0") : keys[i] == new Guid(ServerPart) ? Part("GameSystems.Explosions.BlockDestructionExplosionComponentObjectBuilder") : null);
            var saved = new Keen.VRage.DCS.ObjectBuilders.EntityObjectBuilderObjectBuilder { Definition = definition, ObjectBuilders = new() };
            for (int i = 0; i < old.Length; i++)
                saved.ObjectBuilders.Insert(old[i], i, i == container ? charged : null);

            var context = new Keen.VRage.DCS.Serialization.EOBUpdateContext();
            context.Index(saved);
            // the save records the component list of its own time
            var snapshots = (System.Collections.IDictionary)(typeof(Keen.VRage.DCS.Serialization.EOBUpdateContext).GetProperty("Snapshots", B)?.GetValue(context)
                ?? typeof(Keen.VRage.DCS.Serialization.EOBUpdateContext).GetField("Snapshots", B).GetValue(context));
            ((Keen.VRage.DCS.Serialization.EOBSnapshot)snapshots[id]).Components = System.Collections.Immutable.ImmutableArray.Create(old);
            context.PrepareMigrations(_ => now);
            context.Migrate(saved);

            Check($"save migration {what}: the block gains exactly the new part ({old.Length} to {keys.Length})", saved.ObjectBuilders.Count == keys.Length && saved.ObjectBuilders.Keys.SequenceEqual(keys));
            if (server)
                Check($"save migration {what}: stored charge unchanged ({before})", ReferenceEquals(saved.ObjectBuilders[container], charged) && Equals(level.GetValue(charged), before) && $"{before}".StartsWith("0"));
        }
        catch (Exception e) { Check($"save migration {what}: {(e.InnerException ?? e)}", false); }
    }

    // Quitting in warp crashed the render thread: the field outlived the ship it hangs on. The game's own grid teardown must release it first.
    static void FieldRelease(Type bubble)
    {
        var render = Type.GetType("Keen.Game2.Client.WorldObjects.CubeGrids.GridRenderComponent, Game2.Client", true);
        var teardown = render.GetMethod("OnBeforeRemovedFromScene", B);
        var entity = typeof(Keen.VRage.DCS.Components.Entity);
        object ship = RuntimeHelpers.GetUninitializedObject(entity), other = RuntimeHelpers.GetUninitializedObject(entity);
        var shells = bubble.GetField("_shells", B);
        bool Active() => (bool)bubble.GetProperty("Active", B).GetValue(null);
        void Leaves(object grid)
        {
            var component = RuntimeHelpers.GetUninitializedObject(render);
            typeof(Keen.VRage.DCS.Components.Component).GetProperty("Entity", B).SetValue(component, grid);
            teardown.Invoke(component, null);
        }
        bubble.GetField("_grid", B).SetValue(null, ship);
        shells.SetValue(null, Array.CreateInstance(shells.FieldType.GetElementType(), 5));     // invalid ids: nothing is sent to a renderer
        Leaves(other);
        Check("warp field: another grid leaving the scene does not touch it", Active());
        Leaves(ship);
        Check("warp field: released while its own grid leaves the scene", !Active() && bubble.GetField("_grid", B).GetValue(null) == null);
        Leaves(ship);
        Check("warp field: a second teardown is harmless and the field stays available", !Active() && (bool)bubble.GetProperty("Available", B).GetValue(null));
    }

    static int Done()
    {
        Console.WriteLine(_failed == 0 ? $"GAMEHOST PASS ({_checks} checks)" : $"GAMEHOST FAILED ({_failed} of {_checks})");
        return _failed == 0 ? 0 : 1;
    }

    // Drives the patched SectoredTrigger.UpdateEntity on an uninitialised trigger. A frozen call returns
    // Updated without running the game body; a passthrough runs the body (which may throw on the blank trigger).
    static void Filter(Type transit)
    {
        var core = typeof(Keen.VRage.Core.Game.GameSystems.SectorArgs).Assembly;
        var sectored = core.GetType("Keen.VRage.Core.Game.GameSystems.SpatialTrigger.SectoredTrigger");
        var shaped = core.GetType("Keen.VRage.Core.Game.GameSystems.SpatialTrigger.ShapedSectoredTrigger`1")
            .MakeGenericType(core.GetType("Keen.VRage.Core.Game.GameSystems.SpatialTrigger.BoxTriggerShape"));
        var entityTrigger = core.GetType("Keen.VRage.Core.Game.GameSystems.SpatialTrigger.EntityTrigger");
        var systemType = typeof(Keen.VRage.Core.Game.GameSystems.SpatialTrigger.SpatialTriggerSystemSessionComponent);
        var update = sectored.GetMethod("UpdateEntity", B);
        var setRegistry = transit.GetMethod("SetRegistryForTest", B);
        long Counter(string n) => (long)transit.GetField(n, B).GetValue(null);

        object sysA = RuntimeHelpers.GetUninitializedObject(systemType), sysB = RuntimeHelpers.GetUninitializedObject(systemType);
        var member = (Keen.VRage.DCS.Accessors.DEntity)Activator.CreateInstance(typeof(Keen.VRage.DCS.Accessors.DEntity), B, null, [370, 2u], null);
        var other = (Keen.VRage.DCS.Accessors.DEntity)Activator.CreateInstance(typeof(Keen.VRage.DCS.Accessors.DEntity), B, null, [371, 1u], null);

        object Trigger(object system, Delegate onFirst)
        {
            var t = RuntimeHelpers.GetUninitializedObject(shaped);
            entityTrigger.GetField("_triggerSystem", B).SetValue(t, system);
            object args = new Keen.VRage.Core.Game.GameSystems.SectorArgs { SectorSize = 4096, OnFirstEntityEntered = (Action<Keen.VRage.DCS.Accessors.DEntity, Keen.VRage.Library.Mathematics.Vector3I>)onFirst };
            sectored.GetField("_args", B).SetValue(t, args);
            return t;
        }

        // The real CreateTriggers callbacks, bound to real SectorsInfo instances (encounter layer = base, entity/volume = RefCounting).
        var proc = core.GetType("Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.ProceduralGeneratorSessionComponent+SectorsInfo");
        var refCounting = core.GetType("Keen.VRage.Core.Game.GameSystems.ProceduralGeneration.ProceduralGeneratorSessionComponent+RefCountingSectorsInfo");
        var procedural = new List<(string, Delegate)>();
        foreach (var type in new[] { proc, refCounting })
        {
            var ctor = type.GetConstructors(B)[0];
            object info = ctor.Invoke([4096000000000.0, 4096.0, 512.0, 256.0, Activator.CreateInstance(ctor.GetParameters()[4].ParameterType)]);
            foreach (var m in proc.GetMethods(B).Where(m => m.Name.StartsWith("<CreateTriggers>b__") && m.GetParameters().Length == 2).OrderBy(m => m.Name))
                procedural.Add(($"{type.Name}.{m.Name}", Delegate.CreateDelegate(typeof(Action<Keen.VRage.DCS.Accessors.DEntity, Keen.VRage.Library.Mathematics.Vector3I>), info, m)));
        }
        Check("found the 3 CreateTriggers callbacks on both SectorsInfo layers", procedural.Count == 6);
        Action<Keen.VRage.DCS.Accessors.DEntity, Keen.VRage.Library.Mathematics.Vector3I> foreign = new Foreign().OnEnter;

        (bool frozen, bool threw, string result) Call(object trigger, Keen.VRage.DCS.Accessors.DEntity e)
        {
            long before = Counter("Suppressed");
            object[] a = [e, default(Keen.VRage.DCS.Accessors.DEntityArchetype), default(Keen.VRage.Library.Mathematics.OrientedBoundingBoxD)];
            try
            {
                var r = update.Invoke(trigger, a);
                return (Counter("Suppressed") == before + 1, false, r?.ToString());
            }
            catch (TargetInvocationException) { return (Counter("Suppressed") == before + 1, true, null); }
        }

        Keen.VRage.DCS.Accessors.DEntity[] members = [member];
        setRegistry.Invoke(null, [null, members, true]);
        var c = Call(Trigger(sysA, procedural[0].Item2), member);
        Check("empty registry: native runs", !c.frozen);

        setRegistry.Invoke(null, [sysA, members, true]);
        foreach (var (name, d) in procedural)
        {
            c = Call(Trigger(sysA, d), member);
            Check($"registered member, server procedural trigger ({name}): frozen, result Updated, no native run", c.frozen && !c.threw && c.result == "Updated");
        }
        c = Call(Trigger(sysA, procedural[0].Item2), other);
        Check("non-member entity: native runs", !c.frozen);
        c = Call(Trigger(sysB, procedural[0].Item2), member);
        Check("member on another trigger system (client scene): native runs", !c.frozen);
        c = Call(Trigger(sysA, foreign), member);
        Check("member on a non-procedural sectored trigger: native runs", !c.frozen);
        c = Call(Trigger(sysA, null), member);
        Check("member on a trigger with no enter callback: native runs", !c.frozen);

        long refreshes = Counter("Refreshes");
        setRegistry.Invoke(null, [sysA, members, false]);
        c = Call(Trigger(sysA, procedural[0].Item2), member);
        Check("releasing registry: native runs and the refresh is counted", !c.frozen && Counter("Refreshes") == refreshes + 1);

        setRegistry.Invoke(null, [null, members, true]);
        c = Call(Trigger(sysA, procedural[0].Item2), member);
        Check("registry cleared: native runs", !c.frozen);
        Check("no filter faults", Counter("Faults") == 0);

        // Phase 6A census observer: with no registry the filter only counts, never freezes.
        var census = transit.Assembly.GetType("SE2SubspaceDrive.Game.AssemblyCensus");
        var watch = census.GetMethod("WatchForTest", B);
        int Updates(Keen.VRage.DCS.Accessors.DEntity e) => (int)census.GetMethod("UpdatesForTest", B).Invoke(null, [e]);
        watch.Invoke(null, [sysA, members]);
        c = Call(Trigger(sysA, procedural[0].Item2), member);
        Check("census: watched member on a server procedural trigger is counted, native still runs", !c.frozen && Updates(member) == 1);
        Call(Trigger(sysA, procedural[1].Item2), other);
        Check("census: unwatched entity is not counted", Updates(other) == 0);
        Call(Trigger(sysB, procedural[0].Item2), member);
        Call(Trigger(sysA, foreign), member);
        Call(Trigger(sysA, null), member);
        Check("census: other trigger system, non-procedural and callback-less triggers are not counted", Updates(member) == 1);
        watch.Invoke(null, [null, Array.Empty<Keen.VRage.DCS.Accessors.DEntity>()]);
        Call(Trigger(sysA, procedural[0].Item2), member);
        Check("census: cleared watch counts nothing", Updates(member) == 0);
        Check("census: no filter faults", Counter("Faults") == 0);
    }

    sealed class Foreign
    {
        public void OnEnter(Keen.VRage.DCS.Accessors.DEntity e, Keen.VRage.Library.Mathematics.Vector3I id) { }
    }
}
