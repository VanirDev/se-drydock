using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>Makes a subassembly of blocks of one grid (<see cref="Subassemblies.Create"/>). The result's message is its name.</summary>
public sealed class MakeSubassemblyEdit : Edit
{
    private MyCubeGrid grid;
    private List<MySlimBlock> blocks;
    private Guid parent;

    public MakeSubassemblyEdit()
    {
    }

    public MakeSubassemblyEdit(MyCubeGrid grid, List<MySlimBlock> blocks, Guid parent)
    {
        this.grid = grid;
        this.blocks = blocks;
        this.parent = parent;
    }

    public override void Run(Action<EditResult> done)
    {
        var created = grid == null ? null : Subassemblies.Create(grid, blocks, parent);
        done(created == null
            ? EditResult.Failed("Select blocks of one grid to make a subassembly")
            : new EditResult { Message = created.Name, Count = Subassemblies.Blocks(grid, created).Count });
    }

    public override void Write(BinaryWriter writer)
    {
        writer.Write(grid.EntityId);
        BlockSet.Of(blocks).Write(writer);
        writer.WriteId(parent);
    }

    public override void Read(BinaryReader reader)
    {
        MyEntities.TryGetEntityById(reader.ReadInt64(), out grid);
        blocks = BlockSet.Read(reader).Find();
        parent = reader.ReadId();
    }
}

/// <summary>Changes subassemblies of a grid that are there: breaks them up, or renames one.</summary>
public sealed class ChangeSubassembliesEdit : Edit
{
    private MyCubeGrid grid;
    private List<Guid> ids;
    private string name;

    public ChangeSubassembliesEdit()
    {
    }

    /// <param name="name">The new name of the only one given, null to break them up.</param>
    public ChangeSubassembliesEdit(MyCubeGrid grid, IEnumerable<Subassembly> subassemblies, string name = null)
    {
        this.grid = grid;
        ids = subassemblies.Select(subassembly => subassembly.Id).ToList();
        this.name = name;
    }

    public override void Run(Action<EditResult> done)
    {
        var found = ids.Select(id => Subassemblies.ById(grid, id)).Where(subassembly => subassembly != null).ToList();
        if (found.Count == 0)
        {
            done(EditResult.Failed("The subassembly is gone"));
            return;
        }

        if (name != null)
            Subassemblies.Rename(grid, found[0], name);
        else
            Subassemblies.Dissolve(grid, found);
        done(new EditResult { Count = found.Count });
    }

    public override void Write(BinaryWriter writer)
    {
        writer.Write(grid.EntityId);
        writer.WriteNumber(ids.Count);
        ids.ForEach(writer.WriteId);
        writer.WriteText(name);
    }

    public override void Read(BinaryReader reader)
    {
        MyEntities.TryGetEntityById(reader.ReadInt64(), out grid);
        ids = Enumerable.Range(0, reader.ReadCount()).Select(_ => reader.ReadId()).ToList();
        name = reader.ReadText();
    }
}

/// <summary>Sets, moves or removes one of a grid's mirror planes.</summary>
public sealed class PlaneEdit : Edit
{
    private MyCubeGrid grid;
    private int axis;
    private int? doubled;
    private string name;

    public PlaneEdit()
    {
    }

    /// <param name="doubled">Twice the plane's cell position, null for no plane.</param>
    /// <param name="name">Names the undo step, null to make none.</param>
    public PlaneEdit(MyCubeGrid grid, int axis, int? doubled, string name)
    {
        this.grid = grid;
        this.axis = axis;
        this.doubled = doubled;
        this.name = name;
    }

    public override void Run(Action<EditResult> done)
    {
        if (grid != null)
        {
            var before = Symmetry.PlaneDoubled(grid, axis);
            Symmetry.SetPlane(grid, axis, doubled);
            if (name != null && before != doubled)
                UndoHistory.RecordChange(grid, name, found => Change(found, doubled, before), found => Change(found, before, doubled));
        }

        done(new EditResult { Ok = grid != null });
    }

    /// <summary>False if another player moved the plane since.</summary>
    private bool Change(MyCubeGrid found, int? from, int? to)
    {
        if (SharedWorld.IsShared && Symmetry.PlaneDoubled(found, axis) != from)
            return false;

        Symmetry.SetPlane(found, axis, to);
        return true;
    }

    public override void Write(BinaryWriter writer)
    {
        writer.Write(grid.EntityId);
        writer.Write((byte)axis);
        writer.Write(doubled.HasValue);
        writer.WriteNumber(doubled ?? 0);
        writer.WriteText(name);
    }

    public override void Read(BinaryReader reader)
    {
        MyEntities.TryGetEntityById(reader.ReadInt64(), out grid);
        axis = Math.Min((int)reader.ReadByte(), 2);
        var set = reader.ReadBoolean();
        var value = reader.ReadNumber();
        doubled = set ? value : null;
        name = reader.ReadText();
    }
}

/// <summary>Changes a grid's rotational symmetry.</summary>
public sealed class RotationEdit : Edit
{
    private MyCubeGrid grid;
    private string name;
    private string settings;

    public RotationEdit()
    {
    }

    /// <param name="name">Names the undo step.</param>
    public RotationEdit(MyCubeGrid grid, string name, RotationSettings settings)
    {
        this.grid = grid;
        this.name = name;
        this.settings = RotationalSymmetry.Serialize(settings);
    }

    public override void Run(Action<EditResult> done)
    {
        if (grid != null)
            RotationalSymmetry.Change(grid, name, RotationalSymmetry.Parse(settings));
        done(new EditResult { Ok = grid != null });
    }

    public override void Write(BinaryWriter writer)
    {
        writer.Write(grid.EntityId);
        writer.Write(name);
        writer.WriteText(settings);
    }

    public override void Read(BinaryReader reader)
    {
        MyEntities.TryGetEntityById(reader.ReadInt64(), out grid);
        name = reader.ReadString();
        settings = reader.ReadText();
    }
}

/// <summary>
/// The game's own paste is about to come from this player: it becomes one step, joins the opened subassembly and gets
/// its symmetric copies (<see cref="CopyPaste"/>). The result comes once it has landed.
/// </summary>
public sealed class PasteEdit : Edit
{
    private List<MyCubeGrid> targets;

    public PasteEdit()
    {
    }

    /// <param name="targets">The grids the paste may merge into, null when the paste that was announced isn't coming.</param>
    public PasteEdit(List<MyCubeGrid> targets) => this.targets = targets;

    public override void Run(Action<EditResult> done)
    {
        if (targets != null)
        {
            CopyPaste.Expect(targets, done);
            return;
        }

        CopyPaste.NotComing();
        done(new EditResult());
    }

    public override void Write(BinaryWriter writer)
    {
        writer.Write(targets != null);
        writer.WriteNumber(targets?.Count ?? 0);
        targets?.ForEach(grid => writer.Write(grid.EntityId));
    }

    public override void Read(BinaryReader reader)
    {
        var comes = reader.ReadBoolean();
        var grids = Enumerable.Range(0, reader.ReadCount())
            .Select(_ => MyEntities.TryGetEntityById(reader.ReadInt64(), out MyCubeGrid grid) ? grid : null).Where(grid => grid != null).ToList();
        targets = comes ? grids : null;
    }
}
