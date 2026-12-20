#if HAVOK_PROBE
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using Keen.VRage.Core;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Physics;
using Keen.VRage.Physics.Data;
using SE2Core;

namespace SE2SubspaceDrive.Game;

/// <summary>
/// Phase 6B diagnostic builds only (<c>-p:HavokProbe=true</c>): reads the native Havok motion behind a shared-motion
/// group and judges I1-I3 (<see cref="AssemblyInvariants"/>). Strictly read-only, getters only:
/// <list type="bullet">
/// <item>Managed, by reflection and as by-value copies: each member's <c>SharedMotionData.GroupIndex</c>,
/// <c>BodyProxy.World</c> and <c>ClusterIndex</c>; the group record (<c>MotionType</c>, <c>MotionId</c>, <c>Bodies</c>,
/// <c>MassProperties</c>, <c>World</c>); the live cluster list of <c>HavokLargeWorldManager</c>; the counts of the
/// shared-motion work queues; the session's mass converter scale.</item>
/// <item>Native, through emitted methods: per member <c>world->isBodyAdded(body)</c> and
/// <c>HkWorld.GetBodyMotionId(world, body)</c>; then <c>world->getMotion(id)</c>, <c>IsValid</c>, centre of mass,
/// velocities, inverse mass and inertia, and the world's cluster offset.</item>
/// </list>
/// Lifetime chain, per member, before any native call: its <c>BodyProxy.World</c> is non-null and equals both the live
/// cluster world at its <c>ClusterIndex</c> and the group's world. Only then <c>isBodyAdded</c>, and only for an added
/// body <c>GetBodyMotionId</c>, which must equal the group motion (the identity <c>ValidateEntityWorld</c> asserts). The
/// motion is read only when every member passes, after a non-null and <c>IsValid</c> check. Nothing is cached across calls.
/// Thread: the server <c>Scene.Tick</c> postfix only, after the tick's physics update completed inside <c>Scene.Tick</c>.
/// A reading that cannot be taken is <c>unmeasured</c>, never a pass.
/// </summary>
internal static class HavokMotionProbe
{
    private delegate bool ReadMotion(IntPtr world, uint motionId, double[] o);
    private delegate bool ReadBodyMotion(IntPtr world, DEntity body, out uint motionId);

    /// <summary>One reading: event text and the I1-I3 verdicts (pass, fail, unmeasured; n/a for a lone grid).</summary>
    internal readonly record struct Reading(string Text, string I1, string I2, string I3);

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static bool _resolved;
    private static string? _error;
    private static ReadMotion? _read;
    private static ReadBodyMotion? _bodyMotion;
    private static PropertyInfo? _sharedMotion, _motionIdOfBody, _bodiesCount, _worldManager;
    private static FieldInfo? _groups, _list, _groupIndex, _proxyWorld, _gType, _gMotion, _gBodies, _gMass, _gWorld, _ptrValue;
    private static FieldInfo? _clusters, _clusterList, _clusterWorld, _clusterIndex, _massConverter;
    private static FieldInfo? _qCreate, _qMass, _qBodyType, _qType;
    private static MethodInfo? _tryGet, _massFromHavok;
    private static Type? _sharedMotionData, _bodyProxy, _clusterIndexType, _largeWorld;

    /// <summary>Resolves every member and JIT-compiles the native readers without calling them. Null when ready.</summary>
    internal static string? Resolve()
    {
        if (_resolved)
            return _error;
        _resolved = true;
        try
        {
            var asm = typeof(RigidBodyMassProperties).Assembly;
            Type T(string name) => asm.GetType(name, throwOnError: true)!;
            var session = T("Keen.VRage.Physics.Havok.HavokSessionComponent");
            var group = T("Keen.VRage.Physics.Havok.MotionSharing.MultiEntitySharedMotionGroupInfo");
            _sharedMotionData = T("Keen.VRage.Physics.Havok.MotionSharing.SharedMotionData");
            _bodyProxy = T("Keen.VRage.Physics.Havok.BodyProxy");
            _clusterIndexType = T("Keen.VRage.Physics.Havok.ClusterIndex");
            _largeWorld = T("Keen.VRage.Physics.Havok.WorldManager.HavokLargeWorldManager");
            var clusterInfo = T("Keen.VRage.Physics.Havok.WorldManager.HavokLargeWorldManager+ClusterInfo");
            var bodyMotion = T("Keen.VRage.Physics.Data.BodyMotion");
            var hkWorld = T("Keen.VRage.Physics.Havok.HkWorld");
            var world = T("Keen.VRage.Physics.Havok.Core.HknpWorld");
            var motion = T("Keen.VRage.Physics.Havok.Core.HknpMotion");
            var motionId = T("Keen.VRage.Physics.Havok.Core.HknpMotionId");
            var motionIdRaw = T("Keen.VRage.Physics.Havok.Core.HknpMotionId+__Internal");
            var bodyId = T("Keen.VRage.Physics.Havok.Core.HknpBodyId");
            var converter = T("Keen.VRage.Physics.Havok.Util.MassConverter");

            _sharedMotion = Need(session.GetProperty("SharedMotion", Any), "HavokSessionComponent.SharedMotion");
            _worldManager = Need(session.GetProperty("WorldManager", Any), "HavokSessionComponent.WorldManager");
            _massConverter = Need(session.GetField("MassConverter", Any), "HavokSessionComponent.MassConverter");
            _massFromHavok = Need(converter.GetMethod("MassFromHavok", Any, [typeof(float)]), "MassConverter.MassFromHavok");
            _groups = Need(_sharedMotion.PropertyType.GetField("_groups", Any), "_groups");
            _list = Need(_groups.FieldType.GetField("_list", Any), "FreeList._list");
            _qCreate = Need(_sharedMotion.PropertyType.GetField("_groupsThatNeedMotionCreation", Any), "_groupsThatNeedMotionCreation");
            _qMass = Need(_sharedMotion.PropertyType.GetField("_massRecalculations", Any), "_massRecalculations");
            _qBodyType = Need(_sharedMotion.PropertyType.GetField("_bodyMotionTypeChanges", Any), "_bodyMotionTypeChanges");
            _qType = Need(session.GetField("_motionTypeChanges", Any), "HavokSessionComponent._motionTypeChanges");
            foreach (var q in new[] { _qCreate, _qMass, _qBodyType, _qType })
                if (q.FieldType.GetProperty("Count", Any)?.PropertyType != typeof(int))
                    throw new MissingMemberException($"{q.Name}.Count");
            _clusters = Need(_largeWorld.GetField("_clusters", Any), "HavokLargeWorldManager._clusters");
            _clusterList = Need(_clusters.FieldType.GetField("_list", Any), "FreeList<ClusterInfo>._list");
            _clusterWorld = Need(clusterInfo.GetField("World", Any), "ClusterInfo.World");
            _clusterIndex = Need(_clusterIndexType.GetField("Index", Any), "ClusterIndex.Index");
            _groupIndex = Need(_sharedMotionData.GetField("GroupIndex", Any), "SharedMotionData.GroupIndex");
            _proxyWorld = Need(_bodyProxy.GetField("World", Any), "BodyProxy.World");
            _motionIdOfBody = Need(bodyMotion.GetProperty("MotionId", Any), "BodyMotion.MotionId");
            _gType = Need(group.GetField("MotionType", Any), "group.MotionType");
            _gMotion = Need(group.GetField("MotionId", Any), "group.MotionId");
            _gBodies = Need(group.GetField("Bodies", Any), "group.Bodies");
            _bodiesCount = Need(_gBodies.FieldType.GetProperty("Count", Any), "Set.Count");
            _gMass = Need(group.GetField("MassProperties", Any), "group.MassProperties");
            _gWorld = Need(group.GetField("World", Any), "group.World");
            _ptrValue = Need(_gWorld.FieldType.GetField("Value", Any), "Ptr.Value");
            _tryGet = Need(typeof(DEntityContext).GetMethods().FirstOrDefault(m => m.Name == "TryGet" && m.IsGenericMethodDefinition &&
                m.GetParameters() is [{ ParameterType.IsByRef: true }]), "DEntityContext.TryGet<T>");
            if (_proxyWorld.FieldType != world.MakePointerType() || _clusterWorld.FieldType != world.MakePointerType())
                throw new MissingMemberException("world pointer fields changed");

            _read = EmitMotionReader(world, motion, motionId);
            _bodyMotion = EmitBodyMotionReader(world, hkWorld, bodyId, motionId, motionIdRaw);
            // JIT now: a bad signature fails here, not mid-warp.
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(_read);
            System.Runtime.CompilerServices.RuntimeHelpers.PrepareDelegate(_bodyMotion);
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            Log.Write($"Havok motion probe unavailable: {_error}");
        }
        return _error;
    }

    // bool (HknpWorld* world, uint id, double[] o): getMotion, IsValid, then the getters into o.
    private static ReadMotion EmitMotionReader(Type world, Type motion, Type motionId)
    {
        var getMotion = Need(world.GetMethod("getMotion", Any, [motionId]), "HknpWorld.getMotion");
        var worldData = Need(world.GetProperty("WorldData", Any)?.GetMethod, "HknpWorld.WorldData");
        var offset = Need(worldData.ReturnType.GetElementType()?.GetField("ClusterOffset", Any), "HkWorldData.ClusterOffset");
        var ctor = Need(motionId.GetConstructor([typeof(uint)]), "HknpMotionId(uint)");
        var isValid = Need(motion.GetMethod("IsValid", Any, Type.EmptyTypes), "HknpMotion.IsValid");
        var com = Need(motion.GetMethod("GetCenterOfMassInWorld", Any, Type.EmptyTypes), "HknpMotion.GetCenterOfMassInWorld");
        var lin = Need(motion.GetMethod("GetLinearVelocity", Any, Type.EmptyTypes), "HknpMotion.GetLinearVelocity");
        var ang = Need(motion.GetMethod("GetAngularVelocity", Any, [typeof(Vector4).MakePointerType()]), "HknpMotion.GetAngularVelocity");
        var invMass = Need(motion.GetMethod("GetInverseMass", Any, Type.EmptyTypes), "HknpMotion.GetInverseMass");
        var invInertia = Need(motion.GetMethod("GetInverseInertiaLocal", Any, Type.EmptyTypes), "HknpMotion.GetInverseInertiaLocal");
        if (com.ReturnType != typeof(Vector3D).MakePointerType() || lin.ReturnType != typeof(Vector4) || invInertia.ReturnType != typeof(Vector4) ||
            invMass.ReturnType != typeof(float) || offset.FieldType != typeof(Vector4D))
            throw new MissingMemberException("native reader signatures changed");

        var dm = new DynamicMethod("SubspaceHavokMotionRead", typeof(bool), [typeof(IntPtr), typeof(uint), typeof(double[])],
            typeof(HavokMotionProbe).Module, skipVisibility: true);
        var il = dm.GetILGenerator();
        var m = il.DeclareLocal(typeof(IntPtr));
        var v4 = il.DeclareLocal(typeof(Vector4));
        var v3d = il.DeclareLocal(typeof(Vector3D));
        var v4d = il.DeclareLocal(typeof(Vector4D));
        var fail = il.DefineLabel();
        void Put(int index, LocalBuilder local, Type type, string field, bool single)
        {
            il.Emit(OpCodes.Ldarg_2);
            il.Emit(OpCodes.Ldc_I4, index);
            il.Emit(OpCodes.Ldloc, local);
            il.Emit(OpCodes.Ldfld, type.GetField(field)!);
            if (single)
                il.Emit(OpCodes.Conv_R8);
            il.Emit(OpCodes.Stelem_R8);
        }
        void Put3(int at, LocalBuilder local, Type type, bool single)
        {
            Put(at, local, type, "X", single);
            Put(at + 1, local, type, "Y", single);
            Put(at + 2, local, type, "Z", single);
        }
        il.Emit(OpCodes.Ldarg_0);                          // HknpWorld* as this
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Newobj, ctor);
        il.Emit(OpCodes.Call, getMotion);
        il.Emit(OpCodes.Stloc, m);
        il.Emit(OpCodes.Ldloc, m);
        il.Emit(OpCodes.Brfalse, fail);
        il.Emit(OpCodes.Ldloc, m);
        il.Emit(OpCodes.Call, isValid);
        il.Emit(OpCodes.Brfalse, fail);
        il.Emit(OpCodes.Ldloc, m);                         // o[0..2] centre of mass, Havok (cluster) space
        il.Emit(OpCodes.Call, com);
        il.Emit(OpCodes.Ldobj, typeof(Vector3D));
        il.Emit(OpCodes.Stloc, v3d);
        Put3(0, v3d, typeof(Vector3D), single: false);
        il.Emit(OpCodes.Ldarg_0);                          // o[3..5] cluster offset
        il.Emit(OpCodes.Call, worldData);
        il.Emit(OpCodes.Ldfld, offset);
        il.Emit(OpCodes.Stloc, v4d);
        Put3(3, v4d, typeof(Vector4D), single: false);
        il.Emit(OpCodes.Ldloc, m);                         // o[6..8] linear velocity
        il.Emit(OpCodes.Call, lin);
        il.Emit(OpCodes.Stloc, v4);
        Put3(6, v4, typeof(Vector4), single: true);
        il.Emit(OpCodes.Ldloc, m);                         // o[9..11] angular velocity, world
        il.Emit(OpCodes.Ldloca, v4);
        il.Emit(OpCodes.Conv_U);
        il.Emit(OpCodes.Call, ang);
        Put3(9, v4, typeof(Vector4), single: true);
        il.Emit(OpCodes.Ldarg_2);                          // o[12] inverse mass (Havok units)
        il.Emit(OpCodes.Ldc_I4, 12);
        il.Emit(OpCodes.Ldloc, m);
        il.Emit(OpCodes.Call, invMass);
        il.Emit(OpCodes.Conv_R8);
        il.Emit(OpCodes.Stelem_R8);
        il.Emit(OpCodes.Ldloc, m);                         // o[13..15] local inverse inertia (Havok units)
        il.Emit(OpCodes.Call, invInertia);
        il.Emit(OpCodes.Stloc, v4);
        Put3(13, v4, typeof(Vector4), single: true);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        il.MarkLabel(fail);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<ReadMotion>();
    }

    // bool (HknpWorld* world, DEntity body, out uint motion): world->isBodyAdded(body), then HkWorld.GetBodyMotionId(world, body).
    private static ReadBodyMotion EmitBodyMotionReader(Type world, Type hkWorld, Type bodyId, Type motionId, Type motionIdRaw)
    {
        const BindingFlags S = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var toBody = Need(bodyId.GetMethods(S).FirstOrDefault(m => m.Name == "op_Implicit" && m.ReturnType == bodyId &&
            m.GetParameters() is [{ ParameterType: var p }] && p == typeof(DEntity)), "HknpBodyId(DEntity)");
        var added = Need(world.GetMethod("isBodyAdded", Any, [bodyId]), "HknpWorld.isBodyAdded");
        var getId = Need(hkWorld.GetMethod("GetBodyMotionId", S, [world.MakePointerType(), bodyId]), "HkWorld.GetBodyMotionId");
        var toRaw = Need(motionId.GetMethods(S).FirstOrDefault(m => m.Name == "op_Implicit" && m.ReturnType == motionIdRaw &&
            m.GetParameters() is [{ ParameterType: var p }] && p == motionId), "HknpMotionId.__Internal(HknpMotionId)");
        var value = Need(motionIdRaw.GetField("m_value", Any), "HknpMotionId.__Internal.m_value");
        if (added.ReturnType != typeof(bool) || getId.ReturnType != motionId || value.FieldType != typeof(uint))
            throw new MissingMemberException("body motion reader signatures changed");

        var dm = new DynamicMethod("SubspaceHavokBodyMotion", typeof(bool), [typeof(IntPtr), typeof(DEntity), typeof(uint).MakeByRefType()],
            typeof(HavokMotionProbe).Module, skipVisibility: true);
        var il = dm.GetILGenerator();
        var raw = il.DeclareLocal(motionIdRaw);
        var fail = il.DefineLabel();
        il.Emit(OpCodes.Ldarg_0);                          // HknpWorld* as this
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, toBody);
        il.Emit(OpCodes.Call, added);
        il.Emit(OpCodes.Brfalse, fail);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Call, toBody);
        il.Emit(OpCodes.Call, getId);
        il.Emit(OpCodes.Call, toRaw);
        il.Emit(OpCodes.Stloc, raw);
        il.Emit(OpCodes.Ldloca, raw);
        il.Emit(OpCodes.Ldfld, value);
        il.Emit(OpCodes.Stind_I4);
        il.Emit(OpCodes.Ldc_I4_1);
        il.Emit(OpCodes.Ret);
        il.MarkLabel(fail);
        il.Emit(OpCodes.Ldarg_2);
        il.Emit(OpCodes.Ldc_I4_M1);
        il.Emit(OpCodes.Stind_I4);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Ret);
        return dm.CreateDelegate<ReadBodyMotion>();
    }

    private static TMember Need<TMember>(TMember? member, string what) where TMember : class =>
        member ?? throw new MissingMemberException(what);

    private static object? Internal(DEntityContext data, Type type)
    {
        object?[] args = [null];
        return _tryGet!.MakeGenericMethod(type).Invoke(data, args) is true ? args[0] : null;
    }

    private static unsafe IntPtr Ptr(object? boxed) => boxed == null ? IntPtr.Zero : (IntPtr)Pointer.Unbox(boxed);

    private static Reading Unmeasured(string text) => new(text, "unmeasured", "unmeasured", "unmeasured");

    /// <summary>
    /// One reading of the assembly's shared motion. <paramref name="dcsCom"/> and <paramref name="dcsVelocity"/> are the
    /// mass-weighted member centre of mass and velocity from DCS, <paramref name="memberMass"/> their summed mass (kg).
    /// </summary>
    public static Reading Read(IPhysics physics, Entity[] grids, Func<Entity, bool> inScene, Vector3D dcsCom, Vector3D dcsVelocity,
        Vector3 anchorAngular, double memberMass)
    {
        if (Resolve() is { } unavailable)
            return Unmeasured($"probe=unavailable {unavailable}");
        try
        {
            return ReadVerified(physics, grids, inScene, dcsCom, dcsVelocity, anchorAngular, memberMass);
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";   // never retried this launch
            Log.Write($"Havok motion probe disabled after an error: {_error}");
            return Unmeasured($"probe=error {_error}");
        }
    }

    private static Reading ReadVerified(IPhysics physics, Entity[] grids, Func<Entity, bool> inScene, Vector3D dcsCom, Vector3D dcsVelocity,
        Vector3 anchorAngular, double memberMass)
    {
        if (!_sharedMotion!.DeclaringType!.IsInstanceOfType(physics))
            return Unmeasured("probe=skip reason=physics is not the Havok session");
        var anchor = grids[0];
        if (!inScene(anchor) || Internal(anchor.Data, _sharedMotionData!) is not { } smd)
            return grids.Length > 1
                ? new("probe=fail reason=anchor has no shared motion", "fail", "unmeasured", "unmeasured")
                : new("probe=n/a reason=lone grid", "n/a", "n/a", "n/a");
        int index = (int)_groupIndex!.GetValue(smd)!;
        if (_sharedMotion.GetValue(physics) is not { } component || _groups!.GetValue(component) is not { } groups ||
            _list!.GetValue(groups) is not Array list || index < 0 || index >= list.Length)
            return new($"probe=fail reason=group {index} not addressable", "fail", "unmeasured", "unmeasured");
        if (_worldManager!.GetValue(physics) is not { } manager || !_largeWorld!.IsInstanceOfType(manager) ||
            _clusterList!.GetValue(_clusters!.GetValue(manager)) is not Array clusters)
            return Unmeasured("probe=skip reason=cluster list not readable");
        object group = list.GetValue(index)!;                 // by-value copy of the record
        string type = _gType!.GetValue(group)!.ToString()!;
        uint groupMotion = (uint)_motionIdOfBody!.GetValue(_gMotion!.GetValue(group))!;
        int bodies = (int)_bodiesCount!.GetValue(_gBodies!.GetValue(group))!;
        var mass = (RigidBodyMassProperties)_gMass!.GetValue(group)!;
        IntPtr world = Ptr(_ptrValue!.GetValue(_gWorld!.GetValue(group)));

        // I1: identity and lifetime chain for every member; native calls only past the managed checks.
        var i1 = new List<string>();
        var where = new List<string>();     // member:cluster, migration evidence
        if (type != "Dynamic")
            i1.Add($"motion type {type}");
        if (bodies != grids.Length)
            i1.Add($"group has {bodies} bodies, assembly {grids.Length}");
        if (world == IntPtr.Zero)
            i1.Add("group world null");
        foreach (var grid in grids)
        {
            string id = grid.DEntity.ToString();
            if (!inScene(grid))
            {
                i1.Add($"{id} gone");
                continue;
            }
            var data = grid.Data;
            if (Internal(data, _sharedMotionData!) is not { } member || (int)_groupIndex!.GetValue(member)! != index)
            {
                i1.Add($"{id} not in group {index}");
                continue;
            }
            IntPtr proxyWorld = Internal(data, _bodyProxy!) is { } proxy ? Ptr(_proxyWorld!.GetValue(proxy)) : IntPtr.Zero;
            int cluster = Internal(data, _clusterIndexType!) is { } ci ? (int)_clusterIndex!.GetValue(ci)! : -1;
            where.Add($"{id}:{cluster}");
            IntPtr clusterWorld = cluster >= 0 && cluster < clusters.Length ? Ptr(_clusterWorld!.GetValue(clusters.GetValue(cluster))) : IntPtr.Zero;
            if (proxyWorld == IntPtr.Zero || proxyWorld != clusterWorld || proxyWorld != world)
            {
                i1.Add($"{id} world proxy=0x{proxyWorld:X} cluster{cluster}=0x{clusterWorld:X} group=0x{world:X}");
                continue;
            }
            if (!_bodyMotion!(proxyWorld, grid.DEntity, out uint motion))
                i1.Add($"{id} not added to its world");
            else if (motion != groupMotion)
                i1.Add($"{id} body motion {motion} != group motion {groupMotion}");
        }
        string head = string.Create(CultureInfo.InvariantCulture,
            $"group={index} type={type} bodies={bodies} world=0x{world:X} motion={groupMotion} groupMass={(mass.InvMass > 0 ? 1 / mass.InvMass : 0):F0} memberMass={memberMass:F0} clusters=[{string.Join(",", where)}]");
        if (i1.Count > 0)
            return new($"{head} reason=[{string.Join("; ", i1)}]", "fail", "unmeasured", "unmeasured");

        var o = new double[16];
        if (!_read!(world, groupMotion, o))
            return new($"{head} reason=group motion invalid", "fail", "unmeasured", "unmeasured");
        double scale = _massFromHavok!.Invoke(_massConverter!.GetValue(physics), [1f]) is float f ? f : double.NaN;
        var comWorld = new Vector3D(o[0] + o[3], o[1] + o[4], o[2] + o[5]);
        var d = comWorld - dcsCom;
        var vH = new Vector3D(o[6], o[7], o[8]);
        string? i2 = AssemblyInvariants.Com(d.Length());
        string? i3 = AssemblyInvariants.Mass(o[12], mass.InvMass, [o[13], o[14], o[15]],
            [mass.InvInertiaTensor.X, mass.InvInertiaTensor.Y, mass.InvInertiaTensor.Z], scale, memberMass);
        string V(string? why) => why == null ? "pass" : why.EndsWith("not measurable") ? "unmeasured" : "fail";
        var text = new StringBuilder(head);
        text.Append(CultureInfo.InvariantCulture,
            $" offset=({o[3]:F1},{o[4]:F1},{o[5]:F1}) comDelta=({d.X:F4},{d.Y:F4},{d.Z:F4}) |comDelta|={d.Length():F4} " +
            $"vH=({o[6]:G4},{o[7]:G4},{o[8]:G4}) vDcs=({dcsVelocity.X:G4},{dcsVelocity.Y:G4},{dcsVelocity.Z:G4}) |vH-vDcs|={(vH - dcsVelocity).Length():G4} " +
            $"wH=({o[9]:G4},{o[10]:G4},{o[11]:G4}) wDcs=({anchorAngular.X:G4},{anchorAngular.Y:G4},{anchorAngular.Z:G4}) " +
            $"massScale={scale:G6} invMassH={o[12]:G6} invMassGroup={mass.InvMass:G6} invInertiaH=({o[13]:G6},{o[14]:G6},{o[15]:G6}) " +
            $"invInertiaGroup=({mass.InvInertiaTensor.X:G6},{mass.InvInertiaTensor.Y:G6},{mass.InvInertiaTensor.Z:G6})");
        if (i2 != null || i3 != null)
            text.Append($" reason=[{string.Join("; ", new[] { i2, i3 }.Where(s => s != null))}]");
        return new(text.ToString(), "pass", V(i2), V(i3));
    }

    /// <summary>Counts of the shared-motion work queues, as left after this tick's physics update (processed next tick).</summary>
    public static string Queues(IPhysics physics)
    {
        if (Resolve() != null || !_sharedMotion!.DeclaringType!.IsInstanceOfType(physics))
            return "queues=unavailable";
        try
        {
            if (_sharedMotion.GetValue(physics) is not { } shared)
                return "queues=unavailable";
            int C(FieldInfo f, object owner) => (int)f.FieldType.GetProperty("Count", Any)!.GetValue(f.GetValue(owner))!;
            return $"motionCreation={C(_qCreate!, shared)} massRecalc={C(_qMass!, shared)} bodyMotionTypeChanges={C(_qBodyType!, shared)} motionTypeChanges={C(_qType!, physics)}";
        }
        catch (Exception ex)
        {
            _error = $"{ex.GetType().Name}: {ex.Message}";
            Log.Write($"Havok motion probe disabled after an error: {_error}");
            return $"queues=error {_error}";
        }
    }
}
#endif
