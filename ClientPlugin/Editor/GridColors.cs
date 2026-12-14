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
    // Blocks keep colours converted, so the same colour can differ in the last digits: each exact colour, rounded,
    // with the first of its values and how many blocks have it
    private readonly Dictionary<(int, int, int), (Vector3 Color, int Count)> exact = new Dictionary<(int, int, int), (Vector3, int)>();

    public ColorUse(MyStringHash skin)
    {
        Skin = skin;
    }

    /// <summary>The colour as an HSV offset, as blocks keep it: the one most of the blocks have.</summary>
    public Vector3 Color { get; private set; }

    public MyStringHash Skin { get; }

    public List<MySlimBlock> Blocks { get; } = new List<MySlimBlock>();

    /// <summary>The colour and skin look the same as this one's.</summary>
    public bool Is(Vector3 color, MyStringHash skin) => skin == Skin && GridColors.Look(color) == GridColors.Look(Color);

    /// <summary>The colour and skin look the same as <paramref name="other"/>'s, as a row of an older list.</summary>
    public bool Is(ColorUse other) => Is(other.Color, other.Skin);

    /// <summary>Counts in a block that has this colour, give or take what doesn't show. <see cref="Settle"/> once all are in.</summary>
    public void Add(MySlimBlock block, Vector3 color)
    {
        Blocks.Add(block);
        var rounded = (Round(color.X), Round(color.Y), Round(color.Z));
        exact[rounded] = exact.TryGetValue(rounded, out var seen) ? (seen.Color, seen.Count + 1) : (color, 1);
    }

    /// <summary>Takes the colour most of the blocks counted in have.</summary>
    public ColorUse Settle()
    {
        Color = exact.Values.OrderByDescending(color => color.Count).First().Color;
        return this;
    }

    private static int Round(float value) => (int)Math.Round(value * 10000);
}

/// <summary>
/// The colours and skins in use on grids, most used first. Colours that look the same are one (greys keep the hue and
/// saturation they were painted with, which doesn't show), with the colour most of its blocks have.
/// </summary>
public static class GridColors
{
    public static List<ColorUse> Of(IEnumerable<MyCubeGrid> grids)
    {
        var uses = new Dictionary<(uint, MyStringHash), ColorUse>();
        foreach (var grid in grids)
        {
            if (grid == null || grid.MarkedForClose)
                continue;

            foreach (var block in grid.GetBlocks())
            {
                // What the block really has, not the paint tool's preview
                var (color, skin) = PaintTool.RealColorAndSkin(block);
                var key = (Look(color), skin);
                if (!uses.TryGetValue(key, out var use))
                    uses[key] = use = new ColorUse(skin);
                use.Add(block, color);
            }
        }

        return uses.Values.Select(use => use.Settle()).OrderByDescending(use => use.Blocks.Count).ThenBy(use => use.Color.X).ThenBy(use => use.Skin.String).ToList();
    }

    /// <summary>The colour as it shows, as packed RGB.</summary>
    public static uint Look(Vector3 hsvOffset) => ColorPalette.ToColor(hsvOffset).PackedValue | 0xFF000000;
}
