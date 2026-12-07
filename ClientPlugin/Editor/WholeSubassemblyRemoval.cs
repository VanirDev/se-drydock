using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// A subassembly is removed whole, like a block: when the block builder removes one of its blocks (right click,
/// Ctrl + right drag, or a mirrored copy of either), the rest of the subassembly it acts as part of
/// (<see cref="SubassemblyScope.UnitOf"/>) goes too, with the symmetric copies of its blocks, in the same undo step.
/// </summary>
public static class WholeSubassemblyRemoval
{
    private static readonly AccessTools.FieldRef<MyCubeBuilder, MyCubeBuilderGizmo> Gizmo =
        AccessTools.FieldRefAccess<MyCubeBuilder, MyCubeBuilderGizmo>("m_gizmo");

    // The other members of subassemblies the builder removed a block of, to remove on the next update
    private static readonly List<(MyCubeGrid Grid, List<Vector3I> Members)> Pending = new List<(MyCubeGrid, List<Vector3I>)>();
    private static bool applying;

    /// <summary>The block a right click would remove now, with a block in hand; null if none.</summary>
    public static MySlimBlock BuilderTarget
    {
        get
        {
            var builder = MyCubeBuilder.Static;
            if (builder?.IsActivated != true)
                return null;

            var block = Gizmo(builder)?.SpaceDefault?.m_removeBlock;
            return block?.CubeGrid != null && !block.CubeGrid.MarkedForClose ? block : null;
        }
    }

    /// <summary>
    /// With a block in hand, what a right click removes besides the block under the cursor (the builder outlines
    /// that one): the rest of its subassembly and the symmetric copies. Nothing while the ghost block is hidden.
    /// </summary>
    public static void Draw()
    {
        if (ShipyardController.HideBuilderGhost || BuilderTarget is not { } target)
            return;

        var removes = Targets.Of(target);
        if (removes.Leads.Count > 1 || removes.Copies.Count > 0)
            Overlay.DrawRemoval(removes);
    }

    /// <summary>Called for every block about to be removed, before it leaves its subassembly.</summary>
    internal static void OnBlockRemoving(MyCubeGrid grid, MySlimBlock block)
    {
        if (applying || !ShipyardController.IsOpen || MyCubeBuilder.Static?.IsActivated != true || !UndoHistory.Recording
            || !grid.InScene || grid.IsPreview || grid.IsBlockTrasferInProgress)
            return;

        var unit = SubassemblyScope.UnitOf(block);
        if (unit == null)
            return;

        var others = Subassemblies.Blocks(grid, unit).Select(other => other.Min).Where(min => min != block.Min).ToList();
        if (others.Count > 0)
            Pending.Add((grid, others));
    }

    /// <summary>Forgets what the builder did, when the editor closes.</summary>
    public static void Reset() => Pending.Clear();

    /// <summary>Once per frame while the editor is open, before the undo step closes.</summary>
    public static void Update()
    {
        if (Pending.Count == 0)
            return;

        applying = true;
        try
        {
            foreach (var (grid, members) in Pending)
            {
                if (grid.MarkedForClose)
                    continue;

                var blocks = members.Select(grid.GetCubeBlock).Where(block => block != null && members.Contains(block.Min)).Distinct().ToList();
                foreach (var block in Symmetry.WithCopies(blocks))
                {
                    if (block.CubeGrid == grid && grid.GetCubeBlock(block.Min) == block)
                        grid.RemoveBlock(block, updatePhysics: true);
                }
            }
        }
        finally
        {
            applying = false;
            Pending.Clear();
        }
    }
}
