using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace WhiteGiver.RimIOTCompatFix;

[StaticConstructorOnStartup]
public static class RimIOTCompatFixBootstrap
{
    static RimIOTCompatFixBootstrap() => RimIOTCompatFix.Apply();
}

public static class RimIOTCompatFix
{
    public const string HarmonyId = "whitegiver.rimiot.compatfix";
    private const string LogPrefix = "[RimIOT Compat Fix]";
    private static readonly object Sync = new();

    public static bool Applied { get; private set; }
    internal static RimIOTReflection? Api { get; private set; }

    /// <summary>Applies the audited fix. The hash override exists only for the isolated offline validation driver.</summary>
    public static bool Apply(string? actualCoreHashOverride = null)
    {
        lock (Sync)
        {
            if (Applied) return true;
            Type? managerType = GenTypes.GetTypeInAnyAssembly("RimIOT.MapComponent_NetworkManager");
            if (managerType == null)
            {
                Log.Message($"{LogPrefix} RimIOT is not loaded; nothing to do.");
                return false;
            }

            if (!RimIOTSentinel.ValidateCore(managerType.Assembly, actualCoreHashOverride)) return false;
            RimIOTSentinel.CheckOptionalAsf();
            var harmony = new Harmony(HarmonyId);
            try
            {
                Type harmonyPatches = managerType.Assembly.GetType("RimIOT.HarmonyPatches", throwOnError: true)!;
                RuntimeHelpers.RunClassConstructor(harmonyPatches.TypeHandle);
                var api = new RimIOTReflection(managerType);
                api.ValidateUpstreamPatchesInstalled();

                // No Harmony mutation is permitted before every target above has been resolved and verified.
                foreach (UpstreamPatchSpec patch in api.UpstreamPatches)
                    harmony.Unpatch(patch.Original, patch.PatchMethod);

                Api = api;
                Install(harmony, api);
                Applied = true;
                Log.Message($"{LogPrefix} Applied 8 exact upstream unpatches and 11 guarded patches for the audited RimIOT baseline.");
                return true;
            }
            catch (Exception exception)
            {
                harmony.UnpatchAll(HarmonyId);
                Api = null;
                Log.Error($"{LogPrefix} Validation or installation failed; no sidecar patch retained. RimIOT/vanilla were left fail-closed where possible: {exception}");
                return false;
            }
        }
    }

    private static void Install(Harmony harmony, RimIOTReflection api)
    {
        harmony.Patch(api.DropNoCount, prefix: new HarmonyMethod(typeof(DepositFix), nameof(DepositFix.PrefixNoCount)));
        harmony.Patch(api.DropCount, prefix: new HarmonyMethod(typeof(DepositFix), nameof(DepositFix.PrefixCount)));
        harmony.Patch(api.StartCarry, prefix: new HarmonyMethod(typeof(PickupFix), nameof(PickupFix.Prefix)));
        harmony.Patch(api.RedirectCarry, prefix: new HarmonyMethod(typeof(RedirectGuard), nameof(RedirectGuard.Prefix)));

        harmony.Patch(api.OnItemAdded, prefix: new HarmonyMethod(typeof(StorageSyncFix), nameof(StorageSyncFix.CleanOnItemAdded)));
        harmony.Patch(api.DequeueForRebalance, postfix: new HarmonyMethod(typeof(StorageSyncFix), nameof(StorageSyncFix.GuardReservedDequeue)));
        harmony.Patch(api.RegisterInCell, postfix: new HarmonyMethod(typeof(StorageSyncFix), nameof(StorageSyncFix.RegisterStorageThing)));
        harmony.Patch(api.DeregisterInCell, postfix: new HarmonyMethod(typeof(StorageSyncFix), nameof(StorageSyncFix.DeregisterStorageThing)));
        harmony.Patch(api.StoragePrioritySetter, postfix: new HarmonyMethod(typeof(StorageSyncFix), nameof(StorageSyncFix.PropagateStorageGroupPriority)));
        harmony.Patch(api.ZoneAddCell, postfix: new HarmonyMethod(typeof(StorageSyncFix), nameof(StorageSyncFix.ZoneCellAdded)));
        harmony.Patch(api.ZoneRemoveCell, postfix: new HarmonyMethod(typeof(StorageSyncFix), nameof(StorageSyncFix.ZoneCellRemoved)));
    }
}

public static class RimIOTSentinel
{
    public const string BaselineCoreSha256 = "6194d744f0d89f08d777134160422cbf6e4332bd45361b6bcc3c6c7521d3ffe6";
    public const string BaselineAsfCompatSha256 = "74c052ec2823aaa517b170691610b639b0a70614907a6c7585b19490a3a498eb";
    private const string LogPrefix = "[RimIOT Compat Fix]";

    public static bool ValidateCore(Assembly coreAssembly, string? actualHashOverride = null)
    {
        string? actual = actualHashOverride ?? TryComputeHash(coreAssembly);
        if (string.Equals(actual, BaselineCoreSha256, StringComparison.OrdinalIgnoreCase)) return true;
        Log.Warning($"{LogPrefix} Upstream RimIOT.dll hash changed (expected {BaselineCoreSha256}, actual {actual ?? "<unavailable>"}). " +
                    "Disabling all patches so you can audit upstream fixes and retire RimIOTCompatFix.");
        return false;
    }

    public static void CheckOptionalAsf()
    {
        Type? init = GenTypes.GetTypeInAnyAssembly("RimIOT.Compat.ASF.ASFCompatInit");
        if (init == null) return;
        string? actual = TryComputeHash(init.Assembly);
        if (!string.Equals(actual, BaselineAsfCompatSha256, StringComparison.OrdinalIgnoreCase))
            Log.Warning($"{LogPrefix} Optional RimIOT.Compat.ASF.dll hash differs (expected {BaselineAsfCompatSha256}, actual {actual ?? "<unavailable>"}). " +
                        "This sidecar does not patch that assembly; audit its storage adapter before continuing.");
    }

    private static string? TryComputeHash(Assembly assembly)
    {
        try
        {
            if (string.IsNullOrEmpty(assembly.Location) || !File.Exists(assembly.Location)) return null;
            using FileStream stream = File.OpenRead(assembly.Location);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (Exception exception)
        {
            Log.Warning($"{LogPrefix} Could not hash {assembly.GetName().Name}: {exception.Message}");
            return null;
        }
    }
}

internal enum UpstreamPatchKind { Prefix, Postfix }
internal readonly record struct UpstreamPatchSpec(MethodBase Original, MethodInfo PatchMethod, UpstreamPatchKind Kind);

internal sealed class RimIOTReflection
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    internal readonly Type ManagerType;
    internal readonly Type InterfaceType;
    internal readonly Type NetworkType;
    internal readonly Type CompType;
    private readonly Type nodePropsType;
    private readonly int inputConnectorRole;

    internal readonly MethodInfo DropNoCount;
    internal readonly MethodInfo DropCount;
    internal readonly MethodInfo StartCarry;
    internal readonly MethodInfo RedirectCarry;
    internal readonly MethodInfo OnItemAdded;
    internal readonly MethodInfo DequeueForRebalance;
    internal readonly MethodInfo RegisterInCell;
    internal readonly MethodInfo DeregisterInCell;
    internal readonly MethodInfo StoragePrioritySetter;
    internal readonly MethodInfo ZoneAddCell;
    internal readonly MethodInfo ZoneRemoveCell;
    internal readonly IReadOnlyList<UpstreamPatchSpec> UpstreamPatches;

    internal readonly Func<object, Building, object?> GetNetworkFor;
    internal readonly Func<object, ISlotGroupParent, object?> GetNetworkForContainer;
    internal readonly Func<Pawn, Thing, bool> IsRetrieveScenario;
    internal readonly Func<object, bool> IsPowered;
    internal readonly Action<object, Thing, ISlotGroupParent> RemoveItem;
    internal readonly Action<object, ISlotGroupParent> StorageSettingsChanged;
    internal readonly Action<object> TopologyChanged;
    internal readonly Func<object, object, Thing, ISlotGroupParent, bool> ShouldEnqueue;
    internal readonly Action<object, Thing> AddToIndex;
    internal readonly Action<object, ISlotGroupParent, int> ContainerItemDelta;
    internal readonly Action<object, Thing> Enqueue;
    internal readonly Func<object, ISlotGroupParent, object?> GetSummary;
    internal readonly Action<object> RecalculateSummary;
    internal readonly Action<object> MarkDirty;
    internal readonly FieldInfo NetworkInterfaces;
    private readonly Func<object, object?> getNodeProps;
    private readonly FieldInfo nodeRole;

    internal RimIOTReflection(Type managerType)
    {
        ManagerType = managerType;
        Assembly assembly = managerType.Assembly;
        InterfaceType = RequiredType(assembly, "RimIOT.Building_Interface");
        NetworkType = RequiredType(assembly, "RimIOT.StorageNetwork");
        CompType = RequiredType(assembly, "RimIOT.Comp_NetworkNode");
        nodePropsType = RequiredType(assembly, "RimIOT.CompProperties_NetworkNode");
        Type summaryType = RequiredType(assembly, "RimIOT.StorageNetwork+ContainerSummary");
        Type extenderType = RequiredType(assembly, "RimIOT.ExtenderUtility");
        Type roleType = RequiredType(assembly, "RimIOT.NetworkNodeRole");
        inputConnectorRole = Convert.ToInt32(Enum.Parse(roleType, "InputConnector", ignoreCase: false));

        DropNoCount = RequiredMethod(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryDropCarriedThing),
            new[] { typeof(IntVec3), typeof(ThingPlaceMode), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>) });
        DropCount = RequiredMethod(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryDropCarriedThing),
            new[] { typeof(IntVec3), typeof(int), typeof(ThingPlaceMode), typeof(Thing).MakeByRefType(), typeof(Action<Thing, int>) });
        StartCarry = RequiredMethod(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.TryStartCarry),
            new[] { typeof(Thing), typeof(int), typeof(bool) });
        RegisterInCell = RequiredMethod(typeof(ThingGrid), "RegisterInCell", new[] { typeof(Thing), typeof(IntVec3) });
        DeregisterInCell = RequiredMethod(typeof(ThingGrid), "DeregisterInCell", new[] { typeof(Thing), typeof(IntVec3) });
        StoragePrioritySetter = AccessTools.PropertySetter(typeof(StorageSettings), nameof(StorageSettings.Priority))
            ?? throw new MissingMethodException(typeof(StorageSettings).FullName, "set_Priority");
        ZoneAddCell = RequiredMethod(typeof(Zone_Stockpile), nameof(Zone_Stockpile.AddCell), new[] { typeof(IntVec3) });
        ZoneRemoveCell = RequiredMethod(typeof(Zone_Stockpile), nameof(Zone_Stockpile.RemoveCell), new[] { typeof(IntVec3) });

        Type redirectType = RequiredType(assembly, "RimIOT.Patch_StartPath_NetworkItemRedirect");
        RedirectCarry = RequiredMethod(redirectType, "TryRedirectCarryToInterface",
            new[] { typeof(Pawn), typeof(LocalTargetInfo).MakeByRefType(), typeof(Job) });
        OnItemAdded = RequiredMethod(ManagerType, "OnItemAdded", new[] { typeof(Thing), typeof(ISlotGroupParent) });
        MethodInfo onItemRemoved = RequiredMethod(ManagerType, "OnItemRemoved", new[] { typeof(Thing), typeof(ISlotGroupParent) });
        MethodInfo onSettingsChanged = RequiredMethod(ManagerType, "OnStorageSettingsChanged", new[] { typeof(ISlotGroupParent) });
        MethodInfo topologyChanged = RequiredMethod(ManagerType, "NotifyTopologyChanged", Type.EmptyTypes);
        DequeueForRebalance = RequiredMethod(NetworkType, "DequeueForRebalance", Type.EmptyTypes);

        MethodInfo getNetworkFor = RequiredMethod(ManagerType, "GetNetworkFor", new[] { typeof(Building) });
        MethodInfo getNetworkForContainer = RequiredMethod(ManagerType, "GetNetworkForContainer", new[] { typeof(ISlotGroupParent) });
        MethodInfo isRetrieve = RequiredMethod(extenderType, "IsRetrieveScenario", new[] { typeof(Pawn), typeof(Thing) });
        MethodInfo isPowered = RequiredMethod(InterfaceType, "get_IsPowered", Type.EmptyTypes);
        MethodInfo shouldEnqueue = RequiredMethod(ManagerType, "ShouldEnqueueForRebalance",
            new[] { NetworkType, typeof(Thing), typeof(ISlotGroupParent) });
        MethodInfo addToIndex = RequiredMethod(NetworkType, "AddToIndex", new[] { typeof(Thing) });
        MethodInfo containerDelta = RequiredMethod(NetworkType, "OnContainerItemDelta", new[] { typeof(ISlotGroupParent), typeof(int) });
        MethodInfo enqueue = RequiredMethod(NetworkType, "EnqueueForRebalance", new[] { typeof(Thing) });
        MethodInfo getSummary = RequiredMethod(NetworkType, "GetSummary", new[] { typeof(ISlotGroupParent) });
        MethodInfo recalculateSummary = RequiredMethod(summaryType, "Recalculate", Type.EmptyTypes);
        MethodInfo markDirty = RequiredMethod(NetworkType, "MarkDirty", Type.EmptyTypes);

        GetNetworkFor = Create<Func<object, Building, object?>>(getNetworkFor);
        GetNetworkForContainer = Create<Func<object, ISlotGroupParent, object?>>(getNetworkForContainer);
        IsRetrieveScenario = Create<Func<Pawn, Thing, bool>>(isRetrieve);
        IsPowered = Create<Func<object, bool>>(isPowered);
        RemoveItem = Create<Action<object, Thing, ISlotGroupParent>>(onItemRemoved);
        StorageSettingsChanged = Create<Action<object, ISlotGroupParent>>(onSettingsChanged);
        TopologyChanged = Create<Action<object>>(topologyChanged);
        ShouldEnqueue = Create<Func<object, object, Thing, ISlotGroupParent, bool>>(shouldEnqueue);
        AddToIndex = Create<Action<object, Thing>>(addToIndex);
        ContainerItemDelta = Create<Action<object, ISlotGroupParent, int>>(containerDelta);
        Enqueue = Create<Action<object, Thing>>(enqueue);
        GetSummary = Create<Func<object, ISlotGroupParent, object?>>(getSummary);
        RecalculateSummary = Create<Action<object>>(recalculateSummary);
        MarkDirty = Create<Action<object>>(markDirty);

        NetworkInterfaces = NetworkType.GetField("interfaces", All) ?? throw new MissingFieldException(NetworkType.FullName, "interfaces");
        getNodeProps = Create<Func<object, object?>>(RequiredMethod(CompType, "get_Props", Type.EmptyTypes));
        nodeRole = nodePropsType.GetField("role", All) ?? throw new MissingFieldException(nodePropsType.FullName, "role");

        MethodInfo storeBest = RequiredMethod(typeof(StoreUtility), nameof(StoreUtility.TryFindBestBetterStorageFor), null);
        MethodInfo storeCell = RequiredMethod(typeof(StoreUtility), nameof(StoreUtility.TryFindBestBetterStoreCellFor), null);
        UpstreamPatches = new[]
        {
            Spec(storeBest, assembly, "RimIOT.Patch_StoreUtility_TryFindBest", "Prefix", UpstreamPatchKind.Prefix),
            Spec(storeBest, assembly, "RimIOT.Patch_StoreUtility_TryFindBest", "Postfix", UpstreamPatchKind.Postfix),
            Spec(storeCell, assembly, "RimIOT.Patch_StoreUtility_TryFindBestCellFor", "Prefix", UpstreamPatchKind.Prefix),
            Spec(storeCell, assembly, "RimIOT.Patch_StoreUtility_TryFindBestCellFor", "Postfix", UpstreamPatchKind.Postfix),
            Spec(DropNoCount, assembly, "RimIOT.Patch_TryDropCarriedThing_Deposit_NoCount", "Prefix", UpstreamPatchKind.Prefix),
            Spec(DropCount, assembly, "RimIOT.Patch_TryDropCarriedThing_Deposit_Count", "Prefix", UpstreamPatchKind.Prefix),
            Spec(StartCarry, assembly, "RimIOT.Patch_TryStartCarry", "Prefix", UpstreamPatchKind.Prefix),
            Spec(StartCarry, assembly, "RimIOT.Patch_TryStartCarry_NetworkGeneric", "Prefix", UpstreamPatchKind.Prefix),
        };
    }

    internal object? Manager(Map? map) => map?.GetComponent(ManagerType);

    internal bool IsInputConnector(Thing thing)
    {
        if (thing is not Building building || building.AllComps == null) return false;
        foreach (ThingComp comp in building.AllComps)
        {
            if (!CompType.IsInstanceOfType(comp)) continue;
            object? props = getNodeProps(comp);
            return props != null && Convert.ToInt32(nodeRole.GetValue(props)) == inputConnectorRole;
        }
        return false;
    }

    internal void ValidateUpstreamPatchesInstalled()
    {
        foreach (UpstreamPatchSpec spec in UpstreamPatches)
        {
            Patches? info = Harmony.GetPatchInfo(spec.Original);
            IEnumerable<HarmonyLib.Patch> patches = spec.Kind == UpstreamPatchKind.Prefix
                ? info?.Prefixes ?? Enumerable.Empty<HarmonyLib.Patch>()
                : info?.Postfixes ?? Enumerable.Empty<HarmonyLib.Patch>();
            if (!patches.Any(patch => patch.PatchMethod == spec.PatchMethod))
                throw new InvalidOperationException($"Expected upstream {spec.Kind} {spec.PatchMethod.DeclaringType?.FullName}.{spec.PatchMethod.Name} " +
                                                    $"is not installed on {spec.Original.DeclaringType?.FullName}.{spec.Original.Name}; refusing all mutations.");
        }
    }

    private static UpstreamPatchSpec Spec(MethodInfo original, Assembly assembly, string type, string method, UpstreamPatchKind kind) =>
        new(original, RequiredMethod(RequiredType(assembly, type), method, null), kind);

    private static Type RequiredType(Assembly assembly, string name) => assembly.GetType(name, throwOnError: true)!;

    private static MethodInfo RequiredMethod(Type type, string name, Type[]? parameters)
    {
        MethodInfo? method = parameters == null
            ? type.GetMethods(All).SingleOrDefault(candidate => candidate.Name == name)
            : type.GetMethod(name, All, binder: null, types: parameters, modifiers: null);
        return method ?? throw new MissingMethodException(type.FullName, name);
    }

    private static T Create<T>(MethodInfo method) where T : Delegate
    {
        MethodInfo invoke = typeof(T).GetMethod("Invoke")!;
        ParameterInfo[] delegateParameters = invoke.GetParameters();
        ParameterInfo[] methodParameters = method.GetParameters();
        var wrapper = new DynamicMethod($"RimIOTCompatFix_{method.Name}", invoke.ReturnType,
            delegateParameters.Select(parameter => parameter.ParameterType).ToArray(), typeof(RimIOTReflection).Module, skipVisibility: true);
        ILGenerator il = wrapper.GetILGenerator();
        int argument = 0;
        if (!method.IsStatic)
        {
            il.Emit(OpCodes.Ldarg_0);
            EmitCast(il, delegateParameters[0].ParameterType, method.DeclaringType!);
            argument = 1;
        }
        for (int i = 0; i < methodParameters.Length; i++, argument++)
        {
            il.Emit(OpCodes.Ldarg, argument);
            EmitCast(il, delegateParameters[argument].ParameterType, methodParameters[i].ParameterType);
        }
        il.Emit(OpCodes.Call, method);
        if (method.ReturnType.IsValueType && !invoke.ReturnType.IsValueType) il.Emit(OpCodes.Box, method.ReturnType);
        il.Emit(OpCodes.Ret);
        return (T)wrapper.CreateDelegate(typeof(T));
    }

    private static void EmitCast(ILGenerator il, Type from, Type to)
    {
        if (from == to) return;
        il.Emit(to.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, to);
    }
}
