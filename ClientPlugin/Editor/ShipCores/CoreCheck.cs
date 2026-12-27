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
    Budget,
    Limit,
    Blocks,
    Pcu,
    Mass,

    /// <summary>A core turned another way than the main core.</summary>
    CoreTurn,

    /// <summary>A core of another class than the group's cores.</summary>
    CoreClass,

    /// <summary>A core past the class's backup cores.</summary>
    BackupCores,
}

/// <summary>Why the mod would refuse a block, if it would.</summary>
public readonly struct Refusal
{
    public static readonly Refusal None = default;

    public readonly RefusalKind Kind;
    public readonly CoreLimit Limit;
    public readonly CoreDirection Facing;
    public readonly double Max;

    /// <summary>For <see cref="RefusalKind.CoreClass"/>: the class of the block, and the class of the group's cores.</summary>
    public readonly string Placed;

    public readonly string Other;

    public Refusal(RefusalKind kind, CoreLimit limit = null, CoreDirection facing = CoreDirection.Any, double max = 0, string placed = null, string other = null)
    {
        Kind = kind;
        Limit = limit;
        Facing = facing;
        Max = max;
        Placed = placed;
        Other = other;
    }

    public bool Refused => Kind != RefusalKind.None;

    /// <summary>The core rules, which the mod applies even while the limits are off.</summary>
    public bool Always => Kind is RefusalKind.CoreTurn or RefusalKind.CoreClass or RefusalKind.BackupCores;

    /// <summary>The reason as a player reads it, such as "Point Defense Cannons: limit of 8 reached".</summary>
    public string Text(CoreState state) => Kind switch
    {
        RefusalKind.Facing => $"{Limit.Name}: must face {CoreText.Directions(Limit.Directions)}",
        RefusalKind.Subgrid => $"{Limit.Name}: not allowed on subgrids",
        RefusalKind.Budget => $"{Limit.Name}: limit of {CoreText.Number(Max)} facing {CoreText.Direction(Facing)} reached",
        RefusalKind.Limit => Limit.Max <= 0 ? $"{Limit.Name}: not allowed on {CoreText.Article(state.ClassName)}" : $"{Limit.Name}: limit of {CoreText.Number(Limit.Max)} reached",
        RefusalKind.Blocks => $"Blocks: limit of {Max:N0} reached",
        RefusalKind.Pcu => $"PCU: limit of {Max:N0} reached",
        RefusalKind.Mass => $"Mass: limit of {CoreText.Mass(Max)} reached",
        RefusalKind.CoreTurn => "Backup cores: must be turned the same way as the main core",
        RefusalKind.CoreClass => $"{Placed} core: the grid has {CoreText.Article(Other)} core",
        RefusalKind.BackupCores => $"Backup cores: limit of {Max:N0} reached",
        _ => string.Empty,
    };
}

/// <summary>
/// Blocks added one at a time against what is left of the group's limits, in the order the mod checks a block it
/// is given. A core first has to pass the core rules, which apply even while the limits are off: turned the same way
/// as the main core, no other class in the group, and room for another backup core. Other blocks first have to fit
/// the block, PCU and mass caps. Then each block limit the block counts toward in turn: the direction it faces, the
/// most that may face that way, and the most there may be. A refused block uses nothing up.
/// </summary>
public sealed class CoreBudget
{
    private const double Epsilon = 1e-6;
    private const double SameTurn = 0.999999;

    private readonly CoreState state;
    private readonly Dictionary<CoreLimit, double> used = new Dictionary<CoreLimit, double>();
    private readonly Dictionary<CoreLimit, double[]> perDirection = new Dictionary<CoreLimit, double[]>();
    private readonly HashSet<string> coreSubtypes;
    private int blocks;
    private double pcu;
    private double mass;
    private int cores;
    private int maxBackupCores;
    private (Vector3D Forward, Vector3D Up)? main;

    public CoreBudget(CoreState state)
    {
        this.state = state;
        blocks = state.Blocks;
        pcu = state.Pcu;
        mass = state.Mass;
        cores = state.Cores;
        maxBackupCores = state.MaxBackupCores;
        coreSubtypes = new HashSet<string>(state.CoreSubtypes, StringComparer.OrdinalIgnoreCase);
        if (state.MainCore != null)
            main = CoreLimits.WorldAxes(state.MainCore.CubeGrid, state.MainCore.Orientation);
        foreach (var limit in state.Limits)
        {
            used[limit] = limit.Current;
            if (limit.HasBudgets)
                perDirection[limit] = (double[])limit.PerDirection.Clone();
        }
    }

    public Refusal Take(MyCubeBlockDefinition definition, MyBlockOrientation orientation, MyCubeGrid target)
    {
        if (definition == null)
            return Refusal.None;

        var refusal = CoreRule(definition, orientation, target);
        if (!refusal.Refused && state.Enforced)
            refusal = Check(definition, orientation, target);
        if (!refusal.Refused)
            Add(definition, orientation, target);
        return refusal;
    }

    /// <summary>
    /// Uses up the block whatever the limits say, as while they are off, and says why the mod would refuse it if
    /// they applied. For blocks that pass the core rules.
    /// </summary>
    public Refusal TakeAnyway(MyCubeBlockDefinition definition, MyBlockOrientation orientation, MyCubeGrid target)
    {
        if (definition == null)
            return Refusal.None;

        var refusal = Check(definition, orientation, target);
        Add(definition, orientation, target);
        return refusal;
    }

    /// <summary>
    /// Why the mod would refuse one more of the block on <paramref name="target"/>, turned to face a way it allows; also
    /// while the limits are off. Uses nothing up.
    /// </summary>
    public Refusal Peek(MyCubeBlockDefinition definition, MyCubeGrid target)
    {
        if (definition == null)
            return Refusal.None;

        var refusal = CoreRule(definition, null, target);
        return refusal.Refused ? refusal : Check(definition, null, target);
    }

    /// <summary>Uses up what one of the block counts, without a check and without a direction.</summary>
    public void Add(MyCubeBlockDefinition definition) => Add(definition, null, null);

    /// <summary>Gives back what one of the block counts, as when it is removed first.</summary>
    public void Release(MyCubeBlockDefinition definition, MyBlockOrientation orientation, MyCubeGrid target)
    {
        if (definition == null)
            return;

        var reference = state.Reference;
        foreach (var limit in state.Limits)
        {
            var match = limit.Match(definition.Id);
            if (match == null || match.CountWeight <= 0)
                continue;

            used[limit] -= match.CountWeight;
            if (reference != null && target == reference.CubeGrid && perDirection.TryGetValue(limit, out var counts))
                counts[(int)CoreLimits.FacingOf(reference.Orientation, orientation, match.PrimaryDirection)] -= match.CountWeight;
        }

        blocks--;
        pcu -= definition.PCU;
        mass -= definition.Mass;
        if (CoreLimits.CoreOf(definition) != null)
            cores = Math.Max(0, cores - 1);
    }

    private void Add(MyCubeBlockDefinition definition, MyBlockOrientation? orientation, MyCubeGrid target)
    {
        var reference = state.Reference;
        foreach (var limit in state.Limits)
        {
            var match = limit.Match(definition.Id);
            if (match == null || match.CountWeight <= 0)
                continue;

            used[limit] += match.CountWeight;
            if (orientation != null && reference != null && target == reference.CubeGrid && perDirection.TryGetValue(limit, out var counts))
                counts[(int)CoreLimits.FacingOf(reference.Orientation, orientation.Value, match.PrimaryDirection)] += match.CountWeight;
        }

        blocks++;
        pcu += definition.PCU;
        mass += definition.Mass;

        var core = CoreLimits.CoreOf(definition);
        if (core == null)
            return;

        // The first core of a group becomes its main core, and its class sets how many backups there may be
        if (cores == 0)
            maxBackupCores = core.MaxBackupCores;
        cores++;
        coreSubtypes.Add(definition.Id.SubtypeName ?? string.Empty);
        if (main == null && orientation != null && target != null)
            main = CoreLimits.WorldAxes(target, orientation.Value);
    }

    private Refusal CoreRule(MyCubeBlockDefinition definition, MyBlockOrientation? orientation, MyCubeGrid target)
    {
        var core = CoreLimits.CoreOf(definition);
        if (core == null)
            return Refusal.None;

        if (main is { } axes && orientation != null && target != null)
        {
            var (forward, up) = CoreLimits.WorldAxes(target, orientation.Value);
            if (Vector3D.Dot(forward, axes.Forward) < SameTurn || Vector3D.Dot(up, axes.Up) < SameTurn)
                return new Refusal(RefusalKind.CoreTurn);
        }

        var subtype = definition.Id.SubtypeName ?? string.Empty;
        var other = coreSubtypes.FirstOrDefault(existing => !string.Equals(existing, subtype, StringComparison.OrdinalIgnoreCase));
        if (other != null)
        {
            return new Refusal(RefusalKind.CoreClass, placed: core.UniqueName, other: CoreLimits.CoreOf(other)?.UniqueName ?? other);
        }

        // The mod counts the cores there are without the new one
        if (maxBackupCores > 0 && cores > maxBackupCores)
            return new Refusal(RefusalKind.BackupCores, max: maxBackupCores);

        return Refusal.None;
    }

    private Refusal Check(MyCubeBlockDefinition definition, MyBlockOrientation? orientation, MyCubeGrid target)
    {
        if (CoreLimits.CoreOf(definition) == null)
        {
            if (state.MaxBlocks > 0 && blocks + 1 > state.MaxBlocks)
                return new Refusal(RefusalKind.Blocks, max: state.MaxBlocks);
            if (state.MaxPcu > 0 && pcu + definition.PCU > state.MaxPcu)
                return new Refusal(RefusalKind.Pcu, max: state.MaxPcu);
            if (state.MaxMass > 0 && mass + definition.Mass > state.MaxMass)
                return new Refusal(RefusalKind.Mass, max: state.MaxMass);
        }

        var reference = state.Reference;
        foreach (var limit in state.Limits)
        {
            var match = limit.Match(definition.Id);
            if (match == null || match.CountWeight <= 0)
                continue;

            CoreDirection? facing = null;
            if (reference != null && (limit.HasDirections || limit.HasBudgets))
            {
                if (target != reference.CubeGrid)
                {
                    if (state.SubgridDirectionsBlocked)
                        return new Refusal(RefusalKind.Subgrid, limit);
                }
                else if (orientation != null)
                {
                    facing = CoreLimits.FacingOf(reference.Orientation, orientation.Value, match.PrimaryDirection);
                    if (limit.HasDirections && !limit.Directions.Contains(facing.Value))
                        return new Refusal(RefusalKind.Facing, limit, facing.Value);
                }
            }

            if (facing != null && perDirection.TryGetValue(limit, out var counts))
            {
                var max = limit.MaxFor(facing.Value);
                if (max >= 0 && counts[(int)facing.Value] + match.CountWeight > max + Epsilon)
                    return new Refusal(RefusalKind.Budget, limit, facing.Value, max);
            }

            if (used[limit] + match.CountWeight > limit.Max + Epsilon)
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
    public int BudgetFailed;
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

        if (BudgetFailed > 0 && Facings.Count == 1)
        {
            var facing = Facings.First();
            var full = $"Full facing {CoreText.Direction(facing)} ({CoreText.Number(Limit.MaxFor(facing))})";
            return Count == 1 ? full : $"{full}: {BudgetFailed} of {Count} won't be placed";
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
    public double AddMass;
    public int BlocksFailed;
    public int PcuFailed;
    public int MassFailed;
    public int Failed;

    /// <summary>The first block refused by the core rules, which apply even while the limits are off.</summary>
    public Refusal CoreRefusal;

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
            check.AddMass += definition.Mass;
            var result = attempt.Result;
            if (result.Refused)
            {
                check.Failed++;
                if (result.Kind == RefusalKind.Blocks)
                    check.BlocksFailed++;
                else if (result.Kind == RefusalKind.Pcu)
                    check.PcuFailed++;
                else if (result.Kind == RefusalKind.Mass)
                    check.MassFailed++;
                else if (result.Always && !check.CoreRefusal.Refused)
                    check.CoreRefusal = result;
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
                else if (result.Kind == RefusalKind.Budget)
                {
                    touch.BudgetFailed++;
                    touch.Facings.Add(result.Facing);
                }
            }

            if (!state.HasCore && check.MakesClass == null && !result.Refused)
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

    /// <summary>A mass in kg, or in t from 10 t up: "850 kg", "1,240 t".</summary>
    public static string Mass(double kg) =>
        kg >= 10000 ? $"{(kg / 1000).ToString("N0", CultureInfo.InvariantCulture)} t" : $"{kg.ToString("N0", CultureInfo.InvariantCulture)} kg";

    public static string Direction(CoreDirection direction) => direction.ToString().ToLowerInvariant();

    public static string Directions(IEnumerable<CoreDirection> directions) => string.Join(" or ", directions.Select(Direction));

    /// <summary>"a Corvette", "an Interceptor".</summary>
    public static string Article(string name) =>
        string.IsNullOrEmpty(name) ? "this class" : ("AEIOU".IndexOf(char.ToUpperInvariant(name[0])) >= 0 ? "an " : "a ") + name;
}
