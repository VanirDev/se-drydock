using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.ModAPI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>A grid's rotational symmetry.</summary>
/// <param name="Enabled">The turned copies are made.</param>
/// <param name="Axis">The axis turned around: 0 X, 1 Y, 2 Z.</param>
/// <param name="Order">2 or 4 copies in all (half or quarter turns).</param>
/// <param name="Center">Twice the cell position the axis goes through (only the two other axes matter); null until set.</param>
public readonly record struct RotationSettings(bool Enabled, int Axis, int Order, Vector3I? Center)
{
    public static readonly RotationSettings Default = new RotationSettings(false, 1, 4, null);

    /// <summary>
    /// Quarter turns map cells onto cells only if the axis goes through cell centres or cell corners on both other
    /// axes alike; otherwise the centre is moved by half a cell.
    /// </summary>
    public RotationSettings Fitted()
    {
        if (Order != 4 || !Center.HasValue)
            return this;

        var (a, b) = Axis == 0 ? (1, 2) : Axis == 1 ? (0, 2) : (0, 1);
        var center = Center.Value;
        if (((center[a] ^ center[b]) & 1) == 0)
            return this;

        center[b] += 1;
        return this with { Center = center };
    }

    public override string ToString() => $"{Enabled} {Axis} {Order} {Center}";
}

/// <summary>
/// Rotational symmetry of a grid: copies turned around an axis through the grid, two (half turns) or four (quarter
/// turns) in all. Its turns are symmetric copies like the mirror planes' (<see cref="Symmetry.Of"/>), so selections,
/// moves, copies, pastes and painting take them along; blocks the block builder places or removes get the same done
/// to their turned copies here. The setting is kept in the grid's mod storage.
/// </summary>
public static class RotationalSymmetry
{
    public static readonly Guid Key = new Guid("8c1d7f4e-2a6b-4e93-b0c5-71f3d9a2e604");

    private static readonly GridStorageEntry<StrongBox> Entry = new GridStorageEntry<StrongBox>(Key, text => new StrongBox(Parse(text)), box => Serialize(box.Settings));

    // The entry cache holds classes
    private sealed class StrongBox
    {
        public readonly RotationSettings Settings;

        public StrongBox(RotationSettings settings) => Settings = settings;
    }

    // Blocks the block builder added or removed, to do the same to their turned copies on the next update
    private static readonly List<MySlimBlock> Added = new List<MySlimBlock>();
    private static readonly List<(MyCubeGrid Grid, MySlimBlock Block)> Removed = new List<(MyCubeGrid, MySlimBlock)>();
    private static bool applying;

    public static RotationSettings Of(MyCubeGrid grid) => Entry.Get(grid).Settings;

    /// <summary>Changes the grid's symmetry, as an undo step.</summary>
    public static void Change(MyCubeGrid grid, string name, RotationSettings after)
    {
        var before = Of(grid);
        after = after.Fitted();
        if (after == before)
            return;

        Entry.Set(grid, new StrongBox(after));
        var gridId = grid.EntityId;
        void Set(RotationSettings value)
        {
            if (MyEntities.TryGetEntityById(gridId, out MyCubeGrid found))
                Entry.Set(found, new StrongBox(value));
        }

        UndoHistory.RecordChange(name, () => Set(before), () => Set(after));
    }

    /// <summary>The turns that make the copies (without the identity), for <see cref="Symmetry.Of"/>.</summary>
    public static IEnumerable<MatrixI> Turns(MyCubeGrid grid)
    {
        var settings = Of(grid);
        if (!settings.Enabled || !settings.Center.HasValue)
            yield break;

        var step = settings.Order == 2 ? 2 : 1;
        for (var turns = step; turns < 4; turns += step)
            yield return CellTransform.Rotation(settings.Axis, turns, new BoundingBoxI(Vector3I.Zero, settings.Center.Value));
    }

    /// <summary>"1" for the format, enabled, axis, order and the doubled centre ("-" when not set).</summary>
    private static string Serialize(RotationSettings settings)
    {
        if (settings == RotationSettings.Default)
            return null;

        var c = settings.Center;
        var center = c.HasValue ? string.Join(" ", c.Value.X.ToString(CultureInfo.InvariantCulture), c.Value.Y.ToString(CultureInfo.InvariantCulture), c.Value.Z.ToString(CultureInfo.InvariantCulture)) : "-";
        return string.Join(" ", "1", settings.Enabled ? "1" : "0", settings.Axis.ToString(CultureInfo.InvariantCulture), settings.Order.ToString(CultureInfo.InvariantCulture), center);
    }

    private static RotationSettings Parse(string text)
    {
        var parts = text?.Split(' ');
        if (parts == null || parts.Length < 5 || parts[0] != "1")
            return RotationSettings.Default;

        int Int(int i) => int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
        Vector3I? center = parts.Length == 7 ? new Vector3I(Int(4), Int(5), Int(6)) : null;
        return new RotationSettings(parts[1] == "1", MathHelper.Clamp(Int(2), 0, 2), Int(3) == 2 ? 2 : 4, center).Fitted();
    }

    #region Following the block builder

    /// <summary>Called for every block added to a grid: one the builder placed gets its turned copies.</summary>
    internal static void OnBlockAdded(MyCubeGrid grid, MySlimBlock block)
    {
        if (IsBuilderChange(grid))
            Added.Add(block);
    }

    /// <summary>Called for every block about to be removed: one the builder removes takes its turned copies along.</summary>
    internal static void OnBlockRemoving(MyCubeGrid grid, MySlimBlock block)
    {
        if (IsBuilderChange(grid) && !grid.IsBlockTrasferInProgress)
            Removed.Add((grid, block));
    }

    /// <summary>
    /// A change made by the block builder: in the editor, with a block in hand, and not by the editor itself or an
    /// undo. Cut (Ctrl + X) also works with a block in hand, but puts it away first.
    /// </summary>
    private static bool IsBuilderChange(MyCubeGrid grid)
    {
        return !applying && ShipyardController.IsOpen && MyCubeBuilder.Static?.IsActivated == true && UndoHistory.Recording
               && grid.InScene && !grid.IsPreview && Of(grid).Enabled;
    }

    /// <summary>Forgets what the builder did, when the editor closes.</summary>
    public static void Reset()
    {
        Added.Clear();
        Removed.Clear();
    }

    /// <summary>
    /// Once per frame while the editor is open: does to the turned copies what the builder did. The builder makes
    /// the mirrored copies itself; the copies with a turn are made and removed here, the way the editor's own
    /// copies are (<see cref="SymmetryCopy"/>).
    /// </summary>
    public static void Update()
    {
        if (Added.Count == 0 && Removed.Count == 0)
            return;

        applying = true;
        try
        {
            foreach (var (grid, block) in Removed)
            {
                if (grid.MarkedForClose)
                    continue;

                foreach (var copy in Turned(grid))
                {
                    // The block is gone already: its copy is found by its cells and kind
                    var box = copy.Apply(CellBox.Of(block));
                    var other = grid.GetCubeBlock(box.Min);
                    var definition = block.BlockDefinition;
                    if (other != null && other.Min == box.Min && other.Max == box.Max && (other.BlockDefinition == definition || other.BlockDefinition == SymmetryCopy.Mirrored(definition)))
                        grid.RemoveBlock(other, updatePhysics: true);
                }
            }

            foreach (var block in Added)
            {
                var grid = block.CubeGrid;
                if (grid == null || grid.MarkedForClose || grid.GetCubeBlock(block.Min) != block)
                    continue;

                foreach (var copy in Turned(grid))
                {
                    var builder = copy.Builder(block.GetObjectBuilder(copy: true), block.BlockDefinition);
                    builder.EntityId = 0;
                    if (!CellBox.Cells(SymmetricCopies.Cells(builder)).Any(grid.CubeExists))
                        ((IMyCubeGrid)grid).AddBlock(builder, false);
                }
            }
        }
        finally
        {
            applying = false;
            Reset();
        }
    }

    /// <summary>The grid's symmetric copies that turn: the builder makes the purely mirrored ones itself.</summary>
    private static IEnumerable<SymmetryCopy> Turned(MyCubeGrid grid) => Symmetry.Of(grid).Where(copy => !CellTransform.IsIdentity(copy.Turn));

    #endregion
}
