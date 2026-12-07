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
/// The Paint tool: paints the blocks where the cursor ray hits the grid, within a radius around the hit point, with
/// the colour and skin from the game's colour picker. While hovering, the blocks that would be painted already show
/// the new colour and skin; nothing is kept until the click. Dragging keeps painting, one undo step per stroke.
/// <para>
/// The preview changes the blocks' real colour (the material must show), without recording it. It is taken off
/// (<see cref="RestorePreview"/>) before anything else touches the blocks: the editor drops it with its other
/// transient state before every action, and the world is never saved with it (<see cref="Patches.RestorePaintPreviewPatch"/>).
/// </para>
/// </summary>
public sealed class PaintTool
{
    public const int MaxRadius = 10;

    // A flat radius 10 brush covers about 350 blocks
    private const int MaxOutlines = 400;

    // The blocks showing the preview, with the colour and skin they really have
    private static readonly Dictionary<MySlimBlock, (Vector3 Color, MyStringHash Skin)> Previewed = new Dictionary<MySlimBlock, (Vector3, MyStringHash)>();

    private readonly Ui ui;
    private readonly BlockPicker picker;
    private readonly Func<bool> inUse;
    private readonly Action leaveTool;
    private readonly Action<string, Color, int> showMessage;
    private readonly List<MySlimBlock> targets = new List<MySlimBlock>();
    private readonly HashSet<MySlimBlock> stroke = new HashSet<MySlimBlock>();
    private MyCubeGrid targetGrid;
    private Vector3D targetPoint;
    private int targetRadius = -1;
    private bool targetSurface;
    private Vector3I targetFacing;
    private Vector3 previewColor;
    private MyStringHash previewSkin;
    private bool previewApplyColor;
    private bool previewApplySkin;

    /// <param name="inUse">The tool is chosen and nothing else has the mouse (a block in hand, a paste, a menu).</param>
    /// <param name="leaveTool">Goes back to the Select tool (Esc).</param>
    public PaintTool(Ui ui, BlockPicker picker, Func<bool> inUse, Action leaveTool, Action<string, Color, int> showMessage)
    {
        this.ui = ui;
        this.picker = picker;
        this.inUse = inUse;
        this.leaveTool = leaveTool;
        this.showMessage = showMessage;
    }

    public bool InUse => inUse();

    /// <summary>Alt + click took a block's colour and skin.</summary>
    public event Action<Vector3, MyStringHash> ColorTaken;

    /// <summary>Alt is held: a click takes the colour of the block under the cursor, which shows its own colour meanwhile.</summary>
    private bool IsEyedropping => InUse && !IsStroking && MyInput.Static.IsAnyAltKeyPressed();

    // The block Alt + click would take the colour of
    private MySlimBlock eyedropBlock;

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

    /// <summary>For the status bar: what a click paints, null when the tool isn't in use.</summary>
    public string Status
    {
        get
        {
            if (IsEyedropping && eyedropBlock != null)
                return $"Alt + click takes {ColorPalette.Hex(eyedropBlock.ColorMaskHSV)}, {ColorPalette.SkinName(eyedropBlock.SkinSubtypeId)}";
            return InUse && targets.Count > 0 ? $"Paint {Counts.Blocks(targets.Count)}   radius {Radius}" : null;
        }
    }

    public string Hints => "LMB: paint (drag to keep painting)   Shift + wheel, [ ]: radius   Alt + click: take the block's colour   P: colours   Esc: back to Select";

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

        eyedropBlock = null;
        if (!mouseOverWorld || !picker.HasBlock || IsEyedropping)
        {
            RestorePreview();
            targets.Clear();
            targetGrid = null;
            if (mouseOverWorld && IsEyedropping)
                eyedropBlock = picker.Block;
            return;
        }

        FindTargets(picker.Grid, picker.Block, picker.HitPosition, Facing(picker.Grid, picker.HitNormal));
        if (IsStroking)
            PaintTargets();
        else
            ShowPreview();
    }

    /// <summary>A left press in the world: starts a stroke, or with Alt takes the colour of the block. True if used.</summary>
    public bool TryPress(IMyInput input)
    {
        if (!InUse || !input.IsNewLeftMousePressed())
            return false;

        if (input.IsAnyAltKeyPressed())
        {
            if (picker.HasBlock)
            {
                var block = picker.Block;
                PickColor(block);
                showMessage($"Took {ColorPalette.Hex(block.ColorMaskHSV)}, {ColorPalette.SkinName(block.SkinSubtypeId)}", Theme.Accent, 2500);
                ColorTaken?.Invoke(block.ColorMaskHSV, block.SkinSubtypeId);
            }

            return true;
        }

        if (picker.HasBlock)
            BeginStroke();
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

    private void FindTargets(MyCubeGrid grid, MySlimBlock block, Vector3D point, Vector3I facing)
    {
        var radius = Radius;
        var surface = SurfaceOnly;
        var size = grid.GridSize;

        // Worked out again only when the cursor moved a fair part of a cell, or the settings changed
        if (grid == targetGrid && radius == targetRadius && surface == targetSurface && facing == targetFacing && Vector3D.DistanceSquared(point, targetPoint) < size * size * 0.04
            && targets.Count > 0 && targets.All(IsLive))
            return;

        targetGrid = grid;
        targetPoint = point;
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

        // Cells whose centres are within the radius (in cells, plus half a cell) of the hit point
        var local = Vector3D.Transform(point, grid.PositionComp.WorldMatrixNormalizedInv) / size;
        var reach = radius + 0.5;
        var min = Vector3I.Floor(local - reach);
        var max = Vector3I.Ceiling(local + reach);
        var found = new HashSet<MySlimBlock> { block };
        targets.Add(block);
        for (var x = min.X; x <= max.X; x++)
        for (var y = min.Y; y <= max.Y; y++)
        for (var z = min.Z; z <= max.Z; z++)
        {
            var cell = new Vector3I(x, y, z);
            if (Vector3D.DistanceSquared(cell, local) > reach * reach)
                continue;

            var other = grid.GetCubeBlock(cell);
            if (other == null || !found.Add(other))
                continue;

            if (!surface || IsOnSurface(grid, other, facing, block))
                targets.Add(other);
        }

        AddSymmetricCopies();
    }

    /// <summary>In symmetry mode the symmetric copies are painted too, like the game's painting does.</summary>
    private void AddSymmetricCopies()
    {
        var all = Symmetry.WithCopies(targets);
        targets.Clear();
        targets.AddRange(all);
    }

    private static readonly Vector3I[] Directions = { Vector3I.Right, Vector3I.Left, Vector3I.Up, Vector3I.Down, Vector3I.Backward, Vector3I.Forward };

    /// <summary>
    /// A block that can be seen from the side the surface under the cursor faces, so a radius paints that surface
    /// like a brush and not the hull behind or under it: from one of its cells, the cells towards that side are free
    /// up to the layer of the block under the cursor. Without a known side, any open side counts.
    /// </summary>
    private static bool IsOnSurface(MyCubeGrid grid, MySlimBlock block, Vector3I facing, MySlimBlock hitBlock)
    {
        var axis = facing.X != 0 ? 0 : facing.Y != 0 ? 1 : 2;
        var sign = facing.X + facing.Y + facing.Z;
        var layer = sign > 0 ? hitBlock.Max[axis] : hitBlock.Min[axis];
        foreach (var cell in CellBox.Cells(CellBox.Of(block)))
        {
            if (facing != Vector3I.Zero)
            {
                var next = cell + facing;
                if (grid.CubeExists(next))
                    continue;

                // Nothing in front of it up to the surface the cursor is on
                var clear = true;
                for (next += facing; sign * next[axis] <= sign * layer; next += facing)
                {
                    if (grid.CubeExists(next))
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
                if (!grid.CubeExists(cell + direction))
                    return true;
            }
        }

        return false;
    }

    private static bool IsLive(MySlimBlock block)
    {
        var grid = block.CubeGrid;
        return grid != null && !grid.MarkedForClose && grid.GetCubeBlock(block.Min) == block;
    }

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
                if (IsLive(block))
                    block.CubeGrid.ChangeColorAndSkin(block, original.Color, original.Skin);
            }

            if (!applyColor && !applySkin)
                return;

            foreach (var block in targets)
            {
                if (Previewed.ContainsKey(block) || !IsLive(block))
                    continue;

                Previewed[block] = (block.ColorMaskHSV, block.SkinSubtypeId);
                block.CubeGrid.ChangeColorAndSkin(block, applyColor ? color : null, applySkin ? skin : null);
            }
        }
    }

    /// <summary>Paints the targets not painted yet in this stroke, for real.</summary>
    private void PaintTargets()
    {
        var fresh = targets.Where(block => !stroke.Contains(block) && IsLive(block)).ToList();
        if (fresh.Count == 0)
            return;

        // Back to the real colour first, so the history keeps what the blocks had
        RestorePreview();
        stroke.UnionWith(fresh);
        Painter.Paint(fresh);
    }

    /// <summary>Outlines the blocks the tool paints.</summary>
    public void Draw()
    {
        if (!InUse)
            return;

        if (eyedropBlock != null && IsLive(eyedropBlock))
        {
            Overlay.DrawHoverHighlight(eyedropBlock);
            return;
        }

        var shown = 0;
        foreach (var block in targets)
        {
            if (!IsLive(block))
                continue;

            Overlay.DrawHoverHighlight(block);
            if (++shown >= MaxOutlines)
                break;
        }
    }

    /// <summary>The tool's bar under the toolbar: the colour, the radius and the surface switch.</summary>
    public void DrawBar(float top)
    {
        if (!InUse)
            return;

        var padding = ui.Px(8);
        var rowHeight = ui.Px(28);
        var gap = ui.Px(12);
        var width = ui.Px(640);
        var rect = new RectangleF(ui.Screen.Center.X - width / 2, top, width, rowHeight + 2 * padding);
        ui.Panel(rect, Theme.Menu);

        var x = rect.X + padding;
        var y = rect.Y + padding;
        ui.Label(new Vector2(x, rect.Center.Y), "PAINT", Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        x += ui.MeasureText("PAINT").X + gap;

        // The colour, click to open the colour picker
        var swatch = new RectangleF(x, y + ui.Px(4), rowHeight - ui.Px(8), rowHeight - ui.Px(8));
        if (ui.Button(new RectangleF(x - ui.Px(2), y, swatch.Width + ui.Px(4), rowHeight), "", hint: "The colour and skin to paint with: click to choose (P)"))
            Painter.OpenColorPicker();
        ui.Fill(swatch, Painter.CurrentColor);
        x += swatch.Width + gap;

        var sliderWidth = ui.Px(260);
        var radius = ui.Slider("paint.radius", new RectangleF(x, y, sliderWidth, rowHeight), "Radius", Radius, 0, MaxRadius, "0",
            "How far around the cursor blocks get painted, in blocks (Shift + wheel, [ and ])");
        Radius = (int)Math.Round(radius);
        x += sliderWidth + gap;

        SurfaceOnly = ui.Checkbox(new RectangleF(x, y, rect.Right - padding - x, rowHeight), "Surface only", SurfaceOnly,
            "With a radius, paint only blocks open on the side the cursor points at (like a brush on that surface), not the hull behind or under it");
    }
}
