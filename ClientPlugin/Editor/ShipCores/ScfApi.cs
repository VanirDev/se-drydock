using System;
using System.Collections.Generic;
using ProtoBuf;
using Sandbox.ModAPI;
using VRage;
using VRage.Utils;

namespace ClientPlugin.Editor.ShipCores;

/// <summary>
/// The Ship Core Framework mod's public API (v4) as a client of it: the mod broadcasts a method factory once per
/// session, from its session component's BeforeStart, on <see cref="ApiId"/>. The handler is registered once, when
/// the plugin starts, so it is in place for every session. <see cref="IsLoaded"/> is whether the world runs the mod.
/// </summary>
public static class ScfApi
{
    private const long ApiId = 3217652410L;
    private const int ApiMajor = 4;

    private const int GetGridCore = 10;
    private const int GetBlockLimitsStatus = 13;
    private const int GetGridModifiers = 15;
    private const int GetMaxSpeed = 16;
    private const int GetFullConfig = 40;

    private static Func<int, Func<object, object>> factory;
    private static bool registered;

    /// <summary>The mod is running in this session and offered a compatible API.</summary>
    public static bool IsLoaded => factory != null;

    /// <summary>The assembly the mod's scripts were compiled into, null while it isn't loaded.</summary>
    public static System.Reflection.Assembly Assembly => factory?.Method.DeclaringType?.Assembly;

    public static void Register()
    {
        if (registered)
            return;

        // The game's one utilities object, which keeps its message handlers for as long as the game runs
        MyAPIUtilities.Static.RegisterMessageHandler(ApiId, OnPayload);
        registered = true;
    }

    /// <summary>When the session unloads: the factory belongs to the mod's session.</summary>
    public static void Forget() => factory = null;

    private static void OnPayload(object value)
    {
        try
        {
            var payload = (MyTuple<int, int, Func<int, Func<object, object>>>)value;
            factory = payload.Item1 >> 8 == ApiMajor ? payload.Item3 : null;
        }
        catch (Exception e)
        {
            factory = null;
            MyLog.Default.WriteLine($"{Plugin.Name}: Ship Core Framework API payload not understood: {e.Message}");
        }
    }

    public static ScfCore TryGetGridCore(long gridId) => Read<ScfCore>(GetGridCore, gridId);

    public static Dictionary<string, ScfLimitStatus> TryGetLimitStatus(long gridId) => Read<Dictionary<string, ScfLimitStatus>>(GetBlockLimitsStatus, gridId);

    public static ScfConfig TryGetConfig() => Read<ScfConfig>(GetFullConfig, null);

    /// <summary>The group's stat modifiers, with those of its upgrade modules.</summary>
    public static ScfModifiers TryGetModifiers(long gridId) => Read<ScfModifiers>(GetGridModifiers, gridId);

    /// <summary>The group's speed limit in m/s, null when it can't be read.</summary>
    public static float? TryGetMaxSpeed(long gridId)
    {
        var method = factory?.Invoke(GetMaxSpeed);
        if (method == null)
            return null;

        try
        {
            return method(gridId) is MyTuple<int, object> { Item1: 0, Item2: float speed } ? speed : null;
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: Ship Core Framework API read {GetMaxSpeed} failed: {e.Message}");
            return null;
        }
    }

    /// <summary>A binary read, or null when the mod isn't loaded, isn't ready or failed.</summary>
    private static T Read<T>(int methodId, object argument) where T : class
    {
        var method = factory?.Invoke(methodId);
        if (method == null)
            return null;

        try
        {
            if (method(argument) is not MyTuple<int, object> response || response.Item1 != 0 || response.Item2 is not byte[] bytes || bytes.Length == 0)
                return null;

            return MyAPIGateway.Utilities.SerializeFromBinary<T>(bytes);
        }
        catch (Exception e)
        {
            MyLog.Default.WriteLine($"{Plugin.Name}: Ship Core Framework API read {methodId} failed: {e.Message}");
            return null;
        }
    }
}

// The mod's ApiData contracts, with part of their members. Enums are read as ints, so a value added in a later
// version of the mod doesn't fail the whole read.

[ProtoContract]
public class ScfCore
{
    [ProtoMember(1)] public string SubtypeId;
    [ProtoMember(2)] public string UniqueName;
    [ProtoMember(5)] public int MobilityType;
    [ProtoMember(6)] public int MaxBlocks;
    [ProtoMember(7)] public float MaxMass;
    [ProtoMember(8)] public int MaxPCU;
    [ProtoMember(19)] public int MinBlocks;
    [ProtoMember(21)] public bool IsDeactivated;
    [ProtoMember(29)] public int MaxBackupCores;
    [ProtoMember(32)] public ScfBlockLimit[] BlockLimits = Array.Empty<ScfBlockLimit>();
}

/// <summary>Stat multipliers, 1 for none.</summary>
[ProtoContract]
public class ScfModifiers
{
    [ProtoMember(1)] public float AssemblerSpeed;
    [ProtoMember(2)] public float DrillHarvestMultiplier;
    [ProtoMember(3)] public float GyroEfficiency;
    [ProtoMember(4)] public float GyroForce;
    [ProtoMember(5)] public float PowerProducersOutput;
    [ProtoMember(6)] public float RefineEfficiency;
    [ProtoMember(7)] public float RefineSpeed;
    [ProtoMember(8)] public float ThrusterEfficiency;
    [ProtoMember(9)] public float ThrusterForce;
}

[ProtoContract]
public class ScfBlockLimit
{
    [ProtoMember(1)] public string Name;
    [ProtoMember(2)] public string[] BlockGroupNames = Array.Empty<string>();
    [ProtoMember(3)] public float MaxCount;
    [ProtoMember(6)] public int PunishmentType;
    [ProtoMember(7)] public int[] AllowedDirections = Array.Empty<int>();
    [ProtoMember(9)] public string[] ExcludedBlockGroupNames = Array.Empty<string>();
    [ProtoMember(10)] public float MaxCountPerDirection = -1f;
    [ProtoMember(11)] public int LimitVisibility;
    [ProtoMember(13)] public ScfDirectionBudget[] DirectionBudgets = Array.Empty<ScfDirectionBudget>();
}

[ProtoContract]
public class ScfDirectionBudget
{
    [ProtoMember(1)] public int Direction;
    [ProtoMember(2)] public float MaxCount;
}

[ProtoContract]
public class ScfBlockGroup
{
    [ProtoMember(1)] public string Name;
    [ProtoMember(2)] public ScfBlockType[] BlockTypes = Array.Empty<ScfBlockType>();
}

[ProtoContract]
public class ScfBlockType
{
    [ProtoMember(1)] public string TypeId;
    [ProtoMember(2)] public string SubtypeId;
    [ProtoMember(3)] public float CountWeight;
    [ProtoMember(4)] public int PrimaryDirection;
}

[ProtoContract]
public class ScfLimitStatus
{
    [ProtoMember(1)] public string Name;
    [ProtoMember(2)] public double Current;
    [ProtoMember(3)] public double Max;
    [ProtoMember(4)] public bool IsOverLimit;
}

[ProtoContract]
public class ScfConfig
{
    [ProtoMember(3)] public string SelectedNoCoreUniqueName;
    [ProtoMember(13)] public ScfCore[] ShipCores = Array.Empty<ScfCore>();
    [ProtoMember(17)] public ScfBlockGroup[] BlockGroups = Array.Empty<ScfBlockGroup>();
    [ProtoMember(18)] public bool BlockDirectionalPlacementOnSubgrids = true;
}
