using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRage.ObjectBuilders;
using VRage.ObjectBuilders.Private;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Multiplayer;

/// <summary>Writes and reads the values messages between players are made of. Reading throws on damaged data.</summary>
public static class Wire
{
    /// <summary>A whole number, short when it is near zero.</summary>
    public static void WriteNumber(this BinaryWriter writer, int value)
    {
        var bits = (uint)((value << 1) ^ (value >> 31));
        while (bits >= 0x80)
        {
            writer.Write((byte)(bits | 0x80));
            bits >>= 7;
        }

        writer.Write((byte)bits);
    }

    public static int ReadNumber(this BinaryReader reader)
    {
        uint bits = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            var next = reader.ReadByte();
            bits |= (uint)(next & 0x7F) << shift;
            if ((next & 0x80) == 0)
                return (int)(bits >> 1) ^ -(int)(bits & 1);
        }

        throw new InvalidDataException("A number in the message is too long");
    }

    /// <summary>The number of items that follow, each of which takes at least one byte.</summary>
    public static int ReadCount(this BinaryReader reader)
    {
        var count = reader.ReadNumber();
        if (count < 0 || count > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException($"The message can't hold {count} items");
        return count;
    }

    public static void WriteText(this BinaryWriter writer, string text)
    {
        writer.Write(text != null);
        if (text != null)
            writer.Write(text);
    }

    public static string ReadText(this BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    public static void WriteId(this BinaryWriter writer, Guid id) => writer.Write(id.ToByteArray());

    public static Guid ReadId(this BinaryReader reader) => new Guid(reader.ReadBytes(16));

    public static void WriteCell(this BinaryWriter writer, Vector3I cell)
    {
        writer.WriteNumber(cell.X);
        writer.WriteNumber(cell.Y);
        writer.WriteNumber(cell.Z);
    }

    public static Vector3I ReadCell(this BinaryReader reader) => new Vector3I(reader.ReadNumber(), reader.ReadNumber(), reader.ReadNumber());

    /// <summary>Cells in their order, each by its distance from the one before.</summary>
    public static void WriteCells(this BinaryWriter writer, IReadOnlyCollection<Vector3I> cells)
    {
        writer.WriteNumber(cells.Count);
        var last = Vector3I.Zero;
        foreach (var cell in cells)
        {
            writer.WriteCell(cell - last);
            last = cell;
        }
    }

    public static List<Vector3I> ReadCells(this BinaryReader reader)
    {
        var count = reader.ReadCount();
        var result = new List<Vector3I>(count);
        var last = Vector3I.Zero;
        for (var i = 0; i < count; i++)
        {
            last += reader.ReadCell();
            result.Add(last);
        }

        return result;
    }

    public static void WriteBox(this BinaryWriter writer, BoundingBoxI box)
    {
        writer.WriteCell(box.Min);
        writer.WriteCell(box.Max - box.Min);
    }

    public static BoundingBoxI ReadBox(this BinaryReader reader)
    {
        var min = reader.ReadCell();
        return new BoundingBoxI(min, min + reader.ReadCell());
    }

    public static void WriteTransform(this BinaryWriter writer, MatrixI transform)
    {
        writer.WriteCell(transform.Translation);
        writer.Write((byte)transform.Forward);
        writer.Write((byte)transform.Up);
    }

    public static MatrixI ReadTransform(this BinaryReader reader)
    {
        var translation = reader.ReadCell();
        var forward = (Base6Directions.Direction)reader.ReadByte();
        var up = (Base6Directions.Direction)reader.ReadByte();
        if (forward > Base6Directions.Direction.Down || up > Base6Directions.Direction.Down || Base6Directions.GetAxis(forward) == Base6Directions.GetAxis(up))
            throw new InvalidDataException("The message has a transform with directions that don't fit together");
        return new MatrixI(forward, up) { Translation = translation };
    }

    public static void WriteVector(this BinaryWriter writer, Vector3 vector)
    {
        writer.Write(vector.X);
        writer.Write(vector.Y);
        writer.Write(vector.Z);
    }

    public static Vector3 ReadVector(this BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    /// <summary>A colour, a skin or both to paint with.</summary>
    public static void WritePaint(this BinaryWriter writer, Vector3? color, MyStringHash? skin)
    {
        writer.Write(color.HasValue);
        if (color.HasValue)
            writer.WriteVector(color.Value);
        writer.WriteText(skin.HasValue ? skin.Value.String ?? string.Empty : null);
    }

    public static (Vector3? Color, MyStringHash? Skin) ReadPaint(this BinaryReader reader)
    {
        Vector3? color = reader.ReadBoolean() ? reader.ReadVector() : null;
        var skin = reader.ReadText();
        return (color, skin == null ? null : MyStringHash.GetOrCompute(skin));
    }

    public static void WritePosition(this BinaryWriter writer, Vector3D position)
    {
        writer.Write(position.X);
        writer.Write(position.Y);
        writer.Write(position.Z);
    }

    public static Vector3D ReadPosition(this BinaryReader reader)
    {
        var position = new Vector3D(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
        return position.IsValid() ? position : throw new InvalidDataException("The message has a position that isn't a number");
    }

    /// <summary>Blocks' object builders with everything they hold.</summary>
    public static void WriteBuilders(this BinaryWriter writer, List<MyObjectBuilder_CubeBlock> builders)
    {
        var holder = MyObjectBuilderSerializer.CreateNewObject<MyObjectBuilder_CubeGrid>();
        holder.CubeBlocks = builders;
        using var stream = new MemoryStream();
        if (!MyObjectBuilderSerializerKeen.SerializePB(stream, holder))
            throw new InvalidDataException("The blocks could not be written");
        writer.Write((int)stream.Length);
        writer.Write(stream.GetBuffer(), 0, (int)stream.Length);
    }

    public static List<MyObjectBuilder_CubeBlock> ReadBuilders(this BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length < 0 || length > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("The message ends within its blocks");
        using var stream = new MemoryStream(reader.ReadBytes(length));
        if (!MyObjectBuilderSerializerKeen.DeserializePB(stream, out MyObjectBuilder_CubeGrid holder) || holder == null)
            throw new InvalidDataException("The blocks could not be read");
        return holder.CubeBlocks ?? new List<MyObjectBuilder_CubeBlock>();
    }
}

/// <summary>Blocks as messages name them: by their grid's id and their min cell, in the order given.</summary>
public sealed class BlockSet
{
    private readonly List<(long Grid, List<Vector3I> Mins)> grids = new List<(long, List<Vector3I>)>();

    public static BlockSet Of(IEnumerable<MySlimBlock> blocks)
    {
        var result = new BlockSet();
        foreach (var group in blocks.Where(block => block?.CubeGrid != null).GroupBy(block => block.CubeGrid.EntityId))
            result.grids.Add((group.Key, group.Select(block => block.Min).ToList()));
        return result;
    }

    public int Count => grids.Sum(grid => grid.Mins.Count);

    public IReadOnlyList<(long Grid, List<Vector3I> Mins)> Grids => grids;

    /// <summary>The blocks that are there now.</summary>
    public List<MySlimBlock> Find()
    {
        var result = new List<MySlimBlock>();
        foreach (var (id, mins) in grids)
        {
            if (!MyEntities.TryGetEntityById(id, out MyCubeGrid grid) || grid.MarkedForClose)
                continue;

            foreach (var min in mins)
            {
                if (grid.GetCubeBlock(min) is { } block && block.Min == min)
                    result.Add(block);
            }
        }

        return result;
    }

    public void Write(BinaryWriter writer)
    {
        writer.WriteNumber(grids.Count);
        foreach (var (id, mins) in grids)
        {
            writer.Write(id);
            writer.WriteCells(mins);
        }
    }

    public static BlockSet Read(BinaryReader reader)
    {
        var result = new BlockSet();
        var count = reader.ReadCount();
        for (var i = 0; i < count; i++)
            result.grids.Add((reader.ReadInt64(), reader.ReadCells()));
        return result;
    }
}
