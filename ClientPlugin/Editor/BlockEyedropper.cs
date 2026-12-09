using ClientPlugin.UI;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The block eyedropper, with a block in hand: Alt + click takes the block under the cursor (the one
/// <see cref="BlockPicker"/> aims at) in hand instead, and Alt + drag picks it up like a palette tile, to drop it onto
/// a toolbar slot. While Alt is held the cursor is an eyedropper and the block it would take is highlighted.
/// </summary>
public sealed class BlockEyedropper
{
    private readonly Ui ui;
    private readonly BlockPicker picker;
    private readonly MouseRayPlacementProvider placement;

    // The block offered for dragging by the last Alt + press, until it is let go
    private Pick offered;

    /// <summary>What the eyedropper drags: a block definition, but not a palette tile's, so the palette ignores its click.</summary>
    public sealed class Pick
    {
        public Pick(MyCubeBlockDefinition definition)
        {
            Definition = definition;
        }

        public MyCubeBlockDefinition Definition { get; }
    }

    public BlockEyedropper(Ui ui, BlockPicker picker, MouseRayPlacementProvider placement)
    {
        this.ui = ui;
        this.picker = picker;
        this.placement = placement;
    }

    private static bool IsPlacing => MyCubeBuilder.Static?.IsActivated == true;

    /// <summary>Alt is held with a block in hand, or an Alt + press waits to be let go: the builder gets no clicks.</summary>
    public bool IsActive => (IsPlacing && MyInput.Static.IsAnyAltKeyPressed()) || offered != null;

    /// <summary>The block a click would take, while the eyedropper is on.</summary>
    private MySlimBlock Target => IsActive && picker.HasBlock && picker.Block.BlockDefinition is MyCubeBlockDefinition ? picker.Block : null;

    /// <summary>A left press in the world: offers the block under the cursor for dragging. True if the eyedropper took the press.</summary>
    public bool TryPress(IMyInput input)
    {
        if (!IsActive || !input.IsNewLeftMousePressed())
            return false;

        if (Target?.BlockDefinition is MyCubeBlockDefinition definition)
        {
            offered = new Pick(definition);
            ui.OfferDrag(offered, definition.Icons);
        }

        return true;
    }

    /// <summary>
    /// Once per frame while the UI is drawn, after the toolbar took its drops: a press let go without dragging takes the
    /// block in hand, one dragged onto a slot was put there by the toolbar.
    /// </summary>
    public void Update()
    {
        if (offered == null)
            return;

        if (ui.WasClicked(offered))
        {
            BuilderBlocks.SelectBlock(offered.Definition, placement);
            offered = null;
        }
        else if (!ui.IsDragging && !MyInput.Static.IsLeftMousePressed())
        {
            offered = null;
        }
    }

    /// <summary>The block a click would take.</summary>
    public void Draw(ScreenLines lines)
    {
        if (Target is { } block && !ui.IsDragging)
            Overlay.DrawFindHighlight(lines, block);
    }

    /// <summary>The eyedropper cursor replaces the mouse pointer while Alt is held over the world.</summary>
    public bool ShowsCursor => IsActive && !ui.IsDragging && ui.HasMouse && !ui.MouseOverUi;
}
