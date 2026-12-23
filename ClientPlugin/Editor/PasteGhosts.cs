using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// While the paste preview sits on a grid that has symmetric copies (mirror mode, rotational symmetry), see-through
/// ghosts show where the paste's copies will go, red where one won't fit and will be left out (<see cref="CopyGhosts"/>).
/// </summary>
public static class PasteGhosts
{
    private static readonly CopyGhosts Ghosts = new CopyGhosts(maxShellCells: 6000);

    /// <summary>Lets go of the ghosts and the grid they were on, when the editor closes.</summary>
    public static void Reset() => Ghosts.Reset();

    /// <summary>Once per frame: the ghosts while pasting.</summary>
    public static void Draw(ScreenLines lines)
    {
        var grid = CopyPaste.IsPasting ? CopyPaste.Target : null;
        var previews = CopyPaste.PreviewGrids;

        // Copies are added only when the whole paste lands on the one grid
        if (grid == null || grid.MarkedForClose || previews.Count != 1 || !TryCellMapping(previews[0], grid, out var mapping))
        {
            Ghosts.Reset();
            return;
        }

        var preview = previews[0];
        Ghosts.Draw(lines, grid, $"{mapping.Translation} {mapping.Forward} {mapping.Up} {preview.BlocksCount}", () => Landed(preview, mapping));
    }

    private static readonly GridCache<List<BoundingBoxI>> Boxes = new GridCache<List<BoundingBoxI>>(grid => grid.GetBlocks().Select(CellBox.Of).ToList(), GridRevisions.Of);

    /// <summary>What a paste would do now, for the other players to see: the cells it lands on, or boxes where it makes new grids.</summary>
    public static PendingShape Shape()
    {
        var target = CopyPaste.Target;
        var parts = new List<PendingShape.Part>();
        var loose = new List<(MatrixD, BoundingBoxD)>();
        foreach (var preview in CopyPaste.PreviewGrids)
        {
            if (target is { MarkedForClose: false } && TryCellMapping(preview, target, out var mapping))
            {
                parts.Add(new PendingShape.Part(Boxes.Of(preview), new[] { mapping }));
                continue;
            }

            var size = preview.GridSize;
            loose.Add((preview.WorldMatrix, new BoundingBoxD((Vector3D)preview.Min * size - size / 2, (Vector3D)preview.Max * size + size / 2)));
        }

        return new PendingShape { Grid = parts.Count > 0 ? target.EntityId : 0, Parts = parts, Loose = loose };
    }

    /// <summary>The preview's blocks as they will land on the grid.</summary>
    private static List<SymmetricCopies.Placement> Landed(MyCubeGrid preview, MatrixI mapping)
    {
        var result = new List<SymmetricCopies.Placement>();
        foreach (var block in preview.GetBlocks())
        {
            var orientation = block.Orientation;
            var min = CellTransform.Apply(mapping, CellBox.Of(block)).Min;
            result.Add(new SymmetricCopies.Placement(min, MatrixI.Transform(ref orientation, ref mapping), block.BlockDefinition));
        }

        return result;
    }

    /// <summary>
    /// The preview's cells in the grid's cells, when they line up: the same grid size, turned by whole quarter turns,
    /// and shifted by whole cells. The game only pastes onto a grid then.
    /// </summary>
    private static bool TryCellMapping(MyCubeGrid from, MyCubeGrid to, out MatrixI mapping)
    {
        mapping = default;
        if (from.GridSizeEnum != to.GridSizeEnum)
            return false;

        var relative = from.WorldMatrix * to.PositionComp.WorldMatrixNormalizedInv;
        var forward = Base6Directions.GetClosestDirection((Vector3)relative.Forward);
        var up = Base6Directions.GetClosestDirection((Vector3)relative.Up);
        if (Vector3.Dot((Vector3)relative.Forward, Base6Directions.GetVector(forward)) < 0.999f
            || Vector3.Dot((Vector3)relative.Up, Base6Directions.GetVector(up)) < 0.999f)
            return false;

        var offset = relative.Translation / to.GridSize;
        var cells = new Vector3I((int)System.Math.Round(offset.X), (int)System.Math.Round(offset.Y), (int)System.Math.Round(offset.Z));
        if ((offset - (Vector3D)cells).AbsMax() > 0.05)
            return false;

        mapping = new MatrixI(ref cells, forward, up);
        return true;
    }
}
