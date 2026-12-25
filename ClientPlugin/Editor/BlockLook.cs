using System;
using System.Collections.Generic;
using Sandbox.Game.Entities.Cube;
using VRage.Game.Entity;

namespace ClientPlugin.Editor;

/// <summary>Why the editor makes a block see-through.</summary>
public enum SeeThrough
{
    /// <summary>The block waits to be moved, and its see-through copy shows where it goes (<see cref="PendingMove"/>).</summary>
    Moving,

    /// <summary>The Overlays menu fades or hides the blocks that aren't in the terminal (<see cref="NonFunctionalFilter"/>).</summary>
    NotFunctional,
}

/// <summary>
/// See-through blocks. A block can be see-through for more than one reason at once, each with its own dithering from
/// 0, solid, to 1, gone. It shows the most see-through one, so taking a reason off falls back to the others, and to the
/// block's own look once none is left. Only drawn, never saved.
/// </summary>
public static class BlockLook
{
    private static readonly int ReasonCount = Enum.GetValues(typeof(SeeThrough)).Length;
    private static readonly Dictionary<MySlimBlock, float[]> Reasons = new Dictionary<MySlimBlock, float[]>();

    /// <summary>How see-through the block is for the reason; 0 takes the reason off.</summary>
    public static void Set(MySlimBlock block, SeeThrough reason, float dithering)
    {
        if (!Reasons.TryGetValue(block, out var values))
        {
            if (dithering == 0f)
                return;

            Reasons[block] = values = new float[ReasonCount];
        }

        values[(int)reason] = dithering;
        var shown = 0f;
        foreach (var value in values)
            shown = Math.Max(shown, value);

        if (shown == 0f)
            Reasons.Remove(block);

        Apply(block, shown);
    }

    public static void Clear(MySlimBlock block, SeeThrough reason) => Set(block, reason, 0f);

    private static void Apply(MySlimBlock block, float dithering)
    {
        if (block.CubeGrid == null || block.CubeGrid.Closed || block.Dithering == dithering)
            return;

        block.Dithering = dithering;
        block.UpdateVisual(updatePhysics: false);
        if (block.FatBlock != null)
            SetSubpartTransparency(block.FatBlock, dithering);
    }

    private static void SetSubpartTransparency(MyEntity entity, float transparency)
    {
        if (entity.Subparts == null)
            return;

        foreach (var subpart in entity.Subparts.Values)
        {
            subpart.Render.Transparency = transparency;
            subpart.Render.RemoveRenderObjects();
            subpart.Render.AddRenderObjects();
            SetSubpartTransparency(subpart, transparency);
        }
    }
}
