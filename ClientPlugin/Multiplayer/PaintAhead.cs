using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Editor;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.Multiplayer;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Multiplayer;

/// <summary>
/// A guest's paint shows at once, before the host has it. Until the host's own paint of those blocks comes back, paint
/// from before it is only remembered, so a colour that follows a slider doesn't jump back. Blocks the host left out
/// (they were moved or replaced meanwhile) get what the host has once it has answered.
/// </summary>
public static class PaintAhead
{
    private sealed class Ahead
    {
        public int Sequence;

        // How the host has the block
        public Vector3 Color;
        public MyStringHash Skin;
    }

    private static readonly Dictionary<MySlimBlock, Ahead> Pending = new Dictionary<MySlimBlock, Ahead>();
    private static int last;

    /// <summary>Some blocks look different here than on the host.</summary>
    public static bool Any => Pending.Count > 0;

    /// <summary>Paints the blocks here. Returns the number to send with the paint, and to <see cref="End"/> once it is answered.</summary>
    public static int Begin(IEnumerable<MySlimBlock> blocks, Vector3? color, MyStringHash? skin)
    {
        PaintTool.RestorePreview();
        last++;
        foreach (var block in blocks)
        {
            if (!Pending.TryGetValue(block, out var ahead))
                Pending[block] = ahead = new Ahead { Color = block.ColorMaskHSV, Skin = block.SkinSubtypeId };
            ahead.Sequence = last;
            block.CubeGrid.ChangeColorAndSkin(block, color, skin);
        }

        return last;
    }

    /// <summary>The host painted the block: paints it here, unless this player's newer paint is still on its way.</summary>
    /// <param name="author">Who painted it.</param>
    /// <param name="sequence">The number they gave the paint.</param>
    public static void Follow(MySlimBlock block, Vector3? color, MyStringHash? skin, ulong author, int sequence)
    {
        if (!Pending.TryGetValue(block, out var ahead))
        {
            block.CubeGrid.ChangeColorAndSkin(block, color, skin);
            return;
        }

        ahead.Color = color ?? ahead.Color;
        ahead.Skin = skin ?? ahead.Skin;
        if (author == Sync.MyId && sequence >= ahead.Sequence)
            Show(block, ahead);
    }

    /// <summary>The host has answered the paint with the number: what it left out goes back to how the host has it.</summary>
    public static void End(int sequence)
    {
        PaintTool.RestorePreview();
        foreach (var pair in Pending.Where(pair => pair.Value.Sequence <= sequence).ToList())
            Show(pair.Key, pair.Value);
    }

    private static void Show(MySlimBlock block, Ahead ahead)
    {
        Pending.Remove(block);
        if (SlimBlocks.IsLive(block))
            block.CubeGrid.ChangeColorAndSkin(block, ahead.Color, ahead.Skin);
    }

    public static void Clear() => Pending.Clear();
}
