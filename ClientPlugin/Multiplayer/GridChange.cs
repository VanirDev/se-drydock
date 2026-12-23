using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Editor;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Multiplayer;

/// <summary>
/// A change the host made to a grid that the game doesn't send to the other players. Every change of a grid has the
/// next <see cref="Revision"/>, which also goes with the grid when the game sends it whole (<see cref="GridSync"/>), so
/// each player makes each change exactly once.
/// </summary>
public abstract class GridChange
{
    private enum Kind : byte
    {
        Add,
        Move,
        Paint,
        Settings,
    }

    public long GridId { get; private set; }

    public int Revision { get; private set; }

    private Kind KindOf => this switch
    {
        BlocksAdded => Kind.Add,
        BlocksMoved => Kind.Move,
        BlocksPainted => Kind.Paint,
        _ => Kind.Settings,
    };

    /// <summary>The change can't be made in this frame, try in the next.</summary>
    public virtual bool MustWait => false;

    /// <summary>Makes the change here. False if the grid isn't as it was on the host.</summary>
    public abstract bool Apply(MyCubeGrid grid);

    protected abstract void WriteContents(BinaryWriter writer);

    protected abstract void ReadContents(BinaryReader reader);

    public void Write(BinaryWriter writer, long gridId, int revision)
    {
        writer.Write((byte)KindOf);
        writer.Write(gridId);
        writer.WriteNumber(revision);
        WriteContents(writer);
    }

    public static GridChange Read(BinaryReader reader)
    {
        var kind = (Kind)reader.ReadByte();
        GridChange change = kind switch
        {
            Kind.Add => new BlocksAdded(),
            Kind.Move => new BlocksMoved(),
            Kind.Paint => new BlocksPainted(),
            Kind.Settings => new SettingsChanged(),
            _ => throw new InvalidDataException($"Unknown grid change {kind}"),
        };
        change.GridId = reader.ReadInt64();
        change.Revision = reader.ReadNumber();
        change.ReadContents(reader);
        return change;
    }
}

/// <summary>Blocks added with their settings, contents and terminal groups.</summary>
public sealed class BlocksAdded : GridChange
{
    private List<MyObjectBuilder_CubeBlock> builders = new List<MyObjectBuilder_CubeBlock>();
    private List<List<string>> groups = new List<List<string>>();

    /// <summary>The blocks as they are now.</summary>
    public static BlocksAdded Of(MyCubeGrid grid, IEnumerable<MySlimBlock> blocks)
    {
        var change = new BlocksAdded();
        foreach (var block in blocks)
        {
            if (block.CubeGrid != grid || !SlimBlocks.IsLive(block))
                continue;

            change.builders.Add(block.GetObjectBuilder(copy: true));
            change.groups.Add(TerminalGroups.Of(grid, block));
        }

        return change;
    }

    public bool IsEmpty => builders.Count == 0;

    // A block removed in this frame keeps its id until the frame ends
    public override bool MustWait => builders.Any(builder => builder.EntityId != 0 && MyEntities.TryGetEntityById(builder.EntityId, out var entity) && entity.MarkedForClose);

    public override bool Apply(MyCubeGrid grid)
    {
        var same = true;
        for (var i = 0; i < builders.Count; i++)
        {
            var builder = builders[i];
            Vector3I min = builder.Min;
            if (grid.GetCubeBlock(min) is { } present)
            {
                same &= present.Min == min && present.BlockDefinition.Id.SubtypeName == builder.SubtypeName;
                continue;
            }

            if (((IMyCubeGrid)grid).AddBlock(builder, false) is not MySlimBlock block)
            {
                same = false;
                continue;
            }

            SlimBlocks.ForgetDefaultName(block);
            TerminalGroups.Add(grid, block, groups[i]);
        }

        return same;
    }

    protected override void WriteContents(BinaryWriter writer)
    {
        writer.WriteBuilders(builders);
        foreach (var names in groups)
        {
            writer.WriteNumber(names?.Count ?? 0);
            names?.ForEach(writer.Write);
        }
    }

    protected override void ReadContents(BinaryReader reader)
    {
        builders = reader.ReadBuilders();
        foreach (var _ in builders)
        {
            var count = reader.ReadCount();
            groups.Add(count == 0 ? null : Enumerable.Range(0, count).Select(_ => reader.ReadString()).ToList());
        }
    }
}

/// <summary>Blocks moved and turned within the grid, which stay the same blocks (<see cref="BlockMover"/>).</summary>
public sealed class BlocksMoved : GridChange
{
    private readonly List<(MatrixI Transform, List<Vector3I> Mins)> groups = new List<(MatrixI, List<Vector3I>)>();
    private ulong author;

    /// <param name="moves">Where each block was, and how it moved.</param>
    /// <param name="author">Who moved them.</param>
    public static BlocksMoved Of(IEnumerable<(BoundingBoxI Box, MatrixI Transform)> moves, ulong author)
    {
        var change = new BlocksMoved { author = author };
        foreach (var (box, transform) in moves)
        {
            var index = change.groups.FindIndex(group => CellTransform.Equals(group.Transform, transform));
            if (index < 0)
            {
                index = change.groups.Count;
                change.groups.Add((transform, new List<Vector3I>()));
            }

            change.groups[index].Mins.Add(box.Min);
        }

        return change;
    }

    public override bool Apply(MyCubeGrid grid)
    {
        var moves = new List<(MySlimBlock, MatrixI)>();
        foreach (var (transform, mins) in groups)
        {
            foreach (var min in mins)
            {
                if (grid.GetCubeBlock(min) is not { } block || block.Min != min)
                    return false;
                moves.Add((block, transform));
            }
        }

        var before = moves.Select(move => (CellBox.Of(move.Item1), move.Item2)).ToList();
        BlockMover.Move(grid, moves);
        UndoHistory.Follow(grid, before, author);
        return true;
    }

    protected override void WriteContents(BinaryWriter writer)
    {
        writer.Write(author);
        writer.WriteNumber(groups.Count);
        foreach (var (transform, mins) in groups)
        {
            writer.WriteTransform(transform);
            writer.WriteCells(mins);
        }
    }

    protected override void ReadContents(BinaryReader reader)
    {
        author = reader.ReadUInt64();
        var count = reader.ReadCount();
        for (var i = 0; i < count; i++)
            groups.Add((reader.ReadTransform(), reader.ReadCells()));
    }
}

/// <summary>Blocks painted in one colour and skin.</summary>
public sealed class BlocksPainted : GridChange
{
    private Vector3? color;
    private MyStringHash? skin;
    private List<Vector3I> mins = new List<Vector3I>();
    private ulong author;
    private int sequence;

    public BlocksPainted()
    {
    }

    /// <param name="author">Who painted them.</param>
    /// <param name="sequence">The number they gave the paint, which they have applied already (<see cref="PaintAhead"/>).</param>
    public BlocksPainted(Vector3? color, MyStringHash? skin, ulong author, int sequence)
    {
        this.color = color;
        this.skin = skin;
        this.author = author;
        this.sequence = sequence;
    }

    public bool IsLike(Vector3? otherColor, MyStringHash? otherSkin, int otherSequence) => color == otherColor && skin == otherSkin && sequence == otherSequence;

    public void Add(Vector3I min) => mins.Add(min);

    public override bool Apply(MyCubeGrid grid)
    {
        var same = true;
        foreach (var min in mins)
        {
            if (grid.GetCubeBlock(min) is not { } block || block.Min != min)
                same = false;
            else
                PaintAhead.Follow(block, color, skin, author, sequence);
        }

        grid.GridSystems.EmissiveSystem?.UpdateEmissivity();
        return same;
    }

    protected override void WriteContents(BinaryWriter writer)
    {
        writer.Write(author);
        writer.WriteNumber(sequence);
        writer.WritePaint(color, skin);
        writer.WriteCells(mins);
    }

    protected override void ReadContents(BinaryReader reader)
    {
        author = reader.ReadUInt64();
        sequence = reader.ReadNumber();
        (color, skin) = reader.ReadPaint();
        mins = reader.ReadCells();
    }
}

/// <summary>What the editor keeps about a grid besides its blocks, as it is now: subassemblies, mirror planes and rotational symmetry.</summary>
public sealed class SettingsChanged : GridChange
{
    private string subassemblies;
    private string rotation;
    private readonly int?[] planes = new int?[3];

    public static SettingsChanged Of(MyCubeGrid grid)
    {
        var change = new SettingsChanged { subassemblies = Subassemblies.Snapshot(grid), rotation = RotationalSymmetry.Snapshot(grid) };
        for (var axis = 0; axis < 3; axis++)
            change.planes[axis] = Symmetry.PlaneDoubled(grid, axis);
        return change;
    }

    public override bool Apply(MyCubeGrid grid)
    {
        if (Subassemblies.Snapshot(grid) != subassemblies)
            Subassemblies.Restore(grid, subassemblies);
        if (RotationalSymmetry.Snapshot(grid) != rotation)
            RotationalSymmetry.Restore(grid, rotation);
        for (var axis = 0; axis < 3; axis++)
        {
            if (Symmetry.PlaneDoubled(grid, axis) != planes[axis])
                Symmetry.SetPlane(grid, axis, planes[axis]);
        }

        return true;
    }

    protected override void WriteContents(BinaryWriter writer)
    {
        writer.WriteText(subassemblies);
        writer.WriteText(rotation);
        foreach (var plane in planes)
        {
            writer.Write(plane.HasValue);
            writer.WriteNumber(plane ?? 0);
        }
    }

    protected override void ReadContents(BinaryReader reader)
    {
        subassemblies = reader.ReadText();
        rotation = reader.ReadText();
        for (var axis = 0; axis < 3; axis++)
        {
            var set = reader.ReadBoolean();
            var doubled = reader.ReadNumber();
            planes[axis] = set ? doubled : null;
        }
    }
}
