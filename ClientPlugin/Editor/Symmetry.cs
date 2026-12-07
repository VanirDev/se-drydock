using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sandbox;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The blocks a selection acts on in symmetry mode, split once for everything that uses it (outlines, moves, copies,
/// delete, paint): the leading blocks, and for each symmetric copy the blocks that are copies of them.
/// <para>
/// The rule: of a block and its symmetric copies, the first one in the selection (by grid and cell) leads, and the
/// others follow it, mirrored, whether they are selected or not. So selecting one side, both sides, or a whole
/// symmetric grid all move, turn, copy, delete and paint the same way.
/// </para>
/// </summary>
public sealed class SymmetrySplit
{
    public static readonly SymmetrySplit None = new SymmetrySplit(new List<MySlimBlock>(), new List<(SymmetryCopy, List<MySlimBlock>)>());

    public SymmetrySplit(List<MySlimBlock> leads, List<(SymmetryCopy Copy, List<MySlimBlock> Blocks)> copies)
    {
        Leads = leads;
        Copies = copies;
    }

    /// <summary>The blocks that lead: selected, and no copy of another leading block.</summary>
    public List<MySlimBlock> Leads { get; }

    /// <summary>For each symmetric copy, the blocks that are that copy of leading blocks.</summary>
    public List<(SymmetryCopy Copy, List<MySlimBlock> Blocks)> Copies { get; }

    /// <summary>Every block that follows a leading one.</summary>
    public IEnumerable<MySlimBlock> Followers => Copies.SelectMany(copy => copy.Blocks);

    /// <summary>The leading blocks and their followers.</summary>
    public IEnumerable<MySlimBlock> All => Leads.Concat(Followers);

    public bool IsAlive => All.All(block => block.CubeGrid != null && !block.CubeGrid.MarkedForClose && block.CubeGrid.GetCubeBlock(block.Min) == block);
}

/// <summary>
/// Symmetry mode: the game's mirror mode (the builder's symmetry switch) with up to three mirror planes per grid. The
/// block builder places and removes the mirrored copies itself; the editor does the same for what it selects, moves,
/// turns, removes, copies, pastes and paints (<see cref="Split"/>).
/// </summary>
public static class Symmetry
{
    private static readonly AccessTools.FieldRef<MyCubeBuilder, bool> BuilderUseSymmetry = AccessTools.FieldRefAccess<MyCubeBuilder, bool>("m_useSymmetry");

    // While the editor is open it has mirror mode and makes every copy itself (BuilderSymmetry); the builder's own
    // switch stays off, so its mirrored blocks and ghosts aren't made twice
    private static MyCubeBuilder owner;
    private static bool editorMirrorMode;

    /// <summary>Mirror mode is on: the builder's symmetry switch, which the editor has while it is open.</summary>
    public static bool MirrorMode
    {
        get => owner != null ? editorMirrorMode : MyCubeBuilder.Static?.UseSymmetry == true;
        set
        {
            if (owner != null)
                editorMirrorMode = value;
            else if (MyCubeBuilder.Static != null)
                MyCubeBuilder.Static.UseSymmetry = value;
        }
    }

    /// <summary>The editor takes the builder's mirror mode over (true), or hands it back as it is now (false).</summary>
    public static void TakeOver(bool take)
    {
        var builder = MyCubeBuilder.Static;
        if (take == (owner != null))
            return;

        if (take)
        {
            if (builder == null)
                return;

            // The field, not the property: setting the property saves the game's settings file
            editorMirrorMode = BuilderUseSymmetry(builder);
            BuilderUseSymmetry(builder) = false;
            owner = builder;
            return;
        }

        var mode = editorMirrorMode;
        if (owner == builder && builder != null)
        {
            BuilderUseSymmetry(builder) = mode;
            if (MySandboxGame.Config.CubeBuilderUseSymmetry != mode)
            {
                MySandboxGame.Config.CubeBuilderUseSymmetry = mode;
                MySandboxGame.Config.Save();
            }
        }

        owner = null;
    }

    /// <summary>
    /// Once per frame while the editor has mirror mode: the builder turns its own switch on when its planes are set
    /// with its keys. That turns the editor's on instead.
    /// </summary>
    public static void KeepBuilderOff()
    {
        if (owner == null || owner != MyCubeBuilder.Static || !BuilderUseSymmetry(owner))
            return;

        BuilderUseSymmetry(owner) = false;
        editorMirrorMode = true;
    }

    /// <summary>
    /// The symmetric copies of the grid's blocks: every combination of its mirror planes (while mirror mode is on),
    /// each also turned by every turn of its rotational symmetry (when that is on), leaving out the blocks themselves.
    /// <para>
    /// The copies form a closed set (each copy's copies are among them) when every plane is through the rotation axis
    /// or square to it; a plane off the axis gives copies whose own copies are not all found.
    /// </para>
    /// </summary>
    public static List<SymmetryCopy> Of(MyCubeGrid grid)
    {
        var result = new List<SymmetryCopy>();
        if (grid == null)
            return result;

        var planes = MirrorMode
            ? Enumerable.Range(0, 3).Where(axis => PlaneDoubled(grid, axis).HasValue).Select(axis => (axis, PlaneDoubled(grid, axis).Value)).ToList()
            : new List<(int, int)>();
        var turns = new List<MatrixI> { CellTransform.Identity };
        turns.AddRange(RotationalSymmetry.Turns(grid));

        for (var mask = 0; mask < 1 << planes.Count; mask++)
        {
            var combination = planes.Where((_, i) => (mask & (1 << i)) != 0).ToList();
            foreach (var turn in turns)
            {
                if (mask != 0 || !CellTransform.IsIdentity(turn))
                    result.Add(new SymmetryCopy(combination, turn));
            }
        }

        return result.OrderBy(copy => copy.Planes.Count).ToList();
    }

    /// <summary>What decides the grid's symmetric copies, to notice when they change.</summary>
    public static string StateOf(MyCubeGrid grid) =>
        $"{MirrorMode} {PlaneDoubled(grid, 0)} {PlaneDoubled(grid, 1)} {PlaneDoubled(grid, 2)} {RotationalSymmetry.Of(grid)}";

    /// <summary>Splits blocks into leading ones and their symmetric copies (see <see cref="SymmetrySplit"/>).</summary>
    public static SymmetrySplit Split(IEnumerable<MySlimBlock> blocks)
    {
        var leads = new List<MySlimBlock>();
        var copies = new Dictionary<SymmetryCopy, List<MySlimBlock>>();
        var taken = new HashSet<MySlimBlock>();
        foreach (var gridBlocks in blocks.GroupBy(block => block.CubeGrid).OrderBy(group => group.Key.EntityId))
        {
            var ofGrid = Of(gridBlocks.Key);
            foreach (var block in gridBlocks.OrderBy(block => block.Min.X).ThenBy(block => block.Min.Y).ThenBy(block => block.Min.Z))
            {
                if (!taken.Add(block))
                    continue;

                leads.Add(block);
                foreach (var copy in ofGrid)
                {
                    var other = copy.CopyOf(block);
                    if (other == null || !taken.Add(other))
                        continue;

                    if (!copies.TryGetValue(copy, out var list))
                        copies[copy] = list = new List<MySlimBlock>();
                    list.Add(other);
                }
            }
        }

        return new SymmetrySplit(leads, copies.Select(pair => (pair.Key, pair.Value)).ToList());
    }

    /// <summary>The blocks and all their symmetric copies.</summary>
    public static List<MySlimBlock> WithCopies(IEnumerable<MySlimBlock> blocks) => Split(blocks).All.ToList();

    #region Planes

    /// <summary>
    /// Twice the plane's position in cells. The builder mirrors cell x to 2p - x, or with "odd" to 2p - x - 1 on X
    /// and Y and 2p - x + 1 on Z (the plane between two cells).
    /// </summary>
    public static int Doubled(int axis, int position, bool odd) => 2 * position + (odd ? axis == 2 ? 1 : -1 : 0);

    /// <summary>The builder's plane position and odd flag for twice a position.</summary>
    public static (int Position, bool Odd) FromDoubled(int axis, int doubled)
    {
        if ((doubled & 1) == 0)
            return (doubled / 2, false);

        return axis == 2 ? ((doubled - 1) / 2, true) : ((doubled + 1) / 2, true);
    }

    /// <summary>Twice the grid's plane position on the axis, null without a plane.</summary>
    public static int? PlaneDoubled(MyCubeGrid grid, int axis)
    {
        return axis switch
        {
            0 => grid.XSymmetryPlane.HasValue ? Doubled(0, grid.XSymmetryPlane.Value.X, grid.XSymmetryOdd) : null,
            1 => grid.YSymmetryPlane.HasValue ? Doubled(1, grid.YSymmetryPlane.Value.Y, grid.YSymmetryOdd) : null,
            _ => grid.ZSymmetryPlane.HasValue ? Doubled(2, grid.ZSymmetryPlane.Value.Z, grid.ZSymmetryOdd) : null,
        };
    }

    /// <summary>Sets or removes (null) the grid's plane on the axis, at twice a cell position.</summary>
    public static void SetPlane(MyCubeGrid grid, int axis, int? doubled)
    {
        Vector3I? position = null;
        var odd = false;
        if (doubled.HasValue)
        {
            var (cell, isOdd) = FromDoubled(axis, doubled.Value);
            var vector = Vector3I.Zero;
            vector[axis] = cell;
            position = vector;
            odd = isOdd;
        }

        switch (axis)
        {
            case 0:
                grid.XSymmetryPlane = position;
                grid.XSymmetryOdd = odd;
                break;
            case 1:
                grid.YSymmetryPlane = position;
                grid.YSymmetryOdd = odd;
                break;
            default:
                grid.ZSymmetryPlane = position;
                grid.ZSymmetryOdd = odd;
                break;
        }
    }

    #endregion
}
