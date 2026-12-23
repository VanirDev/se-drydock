using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>Removes blocks as one step, keeping what they hold for an undo.</summary>
public sealed class RemoveEdit : Edit
{
    private List<MySlimBlock> blocks;
    private string verb;

    public RemoveEdit()
    {
    }

    /// <param name="verb">Names the undo step: Delete or Cut.</param>
    public RemoveEdit(List<MySlimBlock> blocks, string verb)
    {
        this.blocks = blocks;
        this.verb = verb;
    }

    public override void Run(Action<EditResult> done)
    {
        UndoHistory.Label($"{verb} {Counts.Blocks(blocks.Count)}");
        var removed = 0;
        foreach (var block in blocks)
        {
            if (!SlimBlocks.IsLive(block))
                continue;

            GridWrites.Remove(block);
            removed++;
        }

        UndoHistory.Commit();
        done(new EditResult { Count = removed });
    }

    public override void Write(BinaryWriter writer)
    {
        BlockSet.Of(blocks).Write(writer);
        writer.Write(verb);
    }

    public override void Read(BinaryReader reader)
    {
        blocks = BlockSet.Read(reader).Find();
        verb = reader.ReadString();
    }
}

/// <summary>Moves and turns blocks within their grid as one step.</summary>
public sealed class MoveEdit : Edit
{
    private MyCubeGrid grid;
    private List<(MySlimBlock Block, MatrixI Transform)> moves;
    private string verb;
    private bool complete = true;

    public MoveEdit()
    {
    }

    /// <param name="verb">Names the undo step: Move or Turn.</param>
    public MoveEdit(MyCubeGrid grid, List<(MySlimBlock Block, MatrixI Transform)> moves, string verb)
    {
        this.grid = grid;
        this.moves = moves;
        this.verb = verb;
    }

    public override void Run(Action<EditResult> done)
    {
        if (!Acting.IsLocal && Obstacle() is { } obstacle)
        {
            done(EditResult.Failed(obstacle));
            return;
        }

        UndoHistory.MoveBlocks(grid, moves, $"{verb} {Counts.Blocks(moves.Count)}");
        done(new EditResult { Count = moves.Count });
    }

    /// <summary>What has changed since the move was asked for that stops it now.</summary>
    private string Obstacle()
    {
        if (!complete || grid == null || moves.Count == 0)
            return "The blocks were changed, so they were not moved";

        var targets = moves.Select(move => CellTransform.Apply(move.Transform, CellBox.Of(move.Block))).ToList();
        var claimed = new HashSet<Vector3I>();
        var free = targets.SelectMany(CellBox.Cells).All(claimed.Add)
                   && BlockMover.InTheWay(grid, targets, new HashSet<MySlimBlock>(moves.Select(move => move.Block))).Count == 0;
        return free ? null : "Something is in the way now, so the blocks were not moved";
    }

    public override void Write(BinaryWriter writer)
    {
        writer.Write(verb);
        writer.Write(grid.EntityId);
        var groups = new List<(MatrixI Transform, List<Vector3I> Mins)>();
        foreach (var (block, transform) in moves)
        {
            if (groups.Count == 0 || !CellTransform.Equals(groups[groups.Count - 1].Transform, transform))
                groups.Add((transform, new List<Vector3I>()));
            groups[groups.Count - 1].Mins.Add(block.Min);
        }

        writer.WriteNumber(groups.Count);
        foreach (var (transform, mins) in groups)
        {
            writer.WriteTransform(transform);
            writer.WriteCells(mins);
        }
    }

    public override void Read(BinaryReader reader)
    {
        verb = reader.ReadString();
        MyEntities.TryGetEntityById(reader.ReadInt64(), out grid);
        moves = new List<(MySlimBlock, MatrixI)>();
        var count = reader.ReadCount();
        for (var i = 0; i < count; i++)
        {
            var transform = reader.ReadTransform();
            foreach (var min in reader.ReadCells())
            {
                var block = grid?.GetCubeBlock(min);
                if (block != null && block.Min == min)
                    moves.Add((block, transform));
                else
                    complete = false;
            }
        }
    }
}

/// <summary>Adds copies of blocks of one grid, each moved and turned from the one before, with their symmetric copies and subassemblies, as one step.</summary>
public sealed class CopyEdit : Edit
{
    private MyCubeGrid grid;
    private List<MySlimBlock> blocks;
    private List<SymmetricCopies.Set> sets;
    private MatrixI transform;
    private int copies;

    public CopyEdit()
    {
    }

    /// <param name="blocks">The blocks to copy, without their symmetric copies.</param>
    /// <param name="sets">What each copy adds: the blocks (without a <see cref="SymmetricCopies.Set.Copy"/>), and each of their symmetric copies.</param>
    public CopyEdit(MyCubeGrid grid, List<MySlimBlock> blocks, List<SymmetricCopies.Set> sets, MatrixI transform, int copies)
    {
        this.grid = grid;
        this.blocks = blocks;
        this.sets = sets;
        this.transform = transform;
        this.copies = copies;
    }

    /// <summary>The transform of each copy from the original blocks: applied once, twice, and so on.</summary>
    public static List<MatrixI> Transforms(MatrixI transform, int copies)
    {
        var result = new List<MatrixI> { transform };
        while (result.Count < copies)
            result.Add(CellTransform.Then(result[result.Count - 1], transform));
        return result;
    }

    public override void Run(Action<EditResult> done)
    {
        if (grid == null || blocks.Count == 0)
        {
            done(EditResult.Failed("The blocks were changed, so they were not copied"));
            return;
        }

        if (sets == null)
        {
            sets = new List<SymmetricCopies.Set> { SymmetricCopies.Of(grid, blocks) };
            sets.AddRange(SymmetricCopies.Symmetric(grid, blocks));
        }

        UndoHistory.Label("Copy {n}");
        var result = new EditResult { Blocks = new List<MySlimBlock>() };
        var skipped = 0;
        foreach (var each in Transforms(transform, copies))
        {
            foreach (var set in sets)
            {
                var newMins = new Dictionary<Vector3I, Vector3I>();
                var added = SymmetricCopies.Add(grid, set, set.Copy == null ? each : set.Copy.Conjugate(each), newMins, ref skipped);
                SymmetricCopies.CopySubassemblies(grid, newMins);
                if (set.Copy == null)
                    result.Blocks.AddRange(added);
                else
                    result.Symmetric += added.Count;
            }
        }

        UndoHistory.Commit();
        result.Count = result.Blocks.Count;
        result.Skipped = skipped;
        result.Ok = result.Count > 0;
        done(result);
    }

    public override void Write(BinaryWriter writer)
    {
        writer.Write(grid.EntityId);
        writer.WriteCells(blocks.Select(block => block.Min).ToList());
        writer.WriteTransform(transform);
        writer.WriteNumber(copies);
    }

    public override void Read(BinaryReader reader)
    {
        MyEntities.TryGetEntityById(reader.ReadInt64(), out grid);
        var mins = reader.ReadCells();
        blocks = mins.Select(min => grid?.GetCubeBlock(min)).Where((block, i) => block != null && block.Min == mins[i]).ToList();
        if (blocks.Count < mins.Count)
            blocks.Clear();
        transform = reader.ReadTransform();
        copies = MathHelper.Clamp(reader.ReadNumber(), 1, PendingCopy.MaxCopies);
    }
}

/// <summary>Gives blocks a colour, a skin or both. Goes into the step that is open, if one is.</summary>
public sealed class PaintEdit : Edit
{
    private List<MySlimBlock> blocks;
    private Vector3? color;
    private MyStringHash? skin;
    private int sequence;

    public PaintEdit()
    {
    }

    public PaintEdit(List<MySlimBlock> blocks, Vector3? color, MyStringHash? skin)
    {
        this.blocks = blocks;
        this.color = color;
        this.skin = skin;
    }

    public override void Run(Action<EditResult> done)
    {
        if (!Acting.IsLocal)
        {
            GridSync.PaintingFor(Acting.Current, sequence);

            // The game's own rules for painting: skins a player owns, on grids that aren't a stranger's
            if (skin.HasValue)
                skin = MySession.Static.GetComponent<MySessionComponentGameInventory>()?.ValidateItem(skin.Value, Acting.Current) ?? MyStringHash.NullOrEmpty;
        }

        var allowed = blocks.Select(block => block.CubeGrid).Distinct().ToDictionary(grid => grid, MayPaint);
        foreach (var block in blocks)
        {
            if (!SlimBlocks.IsLive(block))
                continue;

            if (allowed[block.CubeGrid])
                GridWrites.Paint(block, color, skin);
            else
                GridSync.Painted(block, block.ColorMaskHSV, block.SkinSubtypeId);
        }

        done(new EditResult { Count = blocks.Count });
    }

    private static bool MayPaint(MyCubeGrid grid)
    {
        if (Acting.IsLocal || grid.BigOwners.Count == 0 || MySession.Static.IsUserSpaceMaster(Acting.Current))
            return true;

        var player = MySession.Static.Players.TryGetIdentityId(Acting.Current);
        return grid.BigOwners.Any(owner => MyIDModule.GetRelationPlayerPlayer(owner, player) is MyRelationsBetweenPlayers.Self or MyRelationsBetweenPlayers.Allies);
    }

    public override Action Foresee()
    {
        sequence = PaintAhead.Begin(blocks, color, skin);
        return () => PaintAhead.End(sequence);
    }

    public override void Write(BinaryWriter writer)
    {
        writer.WriteNumber(sequence);
        writer.WritePaint(color, skin);
        BlockSet.Of(blocks).Write(writer);
    }

    public override void Read(BinaryReader reader)
    {
        sequence = reader.ReadNumber();
        (color, skin) = reader.ReadPaint();
        blocks = BlockSet.Read(reader).Find();
    }
}

/// <summary>Opens a step for the paint that follows and keeps it open, or closes it (a stroke, a slider being dragged).</summary>
public sealed class StrokeEdit : Edit
{
    private string name;

    public StrokeEdit()
    {
    }

    /// <param name="name">The step's name, null to end the stroke.</param>
    public StrokeEdit(string name) => this.name = name;

    public override void Run(Action<EditResult> done)
    {
        if (name != null)
        {
            UndoHistory.Label(name);
            UndoHistory.Hold();
        }
        else
        {
            UndoHistory.Release();
            UndoHistory.Commit();
        }

        done(new EditResult());
    }

    public override void Write(BinaryWriter writer) => writer.WriteText(name);

    public override void Read(BinaryReader reader) => name = reader.ReadText();
}

/// <summary>Undoes or redoes the last change to grids of the player asking.</summary>
public sealed class UndoEdit : Edit
{
    private bool undo;

    public UndoEdit()
    {
    }

    /// <param name="undo">False redoes.</param>
    public UndoEdit(bool undo) => this.undo = undo;

    public override void Run(Action<EditResult> done)
    {
        var ok = UndoHistory.Apply(undo, out var message);
        done(new EditResult { Ok = ok, Message = message });
    }

    public override void Write(BinaryWriter writer) => writer.Write(undo);

    public override void Read(BinaryReader reader) => undo = reader.ReadBoolean();
}
