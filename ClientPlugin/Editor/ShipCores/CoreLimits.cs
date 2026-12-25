using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Editor.ShipCores;

/// <summary>The six directions of the Ship Core Framework, relative to the main core, and Any.</summary>
public enum CoreDirection
{
    Forward = 0,
    Backward = 1,
    Up = 2,
    Down = 3,
    Left = 4,
    Right = 5,
    Any = 6,
}

/// <summary>One block limit of a core, with how much of it the group uses.</summary>
public sealed class CoreLimit
{
    public string Name;
    public double Current;
    public double Max;
    public bool Deletes;
    public bool Hidden;
    public bool OnlyNearLimit;

    /// <summary>The directions the blocks may face; empty when any.</summary>
    public CoreDirection[] Directions = Array.Empty<CoreDirection>();

    internal List<ScfBlockType> Types = new List<ScfBlockType>();
    internal List<ScfBlockType> Excluded = new List<ScfBlockType>();
    private readonly Dictionary<MyDefinitionId, ScfBlockType> matches = new Dictionary<MyDefinitionId, ScfBlockType>();

    public bool HasDirections => Directions.Length > 0;

    public LimitState State => CoreLimits.StateOf(Current, Max);

    /// <summary>How much one such block counts toward the limit, 0 if it doesn't; the mod's first matching type wins.</summary>
    public double WeightOf(MyDefinitionId id) => Match(id)?.CountWeight ?? 0;

    internal ScfBlockType Match(MyDefinitionId id)
    {
        if (matches.TryGetValue(id, out var match))
            return match;

        var typeId = CoreLimits.TypeIdOf(id);
        var subtypeId = id.SubtypeName ?? string.Empty;
        match = Excluded.Any(type => Matches(type, typeId, subtypeId)) ? null : Types.FirstOrDefault(type => Matches(type, typeId, subtypeId));
        matches[id] = match;
        return match;
    }

    private static bool Matches(ScfBlockType type, string typeId, string subtypeId)
    {
        if (!string.Equals((type.TypeId ?? string.Empty).Trim(), typeId, StringComparison.Ordinal))
            return false;

        var configured = (type.SubtypeId ?? string.Empty).Trim();
        return string.Equals(configured, "any", StringComparison.OrdinalIgnoreCase) || string.Equals(configured, subtypeId, StringComparison.Ordinal);
    }
}

public enum LimitState
{
    Unused,
    Used,
    Full,
    Over,

    /// <summary>The core allows none of these blocks.</summary>
    None,
}

/// <summary>
/// What the Ship Core Framework allows the focused grid's group (the grid with its subgrids): the core that applies
/// (or the class for grids without one), the block and PCU caps, and every block limit with its use.
/// </summary>
public sealed class CoreState
{
    public MyCubeGrid Grid;
    public string ClassName;
    public bool HasCore;
    public int Cores;
    public bool Deactivated;

    /// <summary>An admin who ignores PCU limits places blocks without the mod's checks.</summary>
    public bool AdminBypass;

    public int Blocks;
    public int MaxBlocks;
    public int Pcu;
    public int MaxPcu;
    public List<CoreLimit> Limits = new List<CoreLimit>();

    /// <summary>The block the directions are relative to: the main core, or a cockpit while there is no core.</summary>
    public MySlimBlock Reference;

    public bool SubgridDirectionsBlocked;
    public List<MyCubeGrid> GroupGrids = new List<MyCubeGrid>();

    /// <summary>Changes whenever any number in it does.</summary>
    public string Key;

    public bool Enforced => !Deactivated && !AdminBypass;

    public string CoreText => !HasCore ? "no core" : Cores <= 1 ? "1 core" : Cores == 2 ? "main + 1 backup" : $"main + {Cores - 1} backups";

    public int Over => Limits.Count(limit => limit.State == LimitState.Over);
    public int Full => Limits.Count(limit => limit.State == LimitState.Full);
}

/// <summary>
/// The focused group's <see cref="CoreState"/>, read from the mod's API at most every few frames, and the mod's
/// configuration (block groups and core types), read once per session.
/// </summary>
public static class CoreLimits
{
    private const int RefreshFrames = 15;
    private const double Epsilon = 1e-6;

    private static ScfConfig config;
    private static Dictionary<string, ScfBlockGroup> groups;
    private static Dictionary<string, string> coreClasses;
    private static readonly Dictionary<MyCubeGrid, (CoreState State, int Frame, int Blocks)> Cached = new Dictionary<MyCubeGrid, (CoreState, int, int)>();
    private static int frame;

    public static void Forget()
    {
        config = null;
        groups = null;
        coreClasses = null;
        Cached.Clear();
    }

    /// <summary>Once per frame: states older than a few frames are read again when asked for.</summary>
    public static void Tick()
    {
        frame++;
        if (Cached.Count > 8)
            Cached.Clear();
    }

    /// <summary>The group's state, or null while the mod isn't loaded or has nothing for the grid yet.</summary>
    public static CoreState Of(MyCubeGrid grid)
    {
        if (!ScfApi.IsLoaded || grid == null || grid.MarkedForClose)
            return null;

        var blocks = GroupBlocks(grid);
        if (Cached.TryGetValue(grid, out var entry) && entry.Blocks == blocks && frame - entry.Frame < RefreshFrames)
            return entry.State;

        return Fresh(grid);
    }

    /// <summary>The group's state read now, for checks made right before blocks are added.</summary>
    public static CoreState Fresh(MyCubeGrid grid)
    {
        if (!ScfApi.IsLoaded || grid == null || grid.MarkedForClose)
            return null;

        var state = Read(grid);
        Cached[grid] = (state, frame, GroupBlocks(grid));
        return state;
    }

    /// <summary>The class a core block makes a grid without one, or null when the block isn't a core.</summary>
    public static string ClassOf(MyCubeBlockDefinition definition)
    {
        EnsureConfig();
        return definition != null && coreClasses != null && coreClasses.TryGetValue(definition.Id.SubtypeName ?? string.Empty, out var name) ? name : null;
    }

    public static LimitState StateOf(double current, double max)
    {
        if (current > max + Epsilon)
            return LimitState.Over;
        if (max <= 0)
            return LimitState.None;
        if (current >= max - Epsilon)
            return LimitState.Full;
        return current > Epsilon ? LimitState.Used : LimitState.Unused;
    }

    internal static string TypeIdOf(MyDefinitionId id) => id.TypeId.ToString().Replace("MyObjectBuilder_", "");

    private static int GroupBlocks(MyCubeGrid grid) =>
        MyCubeGridGroups.Static?.Mechanical.GetGroupNodes(grid)?.Sum(node => node.BlocksCount) ?? grid.BlocksCount;

    private static void EnsureConfig()
    {
        if (config != null || !ScfApi.IsLoaded)
            return;

        config = ScfApi.TryGetConfig();
        if (config == null)
            return;

        groups = new Dictionary<string, ScfBlockGroup>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in config.BlockGroups ?? Array.Empty<ScfBlockGroup>())
        {
            if (group?.Name != null)
                groups[group.Name.Trim()] = group;
        }

        coreClasses = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var core in config.ShipCores ?? Array.Empty<ScfCore>())
        {
            if (!string.IsNullOrEmpty(core?.SubtypeId))
                coreClasses[core.SubtypeId] = core.UniqueName ?? core.SubtypeId;
        }
    }

    private static CoreState Read(MyCubeGrid grid)
    {
        EnsureConfig();
        if (config == null)
            return null;

        var core = ScfApi.TryGetGridCore(grid.EntityId);
        if (core == null)
            return null;

        var status = ScfApi.TryGetLimitStatus(grid.EntityId) ?? new Dictionary<string, ScfLimitStatus>();
        var state = new CoreState
        {
            Grid = grid,
            ClassName = core.UniqueName,
            HasCore = !string.IsNullOrEmpty(core.SubtypeId) && coreClasses.ContainsKey(core.SubtypeId),
            Deactivated = core.IsDeactivated,
            AdminBypass = IsAdminBypass(),
            MaxBlocks = core.MaxBlocks,
            MaxPcu = core.MaxPCU,
            SubgridDirectionsBlocked = config.BlockDirectionalPlacementOnSubgrids,
        };

        state.GroupGrids.AddRange((IEnumerable<MyCubeGrid>)MyCubeGridGroups.Static?.Mechanical.GetGroupNodes(grid) ?? new[] { grid });
        MySlimBlock mainCore = null;
        MySlimBlock cockpit = null;
        foreach (var member in state.GroupGrids)
        {
            state.Blocks += member.BlocksCount;
            state.Pcu += member.BlocksPCU;
            foreach (var fat in member.GetFatBlocks())
            {
                var subtype = fat.BlockDefinition.Id.SubtypeName ?? string.Empty;
                if (coreClasses.ContainsKey(subtype))
                {
                    state.Cores++;
                    if (subtype == core.SubtypeId && (mainCore == null || (member == grid && mainCore.CubeGrid != grid)))
                        mainCore = fat.SlimBlock;
                }
                else if (fat is MyShipController controller && (cockpit == null || controller.IsMainCockpit))
                {
                    cockpit = fat.SlimBlock;
                }
            }
        }

        state.Reference = state.HasCore ? mainCore : cockpit;

        foreach (var data in core.BlockLimits ?? Array.Empty<ScfBlockLimit>())
        {
            if (string.IsNullOrWhiteSpace(data?.Name))
                continue;

            // A limit the mod doesn't evaluate for this group is left out of the status
            if (!status.TryGetValue(data.Name, out var used))
                continue;

            var limit = new CoreLimit
            {
                Name = data.Name,
                Current = used.Current,
                Max = used.Max,
                Deletes = data.PunishmentType == 2 || data.PunishmentType == 4,
                Hidden = data.LimitVisibility == 2,
                OnlyNearLimit = data.LimitVisibility == 1,
                Directions = (data.AllowedDirections ?? Array.Empty<int>()).Contains((int)CoreDirection.Any)
                    ? Array.Empty<CoreDirection>()
                    : (data.AllowedDirections ?? Array.Empty<int>()).Select(direction => (CoreDirection)direction).ToArray(),
            };

            foreach (var name in data.BlockGroupNames ?? Array.Empty<string>())
            {
                if (name != null && groups.TryGetValue(name.Trim(), out var group))
                    limit.Types.AddRange(group.BlockTypes.Where(type => type != null));
            }

            foreach (var name in data.ExcludedBlockGroupNames ?? Array.Empty<string>())
            {
                if (name != null && groups.TryGetValue(name.Trim(), out var group))
                    limit.Excluded.AddRange(group.BlockTypes.Where(type => type != null));
            }

            state.Limits.Add(limit);
        }

        state.Key = $"{state.ClassName} {state.Cores} {state.Deactivated} {state.AdminBypass} {state.Blocks} {state.MaxBlocks} {state.Pcu} {state.MaxPcu} " +
                    string.Join(",", state.Limits.Select(limit => $"{limit.Current:0.###}/{limit.Max:0.###}"));
        return state;
    }

    private static bool IsAdminBypass()
    {
        var session = MySession.Static;
        var player = session?.LocalHumanPlayer;
        if (player == null)
            return false;

        var steamId = player.Id.SteamId;
        return session.IsUserAdmin(steamId) && session.IsUserIgnorePCULimit(steamId);
    }

    /// <summary>The direction relative to <paramref name="reference"/> that the block's primary axis points to.</summary>
    public static CoreDirection FacingOf(MyBlockOrientation reference, MyBlockOrientation block, int primaryDirection)
    {
        Vector3 forward = Base6Directions.GetVector(block.Forward);
        Vector3 up = Base6Directions.GetVector(block.Up);
        var axis = (CoreDirection)primaryDirection switch
        {
            CoreDirection.Backward => -forward,
            CoreDirection.Up => up,
            CoreDirection.Down => -up,
            CoreDirection.Left => Vector3.Cross(up, forward),
            CoreDirection.Right => Vector3.Cross(forward, up),
            _ => forward,
        };

        return Nearest(reference, axis);
    }

    /// <summary>The reference block's direction closest to the grid-local axis.</summary>
    public static CoreDirection Nearest(MyBlockOrientation reference, Vector3 axis)
    {
        Vector3 forward = Base6Directions.GetVector(reference.Forward);
        Vector3 up = Base6Directions.GetVector(reference.Up);
        var candidates = new (CoreDirection Direction, Vector3 Vector)[]
        {
            (CoreDirection.Forward, forward), (CoreDirection.Backward, -forward), (CoreDirection.Left, Vector3.Cross(up, forward)),
            (CoreDirection.Right, Vector3.Cross(forward, up)), (CoreDirection.Up, up), (CoreDirection.Down, -up),
        };

        var best = CoreDirection.Forward;
        var bestDot = float.MinValue;
        foreach (var (direction, vector) in candidates)
        {
            var dot = Vector3.Dot(axis, vector);
            if (dot > bestDot)
            {
                bestDot = dot;
                best = direction;
            }
        }

        return best;
    }
}
