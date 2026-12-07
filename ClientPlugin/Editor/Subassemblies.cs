using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// A named set of blocks of one grid that is selected, moved, turned, copied, painted and removed as one, like a
/// single block. Subassemblies nest: one can hold others, which act as single blocks inside it.
/// </summary>
public sealed class Subassembly
{
    public Guid Id;

    /// <summary>The subassembly it is part of, <see cref="Guid.Empty"/> at the grid's top level.</summary>
    public Guid Parent;

    public string Name;

    /// <summary>Its own blocks, by their min cell. The blocks of the subassemblies in it are theirs.</summary>
    public HashSet<Vector3I> Members = new HashSet<Vector3I>();

    public Subassembly Clone() => new Subassembly { Id = Id, Parent = Parent, Name = Name, Members = new HashSet<Vector3I>(Members) };
}

/// <summary>
/// The subassemblies of each grid, kept in the grid's mod storage (<see cref="GridStorage"/>). Every change goes
/// through <see cref="Edit"/>, which lets the undo history note the grid's subassemblies before the step that changes
/// them, so they are undone with that step: a removed block leaves its subassembly, a paste brings its own, a move
/// keeps them (the move moves their cells).
/// <para>
/// One subassembly can be opened to work inside it (<see cref="Open"/>). Then its own blocks act one by one, the
/// subassemblies in it act as single blocks, and blocks added to its grid join it. Blocks outside it act as they do
/// at the grid's top level.
/// </para>
/// </summary>
public static class Subassemblies
{
    public static readonly Guid Key = new Guid("5f3c8a8e-3b1d-4c55-9a4e-5d7b2c1e9f01");

    // The stored text starts with this, so the format can change later. "1" had no parents.
    private const string FormatVersion = "2";

    // Deeper than this is a broken parent chain
    private const int MaxDepth = 64;

    private static readonly GridStorageEntry<List<Subassembly>> Entry = new GridStorageEntry<List<Subassembly>>(Key, Parse, Serialize);

    // The number of blocks each grid had when its members were last checked
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MyCubeGrid, StrongBox<int>> Checked =
        new System.Runtime.CompilerServices.ConditionalWeakTable<MyCubeGrid, StrongBox<int>>();

    private sealed class StrongBox<TValue>
    {
        public TValue Value;
    }

    /// <summary>Counts changes to any grid's subassemblies, and to the opened one, so panels notice them.</summary>
    public static int Version { get; private set; }

    /// <summary>
    /// The subassemblies of the grid. Members whose block isn't there any more (a split took it, or something
    /// failed to be added) are dropped when read, so a block built there later doesn't join. Dropping them changes
    /// the kept list only; the stored text follows when the game next saves the grid (<see cref="GridStorage.Flush"/>).
    /// </summary>
    public static IReadOnlyList<Subassembly> Of(MyCubeGrid grid)
    {
        if (grid == null)
            return Array.Empty<Subassembly>();

        var list = Entry.Get(grid);
        if (list.Count > 0)
            DropMissing(grid, list);
        return list;
    }

    private static void DropMissing(MyCubeGrid grid, List<Subassembly> list)
    {
        var box = Checked.GetOrCreateValue(grid);
        if (box.Value == grid.BlocksCount)
            return;

        box.Value = grid.BlocksCount;
        var dropped = 0;
        foreach (var subassembly in list)
            dropped += subassembly.Members.RemoveWhere(min => grid.GetCubeBlock(min)?.Min != min);

        if (dropped == 0)
            return;

        Prune(list);
        Store(grid, list);
    }

    public static Subassembly ById(MyCubeGrid grid, Guid id) => id == Guid.Empty ? null : Of(grid).FirstOrDefault(subassembly => subassembly.Id == id);

    /// <summary>The subassembly the block is a member of itself (the innermost one it is in), if any.</summary>
    public static Subassembly Find(MySlimBlock block)
    {
        if (block?.CubeGrid == null)
            return null;

        foreach (var subassembly in Of(block.CubeGrid))
        {
            if (subassembly.Members.Contains(block.Min))
                return subassembly;
        }

        return null;
    }

    /// <summary>The subassembly and the ones it is in, innermost first.</summary>
    public static List<Subassembly> Chain(MyCubeGrid grid, Subassembly subassembly)
    {
        var chain = new List<Subassembly>();
        for (var current = subassembly; current != null && chain.Count < MaxDepth; current = ById(grid, current.Parent))
            chain.Add(current);
        return chain;
    }

    public static IEnumerable<Subassembly> Children(MyCubeGrid grid, Subassembly subassembly) => Of(grid).Where(other => other.Parent == subassembly.Id);

    /// <summary>All its blocks: its own and those of the subassemblies in it, on the grid now.</summary>
    public static List<MySlimBlock> Blocks(MyCubeGrid grid, Subassembly subassembly)
    {
        var result = new List<MySlimBlock>();
        var list = Of(grid);
        var pending = new Stack<Subassembly>();
        var seen = new HashSet<Guid>();
        pending.Push(subassembly);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!seen.Add(current.Id))
                continue;

            AddDirect(grid, current, result);
            foreach (var child in list)
            {
                if (child.Parent == current.Id)
                    pending.Push(child);
            }
        }

        return result;
    }

    private static void AddDirect(MyCubeGrid grid, Subassembly subassembly, List<MySlimBlock> result)
    {
        foreach (var min in subassembly.Members)
        {
            var block = grid.GetCubeBlock(min);
            if (block != null && block.Min == min)
                result.Add(block);
        }
    }

    #region Opened subassembly

    private static MyCubeGrid openGrid;
    private static Guid openId;

    /// <summary>The subassembly being worked inside, null at the top level.</summary>
    public static Subassembly Opened => openGrid == null || openGrid.MarkedForClose ? null : ById(openGrid, openId);

    public static MyCubeGrid OpenedGrid => Opened != null ? openGrid : null;

    /// <summary>The id of the grid's opened subassembly, <see cref="Guid.Empty"/> when none is open there.</summary>
    public static Guid OpenIn(MyCubeGrid grid) => grid != null && grid == openGrid ? openId : Guid.Empty;

    /// <summary>Works inside the subassembly: its blocks act one by one, the subassemblies in it as single blocks.</summary>
    public static void Open(MyCubeGrid grid, Subassembly subassembly)
    {
        openGrid = subassembly == null ? null : grid;
        openId = subassembly?.Id ?? Guid.Empty;
        Version++;
    }

    /// <summary>Goes up one level, to the subassembly the opened one is in or the grid's top level. False if none was open.</summary>
    public static bool CloseOne()
    {
        var opened = Opened;
        if (opened == null)
        {
            CloseAll();
            return false;
        }

        Open(openGrid, ById(openGrid, opened.Parent));
        return true;
    }

    public static void CloseAll()
    {
        if (openGrid == null && openId == Guid.Empty)
            return;

        openGrid = null;
        openId = Guid.Empty;
        Version++;
    }

    /// <summary>Once per frame: lets go of an opened subassembly that is gone (removed, undone, its grid closed).</summary>
    public static void CheckOpened()
    {
        if (openGrid != null && Opened == null)
            CloseAll();
    }

    /// <summary>The opened subassembly and the ones it is in, outermost first.</summary>
    public static List<Subassembly> OpenedPath()
    {
        var opened = Opened;
        if (opened == null)
            return new List<Subassembly>();

        var chain = Chain(openGrid, opened);
        chain.Reverse();
        return chain;
    }

    /// <summary>The block is in the opened subassembly of its grid, or none is open there.</summary>
    public static bool IsInside(MySlimBlock block)
    {
        var open = OpenIn(block?.CubeGrid);
        if (open == Guid.Empty)
            return true;

        var subassembly = Find(block);
        return subassembly != null && Chain(block.CubeGrid, subassembly).Any(other => other.Id == open);
    }

    #endregion

    #region Picking

    /// <summary>
    /// The subassembly the block acts as part of: in the opened subassembly, the outermost one in it that holds the
    /// block; elsewhere the outermost one. Null when the block acts on its own.
    /// </summary>
    public static Subassembly UnitOf(MySlimBlock block)
    {
        var subassembly = Find(block);
        if (subassembly == null)
            return null;

        var chain = Chain(block.CubeGrid, subassembly);
        var open = OpenIn(block.CubeGrid);
        if (open != Guid.Empty)
        {
            var index = chain.FindIndex(other => other.Id == open);
            if (index >= 0)
                return index == 0 ? null : chain[index - 1];
        }

        return chain[chain.Count - 1];
    }

    /// <summary>The block, or all blocks of the subassembly it acts as part of.</summary>
    public static List<MySlimBlock> Pick(MySlimBlock block) => Expand(new[] { block });

    /// <summary>The blocks, with every other block of the subassemblies they act as part of (<see cref="UnitOf"/>).</summary>
    public static List<MySlimBlock> Expand(IEnumerable<MySlimBlock> blocks)
    {
        var result = new HashSet<MySlimBlock>();
        var done = new HashSet<Subassembly>();
        foreach (var block in blocks)
        {
            if (!result.Add(block))
                continue;

            var unit = UnitOf(block);
            if (unit != null && done.Add(unit))
                result.UnionWith(Blocks(block.CubeGrid, unit));
        }

        return result.ToList();
    }

    /// <summary>The subassemblies of the grid that act as single blocks there and all of whose blocks are selected.</summary>
    public static List<Subassembly> WholeIn(Selection selection, MyCubeGrid grid)
    {
        var result = new List<Subassembly>();
        var seen = new HashSet<Subassembly>();
        foreach (var block in selection.Blocks)
        {
            if (block.CubeGrid != grid)
                continue;

            var unit = UnitOf(block);
            if (unit != null && seen.Add(unit) && Blocks(grid, unit).All(selection.Contains))
                result.Add(unit);
        }

        return result;
    }

    #endregion

    #region Changes

    /// <summary>
    /// Makes a subassembly of the blocks of one grid, as an undo step, in the opened subassembly (or at the top
    /// level). The subassemblies they act as part of go into it whole; the blocks on their own become its own.
    /// </summary>
    public static Subassembly Create(MyCubeGrid grid, IEnumerable<MySlimBlock> blocks)
    {
        var picked = blocks.Where(block => block.CubeGrid == grid && IsInside(block)).ToList();
        var units = picked.Select(UnitOf).Where(unit => unit != null).Select(unit => unit.Id).Distinct().ToList();
        var own = new HashSet<Vector3I>(picked.Where(block => UnitOf(block) == null).Select(block => block.Min));
        if (units.Count == 0 && own.Count == 0)
            return null;

        var context = OpenIn(grid);
        Subassembly created = null;
        Step("Make subassembly", () => Edit(grid, list =>
        {
            Claim(list, own);
            created = new Subassembly { Id = Guid.NewGuid(), Parent = context, Name = NextName(list), Members = own };
            list.Add(created);
            foreach (var unit in list.Where(other => units.Contains(other.Id)))
                unit.Parent = created.Id;
            Prune(list);
        }));
        return created;
    }

    /// <summary>
    /// Breaks the subassemblies up one level, as an undo step: their blocks and the subassemblies in them go to
    /// the subassembly they were in, or the top level.
    /// </summary>
    public static void Dissolve(MyCubeGrid grid, ICollection<Subassembly> subassemblies)
    {
        var ids = new HashSet<Guid>(subassemblies.Select(subassembly => subassembly.Id));
        Step(subassemblies.Count == 1 ? "Break up subassembly" : $"Break up {subassemblies.Count} subassemblies", () => Edit(grid, list =>
        {
            foreach (var target in list.Where(subassembly => ids.Contains(subassembly.Id)).ToList())
            {
                list.FirstOrDefault(other => other.Id == target.Parent)?.Members.UnionWith(target.Members);
                foreach (var child in list.Where(other => other.Parent == target.Id))
                    child.Parent = target.Parent;
                list.Remove(target);
            }

            Prune(list);
        }));
    }

    /// <summary>Renames the subassembly as an undo step.</summary>
    public static void Rename(MyCubeGrid grid, Subassembly subassembly, string name)
    {
        name = Clean(name);
        if (string.IsNullOrWhiteSpace(name) || name == subassembly.Name)
            return;

        Step($"Rename subassembly to {name}", () => Edit(grid, list =>
        {
            var target = list.FirstOrDefault(other => other.Id == subassembly.Id);
            if (target != null)
                target.Name = name;
        }));
    }

    /// <summary>
    /// Adds copies of subassemblies (for blocks that were copied there), with new ids. A copy whose parent isn't
    /// among them goes into the grid's opened subassembly, or the top level.
    /// </summary>
    public static void AddCopies(MyCubeGrid grid, IEnumerable<Subassembly> copies)
    {
        var added = copies.ToList();
        if (!added.Any(copy => copy.Members.Count > 0))
            return;

        var context = OpenIn(grid);
        Edit(grid, list =>
        {
            var ids = added.ToDictionary(copy => copy.Id, _ => Guid.NewGuid());
            foreach (var copy in added)
            {
                Claim(list, copy.Members);
                copy.Parent = ids.TryGetValue(copy.Parent, out var parent) ? parent : context;
                copy.Id = ids[copy.Id];
                list.Add(copy);
            }

            Prune(list);
        });
    }

    /// <summary>
    /// A block added to the grid by the user (placed, pasted, copied) joins the grid's opened subassembly, if it
    /// isn't in a subassembly already.
    /// </summary>
    internal static void Added(MyCubeGrid grid, MySlimBlock block)
    {
        var open = OpenIn(grid);
        if (open == Guid.Empty || grid.IsBlockTrasferInProgress || Find(block) != null)
            return;

        Join(grid, new[] { block.Min });
    }

    /// <summary>Blocks that merged into the grid with a paste join its opened subassembly, those not in one already.</summary>
    internal static void Merged(MyCubeGrid grid, IEnumerable<MySlimBlock> blocks)
    {
        if (OpenIn(grid) == Guid.Empty)
            return;

        Join(grid, blocks.Where(block => block.CubeGrid == grid && Find(block) == null).Select(block => block.Min).ToList());
    }

    private static void Join(MyCubeGrid grid, ICollection<Vector3I> mins)
    {
        var open = OpenIn(grid);
        if (mins.Count == 0 || ById(grid, open) == null)
            return;

        Edit(grid, list => list.FirstOrDefault(subassembly => subassembly.Id == open)?.Members.UnionWith(mins));
    }

    /// <summary>A block is being removed (by the user): it leaves its subassembly, in the step that removes it.</summary>
    internal static void Removing(MyCubeGrid grid, MySlimBlock block)
    {
        var min = block.Min;
        if (!Of(grid).Any(subassembly => subassembly.Members.Contains(min)))
            return;

        Edit(grid, list =>
        {
            foreach (var subassembly in list)
                subassembly.Members.Remove(min);
            Prune(list);
        });
    }

    /// <summary>
    /// Members moved within their grid: from the cells in <paramref name="before"/> to those in
    /// <paramref name="after"/> (block mins, in the same order). Part of the move, which is undone by moving back.
    /// </summary>
    public static void Moved(MyCubeGrid grid, List<Vector3I> before, List<Vector3I> after)
    {
        var list = Entry.Get(grid);
        var changed = false;
        foreach (var subassembly in list)
        {
            var moved = new List<Vector3I>();
            for (var i = 0; i < before.Count; i++)
            {
                if (subassembly.Members.Remove(before[i]))
                    moved.Add(after[i]);
            }

            subassembly.Members.UnionWith(moved);
            changed |= moved.Count > 0;
        }

        if (changed)
            Store(grid, list);
    }

    /// <summary>
    /// Copies of the grid's subassemblies with members among the cells, keeping only those members, and of the ones
    /// they are in. Parents and ids are the originals'. The opened subassembly and the ones it is in aren't copied:
    /// blocks copied from inside it are on their own in the copy.
    /// </summary>
    public static List<Subassembly> CopiesWithin(MyCubeGrid grid, ICollection<Vector3I> cells)
    {
        var list = Of(grid);
        var opened = ById(grid, OpenIn(grid));
        var around = new HashSet<Guid>(opened == null ? Enumerable.Empty<Guid>() : Chain(grid, opened).Select(subassembly => subassembly.Id));
        var copies = new List<Subassembly>();
        foreach (var subassembly in list)
        {
            if (around.Contains(subassembly.Id))
                continue;

            var copy = subassembly.Clone();
            copy.Members.IntersectWith(cells);
            copies.Add(copy);
        }

        Prune(copies);
        return copies;
    }

    /// <summary>The stored text of the subassemblies with members among the cells, null if none (for a copy's object builder).</summary>
    public static string TextWithin(MyCubeGrid grid, ICollection<Vector3I> cells) => Serialize(CopiesWithin(grid, cells));

    /// <summary>The grid's subassemblies with their own blocks, for blocks moving to other grids (<see cref="Adopt"/>).</summary>
    internal static List<(Subassembly Copy, List<MySlimBlock> Blocks)> WithBlocks(MyCubeGrid grid)
    {
        var result = new List<(Subassembly, List<MySlimBlock>)>();
        foreach (var subassembly in Of(grid))
        {
            var blocks = new List<MySlimBlock>();
            AddDirect(grid, subassembly, blocks);
            result.Add((subassembly.Clone(), blocks));
        }

        return result;
    }

    /// <summary>
    /// Blocks that came from another grid (a paste merging in, a split) bring their subassemblies along, as they
    /// were nested there: each subassembly with the blocks of it that are on this grid now.
    /// </summary>
    internal static void Adopt(MyCubeGrid grid, List<(Subassembly Copy, List<MySlimBlock> Blocks)> from)
    {
        var copies = from.Select(item =>
        {
            var copy = item.Copy.Clone();
            copy.Members = new HashSet<Vector3I>(item.Blocks.Where(block => block.CubeGrid == grid).Select(block => block.Min));
            return copy;
        }).ToList();

        Prune(copies);
        AddCopies(grid, copies);
    }

    /// <summary>The grid's subassemblies as text, for the undo history.</summary>
    internal static string Snapshot(MyCubeGrid grid) => Serialize(Entry.Get(grid));

    /// <summary>Puts the grid's subassemblies back as they were in a <see cref="Snapshot(MyCubeGrid)"/>.</summary>
    internal static void Restore(MyCubeGrid grid, string text) => Store(grid, Parse(text));

    /// <summary>Changes the grid's subassemblies; the undo history notes them first if a step is being recorded.</summary>
    private static void Edit(MyCubeGrid grid, Action<List<Subassembly>> change)
    {
        UndoHistory.OnSubassembliesChanging(grid);
        var list = Entry.Get(grid);
        change(list);
        Store(grid, list);
    }

    /// <summary>A change of its own, as one undo step.</summary>
    private static void Step(string name, Action change)
    {
        UndoHistory.Label(name);
        change();
        UndoHistory.Commit();
    }

    /// <summary>The cells leave the subassemblies they are in (<see cref="Prune"/> drops the ones left empty).</summary>
    private static void Claim(List<Subassembly> list, ICollection<Vector3I> cells)
    {
        foreach (var other in list)
            other.Members.ExceptWith(cells);
    }

    /// <summary>
    /// Drops subassemblies without blocks of their own or subassemblies in them, until none is left, and moves ones
    /// whose parent is gone to the top level.
    /// </summary>
    private static void Prune(List<Subassembly> list)
    {
        while (true)
        {
            var ids = new HashSet<Guid>(list.Select(subassembly => subassembly.Id));
            foreach (var subassembly in list)
            {
                if (subassembly.Parent != Guid.Empty && (!ids.Contains(subassembly.Parent) || subassembly.Parent == subassembly.Id))
                    subassembly.Parent = Guid.Empty;
            }

            var parents = new HashSet<Guid>(list.Select(subassembly => subassembly.Parent));
            if (list.RemoveAll(subassembly => subassembly.Members.Count == 0 && !parents.Contains(subassembly.Id)) == 0)
                return;
        }
    }

    private static void Store(MyCubeGrid grid, List<Subassembly> list)
    {
        Entry.Set(grid, list);
        Version++;
    }

    #endregion

    #region Stored text

    /// <summary>
    /// "2" on the first line, then one line per subassembly: id, parent id (empty at the top level), name and its
    /// own member cells. Null for none.
    /// </summary>
    private static string Serialize(List<Subassembly> list)
    {
        var text = new StringBuilder();
        foreach (var subassembly in list)
        {
            text.Append('\n').Append(subassembly.Id.ToString("N")).Append('\t');
            if (subassembly.Parent != Guid.Empty)
                text.Append(subassembly.Parent.ToString("N"));
            text.Append('\t').Append(Clean(subassembly.Name)).Append('\t');
            text.Append(string.Join(";", subassembly.Members.Select(min => string.Join(",",
                min.X.ToString(CultureInfo.InvariantCulture), min.Y.ToString(CultureInfo.InvariantCulture), min.Z.ToString(CultureInfo.InvariantCulture)))));
        }

        return text.Length == 0 ? null : FormatVersion + text;
    }

    /// <summary>Reads format 2, and format 1 (no parents: every subassembly at the top level).</summary>
    private static List<Subassembly> Parse(string text)
    {
        var list = new List<Subassembly>();
        var lines = text?.Split('\n');
        if (lines == null || (lines[0] != FormatVersion && lines[0] != "1"))
            return list;

        var withParents = lines[0] == FormatVersion;
        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split('\t');
            if (parts.Length != (withParents ? 4 : 3) || !Guid.TryParse(parts[0], out var id))
                continue;

            var parent = Guid.Empty;
            if (withParents && parts[1].Length > 0 && !Guid.TryParse(parts[1], out parent))
                parent = Guid.Empty;

            var subassembly = new Subassembly { Id = id, Parent = parent, Name = parts[withParents ? 2 : 1] };
            foreach (var cell in parts[withParents ? 3 : 2].Split(';'))
            {
                var xyz = cell.Split(',');
                if (xyz.Length == 3 && int.TryParse(xyz[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
                                    && int.TryParse(xyz[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
                                    && int.TryParse(xyz[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var z))
                    subassembly.Members.Add(new Vector3I(x, y, z));
            }

            list.Add(subassembly);
        }

        Prune(list);
        return list;
    }

    private static string NextName(List<Subassembly> list)
    {
        for (var i = 1; ; i++)
        {
            var name = $"Subassembly {i}";
            if (list.All(other => other.Name != name))
                return name;
        }
    }

    private static string Clean(string name) => (name ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ').Trim();

    #endregion
}
