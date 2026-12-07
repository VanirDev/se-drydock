using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>A colour and skin in use, with the blocks that have it.</summary>
public sealed class ColorUse
{
    public ColorUse(Vector3 color, MyStringHash skin)
    {
        Color = color;
        Skin = skin;
    }

    /// <summary>The colour as an HSV offset, as blocks keep it.</summary>
    public Vector3 Color { get; }

    public MyStringHash Skin { get; }

    public List<MySlimBlock> Blocks { get; } = new List<MySlimBlock>();

    public bool Is(Vector3 color, MyStringHash skin) => skin == Skin && Painter.SameColor(color, Color);
}

/// <summary>The colours and skins in use on grids, most used first.</summary>
public static class GridColors
{
    public static List<ColorUse> Of(IEnumerable<MyCubeGrid> grids)
    {
        var uses = new Dictionary<(int, int, int, MyStringHash), ColorUse>();
        foreach (var grid in grids)
        {
            if (grid == null || grid.MarkedForClose)
                continue;

            foreach (var block in grid.GetBlocks())
            {
                // What the block really has, not the paint tool's preview
                var (color, skin) = PaintTool.RealColorAndSkin(block);
                var key = (Round(color.X), Round(color.Y), Round(color.Z), skin);
                if (!uses.TryGetValue(key, out var use))
                    uses[key] = use = new ColorUse(color, skin);
                use.Blocks.Add(block);
            }
        }

        return uses.Values.OrderByDescending(use => use.Blocks.Count).ThenBy(use => use.Color.X).ThenBy(use => use.Skin.String).ToList();
    }

    // Blocks keep colours converted: the same colour can differ in the last digits
    private static int Round(float value) => (int)Math.Round(value * 10000);
}
