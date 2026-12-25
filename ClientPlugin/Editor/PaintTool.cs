using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The Paint tool: paints the block the cursor ray hits, and with a radius the blocks around its cell, with
/// the colour and skin from the game's colour picker. While hovering, the blocks that would be painted already show
/// the new colour and skin; nothing is kept until the click. Dragging keeps painting, one undo step per stroke.
/// Ctrl + Shift + click paints the whole grid under the cursor instead, like the game's Ctrl + Shift paint does.
/// Blocks the Overlays menu fades or hides are treated as not there (<see cref="NonFunctionalFilter"/>).
/// <para>
/// The preview changes the blocks' real colour (the material must show), without recording it. It is taken off
/// (<see cref="RestorePreview"/>) before anything else touches the blocks: the editor drops it with its other
/// transient state before every action, and the world is never saved with it (<see cref="Patches.RestorePaintPreviewPatch"/>).
/// </para>
/// </summary>
public sealed class PaintTool
{
    public const int MaxRadius = 10;

    // The blocks showing the preview, with the colour and skin they really have
    private static readonly Dictionary<MySlimBlock, (Vector3 Color, MyStringHash Skin)> Previewed = new Dictionary<MySlimBlock, (Vector3, MyStringHash)>();

    private readonly Ui ui;
    private readonly BlockPicker picker;
    private readonly NonFunctionalFilter filter;
    private readonly Func<bool> inUse;
    private readonly Action leaveTool;
    private readonly Action<string, Color, int> showMessage;
    private readonly List<MySlimBlock> targets = new List<MySlimBlock>();
    private SymmetrySplit targetSplit = SymmetrySplit.None;
    private readonly HashSet<MySlimBlock> stroke = new HashSet<MySlimBlock>();
    private MyCubeGrid targetGrid;
    private MySlimBlock targetBlock;
    private int targetRadius = -1;
    private bool targetSurface;
    private Vector3I targetFacing;
    private Vector3 previewColor;
    private MyStringHash previewSkin;
    private bool previewApplyColor;
    private bool previewApplySkin;

    /// <param name="inUse">The tool is chosen and nothing else has the mouse (a block in hand, a paste, a menu).</param>
    /// <param name="leaveTool">Goes back to the Select tool (Esc).</param>
    public PaintTool(Ui ui, BlockPicker picker, NonFunctionalFilter filter, Func<bool> inUse, Action leaveTool, Action<string, Color, int> showMessage)
    {
        this.ui = ui;
        this.picker = picker;
        this.filter = filter;
        this.inUse = inUse;
        this.leaveTool = leaveTool;
        this.showMessage = showMessage;
    }

    public bool InUse => inUse();

    /// <summary>Alt + click took a block's colour and skin.</summary>
    public event Action<Vector3, MyStringHash> ColorTaken;

    /// <summary>Ctrl + Shift + click asked to paint every block of the grid (not its subgrids).</summary>
    public event Action<MyCubeGrid> GridPaintRequested;

    /// <summary>What a left click in the world does, by the modifiers held.</summary>
    private enum ClickAction
    {
        /// <summary>Paints with the brush, a drag keeps painting.</summary>
        Paint,

        /// <summary>Alt: takes the colour and skin of the block (eyedropper).</summary>
        TakeColor,

        /// <summary>Ctrl + Shift: paints every block of the block's grid, like the game's Ctrl + Shift paint.</summary>
        PaintGrid,
    }

    private static ClickAction ActionFor(IMyInput input) =>
        input.IsAnyAltKeyPressed() ? ClickAction.TakeColor
        : input.IsAnyCtrlKeyPressed() && input.IsAnyShiftKeyPressed() ? ClickAction.PaintGrid
        : ClickAction.Paint;

    /// <summary>What a click would do now: while a stroke goes on, the brush keeps painting whatever is held.</summary>
    private ClickAction Hovered => InUse && !IsStroking ? ActionFor(MyInput.Static) : ClickAction.Paint;

    /// <summary>Alt is held: a click takes the colour of the block under the cursor, which shows its own colour meanwhile.</summary>
    public bool IsEyedropping => Hovered == ClickAction.TakeColor;

    // A modifier other than the brush is held over a block: the block it acts on, shown instead of the brush's
    private ClickAction aimAction;
    private MySlimBlock aimBlock;

    private MySlimBlock AimBlock => aimBlock != null && SlimBlocks.IsLive(aimBlock) ? aimBlock : null;

    /// <summary>A stroke is being painted: the left button is held after a press in the world.</summary>
    public bool IsStroking { get; private set; }

    public int Radius
    {
        get => MathHelper.Clamp((int)Math.Round(Config.Current.PaintRadius), 0, MaxRadius);
        set => Config.Current.PaintRadius = MathHelper.Clamp(value, 0, MaxRadius);
    }

    /// <summary>With a radius, only blocks on the surface are painted, not the ones inside the hull.</summary>
    public bool SurfaceOnly
    {
        get => Config.Current.PaintSurfaceOnly;
        set => Config.Current.PaintSurfaceOnly = value;
    }

    /// <summary>Puts every previewed block back to its own colour and skin. Safe to call any time.</summary>
    public static void RestorePreview()
    {
        if (Previewed.Count == 0)
            return;

        using (UndoHistory.Suppress())
        {
            foreach (var pair in Previewed)
            {
                var block = pair.Key;
                var grid = block.CubeGrid;
                if (grid == null || grid.MarkedForClose || grid.GetCubeBlock(block.Min) != block)
                    continue;

                grid.ChangeColorAndSkin(block, pair.Value.Color, pair.Value.Skin);
            }
        }

        Previewed.Clear();
    }

    /// <summary>The colour and skin the block really has, under the preview it may be showing.</summary>
    public static (Vector3 Color, MyStringHash Skin) RealColorAndSkin(MySlimBlock block) =>
        Previewed.TryGetValue(block, out var original) ? original : (block.ColorMaskHSV, block.SkinSubtypeId);

    /// <summary>Ends the tool's work: a stroke ends, the preview goes away.</summary>
    public void Reset()
    {
        if (IsStroking)
            EndStroke();
        RestorePreview();
        targets.Clear();
        targetGrid = null;
        targetRadius = -1;
        aimBlock = null;
    }

    /// <summary>
    /// Once per frame: finds the blocks under the cursor and shows the preview on them, or paints them while a
    /// stroke is going on. Without the tool in use, or the cursor over the world, nothing is previewed.
    /// </summary>
    public void Update(bool mouseOverWorld)
    {
        if (!InUse)
        {
            Reset();
            return;
        }

        // Alt and Ctrl + Shift take the brush preview off, so the blocks show their own colour
        aimAction = Hovered;
        aimBlock = mouseOverWorld && aimAction != ClickAction.Paint ? picker.Block : null;
        if (!mouseOverWorld || !picker.HasBlock || aimAction != ClickAction.Paint)
        {
            RestorePreview();
            targets.Clear();
            targetGrid = null;
            return;
        }

        FindTargets(picker.Grid, picker.Block, Facing(picker.Grid, picker.HitNormal));
        if (IsStroking)
            PaintTargets();
        else
            ShowPreview();
    }

    /// <summary>
    /// A left press in the world: starts a stroke, with Alt takes the colour of the block, with Ctrl + Shift paints its
    /// whole grid. True if used.
    /// </summary>
    public bool TryPress(IMyInput input)
    {
        if (!InUse || !input.IsNewLeftMousePressed())
            return false;

        if (!picker.HasBlock)
            return true;

        var block = picker.Block;
        switch (ActionFor(input))
        {
            case ClickAction.TakeColor:
                PickColor(block);
                showMessage($"Picked {ColorPalette.Hex(block.ColorMaskHSV)}, {ColorPalette.SkinName(block.SkinSubtypeId)}", Theme.Accent, 2500);
                ColorTaken?.Invoke(block.ColorMaskHSV, block.SkinSubtypeId);
                break;
            case ClickAction.PaintGrid:
                GridPaintRequested?.Invoke(picker.Grid);
                break;
            default:
                BeginStroke();
                break;
        }

        return true;
    }

    /// <summary>While a stroke goes on, wherever the cursor is: it ends when the button is let go. True while stroking.</summary>
    public bool ContinueStroke(IMyInput input)
    {
        if (!IsStroking)
            return false;

        if (!input.IsLeftMousePressed() || !InUse)
            EndStroke();
        return true;
    }

    /// <summary>Shift + wheel, [ and ] change the radius. True if the input was used.</summary>
    public bool HandleKeys(IMyInput input)
    {
        if (!InUse || ui.KeyboardCaptured)
            return false;

        var wheel = Ui.WheelNotches;
        if (wheel != 0 && input.IsAnyShiftKeyPressed())
        {
            Radius += wheel > 0 ? 1 : -1;
            return true;
        }

        if (input.IsNewKeyPressed(MyKeys.OemOpenBrackets))
        {
            Radius--;
            return true;
        }

        if (input.IsNewKeyPressed(MyKeys.OemCloseBrackets))
        {
            Radius++;
            return true;
        }

        return false;
    }

    /// <summary>Esc: ends a stroke, then leaves the tool. False if the tool isn't in use.</summary>
    public bool TryCancel()
    {
        if (IsStroking)
        {
            EndStroke();
            return true;
        }

        if (!InUse)
            return false;

        Reset();
        leaveTool();
        return true;
    }

    private void BeginStroke()
    {
        IsStroking = true;
        stroke.Clear();
        UndoHistory.Label("Paint {p}");
        UndoHistory.Hold();
        PaintTargets();
    }

    private void EndStroke()
    {
        IsStroking = false;
        stroke.Clear();
        UndoHistory.Release();
        UndoHistory.Commit();
    }

    /// <summary>Takes the colour and skin of the block as the ones to paint and build with.</summary>
    private static void PickColor(MySlimBlock block)
    {
        if (block == null)
            return;

        // The block's own colour, not the preview it may be showing
        RestorePreview();
        ColorPalette.Take(block.ColorMaskHSV, block.SkinSubtypeId);
    }

    /// <summary>The grid direction the hit surface faces, zero if not known.</summary>
    private static Vector3I Facing(MyCubeGrid grid, Vector3 normal)
    {
        if (normal.LengthSquared() < 0.25f)
            return Vector3I.Zero;

        var local = Vector3D.TransformNormal(normal, grid.PositionComp.WorldMatrixNormalizedInv);
        var abs = Vector3D.Abs(local);
        if (abs.X >= abs.Y && abs.X >= abs.Z)
            return new Vector3I(Math.Sign(local.X), 0, 0);
        if (abs.Y >= abs.Z)
            return new Vector3I(0, Math.Sign(local.Y), 0);
        return new Vector3I(0, 0, Math.Sign(local.Z));
    }

    private void FindTargets(MyCubeGrid grid, MySlimBlock block, Vector3I facing)
    {
        var radius = Radius;
        var surface = SurfaceOnly;

        // Worked out again only when the cursor is on another block or face, or the settings changed
        if (grid == targetGrid && block == targetBlock && radius == targetRadius && surface == targetSurface && facing == targetFacing
            && targets.Count > 0 && targets.All(SlimBlocks.IsLive))
            return;

        targetGrid = grid;
        targetBlock = block;
        targetRadius = radius;
        targetSurface = surface;
        targetFacing = facing;
        targets.Clear();

        if (radius == 0)
        {
            targets.Add(block);
            AddSymmetricCopies();
            return;
        }

        // Cells whose centres are within the radius (in cells, plus half a cell) of the block's cell, like the game's
        // painting, which centres its brush on the block's position: the same shape wherever on the block the cursor is
        var center = block.Position;
        var reach = radius + 0.5;
        var min = center - new Vector3I(radius);
        var max = center + new Vector3I(radius);
        var found = new HashSet<MySlimBlock> { block };
        targets.Add(block);
        for (var x = min.X; x <= max.X; x++)
        for (var y = min.Y; y <= max.Y; y++)
        for (var z = min.Z; z <= max.Z; z++)
        {
            var cell = new Vector3I(x, y, z);
            var offset = cell - center;
            if (offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z > reach * reach)
                continue;

            var other = grid.GetCubeBlock(cell);
            if (other == null || filter.Filters(other) || !found.Add(other))
                continue;

            if (!surface || IsOnSurface(grid, other, facing, block))
                targets.Add(other);
        }

        AddSymmetricCopies();
    }

    /// <summary>
    /// A subassembly is painted whole, like a block; in symmetry mode the symmetric copies are painted too, like the
    /// game's painting does.
    /// </summary>
    private void AddSymmetricCopies()
    {
        targetSplit = Targets.Of(targets);
        targets.Clear();
        targets.AddRange(targetSplit.All);
    }

    private static readonly Vector3I[] Directions = { Vector3I.Right, Vector3I.Left, Vector3I.Up, Vector3I.Down, Vector3I.Backward, Vector3I.Forward };

    /// <summary>
    /// A block that can be seen from the side the surface under the cursor faces, so a radius paints that surface
    /// like a brush and not the hull behind or under it: from one of its cells, the cells towards that side are free
    /// up to the layer of the block under the cursor. Without a known side, any open side counts. A cell with a block
    /// the Overlays menu fades or hides counts as free.
    /// </summary>
    private bool IsOnSurface(MyCubeGrid grid, MySlimBlock block, Vector3I facing, MySlimBlock hitBlock)
    {
        var axis = facing.X != 0 ? 0 : facing.Y != 0 ? 1 : 2;
        var sign = facing.X + facing.Y + facing.Z;
        var layer = sign > 0 ? hitBlock.Max[axis] : hitBlock.Min[axis];
        foreach (var cell in CellBox.Cells(CellBox.Of(block)))
        {
            if (facing != Vector3I.Zero)
            {
                var next = cell + facing;
                if (Occupied(grid, next))
                    continue;

                // Nothing in front of it up to the surface the cursor is on
                var clear = true;
                for (next += facing; sign * next[axis] <= sign * layer; next += facing)
                {
                    if (Occupied(grid, next))
                    {
                        clear = false;
                        break;
                    }
                }

                if (clear)
                    return true;
                continue;
            }

            foreach (var direction in Directions)
            {
                if (!Occupied(grid, cell + direction))
                    return true;
            }
        }

        return false;
    }

    private bool Occupied(MyCubeGrid grid, Vector3I cell) => grid.GetCubeBlock(cell) is { } block && !filter.Filters(block);

    /// <summary>Shows the colour and skin on the target blocks, and takes it off blocks that are no longer targets.</summary>
    private void ShowPreview()
    {
        var applyColor = Painter.ApplyColor;
        var applySkin = Painter.ApplySkin;
        var color = MyPlayer.SelectedColor;
        var skin = MyStringHash.GetOrCompute(MyPlayer.SelectedArmorSkin);

        // The colour picker changed: show the new choice
        if (!Painter.SameColor(color, previewColor) || skin != previewSkin || applyColor != previewApplyColor || applySkin != previewApplySkin)
        {
            RestorePreview();
            previewColor = color;
            previewSkin = skin;
            previewApplyColor = applyColor;
            previewApplySkin = applySkin;
        }

        if (Previewed.Count == targets.Count && targets.All(Previewed.ContainsKey))
            return;

        var keep = new HashSet<MySlimBlock>(targets);
        using (UndoHistory.Suppress())
        {
            foreach (var block in Previewed.Keys.Where(block => !keep.Contains(block)).ToList())
            {
                var original = Previewed[block];
                Previewed.Remove(block);
                if (SlimBlocks.IsLive(block))
                    block.CubeGrid.ChangeColorAndSkin(block, original.Color, original.Skin);
            }

            if (!applyColor && !applySkin)
                return;

            foreach (var block in targets)
            {
                if (Previewed.ContainsKey(block) || !SlimBlocks.IsLive(block))
                    continue;

                Previewed[block] = (block.ColorMaskHSV, block.SkinSubtypeId);
                block.CubeGrid.ChangeColorAndSkin(block, applyColor ? color : null, applySkin ? skin : null);
            }
        }
    }

    /// <summary>Paints the targets not painted yet in this stroke, for real.</summary>
    private void PaintTargets()
    {
        var fresh = targets.Where(block => !stroke.Contains(block) && SlimBlocks.IsLive(block)).ToList();
        if (fresh.Count == 0)
            return;

        // Back to the real colour first, so the history keeps what the blocks had
        RestorePreview();
        stroke.UnionWith(fresh);
        Painter.Paint(fresh);
    }

    /// <summary>Outlines the blocks the tool paints.</summary>
    public void Draw(ScreenLines lines)
    {
        if (!InUse)
            return;

        var aim = AimBlock;
        if (aim != null && aimAction == ClickAction.TakeColor)
            Overlay.DrawFindHighlight(lines, aim);
        else if (aim != null && aimAction == ClickAction.PaintGrid)
            Overlay.DrawGridBox(lines, aim.CubeGrid, hovered: true);
        else if (targets.Count > 0 && targetSplit.IsAlive)
            Overlay.DrawTarget(lines, targetSplit);
    }

    /// <summary>
    /// The tool's options, centred under <paramref name="topCenter"/>: the radius and the surface switch, while Alt is
    /// held the colour and skin a click would take, and while Ctrl + Shift are held the grid a click would paint.
    /// </summary>
    public void DrawBar(Vector2 topCenter)
    {
        if (!InUse)
            return;

        var padding = ui.Px(4);
        var rowHeight = ui.Px(26);
        var gap = ui.Px(12);
        var aim = AimBlock;
        var height = (aim != null ? 2 : 1) * rowHeight + 2 * padding;
        var width = ui.Px(420);
        var rect = new RectangleF(topCenter.X - width / 2, topCenter.Y, width, height);
        ui.Panel(rect);

        var x = rect.X + padding + ui.Px(8);
        var y = rect.Y + padding;
        var sliderWidth = ui.Px(250);
        var radius = ui.Slider("paint.radius", new RectangleF(x, y, sliderWidth, rowHeight), "Radius", Radius, 0, MaxRadius, "0",
            "How far around the block under the cursor blocks get painted, in blocks (Shift + wheel, [ and ])");
        Radius = (int)Math.Round(radius);
        x += sliderWidth + gap;

        SurfaceOnly = ui.Checkbox(new RectangleF(x, y, rect.Right - padding - x, rowHeight), "Surface only", SurfaceOnly,
            Config.PaintSurfaceOnlyDescription);

        if (aim == null)
            return;

        // What the click does with the modifier held
        y += rowHeight;
        var left = rect.X + padding + ui.Px(8);
        if (aimAction == ClickAction.PaintGrid)
        {
            var grid = aim.CubeGrid;
            var filtered = filter.CountOn(grid);
            var painted = filtered > 0 ? Counts.FunctionalBlocks(grid.BlocksCount - filtered) : Counts.Blocks(grid.BlocksCount);
            ui.Label(new Vector2(left, y + rowHeight / 2), $"Click paints all {painted} of {grid.DisplayName}", Theme.Text,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, width - 2 * padding - ui.Px(16));
            return;
        }

        var swatch = ui.Px(14);
        ui.Fill(new RectangleF(left, y + rowHeight / 2 - swatch / 2, swatch, swatch), ColorPalette.ToColor(aim.ColorMaskHSV));
        ui.Label(new Vector2(left + swatch + ui.Px(8), y + rowHeight / 2),
            $"Click picks {ColorPalette.Hex(aim.ColorMaskHSV)}, {ColorPalette.SkinName(aim.SkinSubtypeId)}", Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
    }
}
