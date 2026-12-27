using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Definitions;
using VRageMath;

namespace ClientPlugin.Editor.ShipCores;

public enum MarkKind
{
    None,

    /// <summary>One more fits, and then a limit is full.</summary>
    Last,

    /// <summary>One more would be refused.</summary>
    Refused,

    /// <summary>One more goes over a limit, and is placed anyway because the limits are off.</summary>
    Over,
}

/// <summary>What one more of a block would do to the focused group's core limits, with the tooltip lines that say so.</summary>
public sealed class BlockMark
{
    public static readonly BlockMark None = new BlockMark();

    public MarkKind Kind;

    /// <summary>What one block costs toward each limit it counts toward, and how much of the limit is used.</summary>
    public readonly List<(string Cost, string Limit, string Used)> Rows = new List<(string, string, string)>();

    public readonly List<(string Text, Color Color)> Lines = new List<(string, Color)>();

    /// <summary>The block's tooltip: its name, then the limits it counts toward and what one more would do.</summary>
    public Tooltip Tooltip(string name)
    {
        if (Rows.Count == 0 && Lines.Count == 0)
            return name;

        var tooltip = new Tooltip(name, Rows.ToArray());
        tooltip.Lines.AddRange(Lines);
        return tooltip;
    }
}

/// <summary>
/// Marks the block tiles of the palette and the toolbar by what one more of the block would do on the focused grid
/// under the Ship Core Framework's limits: a red icon and bar where it would be refused, a red bar alone where it goes
/// over a limit while the limits are off, and an amber bar where it is the last that fits.
/// </summary>
public static class BlockMarks
{
    /// <summary>The icon tint of a refused block: the game's own, which its production screen uses for missing items.</summary>
    public static readonly Vector4 RefusedIconMask = new Vector4(1f, 0.5f, 0.5f, 1f);

    private static CoreState state;
    private static readonly Dictionary<MyCubeBlockDefinition, BlockMark> Marks = new Dictionary<MyCubeBlockDefinition, BlockMark>();

    /// <summary>Once per frame, with the focused grid's state: null without the mod or a grid in focus.</summary>
    public static void Update(CoreState current)
    {
        if (current == null || state == null || current.Grid != state.Grid || current.Key != state.Key)
            Marks.Clear();
        state = current;
    }

    public static void Clear()
    {
        state = null;
        Marks.Clear();
    }

    /// <summary>The mark of a tile's block, in the size of the focused grid like a pick from the tile gives.</summary>
    public static BlockMark Of(MyCubeBlockDefinition tileBlock)
    {
        if (state == null || tileBlock == null)
            return BlockMark.None;

        if (!Marks.TryGetValue(tileBlock, out var mark))
        {
            var block = BuilderBlocks.InSize(tileBlock, state.Grid.GridSizeEnum);
            Marks[tileBlock] = mark = block == null ? BlockMark.None : Mark(block);
        }

        return mark;
    }

    private static BlockMark Mark(MyCubeBlockDefinition block)
    {
        var mark = new BlockMark();
        var counted = new List<CoreLimit>();
        foreach (var limit in state.Limits)
        {
            var weight = limit.WeightOf(block.Id);
            if (weight <= 0 || limit.Hidden)
                continue;

            counted.Add(limit);
            mark.Rows.Add(($"+{CoreText.Number(weight)}", limit.Name, $"{CoreText.Number(limit.Current)} / {CoreText.Number(limit.Max)}"));
        }

        var facing = counted.Where(limit => limit.HasDirections && limit.Max > 0).ToList();
        foreach (var limit in facing)
            mark.Lines.Add(($"{(facing.Count == 1 ? "Must" : $"{limit.Name}: must")} face {CoreText.Directions(limit.Directions)}", Theme.TextDim));
        if (state.MainCore != null && CoreLimits.CoreOf(block) != null)
            mark.Lines.Add(("Must be turned the same way as the main core", Theme.TextDim));

        var budget = new CoreBudget(state);
        var refusal = budget.Peek(block, state.Grid);
        if (refusal.Refused)
        {
            var refused = state.Enforced || refusal.Always;
            mark.Kind = refused ? MarkKind.Refused : MarkKind.Over;
            AddCap(mark, refusal, block);
            mark.Lines.Add((Verdict(refusal, counted.Count, refused), Theme.Bad));
            return mark;
        }

        budget.Add(block);
        var next = budget.Peek(block, state.Grid);
        if (next.Kind is RefusalKind.Limit or RefusalKind.Blocks or RefusalKind.Pcu or RefusalKind.Mass or RefusalKind.BackupCores)
        {
            mark.Kind = MarkKind.Last;
            AddCap(mark, next, block);
            mark.Lines.Add(("Room for 1 more", Theme.Warning));
        }

        return mark;
    }

    private static string Verdict(Refusal refusal, int counted, bool refused)
    {
        if (refusal.Kind == RefusalKind.Subgrid)
            return "Not allowed on subgrids";
        if (refusal.Kind == RefusalKind.Limit && refusal.Limit.Max <= 0)
            return $"Not allowed on {CoreText.Article(state.ClassName)}";
        if (refusal.Kind == RefusalKind.CoreClass)
            return $"Won't be placed: the grid has {CoreText.Article(refusal.Other)} core";

        // A block limit is named only when the rows don't make it plain which it is
        var which = refusal.Kind switch
        {
            RefusalKind.Blocks => "the block count limit",
            RefusalKind.Pcu => "the PCU limit",
            RefusalKind.Mass => "the mass limit",
            RefusalKind.BackupCores => "the backup core limit",
            _ when counted != 1 || refusal.Limit.Hidden => $"the {refusal.Limit.Name} limit",
            _ => "the limit",
        };
        return refused ? $"Won't be placed: over {which}" : $"It would go over {which}";
    }

    private static void AddCap(BlockMark mark, Refusal refusal, MyCubeBlockDefinition block)
    {
        if (refusal.Kind == RefusalKind.Blocks)
            mark.Rows.Add(("+1", "Blocks", $"{state.Blocks:N0} / {state.MaxBlocks:N0}"));
        else if (refusal.Kind == RefusalKind.Pcu)
            mark.Rows.Add(($"+{block.PCU:N0}", "PCU", $"{state.Pcu:N0} / {state.MaxPcu:N0}"));
        else if (refusal.Kind == RefusalKind.Mass)
            mark.Rows.Add(($"+{CoreText.Mass(block.Mass)}", "Mass", $"{CoreText.Mass(state.Mass)} / {CoreText.Mass(state.MaxMass)}"));
        else if (refusal.Kind == RefusalKind.BackupCores)
            mark.Rows.Add(("+1", "Backup cores", $"{Math.Max(0, state.Cores - 1):N0} / {state.MaxBackupCores:N0}"));
    }

    /// <summary>The mask to draw a tile's icons with.</summary>
    public static Vector4 IconMask(MarkKind kind) => kind == MarkKind.Refused ? RefusedIconMask : Vector4.One;

    /// <summary>
    /// Over a tile, after it is drawn with <see cref="IconMask"/>: a bar along the bottom, red where one more would be
    /// refused or go over a limit, amber on the last. Only the bottom edge, which the toolbar's slots keep square.
    /// </summary>
    public static void Draw(Ui ui, RectangleF tile, MarkKind kind)
    {
        if (kind == MarkKind.None)
            return;

        var bar = Math.Max(2f, (float)Math.Round(ui.Px(3)));
        ui.Fill(new RectangleF(tile.X, tile.Bottom - bar, tile.Width, bar), kind == MarkKind.Last ? Theme.Warning : Theme.Bad);
    }
}
