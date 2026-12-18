using Sandbox.Game.Entities.Cube;
using VRage.Game.Entity;

namespace ClientPlugin.Editor;

/// <summary>
/// See-through blocks. Dithering from 0 to 1 dissolves a block, at 1 entirely. Below 0 the block is drawn as the game
/// draws a projection, more see-through further from 0.
/// </summary>
public static class BlockLook
{
    public static void SetDithering(MySlimBlock block, float dithering)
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
