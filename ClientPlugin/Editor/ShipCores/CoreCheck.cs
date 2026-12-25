using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Editor.ShipCores;

public enum RefusalKind
{
    None,
    Facing,
    Subgrid,
    Limit,
    Blocks,
    Pcu,
}

/// <summary>Why the mod would refuse a block, if it would.</summary>
public readonly struct Refusal
{
    public static readonly Refusal None = default;

    public readonly RefusalKind Kind;
    public readonly CoreLimit Limit;
    public readonly CoreDirection Facing;
    public readonly double Max;

    public Refusal(RefusalKind kind, CoreLimit limit = null, CoreDirection facing = CoreDirection.Any, double max = 0)
    {
        Kind = kind;
        Limit = limit;
        Facing = facing;
        Max = max;
    }

    public bool Refused => Kind != RefusalKind.None;

    /// <summary>The reason as a player reads it, such as "Point Defense Cannons: limit of 8 reached".</summary>
    public string Text(CoreState state) => Kind switch
    {
        RefusalKind.Facing => $"{Limit.Name}: must face {CoreText.Directions(Limit.Directions)}",
        RefusalKind.Subgrid => $"{Limit.Name}: not allowed on subgrids",
        RefusalKind.Limit => Limit.Max <= 0 ? $"{Limit.Name}: not allowed on {CoreText.Article(state.ClassName)}" : $"{Limit.Name}: limit of {CoreText.Number(Limit.Max)} reached",
        RefusalKind.Blocks => $"Blocks: limit of {Max:N0} reached",
        RefusalKind.Pcu => $"PCU: limit of {Max:N0} reached",
        _ => string.Empty,
    };
}

/// <summary>
/// Blocks added one at a time against what is left of the group's limits, in the order the mod checks a block it
/// is given: the block and PCU caps (not for cores), the directions, then the block limits. A refused block uses
/// nothing up.
/// </summary>
public sealed class CoreBudget
{
    private const double Epsilon = 1e-6;

    private readonly CoreState state;
    private readonly Dictionary<CoreLimit, double> used = new Dictionary<CoreLimit, double>();
    private int blocks;
    private double pcu;

    public CoreBudget(CoreState state)
    {
        this.state = state;
        blocks = state.Blocks;
        pcu = state.Pcu;
        foreach (var limit in state.Limits)
            used[limit] = limit.Current;
    }

    public Refusal Take(MyCubeBlockDefinition definition, MyBlockOrientation orientation, MyCubeGrid target)
    {
        if (definition == null)
            return Refusal.None;

        var refusal = state.Enforced ? Check(definition, orientation, target) : Refusal.None;
        if (!refusal.Refused)
            Add(definition);
        return refusal;
    }

    /// <summary>
    /// Uses up the block whatever the limits say, as while they are off, and says why the mod would refuse it if
    /// they applied.
    /// </summary>
    public Refusal TakeAnyway(MyCubeBlockDefinition definition, MyBlockOrientation orientation, MyCubeGrid target)
    {
        if (definition == null)
            return Refusal.None;

        var refusal = Check(definition, orientation, target);
        Add(definition);
        return refusal;
    }

    /// <summary>
    /// Why the mod would refuse one more of the block on <paramref name="target"/>, turned to face a way it allows; also
    /// while the limits are off. Uses nothing up.
    /// </summary>
    public Refusal Peek(MyCubeBlockDefinition definition, MyCubeGrid target) => definition == null ? Refusal.None : Check(definition, null, target);

    /// <summary>Uses up what one of the block counts, without a check.</summary>
    public void Add(MyCubeBlockDefinition definition)
    {
        foreach (var limit in state.Limits)
            used[limit] += limit.WeightOf(definition.Id);
        blocks++;
        pcu += definition.PCU;
    }

    private Refusal Check(MyCubeBlockDefinition definition, MyBlockOrientation? orientation, MyCubeGrid target)
    {
        if (CoreLimits.ClassOf(definition) == null)
        {
            if (state.MaxBlocks > 0 && blocks + 1 > state.MaxBlocks)
                return new Refusal(RefusalKind.Blocks, max: state.MaxBlocks);
            if (state.MaxPcu > 0 && pcu + definition.PCU > state.MaxPcu)
                return new Refusal(RefusalKind.Pcu, max: state.MaxPcu);
        }

        var reference = state.Reference;
        foreach (var limit in state.Limits)
        {
            if (!limit.HasDirections || reference == null)
                continue;

            var match = limit.Match(definition.Id);
            if (match == null || match.CountWeight <= 0)
                continue;

            if (target != reference.CubeGrid)
            {
                if (state.SubgridDirectionsBlocked)
                    return new Refusal(RefusalKind.Subgrid, limit);
                continue;
            }

            if (orientation == null)
                continue;

            var facing = CoreLimits.FacingOf(reference.Orientation, orientation.Value, match.PrimaryDirection);
            if (!limit.Directions.Contains(facing))
                return new Refusal(RefusalKind.Facing, limit, facing);
        }

        foreach (var limit in state.Limits)
        {
            var weight = limit.WeightOf(definition.Id);
            if (weight > 0 && used[limit] + weight > limit.Max + Epsilon)
                return new Refusal(RefusalKind.Limit, limit);
        }

        return Refusal.None;
    }
}

/// <summary>How a placement's blocks touch one limit.</summary>
public sealed class Touch
{
    public CoreLimit Limit;
    public double Added;

    /// <summary>The part of <see cref="Added"/> that will be placed.</summary>
    public double Accepted;

    public int Count;
    public int Failed;
    public int FacingFailed;
    public readonly HashSet<CoreDirection> Facings = new HashSet<CoreDirection>();

    /// <summary>A line under the limit's row about what won't be placed; empty when everything will.</summary>
    public string Note(CoreState state, int total)
    {
        if (Limit.Max <= 0 && Failed > 0)
            return $"Not allowed on {CoreText.Article(state.ClassName)}";
        if (FacingFailed > 0)
        {
            var need = $"Must face {CoreText.Directions(Limit.Directions)}";
            return Count == 1 && Facings.Count == 1 ? $"{need} (faces {CoreText.Direction(Facings.First())})" : $"{need}: {FacingFailed} of {Count} won't be placed";
        }

        if (Failed > 0)
            return total == 1 ? "Won't be placed" : $"{Failed} of {Count} won't be placed";
        return string.Empty;
    }
}

/// <summary>One block a placement adds: an original or a symmetric copy of one, and what the mod would say.</summary>
public sealed class Attempt
{
    public MyCubeBlockDefinition Definition;
    public MyBlockOrientation Orientation;
    public BoundingBoxI Cells;

    /// <summary>The original this copies, by index; -1 for an original.</summary>
    public int Source = -1;

    public Refusal Result;
}

/// <summary>A placement checked against the group's limits as the blocks would be added, one at a time.</summary>
public sealed class CoreCheck
{
    public CoreState State;
    public MyCubeGrid Grid;
    public List<Attempt> Attempts;
    public readonly List<Touch> Touched = new List<Touch>();
    public int AddBlocks;
    public double AddPcu;
    public int BlocksFailed;
    public int PcuFailed;
    public int Failed;

    /// <summary>The class a grid without a core becomes with this placement; null otherwise.</summary>
    public string MakesClass;

    public int Total => Attempts.Count;

    public Touch TouchOf(CoreLimit limit) => Touched.FirstOrDefault(touch => touch.Limit.Name == limit.Name);

    /// <summary>
    /// Checks the blocks in order. The originals of a line or plane are placed together or not at all, and the copies
    /// are made from the placed originals only, so a refused original takes its copies with it.
    /// </summary>
    public static CoreCheck Run(CoreState state, MyCubeGrid grid, List<Attempt> attempts)
    {
        var check = new CoreCheck { State = state, Grid = grid, Attempts = attempts };
        var budget = new CoreBudget(state);
        var originals = attempts.Where(attempt => attempt.Source < 0).ToList();
        if (originals.Count > 1)
        {
            // An area: the builder places all of it or none
            var trial = new CoreBudget(state);
            var refusal = originals.Select(attempt => trial.Take(attempt.Definition, attempt.Orientation, grid)).FirstOrDefault(result => result.Refused);
            if (refusal.Refused)
            {
                foreach (var attempt in attempts)
                    attempt.Result = refusal;
            }
        }

        foreach (var attempt in attempts)
        {
            if (attempt.Result.Refused)
                continue;

            attempt.Result = attempt.Source >= 0 && attempts[attempt.Source].Result.Refused
                ? attempts[attempt.Source].Result
                : budget.Take(attempt.Definition, attempt.Orientation, grid);
        }

        foreach (var attempt in attempts)
        {
            var definition = attempt.Definition;
            check.AddBlocks++;
            check.AddPcu += definition.PCU;
            var result = attempt.Result;
            if (result.Refused)
            {
                check.Failed++;
                if (result.Kind == RefusalKind.Blocks)
                    check.BlocksFailed++;
                else if (result.Kind == RefusalKind.Pcu)
                    check.PcuFailed++;
            }

            foreach (var limit in state.Limits)
            {
                var match = limit.Match(definition.Id);
                if (match == null || match.CountWeight <= 0)
                    continue;

                var touch = check.TouchOf(limit);
                if (touch == null)
                    check.Touched.Add(touch = new Touch { Limit = limit });
                touch.Added += match.CountWeight;
                touch.Count++;
                if (!result.Refused)
                    touch.Accepted += match.CountWeight;
                if (!result.Refused || result.Limit != limit)
                    continue;

                touch.Failed++;
                if (result.Kind == RefusalKind.Facing)
                {
                    touch.FacingFailed++;
                    touch.Facings.Add(result.Facing);
                }
            }

            if (!state.HasCore && check.MakesClass == null)
                check.MakesClass = CoreLimits.ClassOf(definition);
        }

        return check;
    }
}

/// <summary>Numbers and words as the core panel writes them.</summary>
public static class CoreText
{
    /// <summary>Whole numbers with separators, others with up to two decimals: weights can be 0.25.</summary>
    public static string Number(double value)
    {
        var rounded = Math.Round(value, 2);
        return Math.Abs(rounded - Math.Round(rounded)) < 1e-9 ? rounded.ToString("N0", CultureInfo.InvariantCulture) : rounded.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public static string Direction(CoreDirection direction) => direction.ToString().ToLowerInvariant();

    public static string Directions(IEnumerable<CoreDirection> directions) => string.Join(" or ", directions.Select(Direction));

    /// <summary>"a Corvette", "an Interceptor".</summary>
    public static string Article(string name) =>
        string.IsNullOrEmpty(name) ? "this class" : ("AEIOU".IndexOf(char.ToUpperInvariant(name[0])) >= 0 ? "an " : "a ") + name;
}
