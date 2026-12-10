using System;
using System.Collections.Generic;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Input;

namespace ClientPlugin.Editor;

/// <summary>
/// Which block the game's block builder has in hand: picking a block from the palette in the right size and variant,
/// and stepping through the variants of the block in hand like the game's mouse wheel does.
/// </summary>
public static class BuilderBlocks
{
    private static MyCubeBuilder Builder => MyCubeBuilder.Static;

    private static MyCubeBlockDefinition Held => Builder?.IsActivated == true ? Builder.CurrentBlockDefinition : null;

    /// <summary>
    /// The block a variant group's palette tile put in hand, or the variant Ctrl + wheel stepped to from it. While
    /// exactly this block is in hand, the group's tile is in hand too. Any other change of the block in hand forgets it:
    /// the editor's own ways here, and the builder taking a block or putting it away (<see cref="ForgetGroupPick"/>).
    /// A variant step outside the editor leaves a different block in hand, so the pick no longer matches.
    /// </summary>
    private static MyCubeBlockDefinition groupPick;

    /// <summary>The builder took a block in hand or put it away, so the block in hand no longer comes from a group tile.</summary>
    public static void ForgetGroupPick() => groupPick = null;

    /// <summary>
    /// A palette tile stands for both sizes of its block. Like the size choice of the G menu's info panel, it gives
    /// the size the builder is set to. Like a toolbar slot, picking it again while its block is in hand switches size.
    /// </summary>
    public static void PickTile(MyCubeBlockDefinition tileBlock, MouseRayPlacementProvider placement)
    {
        var builder = Builder;
        var held = Held;

        MyCubeBlockDefinition block;
        if (IsInHand(tileBlock))
        {
            // Keep the variant in hand, in the other size if it has one
            block = InSize(held, held.CubeSize == MyCubeSize.Large ? MyCubeSize.Small : MyCubeSize.Large) ?? held;
        }
        else
        {
            var size = builder?.CubeBuilderState?.CubeSizeMode ?? tileBlock.CubeSize;
            block = InSize(tileBlock, size) ?? tileBlock;
        }

        if (block != held)
            SelectBlock(block, placement);

        // SelectBlock forgets the pick, so remember it after
        groupPick = BlockCatalog.IsVariantGroupTile(tileBlock) ? Held : null;
    }

    /// <summary>
    /// The block in hand is this palette tile's block, in either size. A variant group's tile is also in hand while
    /// another variant of the group is, as long as that tile put it in hand (<see cref="groupPick"/>). A tile of a single
    /// variant is not in hand while its group's tile is.
    /// </summary>
    public static bool IsInHand(MyCubeBlockDefinition tileBlock)
    {
        var held = Held;
        if (held == null)
            return false;

        if (held == tileBlock || SamePair(held, tileBlock))
            return true;

        return held == groupPick && tileBlock.BlockVariantsGroup == held.BlockVariantsGroup && BlockCatalog.IsVariantGroupTile(tileBlock);
    }

    /// <summary>The block of the same pair in the given size, if it exists and can be used.</summary>
    private static MyCubeBlockDefinition InSize(MyCubeBlockDefinition block, MyCubeSize size)
    {
        if (block.CubeSize == size)
            return block;

        var sized = string.IsNullOrEmpty(block.BlockPairName) ? null : MyDefinitionManager.Static.TryGetDefinitionGroup(block.BlockPairName)?[size];
        return sized != null && sized.Public && sized.Enabled ? sized : null;
    }

    /// <summary>Puts exactly this block, in its own size, in hand.</summary>
    public static void SelectBlock(MyCubeBlockDefinition definition, MouseRayPlacementProvider placement)
    {
        groupPick = null;
        CopyPaste.Cancel();
        var builder = Builder;
        if (builder == null || (builder.IsActivated && builder.CurrentBlockDefinition == definition))
            return;

        // Activating the block that is already selected makes the builder switch grid size,
        // so always start from a deactivated builder to get exactly the block that was picked
        if (builder.IsActivated)
            builder.Deactivate();

        // With nothing in hand the builder activates the block in its current size mode (a small block turns into
        // its large counterpart), so switch the size mode first, and make sure the exact variant picked is in hand
        builder.CubeBuilderState?.SetCubeSize(definition.CubeSize);
        builder.Activate(BaseOfVariants(definition).Id);
        if (builder.IsActivated && builder.CurrentBlockDefinition != definition)
            UpdateCubeBlockStageDefinition(builder, definition);

        MyBlockBuilderBase.PlacementProvider = placement;
    }

    /// <summary>
    /// The game's own activation of a toolbar slot: picking the slot of the block already in hand switches its grid size.
    /// </summary>
    public static void ActivateToolbarSlot(MyToolbar toolbar, int slot)
    {
        groupPick = null;
        toolbar.ActivateItemAtSlot(slot);
    }

    /// <summary>
    /// The block whose variant list contains this variant, in the same size. The builder only fills its variant list
    /// (what Ctrl + wheel steps through) when that block is activated, then the variant is switched to.
    /// </summary>
    // BlockStages is what the builder itself still fills its variant list from
#pragma warning disable CS0618
    private static MyCubeBlockDefinition BaseOfVariants(MyCubeBlockDefinition variant)
    {
        if (variant.BlockStages != null && variant.BlockStages.Length > 0)
            return variant;

        var blocks = variant.BlockVariantsGroup?.Blocks;
        if (blocks == null)
            return variant;

        foreach (var candidate in blocks)
        {
            if (candidate.CubeSize == variant.CubeSize && candidate.BlockStages != null && Array.IndexOf(candidate.BlockStages, variant.Id) >= 0)
                return candidate;
        }

        return variant;
    }
#pragma warning restore CS0618

    private static readonly Action<MyCubeBuilder, MyCubeBlockDefinition> UpdateCubeBlockStageDefinition =
        AccessTools.MethodDelegate<Action<MyCubeBuilder, MyCubeBlockDefinition>>(
            AccessTools.Method(typeof(MyCubeBuilder), "UpdateCubeBlockStageDefinition"));

    /// <summary>
    /// Steps through the variants of the block in hand, the same list and filters the game uses for its mouse wheel
    /// (MyCubeBuilder.HandleBlockVariantsInput). The rotation of each variant is remembered by the game.
    /// </summary>
    public static void CycleVariant(int direction)
    {
        var builder = Builder;
        var current = builder?.CurrentBlockDefinition;
        var variants = GetVariants();
        if (current == null || variants.Count < 2)
            return;

        if (MyInput.Static.GetMouseScrollBlockSelectionInversion())
            direction = -direction;

        var index = Math.Max(0, variants.IndexOf(current));
        SetVariant(variants[((index + direction) % variants.Count + variants.Count) % variants.Count]);
    }

    /// <summary>
    /// Switches the block in hand to another variant of its group, as the game's mouse wheel does. A block a group's
    /// palette tile put in hand keeps that tile in hand.
    /// </summary>
    public static void SetVariant(MyCubeBlockDefinition variant)
    {
        var builder = Builder;
        if (builder?.CubeBuilderState == null)
            return;

        var followsPick = groupPick != null && groupPick == Held;
        UpdateCubeBlockStageDefinition(builder, variant);
        builder.CubeBuilderState.SetCurrentBlockForBlockVariantGroup(MyDefinitionManager.Static.GetDefinitionGroup(variant.BlockPairName));
        if (followsPick)
            groupPick = Held;
    }

    /// <summary>The variants of the block in hand that can be used, with the game's own filters for its mouse wheel.</summary>
    public static List<MyCubeBlockDefinition> GetVariants()
    {
        var result = new List<MyCubeBlockDefinition>();
        var stages = Builder?.CubeBuilderState?.CurrentBlockDefinitionStages;
        if (stages == null)
            return result;

        var dlc = MySession.Static.GetComponent<MySessionComponentDLC>();
        foreach (var candidate in stages)
        {
            if (candidate.Public && !candidate.IsInventoryItem && (dlc == null || dlc.HasDefinitionDLC(candidate, Sync.MyId)))
                result.Add(candidate);
        }

        return result;
    }

    /// <summary>A toolbar slot's block is "in hand" if it is the block in hand, its other size, or another variant of it.</summary>
    public static bool IsActiveBlock(MyCubeBlockDefinition slotBlock)
    {
        var current = Held;
        if (current == null || slotBlock == null)
            return false;

        if (slotBlock == current || SamePair(slotBlock, current))
            return true;
        if (slotBlock.BlockVariantsGroup != null && slotBlock.BlockVariantsGroup == current.BlockVariantsGroup)
            return true;

        // The variants the builder steps through for the block in hand
        var variants = Builder.CubeBuilderState?.CurrentBlockDefinitionStages;
        if (variants == null)
            return false;

        foreach (var variant in variants)
        {
            if (variant == slotBlock || SamePair(variant, slotBlock))
                return true;
        }

        return false;
    }

    private static bool SamePair(MyCubeBlockDefinition a, MyCubeBlockDefinition b)
    {
        return !string.IsNullOrEmpty(a.BlockPairName) && a.BlockPairName == b.BlockPairName;
    }
}
