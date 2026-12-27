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

    /// <summary>The group's blocks counted by their weights, as the mod counts blocks placed on the grid itself.</summary>
    public double Current;

    public double Max;

    /// <summary>The mod's punishment for blocks over the limit: 0 shut off, 1 damage, 2 delete, 3 explode, 4 delete without refund.</summary>
    public int Punishment;

    public bool Hidden;
    public bool OnlyNearLimit;

    /// <summary>The directions the blocks may face; empty when any.</summary>
    public CoreDirection[] Directions = Array.Empty<CoreDirection>();

    /// <summary>The most the blocks facing one direction may count, -1 for no limit; <see cref="Budgets"/> overrides it per direction.</summary>
    public float MaxPerDirection = -1f;

    public readonly Dictionary<CoreDirection, float> Budgets = new Dictionary<CoreDirection, float>();

    /// <summary>What the blocks on the main core's grid count, by the direction they face (<see cref="CoreDirection"/>).</summary>
    public readonly double[] PerDirection = new double[6];

    internal List<ScfBlockType> Types = new List<ScfBlockType>();
    internal List<ScfBlockType> Excluded = new List<ScfBlockType>();
    internal Dictionary<MyDefinitionId, ScfBlockType> Matched = new Dictionary<MyDefinitionId, ScfBlockType>();

    public bool HasDirections => Directions.Length > 0;

    public bool HasBudgets => MaxPerDirection >= 0f || Budgets.Count > 0;

    /// <summary>The blocks are removed or destroyed over the limit, not only shut off or damaged.</summary>
    public bool Deletes => Punishment is 2 or 3 or 4;

    /// <summary>What the punishment does to a block, as in "extra blocks are shut off".</summary>
    public string PunishmentText => Punishment switch
    {
        1 => "damaged",
        2 or 4 => "removed",
        3 => "blown up",
        _ => "shut off",
    };

    public LimitState State => CoreLimits.StateOf(Current, Max);

    /// <summary>The most the blocks facing the direction may count, -1 for no limit.</summary>
    public float MaxFor(CoreDirection direction) => Budgets.TryGetValue(direction, out var max) ? max : MaxPerDirection;

    /// <summary>How much one such block counts toward the limit, 0 if it doesn't; the mod's first matching type wins.</summary>
    public double WeightOf(MyDefinitionId id) => Match(id)?.CountWeight ?? 0;

    internal ScfBlockType Match(MyDefinitionId id)
    {
        if (Matched.TryGetValue(id, out var match))
            return match;

        var typeId = CoreLimits.TypeIdOf(id);
        var subtypeId = id.SubtypeName ?? string.Empty;
        match = Excluded.Any(type => Matches(type, typeId, subtypeId)) ? null : Types.FirstOrDefault(type => Matches(type, typeId, subtypeId));
        Matched[id] = match;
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
/// (or the class for grids without one), the block, PCU and mass caps, and every block limit with its use.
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

    /// <summary>
    /// The mod leaves the group's blocks alone when it checks the whole group: the group has no owner, or its owner
    /// is the local admin who ignores PCU limits.
    /// </summary>
    public bool Ignored;

    public int Blocks;
    public int MaxBlocks;
    public int Pcu;
    public int MaxPcu;

    /// <summary>The blocks' dry mass in kg, as the mod adds it up.</summary>
    public double Mass;

    public float MaxMass;
    public List<CoreLimit> Limits = new List<CoreLimit>();

    /// <summary>The main core, null without a core. New cores must be turned the same way as it.</summary>
    public MySlimBlock MainCore;

    /// <summary>The subtypes of the group's core blocks.</summary>
    public readonly HashSet<string> CoreSubtypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many backup cores the class allows, 0 or less for any number.</summary>
    public int MaxBackupCores;

    /// <summary>Below this many blocks the mod shuts off the blocks its limits cover, after a grace time; 0 or less for none.</summary>
    public int MinBlocks;

    /// <summary>The mod's mobility type of the class: 0 stations, 1 ships, 2 both.</summary>
    public int Mobility = 2;

    /// <summary>The block the directions are relative to: the main core, or a cockpit while there is no core.</summary>
    public MySlimBlock Reference;

    public bool SubgridDirectionsBlocked;
    public List<MyCubeGrid> GroupGrids = new List<MyCubeGrid>();

    /// <summary>Changes whenever any number in it does.</summary>
    public string Key;

    public bool Enforced => !Deactivated && !AdminBypass;

    /// <summary>
    /// The mod punishes the group's blocks that break a limit when it checks the whole group, which it does after
    /// blocks are moved within a grid or merged into one.
    /// </summary>
    public bool Punishes => !Deactivated && !Ignored;

    public string CoreText => !HasCore ? "no core" : Cores <= 1 ? "1 core" : Cores == 2 ? "main + 1 backup" : $"main + {Cores - 1} backups";

    public int Over => Limits.Count(limit => limit.State == LimitState.Over);
    public int Full => Limits.Count(limit => limit.State == LimitState.Full);
}

/// <summary>
/// The focused group's <see cref="CoreState"/>, read from the mod's API at most every few frames, and the mod's
/// configuration (block groups and core types), read once per session. The blocks are counted here rather than taken
/// from the mod's numbers, which leave out blocks an admin placed while ignoring limits until the mod counts again,
/// and include ships docked by connector, which its check of a new block doesn't.
/// </summary>
public static class CoreLimits
{
    private const int RefreshFrames = 15;
    private const double Epsilon = 1e-6;

    private static ScfConfig config;
    private static Dictionary<string, ScfBlockGroup> groups;
    private static Dictionary<string, ScfCore> cores;
    private static readonly Dictionary<string, Dictionary<MyDefinitionId, ScfBlockType>> MatchCache = new Dictionary<string, Dictionary<MyDefinitionId, ScfBlockType>>();
    private static readonly Dictionary<MyCubeGrid, (CoreState State, int Frame, int Blocks)> Cached = new Dictionary<MyCubeGrid, (CoreState, int, int)>();
    private static int frame;

    public static void Forget()
    {
        config = null;
        groups = null;
        cores = null;
        MatchCache.Clear();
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
    public static string ClassOf(MyCubeBlockDefinition definition) => CoreOf(definition)?.UniqueName;

    /// <summary>The core a core block stands for, or null when the block isn't a core.</summary>
    public static ScfCore CoreOf(MyCubeBlockDefinition definition) => definition == null ? null : CoreOf(definition.Id.SubtypeName);

    /// <summary>The core a block subtype stands for, or null when it isn't a core.</summary>
    public static ScfCore CoreOf(string subtype)
    {
        EnsureConfig();
        return cores != null && cores.TryGetValue(subtype ?? string.Empty, out var core) ? core : null;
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

        cores = new Dictionary<string, ScfCore>(StringComparer.OrdinalIgnoreCase);
        foreach (var core in config.ShipCores ?? Array.Empty<ScfCore>())
        {
            if (!string.IsNullOrEmpty(core?.SubtypeId))
            {
                core.UniqueName ??= core.SubtypeId;
                cores[core.SubtypeId] = core;
            }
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
            HasCore = !string.IsNullOrEmpty(core.SubtypeId) && cores.ContainsKey(core.SubtypeId),
            Deactivated = core.IsDeactivated,
            AdminBypass = IsAdminBypass(),
            MaxBlocks = core.MaxBlocks,
            MaxPcu = core.MaxPCU,
            MaxMass = core.MaxMass,
            MaxBackupCores = core.MaxBackupCores,
            MinBlocks = core.MinBlocks,
            Mobility = core.MobilityType,
            SubgridDirectionsBlocked = config.BlockDirectionalPlacementOnSubgrids,
        };

        state.GroupGrids.AddRange((IEnumerable<MyCubeGrid>)MyCubeGridGroups.Static?.Mechanical.GetGroupNodes(grid) ?? new[] { grid });
        var counts = new Dictionary<MyDefinitionId, int>();
        MySlimBlock cockpit = null;
        foreach (var member in state.GroupGrids)
        {
            state.Blocks += member.BlocksCount;
            state.Pcu += member.BlocksPCU;
            foreach (var block in member.GetBlocks())
            {
                var definition = block.BlockDefinition;
                counts[definition.Id] = counts.TryGetValue(definition.Id, out var count) ? count + 1 : 1;
                state.Mass += definition.Mass;
                if (block.FatBlock == null)
                    continue;

                var subtype = definition.Id.SubtypeName ?? string.Empty;
                if (cores.ContainsKey(subtype))
                {
                    state.Cores++;
                    state.CoreSubtypes.Add(subtype);
                    if (string.Equals(subtype, core.SubtypeId, StringComparison.OrdinalIgnoreCase) && (state.MainCore == null || (member == grid && state.MainCore.CubeGrid != grid)))
                        state.MainCore = block;
                }
                else if (block.FatBlock is MyShipController controller && (cockpit == null || controller.IsMainCockpit))
                {
                    cockpit = block;
                }
            }
        }

        if (!state.HasCore)
            state.MainCore = null;
        state.Reference = state.MainCore ?? cockpit;

        var owner = (state.MainCore?.CubeGrid ?? grid).BigOwners.FirstOrDefault();
        state.Ignored = owner == 0 || (state.AdminBypass && owner == MySession.Static?.LocalPlayerId);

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
                Max = used.Max,
                Punishment = data.PunishmentType,
                Hidden = data.LimitVisibility == 2,
                OnlyNearLimit = data.LimitVisibility == 1,
                Directions = (data.AllowedDirections ?? Array.Empty<int>()).Contains((int)CoreDirection.Any)
                    ? Array.Empty<CoreDirection>()
                    : (data.AllowedDirections ?? Array.Empty<int>()).Select(direction => (CoreDirection)direction).ToArray(),
                MaxPerDirection = data.MaxCountPerDirection,
            };

            foreach (var budget in data.DirectionBudgets ?? Array.Empty<ScfDirectionBudget>())
            {
                if (budget != null && budget.Direction is >= 0 and < 6)
                    limit.Budgets[(CoreDirection)budget.Direction] = budget.MaxCount;
            }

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

            // Which block types count toward a limit only changes with the configuration
            var cacheKey = $"{core.SubtypeId}\n{core.UniqueName}\n{data.Name}";
            if (!MatchCache.TryGetValue(cacheKey, out limit.Matched))
                MatchCache[cacheKey] = limit.Matched = new Dictionary<MyDefinitionId, ScfBlockType>();

            foreach (var pair in counts)
                limit.Current += pair.Value * limit.WeightOf(pair.Key);

            if (limit.HasBudgets && state.Reference != null)
            {
                foreach (var block in state.Reference.CubeGrid.GetBlocks())
                {
                    var match = limit.Match(block.BlockDefinition.Id);
                    if (match != null && match.CountWeight > 0)
                        limit.PerDirection[(int)FacingOf(state.Reference.Orientation, block.Orientation, match.PrimaryDirection)] += match.CountWeight;
                }
            }

            state.Limits.Add(limit);
        }

        state.Key = $"{state.ClassName} {state.Cores} {state.Deactivated} {state.AdminBypass} {state.Ignored} {state.Blocks} {state.MaxBlocks} {state.Pcu} {state.MaxPcu} {state.Mass:0} " +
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

    /// <summary>The world directions a block's forward and up point to, turned as <paramref name="orientation"/> on the grid.</summary>
    public static (Vector3D Forward, Vector3D Up) WorldAxes(MyCubeGrid grid, MyBlockOrientation orientation)
    {
        var world = grid.WorldMatrix;
        return (Vector3D.TransformNormal((Vector3D)Base6Directions.GetVector(orientation.Forward), world),
            Vector3D.TransformNormal((Vector3D)Base6Directions.GetVector(orientation.Up), world));
    }
}
