using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Editor.ShipCores;

/// <summary>A block the mod's whole-group check punishes, and why.</summary>
public readonly struct PassHit
{
    public readonly MySlimBlock Block;
    public readonly CoreLimit Limit;

    /// <summary><see cref="RefusalKind.Facing"/>, <see cref="RefusalKind.Subgrid"/>, <see cref="RefusalKind.Budget"/> or <see cref="RefusalKind.Limit"/>.</summary>
    public readonly RefusalKind Kind;

    public readonly CoreDirection Facing;

    public PassHit(MySlimBlock block, CoreLimit limit, RefusalKind kind, CoreDirection facing = CoreDirection.Any)
    {
        Block = block;
        Limit = limit;
        Kind = kind;
        Facing = facing;
    }

    /// <summary>The punishment changes the block: shutting off a block that is off already, or can't be, doesn't.</summary>
    public bool Changes => Limit.Punishment switch
    {
        0 => Block.FatBlock is MyFunctionalBlock { Enabled: true },
        1 => Block.Integrity > Block.MaxIntegrity * 0.5f,
        _ => true,
    };

    public Refusal Reason => new Refusal(Kind, Limit, Facing, Kind == RefusalKind.Budget ? Limit.MaxFor(Facing) : 0);
}

/// <summary>
/// What the Ship Core Framework does when it checks a group whole, as it does after blocks are moved within a grid (a
/// move or a turn, and their undo) or merged into one (a paste): every block facing a way its limit doesn't allow,
/// beyond the most that may face one way, or beyond the limit gets the limit's punishment. Of the blocks over a limit,
/// the lightest go first, then by grid and cell. Worked out for the blocks turned as they would be afterwards.
/// </summary>
public static class CorePass
{
    private const double Epsilon = 1e-6;

    /// <summary>
    /// The blocks the check punishes. <paramref name="orientationOf"/> gives each block's orientation afterwards,
    /// <paramref name="positionOf"/> its position, both as now when null.
    /// </summary>
    public static List<PassHit> Run(CoreState state, Func<MySlimBlock, MyBlockOrientation> orientationOf = null, Func<MySlimBlock, Vector3I> positionOf = null)
    {
        orientationOf ??= block => block.Orientation;
        positionOf ??= block => block.Position;
        var hits = new List<PassHit>();
        var reference = state.Reference;
        var referenceOrientation = reference == null ? default : orientationOf(reference);
        foreach (var limit in state.Limits)
        {
            var members = Members(state, limit);
            if (members.Count == 0)
                continue;

            var punished = new HashSet<MySlimBlock>();
            var candidates = new List<(MySlimBlock Block, double Weight)>();
            var byDirection = new List<(MySlimBlock Block, double Weight)>[6];
            var perDirection = new double[6];
            var total = 0.0;
            foreach (var (block, match) in members)
            {
                total += match.CountWeight;
                var onReference = reference != null && block.CubeGrid == reference.CubeGrid;
                var facing = onReference ? CoreLimits.FacingOf(referenceOrientation, orientationOf(block), match.PrimaryDirection) : CoreDirection.Any;
                if (limit.HasBudgets && onReference)
                    perDirection[(int)facing] += match.CountWeight;

                if (reference != null && (limit.HasDirections || limit.HasBudgets) && !onReference && state.SubgridDirectionsBlocked)
                {
                    hits.Add(new PassHit(block, limit, RefusalKind.Subgrid));
                    punished.Add(block);
                    continue;
                }

                if (onReference && limit.HasDirections && !limit.Directions.Contains(facing))
                {
                    hits.Add(new PassHit(block, limit, RefusalKind.Facing, facing));
                    punished.Add(block);
                    continue;
                }

                candidates.Add((block, match.CountWeight));
                if (limit.HasBudgets && onReference)
                    (byDirection[(int)facing] ??= new List<(MySlimBlock, double)>()).Add((block, match.CountWeight));
            }

            Comparison<(MySlimBlock Block, double Weight)> order = (a, b) =>
            {
                var compare = a.Weight.CompareTo(b.Weight);
                if (compare != 0)
                    return compare;
                compare = a.Block.CubeGrid.EntityId.CompareTo(b.Block.CubeGrid.EntityId);
                if (compare != 0)
                    return compare;
                var pa = positionOf(a.Block);
                var pb = positionOf(b.Block);
                return pa.X != pb.X ? pa.X.CompareTo(pb.X) : pa.Y != pb.Y ? pa.Y.CompareTo(pb.Y) : pa.Z.CompareTo(pb.Z);
            };

            var budgetWeight = 0.0;
            if (limit.HasBudgets)
            {
                for (var direction = 0; direction < 6; direction++)
                {
                    var max = limit.MaxFor((CoreDirection)direction);
                    var over = perDirection[direction] - max;
                    if (max < 0 || over <= Epsilon || byDirection[direction] == null)
                        continue;

                    byDirection[direction].Sort(order);
                    foreach (var (block, weight) in byDirection[direction])
                    {
                        if (over <= Epsilon)
                            break;
                        if (!punished.Add(block))
                            continue;

                        hits.Add(new PassHit(block, limit, RefusalKind.Budget, (CoreDirection)direction));
                        budgetWeight += weight;
                        over -= weight;
                    }
                }
            }

            var excess = total - limit.Max - budgetWeight;
            if (total <= limit.Max + Epsilon || excess <= Epsilon)
                continue;

            candidates.Sort(order);
            foreach (var (block, weight) in candidates)
            {
                if (excess <= Epsilon)
                    break;
                if (punished.Contains(block))
                    continue;

                hits.Add(new PassHit(block, limit, RefusalKind.Limit));
                excess -= weight;
            }
        }

        return hits;
    }

    private static readonly Dictionary<CoreState, Dictionary<CoreLimit, List<(MySlimBlock, ScfBlockType)>>> MemberCache =
        new Dictionary<CoreState, Dictionary<CoreLimit, List<(MySlimBlock, ScfBlockType)>>>();

    /// <summary>The group's blocks that count toward the limit, with the type they match.</summary>
    public static List<(MySlimBlock Block, ScfBlockType Match)> Members(CoreState state, CoreLimit limit)
    {
        if (!MemberCache.TryGetValue(state, out var byLimit))
        {
            if (MemberCache.Count > 4)
                MemberCache.Clear();
            MemberCache[state] = byLimit = new Dictionary<CoreLimit, List<(MySlimBlock, ScfBlockType)>>();
            foreach (var each in state.Limits)
                byLimit[each] = new List<(MySlimBlock, ScfBlockType)>();
            foreach (var grid in state.GroupGrids)
            {
                foreach (var block in grid.GetBlocks())
                {
                    foreach (var each in state.Limits)
                    {
                        var match = each.Match(block.BlockDefinition.Id);
                        if (match != null && match.CountWeight > 0)
                            byLimit[each].Add((block, match));
                    }
                }
            }
        }

        return byLimit.TryGetValue(limit, out var members) ? members : new List<(MySlimBlock, ScfBlockType)>();
    }

    /// <summary>"shuts off 2 blocks and removes 1 block", for the hits that change their block; empty when none do.</summary>
    public static string Effect(IEnumerable<PassHit> hits)
    {
        var changed = hits.Where(hit => hit.Changes).GroupBy(hit => hit.Block).Select(group => group.First()).ToList();
        var parts = new List<string>();
        var off = changed.Count(hit => hit.Limit.Punishment == 0);
        var damaged = changed.Count(hit => hit.Limit.Punishment == 1);
        var removed = changed.Count(hit => hit.Limit.Punishment is 2 or 4);
        var exploded = changed.Count(hit => hit.Limit.Punishment == 3);
        if (off > 0)
            parts.Add($"shuts off {Counts.Blocks(off)}");
        if (damaged > 0)
            parts.Add($"damages {Counts.Blocks(damaged)}");
        if (removed > 0)
            parts.Add($"removes {Counts.Blocks(removed)}");
        if (exploded > 0)
            parts.Add($"blows up {Counts.Blocks(exploded)}");
        return parts.Count switch
        {
            0 => string.Empty,
            1 => parts[0],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[parts.Count - 1],
        };
    }
}

/// <summary>
/// A move or turn of blocks within their grid, checked against the core rules. The mod takes moved blocks out and
/// puts them back, so it checks the whole group afterwards (<see cref="CorePass"/>): blocks the move turns to a way
/// their limit doesn't allow are punished, and so is every block that breaks a limit already. A core turned another
/// way than the main core is removed, even while the limits are off.
/// </summary>
public sealed class MoveCoreCheck
{
    /// <summary>Why the mod would punish blocks because of the move, if it would.</summary>
    public Refusal Refusal = Refusal.None;

    /// <summary>The blocks the move makes break a rule, by where they would be.</summary>
    public readonly List<MySlimBlock> Breaking = new List<MySlimBlock>();

    /// <summary>The blocks that break a limit already, which the check after the move punishes too.</summary>
    public readonly List<PassHit> Already = new List<PassHit>();

    /// <summary>The move is refused: the mod would punish what it moves or turns.</summary>
    public bool Refused => Refusal.Refused && (Refusal.Always || State.Punishes);

    /// <summary>What applying it does to blocks that break a limit already; empty when nothing changes.</summary>
    public string Effect => State.Punishes ? CorePass.Effect(Already) : string.Empty;

    public CoreState State;

    public static MoveCoreCheck Run(CoreState state, MyCubeGrid grid, IReadOnlyList<(MySlimBlock Block, MatrixI Transform)> moves)
    {
        var check = new MoveCoreCheck { State = state };
        var turned = new Dictionary<MySlimBlock, MatrixI>();
        foreach (var (block, transform) in moves)
            turned[block] = transform;

        MyBlockOrientation OrientationOf(MySlimBlock block)
        {
            if (!turned.TryGetValue(block, out var transform))
                return block.Orientation;
            var orientation = block.Orientation;
            return MatrixI.Transform(ref orientation, ref transform);
        }

        Vector3I PositionOf(MySlimBlock block) => turned.TryGetValue(block, out var transform) ? Vector3I.Transform(block.Position, transform) : block.Position;

        // Cores must all stay turned the same way as each other
        var cores = state.GroupGrids.SelectMany(member => member.GetFatBlocks()).Where(fat => CoreLimits.CoreOf(fat.BlockDefinition) != null).Select(fat => fat.SlimBlock).ToList();
        var main = state.MainCore != null ? CoreLimits.WorldAxes(state.MainCore.CubeGrid, OrientationOf(state.MainCore)) : ((Vector3D, Vector3D)?)null;
        foreach (var core in cores)
        {
            if (main == null || core == state.MainCore)
                continue;

            var (forward, up) = CoreLimits.WorldAxes(core.CubeGrid, OrientationOf(core));
            if (Vector3D.Dot(forward, main.Value.Item1) < 0.999999 || Vector3D.Dot(up, main.Value.Item2) < 0.999999)
            {
                check.Breaking.Add(turned.ContainsKey(core) ? core : state.MainCore);
                if (!check.Refusal.Refused)
                    check.Refusal = new Refusal(RefusalKind.CoreTurn);
            }
        }

        var before = new HashSet<(MySlimBlock, string)>(CorePass.Run(state).Where(hit => hit.Kind != RefusalKind.Limit).Select(hit => (hit.Block, hit.Limit.Name)));
        foreach (var hit in CorePass.Run(state, OrientationOf, PositionOf))
        {
            // Counts don't change with a move, so a block over a count limit is over it already
            if (hit.Kind == RefusalKind.Limit || before.Contains((hit.Block, hit.Limit.Name)))
            {
                check.Already.Add(hit);
                continue;
            }

            check.Breaking.Add(hit.Block);
            if (!check.Refusal.Refused)
                check.Refusal = hit.Reason;
        }

        return check;
    }
}
