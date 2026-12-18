using System;
using System.Collections.Generic;
using Sandbox.Definitions;
using Sandbox.Game.EntityComponents;
using Sandbox.Game.Entities;
using Sandbox.Game.GameSystems.Conveyors;
using Sandbox.ModAPI;
using VRage;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>How a mark of the conveyor overlay is drawn.</summary>
[Flags]
public enum ConveyorMarks : byte
{
    None = 0,

    /// <summary>Of a small conveyor port: drawn thinner.</summary>
    Small = 1,

    /// <summary>Not working or not connected: its thickness pulses.</summary>
    Pulse = 2,
}

/// <summary>A line from a block's middle to one of its ports, in grid space.</summary>
public readonly record struct ConveyorLine(Vector3 From, Vector3 To, Color Color, ConveyorMarks Marks);

/// <summary>A dot at a block's middle, in grid space.</summary>
public readonly record struct ConveyorDot(Vector3 At, Color Color, ConveyorMarks Marks);

/// <summary>An arrow on a one-way port, pointing the way items go, in grid space.</summary>
public readonly record struct ConveyorArrow(Vector3 At, Base6Directions.Direction Direction, Color Color, ConveyorMarks Marks);

/// <summary>A see-through box for one of a block's inventories, in grid space.</summary>
public readonly record struct ConveyorBox(Vector3 At, Color Color);

/// <summary>A line between two blocks on different grids that pass items (connectors, rotors, pistons, hinges).</summary>
public readonly record struct ConveyorLink(MyCubeBlock From, MyCubeBlock To, Color Color, ConveyorMarks Marks);

/// <summary>The marks of the conveyor overlay on one grid.</summary>
public sealed class ConveyorGridMarks
{
    public ConveyorGridMarks(MyCubeGrid grid)
    {
        Grid = grid;
    }

    public MyCubeGrid Grid { get; }
    public List<ConveyorLine> Lines { get; } = new List<ConveyorLine>();
    public List<ConveyorDot> Dots { get; } = new List<ConveyorDot>();
    public List<ConveyorArrow> Arrows { get; } = new List<ConveyorArrow>();
    public List<ConveyorBox> Boxes { get; } = new List<ConveyorBox>();
}

/// <summary>
/// The conveyor networks of a group of grids, worked out the way the Build Info mod's conveyor view (<c>/bi cn</c>)
/// does it, for the same picture: each block that takes conveyors has a line from its middle to each port that meets
/// a matching port of the next block. Blocks reached from one another through working blocks are a network, drawn in
/// one colour; the colours repeat after seven networks. A block that is not working (unfinished, damaged, a sorter
/// that is off or has no power) is drawn red and ends the network there, a block with no connection dark red.
/// Connectors, rotors, pistons and hinges have a magenta dot and a line to the block on the other grid, a block with
/// one port and one connection a dot in its network's colour (a dead end), a one-way port an arrow and an inventory
/// a see-through box.
/// </summary>
/// <remarks>
/// Ports come from the "detector_conveyor..." dummies of the block's model, as the game reads them
/// (<see cref="MyConveyorLine.GetBlockLinePositions"/>), less the ones that lead into the block itself.
/// </remarks>
public sealed class ConveyorNetworks
{
    public static readonly Color[] NetworkColors =
    {
        Color.Yellow,
        Color.Cyan,
        new Color(255, 190, 20),
        Color.Blue,
        Color.MediumSpringGreen,
        Color.SkyBlue,
        Color.LimeGreen,
    };

    /// <summary>Can connect to another grid: connectors, and the bases and tops of rotors, pistons and hinges.</summary>
    public static readonly Color ConnectableColor = new Color(255, 0, 255);

    /// <summary>Not connected to any other block.</summary>
    public static readonly Color IsolatedColor = new Color(100, 0, 0);

    /// <summary>Not working: items don't pass.</summary>
    public static readonly Color BrokenColor = new Color(255, 0, 0);

    /// <summary>Side of an inventory's box on a large grid, and on a small one.</summary>
    public const float BoxSizeLarge = 0.6f;

    public const float BoxSizeSmall = 0.18f;

    private const float BoxSpacing = 0.05f;

    // The Build Info mod draws no more boxes for a block than this
    private const int MaxBoxes = 5;

    private readonly Dictionary<MyCubeGrid, ConveyorGridMarks> grids = new Dictionary<MyCubeGrid, ConveyorGridMarks>();

    private ConveyorNetworks()
    {
    }

    public IReadOnlyCollection<ConveyorGridMarks> Grids => grids.Values;

    public List<ConveyorLink> Links { get; } = new List<ConveyorLink>();

    /// <summary>How many networks: groups of connected blocks, each in a colour.</summary>
    public int Networks { get; private set; }

    /// <summary>How many blocks take conveyors.</summary>
    public int Blocks { get; private set; }

    /// <summary>How many of the grids have power, of <see cref="GridCount"/>.</summary>
    public int Powered { get; private set; }

    public int GridCount { get; private set; }

    /// <summary>A port of a block's definition: its cell (from the definition's centre), its side and what passes.</summary>
    public readonly record struct Port(Vector3I Cell, Base6Directions.Direction Side, bool Small, bool In, bool Out);

    /// <summary>The ports of each block definition, worked out once.</summary>
    public sealed class PortCache
    {
        private readonly Dictionary<MyCubeBlockDefinition, Port[]> ports = new Dictionary<MyCubeBlockDefinition, Port[]>();

        public Port[] Of(MyCubeBlock block)
        {
            var definition = block.BlockDefinition;
            if (!ports.TryGetValue(definition, out var found))
                ports[definition] = found = Read(block);
            return found;
        }

        private static Port[] Read(MyCubeBlock block)
        {
            var definition = block.BlockDefinition;
            if (string.IsNullOrEmpty(definition.Model))
                return Array.Empty<Port>();

            MyConveyorLine.BlockLinePositionInformation[] positions;
            try
            {
                positions = MyConveyorLine.GetBlockLinePositions(block);
            }
            catch (Exception e)
            {
                MyLog.Default.WriteLine($"{Plugin.Name}: could not read the conveyor ports of {definition.Id}: {e.Message}");
                return Array.Empty<Port>();
            }

            var size = new BoundingBoxI(Vector3I.Zero, definition.Size - Vector3I.One);
            var result = new List<Port>(positions.Length);
            foreach (var position in positions)
            {
                // A port that leads into the block's own cells can't connect to another block
                var cell = position.Position.LocalGridPosition;
                var next = cell + definition.Center + Base6Directions.GetIntVector(position.Position.Direction);
                if (size.Contains(next) != ContainmentType.Disjoint)
                    continue;

                var conductivity = position.LineConductivity;
                result.Add(new Port(cell, position.Position.Direction, position.LineType == MyObjectBuilder_ConveyorLine.LineType.SMALL_LINE,
                    conductivity == MyObjectBuilder_ConveyorLine.LineConductivity.FORWARD, conductivity == MyObjectBuilder_ConveyorLine.LineConductivity.BACKWARD));
            }

            return result.ToArray();
        }
    }

    // A block's port that meets a port of the next block, and where the port is in grid space
    private readonly record struct Connection(int Port, Vector3 At, MyCubeBlock Other);

    private sealed class Conveyor
    {
        public Port[] Ports;
        public readonly List<Connection> Connections = new List<Connection>();
    }

    /// <summary>The networks of the grids, as they are now.</summary>
    public static ConveyorNetworks Find(ICollection<MyCubeGrid> grids, PortCache ports)
    {
        var networks = new ConveyorNetworks { GridCount = grids.Count };
        foreach (var grid in grids)
        {
            var state = grid.GridSystems?.ResourceDistributor?.ResourceStateByType(MyResourceDistributorComponent.ElectricityId);
            if (state is MyResourceStateEnum.Ok or MyResourceStateEnum.OverloadAdaptible)
                networks.Powered++;
        }

        var conveyors = Collect(grids, ports);
        networks.Blocks = conveyors.Count;
        networks.Map(conveyors);
        return networks;
    }

    /// <summary>Each block that takes conveyors, with the ports that meet a port of the next block.</summary>
    private static Dictionary<MyCubeBlock, Conveyor> Collect(ICollection<MyCubeGrid> grids, PortCache ports)
    {
        var conveyors = new Dictionary<MyCubeBlock, Conveyor>();
        foreach (var grid in grids)
        {
            foreach (var block in grid.GetFatBlocks())
            {
                if (TryGetPorts(block, ports, out var blockPorts))
                    conveyors[block] = new Conveyor { Ports = blockPorts };
            }
        }

        foreach (var pair in conveyors)
        {
            var block = pair.Key;
            var conveyor = pair.Value;
            var grid = block.CubeGrid;
            for (var p = 0; p < conveyor.Ports.Length; p++)
            {
                var port = conveyor.Ports[p];
                var (cell, side) = ToGrid(block, port);
                var facingCell = cell + Base6Directions.GetIntVector(side);
                var facingSide = Base6Directions.GetOppositeDirection(side);

                var other = grid.GetCubeBlock(facingCell)?.FatBlock;
                if (other == null || other == block || !conveyors.TryGetValue(other, out var otherConveyor))
                    continue;

                foreach (var otherPort in otherConveyor.Ports)
                {
                    if (otherPort.Small != port.Small)
                        continue;

                    var (otherCell, otherSide) = ToGrid(other, otherPort);
                    if (otherCell != facingCell || otherSide != facingSide)
                        continue;

                    // Two ports that both only take in, or both only give out, don't connect
                    if ((port.Out && otherPort.Out) || (port.In && otherPort.In))
                        continue;

                    var at = (Vector3)cell * grid.GridSize + Base6Directions.GetVector(side) * grid.GridSizeHalf;
                    conveyor.Connections.Add(new Connection(p, at, other));
                    break;
                }
            }
        }

        return conveyors;
    }

    private static bool TryGetPorts(MyCubeBlock block, PortCache ports, out Port[] blockPorts)
    {
        blockPorts = null;
        if (block.MarkedForClose || (block is not IMyConveyorEndpointBlock && block is not IMyConveyorSegmentBlock))
            return false;

        blockPorts = ports.Of(block);
        return blockPorts.Length > 0;
    }

    /// <summary>The port's cell and side on the block's grid.</summary>
    private static (Vector3I Cell, Base6Directions.Direction Side) ToGrid(MyCubeBlock block, Port port)
    {
        var orientation = block.Orientation;
        var matrix = new MatrixI(block.Position, orientation.Forward, orientation.Up);
        return (Vector3I.Transform(port.Cell, ref matrix), orientation.TransformDirection(port.Side));
    }

    private ConveyorGridMarks MarksOf(MyCubeGrid grid)
    {
        if (!grids.TryGetValue(grid, out var marks))
            grids[grid] = marks = new ConveyorGridMarks(grid);
        return marks;
    }

    /// <summary>Walks from each block not reached yet to all it connects to, giving each network a colour.</summary>
    private void Map(Dictionary<MyCubeBlock, Conveyor> conveyors)
    {
        var reached = new HashSet<MyCubeBlock>();
        var next = new Stack<MyCubeBlock>();
        var network = 0;
        foreach (var start in conveyors.Keys)
        {
            if (!reached.Add(start))
                continue;

            var color = NetworkColors[network % NetworkColors.Length];
            var connected = false;
            next.Push(start);
            while (next.Count > 0)
                connected |= Mark(next.Pop(), conveyors, color, reached, next);

            if (connected)
                network++;
        }

        Networks = network;
    }

    /// <summary>Adds the block's marks and the blocks it passes items to. False if it connects to nothing.</summary>
    private bool Mark(MyCubeBlock block, Dictionary<MyCubeBlock, Conveyor> conveyors, Color networkColor, HashSet<MyCubeBlock> reached, Stack<MyCubeBlock> next)
    {
        var conveyor = conveyors[block];
        var marks = MarksOf(block.CubeGrid);
        var grid = block.CubeGrid;
        var connections = conveyor.Connections;
        var hasConnections = connections.Count > 0;
        var hasLargePorts = Array.Exists(conveyor.Ports, port => !port.Small);
        var deadEnd = connections.Count == 1 && conveyor.Ports.Length == 1;
        var center = (Vector3)block.Position * grid.GridSize;

        // As MyGridConveyorSystem lets items through: a sorter must be working, any other block functional
        var working = block is IMyConveyorSorter ? block.IsWorking : block.IsFunctional;
        var color = working ? networkColor : BrokenColor;
        var pulse = working ? ConveyorMarks.None : ConveyorMarks.Pulse;

        foreach (var connection in connections)
        {
            var port = conveyor.Ports[connection.Port];
            var marksOfPort = pulse | (port.Small ? ConveyorMarks.Small : ConveyorMarks.None);
            marks.Lines.Add(new ConveyorLine(center, connection.At, color, marksOfPort));

            if (port.In || port.Out)
            {
                var side = ToGrid(block, port).Side;
                marks.Arrows.Add(new ConveyorArrow(connection.At, port.In ? Base6Directions.GetOppositeDirection(side) : side, color, marksOfPort));
            }

            if (working && reached.Add(connection.Other))
                next.Push(connection.Other);
        }

        // Connectors, and the bases and tops of rotors, pistons and hinges, pass items to the block on the other grid
        var linksGrids = false;
        MyCubeBlock across = null;
        switch (block)
        {
            case IMyShipConnector connector:
                linksGrids = true;
                if (connector.Status == Sandbox.ModAPI.Ingame.MyShipConnectorStatus.Connected)
                    across = connector.OtherConnector as MyCubeBlock;
                break;
            case IMyMechanicalConnectionBlock mechanical:
                linksGrids = true;
                across = mechanical.Top as MyCubeBlock;
                break;
            case IMyAttachableTopBlock top:
                linksGrids = true;
                across = top.Base as MyCubeBlock;
                break;
        }

        if (across != null && conveyors.TryGetValue(across, out var acrossConveyor))
        {
            hasConnections = true;
            if (reached.Add(across))
            {
                var acrossWorking = across.IsFunctional;
                var acrossLarge = Array.Exists(acrossConveyor.Ports, port => !port.Small);
                var linkMarks = (working && acrossWorking ? ConveyorMarks.None : ConveyorMarks.Pulse) | (hasLargePorts && acrossLarge ? ConveyorMarks.None : ConveyorMarks.Small);
                Links.Add(new ConveyorLink(block, across, working && acrossWorking ? color : BrokenColor, linkMarks));
                if (working)
                    next.Push(across);
            }
        }

        var size = hasLargePorts ? ConveyorMarks.None : ConveyorMarks.Small;
        if (linksGrids)
        {
            marks.Dots.Add(new ConveyorDot(center, working ? ConnectableColor : BrokenColor, size));
            deadEnd = false;
        }

        if (!hasConnections)
        {
            foreach (var port in conveyor.Ports)
            {
                var (cell, side) = ToGrid(block, port);
                var at = (Vector3)cell * grid.GridSize + Base6Directions.GetVector(side) * grid.GridSizeHalf;
                marks.Lines.Add(new ConveyorLine(center, at, IsolatedColor, ConveyorMarks.Pulse | (port.Small ? ConveyorMarks.Small : ConveyorMarks.None)));
            }
        }

        if (block.HasInventory)
            AddBoxes(marks, block, center, hasConnections ? color : IsolatedColor);

        if (deadEnd)
            marks.Dots.Add(new ConveyorDot(center, color, size));

        return hasConnections;
    }

    /// <summary>A box for each inventory, in a row down the block's own down direction.</summary>
    private static void AddBoxes(ConveyorGridMarks marks, MyCubeBlock block, Vector3 center, Color color)
    {
        var boxSize = block.CubeGrid.GridSizeEnum == MyCubeSize.Large ? BoxSizeLarge : BoxSizeSmall;
        var count = Math.Min(block.InventoryCount, MaxBoxes);
        var step = block.PositionComp.LocalMatrixRef.Down * (boxSize + BoxSpacing);
        var first = center - step * ((count - 1) * 0.5f);
        for (var i = 0; i < count; i++)
            marks.Boxes.Add(new ConveyorBox(first + step * i, color));
    }
}
