using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>A named set of blocks of one grid that is selected, moved, turned, copied and removed as one.</summary>
public sealed class Subassembly
{
    public Guid Id;
    public string Name;

    /// <summary>The members, by their block's min cell.</summary>
    public HashSet<Vector3I> Members = new HashSet<Vector3I>();

    public Subassembly Clone() => new Subassembly { Id = Id, Name = Name, Members = new HashSet<Vector3I>(Members) };
}

/// <summary>
/// The subassemblies of each grid, kept in the grid's mod storage (<see cref="GridStorage"/>). Every change goes
/// through <see cref="Edit"/>, which lets the undo history note the grid's subassemblies before the step that changes
/// them, so they are undone with that step: a removed block leaves its subassembly, a paste brings its own, a move
/// keeps them (the move moves their cells).
/// </summary>
public static class Subassemblies
{
    public static readonly Guid Key = new Guid("5f3c8a8e-3b1d-4c55-9a4e-5d7b2c1e9f01");

    // The stored text starts with this, so the format can change later
    private const string FormatVersion = "1";

    private static readonly GridStorageEntry<List<Subassembly>> Entry = new GridStorageEntry<List<Subassembly>>(Key, Parse, Serialize);

    // The number of blocks each grid had when its members were last checked
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MyCubeGrid, StrongBox<int>> Checked =
        new System.Runtime.CompilerServices.ConditionalWeakTable<MyCubeGrid, StrongBox<int>>();

    private sealed class StrongBox<TValue>
    {
        public TValue Value;
    }

    /// <summary>Counts changes to any grid's subassemblies, so panels notice them.</summary>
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

        list.RemoveAll(subassembly => subassembly.Members.Count == 0);
        Store(grid, list);
    }

    /// <summary>The subassembly the block belongs to, if any.</summary>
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

    /// <summary>The members that are on the grid now.</summary>
    public static List<MySlimBlock> Blocks(MyCubeGrid grid, Subassembly subassembly)
    {
        var result = new List<MySlimBlock>();
        foreach (var min in subassembly.Members)
        {
            var block = grid.GetCubeBlock(min);
            if (block != null && block.Min == min)
                result.Add(block);
        }

        return result;
    }

    /// <summary>What picking the block picks: its whole subassembly, or with <paramref name="single"/> (Alt) just the block.</summary>
    public static List<MySlimBlock> Pick(MySlimBlock block, bool single) => single ? new List<MySlimBlock> { block } : Expand(new[] { block });

    /// <summary>The blocks, with every other member of the subassemblies they are in.</summary>
    public static List<MySlimBlock> Expand(IEnumerable<MySlimBlock> blocks)
    {
        var result = new HashSet<MySlimBlock>();
        var done = new HashSet<Subassembly>();
        foreach (var block in blocks)
        {
            if (!result.Add(block))
                continue;

            var subassembly = Find(block);
            if (subassembly != null && done.Add(subassembly))
                result.UnionWith(Blocks(block.CubeGrid, subassembly));
        }

        return result.ToList();
    }

    /// <summary>The subassemblies of the grid all of whose blocks are selected.</summary>
    public static List<Subassembly> WholeIn(Selection selection, MyCubeGrid grid)
    {
        var result = new List<Subassembly>();
        var seen = new HashSet<Subassembly>();
        foreach (var block in selection.Blocks)
        {
            if (block.CubeGrid != grid)
                continue;

            var subassembly = Find(block);
            if (subassembly != null && seen.Add(subassembly) && Blocks(grid, subassembly).All(selection.Contains))
                result.Add(subassembly);
        }

        return result;
    }

    #region Changes

    /// <summary>
    /// Makes a subassembly of the blocks, which must be on one grid, as an undo step. Blocks already in another
    /// subassembly leave it; subassemblies left without members go away.
    /// </summary>
    public static Subassembly Create(MyCubeGrid grid, IEnumerable<MySlimBlock> blocks)
    {
        var members = new HashSet<Vector3I>(blocks.Where(block => block.CubeGrid == grid).Select(block => block.Min));
        if (members.Count == 0)
            return null;

        Subassembly created = null;
        Step("Make subassembly", () => Edit(grid, list =>
        {
            Claim(list, members);
            created = new Subassembly { Id = Guid.NewGuid(), Name = NextName(list), Members = members };
            list.Add(created);
        }));
        return created;
    }

    /// <summary>Breaks the subassemblies up as an undo step; the blocks stay.</summary>
    public static void Dissolve(MyCubeGrid grid, ICollection<Subassembly> subassemblies)
    {
        var ids = new HashSet<Guid>(subassemblies.Select(subassembly => subassembly.Id));
        Step(subassemblies.Count == 1 ? "Break up subassembly" : $"Break up {subassemblies.Count} subassemblies",
            () => Edit(grid, list => list.RemoveAll(subassembly => ids.Contains(subassembly.Id))));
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

    /// <summary>Adds copies of subassemblies (for blocks that were copied there), with new ids.</summary>
    public static void AddCopies(MyCubeGrid grid, IEnumerable<Subassembly> copies)
    {
        var added = copies.Where(copy => copy.Members.Count > 0).ToList();
        if (added.Count == 0)
            return;

        Edit(grid, list =>
        {
            foreach (var copy in added)
            {
                Claim(list, copy.Members);
                copy.Id = Guid.NewGuid();
                list.Add(copy);
            }
        });
    }

    /// <summary>Blocks that came from another grid (a paste merging in, a split) bring their subassemblies along.</summary>
    internal static void Adopt(MyCubeGrid grid, List<(string Name, List<MySlimBlock> Blocks)> from)
    {
        from = from.Where(item => item.Blocks.Count > 0).ToList();
        if (from.Count == 0)
            return;

        AddCopies(grid, from.Select(item => new Subassembly { Name = item.Name, Members = new HashSet<Vector3I>(item.Blocks.Select(block => block.Min)) }));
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
            list.RemoveAll(subassembly => subassembly.Members.Count == 0);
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

    /// <summary>The copies of the subassemblies with members among the given cells, keeping only those members.</summary>
    public static List<Subassembly> CopiesWithin(MyCubeGrid grid, ICollection<Vector3I> cells)
    {
        var result = new List<Subassembly>();
        foreach (var subassembly in Of(grid))
        {
            var copy = subassembly.Clone();
            copy.Members.IntersectWith(cells);
            if (copy.Members.Count > 0)
                result.Add(copy);
        }

        return result;
    }

    /// <summary>The stored text of the subassemblies with members among the cells, null if none (for a copy's object builder).</summary>
    public static string TextWithin(MyCubeGrid grid, ICollection<Vector3I> cells) => Serialize(CopiesWithin(grid, cells));

    /// <summary>The grid's subassemblies as text, for the undo history.</summary>
    internal static string Snapshot(MyCubeGrid grid) => Serialize(Entry.Get(grid));

    /// <summary>Puts the grid's subassemblies back as they were in a <see cref="Snapshot"/>.</summary>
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

    /// <summary>The cells leave the subassemblies they are in; subassemblies left empty go away.</summary>
    private static void Claim(List<Subassembly> list, ICollection<Vector3I> cells)
    {
        foreach (var other in list)
            other.Members.ExceptWith(cells);
        list.RemoveAll(other => other.Members.Count == 0);
    }

    private static void Store(MyCubeGrid grid, List<Subassembly> list)
    {
        Entry.Set(grid, list);
        Version++;
    }

    #endregion

    #region Stored text

    /// <summary>"1" on the first line, then one line per subassembly: id, name and member cells. Null for none.</summary>
    private static string Serialize(List<Subassembly> list)
    {
        var text = new StringBuilder();
        foreach (var subassembly in list)
        {
            if (subassembly.Members.Count == 0)
                continue;

            text.Append('\n').Append(subassembly.Id.ToString("N")).Append('\t').Append(Clean(subassembly.Name)).Append('\t');
            text.Append(string.Join(";", subassembly.Members.Select(min => string.Join(",",
                min.X.ToString(CultureInfo.InvariantCulture), min.Y.ToString(CultureInfo.InvariantCulture), min.Z.ToString(CultureInfo.InvariantCulture)))));
        }

        return text.Length == 0 ? null : FormatVersion + text;
    }

    private static List<Subassembly> Parse(string text)
    {
        var list = new List<Subassembly>();
        var lines = text?.Split('\n');
        if (lines == null || lines[0] != FormatVersion)
            return list;

        foreach (var line in lines.Skip(1))
        {
            var parts = line.Split('\t');
            if (parts.Length != 3 || !Guid.TryParse(parts[0], out var id))
                continue;

            var subassembly = new Subassembly { Id = id, Name = parts[1] };
            foreach (var cell in parts[2].Split(';'))
            {
                var xyz = cell.Split(',');
                if (xyz.Length == 3 && int.TryParse(xyz[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)
                                    && int.TryParse(xyz[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y)
                                    && int.TryParse(xyz[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var z))
                    subassembly.Members.Add(new Vector3I(x, y, z));
            }

            if (subassembly.Members.Count > 0)
                list.Add(subassembly);
        }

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
