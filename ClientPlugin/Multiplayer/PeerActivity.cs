using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Editor;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Multiplayer;

/// <summary>Where someone's camera is (<see cref="OrbitCamera"/>).</summary>
/// <param name="Frame">What the angles are measured in.</param>
public readonly record struct CameraView(Vector3D Pivot, double Distance, double Yaw, double Pitch, Quaternion Frame)
{
    public void Write(BinaryWriter writer)
    {
        writer.WritePosition(Pivot);
        writer.Write((float)Distance);
        writer.Write((float)Yaw);
        writer.Write((float)Pitch);
        writer.WriteVector(new Vector3(Frame.X, Frame.Y, Frame.Z));
        writer.Write(Frame.W);
    }

    public static CameraView Read(BinaryReader reader)
    {
        var pivot = reader.ReadPosition();
        double distance = reader.ReadSingle(), yaw = reader.ReadSingle(), pitch = reader.ReadSingle();
        return new CameraView(pivot, distance, yaw, pitch, new Quaternion(reader.ReadVector(), reader.ReadSingle()));
    }
}

/// <summary>Where someone's camera is, and what their cursor points at.</summary>
/// <param name="HasCursor">The cursor is over the world, not over a panel.</param>
/// <param name="Grid">The grid the cursor is on, 0 for none.</param>
/// <param name="Cursor">The point under the cursor: on the grid, or in the world without one.</param>
public readonly record struct PointerState(CameraView View, bool HasCursor, long Grid, Vector3D Cursor)
{
    /// <summary>The point under the cursor in the world, null when there is none.</summary>
    public Vector3D? InWorld
    {
        get
        {
            if (!HasCursor)
                return null;
            if (Grid == 0)
                return Cursor;
            return MyEntities.TryGetEntityById(Grid, out MyCubeGrid grid) ? Vector3D.Transform(Cursor, grid.WorldMatrix) : null;
        }
    }

    public void Write(BinaryWriter writer)
    {
        View.Write(writer);
        writer.Write(HasCursor);
        writer.Write(Grid);
        writer.WritePosition(Cursor);
    }

    public static PointerState Read(BinaryReader reader) =>
        new PointerState(CameraView.Read(reader), reader.ReadBoolean(), reader.ReadInt64(), reader.ReadPosition());
}

/// <summary>What someone has selected of a grid: all of it, some blocks, or for very many the box around them.</summary>
public sealed class SelectedPart
{
    private enum Form : byte
    {
        Whole,
        Blocks,
        Box,
    }

    /// <summary>More blocks than this are shown as a box around them.</summary>
    public const int MaxBlocks = 1500;

    private List<MySlimBlock> found;
    private int foundAt;

    public long Grid { get; private set; }

    public bool IsWhole { get; private set; }

    /// <summary>The blocks' mins, null when it isn't blocks one by one.</summary>
    public List<Vector3I> Mins { get; private set; }

    public BoundingBoxI Box { get; private set; }

    /// <summary>The blocks one by one that are on the grid now.</summary>
    public IReadOnlyCollection<MySlimBlock> BlocksOn(MyCubeGrid grid)
    {
        var revision = GridRevisions.Of(grid);
        if (found == null || revision != foundAt)
        {
            foundAt = revision;
            found = Mins.Select(grid.GetCubeBlock).Where(block => block != null).Distinct().ToList();
        }

        return found;
    }

    public static List<SelectedPart> Of(Selection selection)
    {
        var whole = selection.WholeGrids();
        return selection.Blocks.GroupBy(block => block.CubeGrid).Where(group => group.Key != null).Select(group =>
        {
            var part = new SelectedPart { Grid = group.Key.EntityId, IsWhole = whole.Contains(group.Key) };
            if (part.IsWhole)
                return part;

            var blocks = group.ToList();
            if (blocks.Count <= MaxBlocks)
                part.Mins = blocks.Select(block => block.Min).ToList();
            else
                part.Box = CellBox.Of(blocks);
            return part;
        }).ToList();
    }

    public void Write(BinaryWriter writer)
    {
        writer.Write(Grid);
        writer.Write((byte)(IsWhole ? Form.Whole : Mins != null ? Form.Blocks : Form.Box));
        if (IsWhole)
            return;

        if (Mins != null)
            writer.WriteCells(Mins);
        else
            writer.WriteBox(Box);
    }

    public static SelectedPart Read(BinaryReader reader)
    {
        var part = new SelectedPart { Grid = reader.ReadInt64() };
        switch ((Form)reader.ReadByte())
        {
            case Form.Whole:
                part.IsWhole = true;
                break;
            case Form.Blocks:
                part.Mins = reader.ReadCells();
                break;
            default:
                part.Box = reader.ReadBox();
                break;
        }

        return part;
    }
}

/// <summary>
/// What someone is about to do, not applied yet: blocks being moved, an array, a paste, the block in hand. The cells it
/// would fill on a grid, or boxes in the world where it isn't on one.
/// </summary>
public sealed class PendingShape
{
    /// <summary>Blocks that go to every one of the transforms.</summary>
    /// <param name="Boxes">The blocks' cells before they are transformed.</param>
    public sealed record Part(IReadOnlyList<BoundingBoxI> Boxes, IReadOnlyList<MatrixI> Transforms);

    // More blocks than this are sent as the box around them
    private const int MaxBoxes = 2000;

    /// <summary>The grid it would change, 0 when it isn't on one.</summary>
    public long Grid { get; init; }

    /// <summary>It doesn't fit where it is now.</summary>
    public bool Blocked { get; init; }

    public IReadOnlyList<Part> Parts { get; init; } = Array.Empty<Part>();

    /// <summary>Boxes in the world, each in the space of its matrix.</summary>
    public IReadOnlyList<(MatrixD World, BoundingBoxD Box)> Loose { get; init; } = Array.Empty<(MatrixD, BoundingBoxD)>();

    // More cells than this are shown as boxes around them
    private const int MaxCells = 6000;

    private HashSet<Vector3I> cells;
    private List<BoundingBoxI> bounds;

    /// <summary>The cells it would fill on the grid, null for too many to show one by one.</summary>
    public HashSet<Vector3I> Cells
    {
        get
        {
            if (cells == null && bounds == null)
                Work();
            return cells;
        }
    }

    /// <summary>A box around each part wherever it goes, when there are too many <see cref="Cells"/>.</summary>
    public IReadOnlyList<BoundingBoxI> Bounds => bounds;

    private void Work()
    {
        var count = Parts.Sum(part => (long)part.Transforms.Count * part.Boxes.Sum(box => (long)(box.Max - box.Min + 1).Volume()));
        if (count > MaxCells)
        {
            bounds = Parts.Where(part => part.Boxes.Count > 0).SelectMany(part => part.Transforms.Select(transform => CellTransform.Apply(transform, Around(part.Boxes)))).ToList();
            return;
        }

        cells = new HashSet<Vector3I>();
        foreach (var part in Parts)
        {
            foreach (var transform in part.Transforms)
            {
                foreach (var box in part.Boxes)
                    cells.UnionWith(CellBox.Cells(CellTransform.Apply(transform, box)));
            }
        }
    }

    /// <summary>The same blocks, wherever they go. Compared by the lists, which tools keep while the blocks stay the same.</summary>
    public bool HasBlocksOf(PendingShape other) =>
        other != null && Parts.Count == other.Parts.Count && Parts.Zip(other.Parts, (a, b) => ReferenceEquals(a.Boxes, b.Boxes)).All(same => same);

    public bool IsSame(PendingShape other) =>
        HasBlocksOf(other) && Grid == other.Grid && Blocked == other.Blocked
        && Parts.Zip(other.Parts, (a, b) => a.Transforms.SequenceEqual(b.Transforms)).All(same => same)
        && Loose.SequenceEqual(other.Loose);

    /// <param name="withBoxes">False when the reader has the same blocks already.</param>
    public void Write(BinaryWriter writer, bool withBoxes)
    {
        writer.Write(Grid);
        writer.Write(Blocked);
        writer.Write(withBoxes);
        writer.WriteNumber(Parts.Count);
        foreach (var part in Parts)
        {
            if (withBoxes)
            {
                var boxes = part.Boxes.Count <= MaxBoxes ? part.Boxes : new[] { Around(part.Boxes) };
                writer.WriteNumber(boxes.Count);
                foreach (var box in boxes)
                    writer.WriteBox(box);
            }

            writer.WriteNumber(part.Transforms.Count);
            foreach (var transform in part.Transforms)
                writer.WriteTransform(transform);
        }

        writer.WriteNumber(Loose.Count);
        foreach (var (world, box) in Loose)
        {
            writer.WritePosition(world.Translation);
            writer.WriteVector(world.Forward);
            writer.WriteVector(world.Up);
            writer.WriteVector(box.Min);
            writer.WriteVector(box.Max);
        }
    }

    /// <param name="before">What the same player showed before, whose blocks may be meant.</param>
    public static PendingShape Read(BinaryReader reader, PendingShape before)
    {
        var grid = reader.ReadInt64();
        var blocked = reader.ReadBoolean();
        var withBoxes = reader.ReadBoolean();
        var parts = new Part[reader.ReadCount()];
        for (var i = 0; i < parts.Length; i++)
        {
            var boxes = withBoxes
                ? Enumerable.Range(0, reader.ReadCount()).Select(_ => reader.ReadBox()).ToList()
                : i < before?.Parts.Count ? before.Parts[i].Boxes : Array.Empty<BoundingBoxI>();
            parts[i] = new Part(boxes, Enumerable.Range(0, reader.ReadCount()).Select(_ => reader.ReadTransform()).ToList());
        }

        var loose = new (MatrixD, BoundingBoxD)[reader.ReadCount()];
        for (var i = 0; i < loose.Length; i++)
        {
            var world = MatrixD.CreateWorld(reader.ReadPosition(), reader.ReadVector(), reader.ReadVector());
            loose[i] = (world, new BoundingBoxD(reader.ReadVector(), reader.ReadVector()));
        }

        return new PendingShape { Grid = grid, Blocked = blocked, Parts = parts, Loose = loose };
    }

    public static BoundingBoxI Around(IReadOnlyList<BoundingBoxI> boxes)
    {
        var around = boxes[0];
        foreach (var box in boxes)
            around.Include(box);
        return around;
    }
}

/// <summary>What a player shows of what they are doing.</summary>
public sealed class PeerActivity
{
    /// <summary>Their camera and cursor, null until they have been told or while their editor is closed.</summary>
    public PointerState? Pointer { get; internal set; }

    /// <summary>When the cursor last moved, in <see cref="Presence.Now"/>.</summary>
    public double PointedAt { get; internal set; }

    public IReadOnlyList<SelectedPart> Selected { get; internal set; } = Array.Empty<SelectedPart>();

    /// <summary>What they are about to do, null for nothing.</summary>
    public PendingShape Pending { get; internal set; }

    // The number of the last pointer message, which may arrive out of order
    internal byte LastPointer;
}
