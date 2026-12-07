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

    /// <summary>The colour and skin look the same as this one's.</summary>
    public bool Is(Vector3 color, MyStringHash skin) => skin == Skin && GridColors.Look(color) == GridColors.Look(Color);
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
        var colors = new Dictionary<(uint, MyStringHash), Dictionary<(int, int, int), (Vector3 Color, int Count)>>();
        foreach (var grid in grids)
        {
            if (grid == null || grid.MarkedForClose)
                continue;

            foreach (var block in grid.GetBlocks())
            {
                // What the block really has, not the paint tool's preview
                var (color, skin) = PaintTool.RealColorAndSkin(block);
                var key = (Look(color), skin);
                if (!uses.TryGetValue(key, out var blocks))
                {
                    uses[key] = blocks = new ColorUse(color, skin);
                    colors[key] = new Dictionary<(int, int, int), (Vector3, int)>();
                }

                blocks.Blocks.Add(block);

                // Blocks keep colours converted: the same colour can differ in the last digits
                var exact = colors[key];
                var rounded = (Round(color.X), Round(color.Y), Round(color.Z));
                exact[rounded] = exact.TryGetValue(rounded, out var seen) ? (seen.Color, seen.Count + 1) : (color, 1);
            }
        }

        return uses.Select(pair => Commonest(pair.Value, colors[pair.Key]))
            .OrderByDescending(use => use.Blocks.Count).ThenBy(use => use.Color.X).ThenBy(use => use.Skin.String).ToList();
    }

    /// <summary>The colour as it shows, as packed RGB.</summary>
    public static uint Look(Vector3 hsvOffset) => ColorPalette.ToColor(hsvOffset).PackedValue | 0xFF000000;

    private static ColorUse Commonest(ColorUse use, Dictionary<(int, int, int), (Vector3 Color, int Count)> exact)
    {
        if (exact.Count < 2)
            return use;

        var result = new ColorUse(exact.Values.OrderByDescending(color => color.Count).First().Color, use.Skin);
        result.Blocks.AddRange(use.Blocks);
        return result;
    }

    private static int Round(float value) => (int)Math.Round(value * 10000);
}
