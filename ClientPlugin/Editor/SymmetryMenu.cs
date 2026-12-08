using System;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game;
using Sandbox.Game.Entities;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The toolbar's Symmetry menu: mirror mode on or off (the builder's symmetry switch, so placing blocks mirrors
/// too), and the focused grid's three mirror planes: each on or off, moved by half a cell, or put through the middle
/// of the selection. Plane changes are undo steps. The planes are drawn in the world while mirror mode is on.
/// </summary>
public sealed class SymmetryMenu : IBarMenu
{
    private static readonly string[] AxisNames = { "X", "Y", "Z" };
    private static readonly string[] PlaneNames = { "X (left / right)", "Y (up / down)", "Z (front / back)" };

    private readonly Ui ui;
    private readonly EditFocus focus;
    private readonly Selection selection;
    private readonly Action<string, Color, int> showMessage;
    private bool showPlanes = true;

    // What the rows were built for
    private MyCubeGrid builtGrid;
    private bool builtRotation;

    public SymmetryMenu(Ui ui, EditFocus focus, Selection selection, Action<string, Color, int> showMessage)
    {
        this.ui = ui;
        this.focus = focus;
        this.selection = selection;
        this.showMessage = showMessage;
    }

    /// <summary>The game's symmetry key (M) switches mirror mode, with or without a block in hand.</summary>
    public void HandleKey(IMyInput input)
    {
        if (!input.IsNewGameControlPressed(MyControlsSpace.USE_SYMMETRY) || input.IsGameControlPressed(MyControlsSpace.SYMMETRY_SWITCH_MODE))
            return;

        SetMirrorMode(!BuilderEdits.MirrorMode);
        showMessage(BuilderEdits.MirrorMode ? "Mirror mode on" : "Mirror mode off", Theme.Accent, 2500);
    }

    /// <summary>Mirror mode is on, or the focused grid's rotational symmetry makes copies (it has a centre).</summary>
    public bool IsOn => BuilderEdits.MirrorMode || (focus.Grid != null && RotationalSymmetry.Of(focus.Grid) is { Enabled: true, Center: not null });

    public float Width => 440;

    /// <summary>Turns mirror mode on or off; on, a grid without planes gets one across its middle on X.</summary>
    public void SetMirrorMode(bool on)
    {
        BuilderEdits.MirrorMode = on;
        var grid = focus.Grid;
        if (on && grid != null && Enumerable.Range(0, 3).All(axis => Symmetry.PlaneDoubled(grid, axis) == null))
            SetPlane(grid, 0, Center(grid, 0), null);
    }

    /// <summary>The focused grid changed, or its rotational symmetry was turned on or off.</summary>
    public bool Outdated => focus.Grid != builtGrid || RotationOn(focus.Grid) != builtRotation;

    private static bool RotationOn(MyCubeGrid grid) => grid != null && RotationalSymmetry.Of(grid).Enabled;

    public void Build(RowList rows, float rowHeight)
    {
        builtGrid = focus.Grid;
        builtRotation = RotationOn(builtGrid);

        var gap = ui.Px(4);
        rows.Add(rowHeight, DrawMirrorMode).Add(ui.Px(6));
        if (builtGrid == null)
        {
            rows.Add(rowHeight, row => ui.Label(new Vector2(row.X, row.Center.Y), "Focus a grid to set its planes", Theme.TextDim,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER));
            return;
        }

        rows.Add(rowHeight, row => ui.Label(new Vector2(row.X, row.Center.Y), $"Planes of {focus.Grid?.DisplayName}", Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, row.Width));
        for (var axis = 0; axis < 3; axis++)
        {
            var plane = axis;
            rows.Add(rowHeight, row =>
            {
                if (focus.Grid is { } grid)
                    DrawPlaneRow(row, grid, plane);
            }).Add(gap);
        }

        rows.Add(gap)
            .Add(rowHeight, row => showPlanes = ui.Checkbox(row, "Show planes and axis", showPlanes, "Draw the mirror planes and the rotation axis in the world"))
            .Add(ui.Px(10))
            .Add(rowHeight, DrawRotationSwitch);
        if (!builtRotation)
            return;

        rows.Add(gap)
            .Add(rowHeight, DrawRotationAxis)
            .Add(gap)
            .Add(rowHeight, DrawRotationCenter);
    }

    private void DrawMirrorMode(RectangleF row)
    {
        var enabled = BuilderEdits.MirrorMode;
        var toggled = ui.Checkbox(row, "Mirror mode", enabled,
            "Placing, removing, selecting, moving, turning, copying, pasting and painting also do it mirrored across the planes");
        if (toggled != enabled)
            SetMirrorMode(toggled);
    }

    // Rotational symmetry of the focused grid: on or off, the axis turned around, two or four copies, and where the
    // axis goes through. Each change is an undo step. A row draws nothing in the frame the grid goes away or the
    // rotation is turned off, before the rows are built again.

    private void DrawRotationSwitch(RectangleF row)
    {
        if (focus.Grid is not { } grid)
            return;

        var settings = RotationalSymmetry.Of(grid);
        var enabled = ui.Checkbox(row, "Rotational symmetry", settings.Enabled,
            "Placing and removing blocks also does it turned around an axis, and the turned copies go along with selections, moves, copies and pastes");
        if (enabled != settings.Enabled)
            RotationalSymmetry.Change(grid, enabled ? "Rotational symmetry on" : "Rotational symmetry off", settings with { Enabled = enabled, Center = settings.Center ?? Center(grid) });
    }

    private void DrawRotationAxis(RectangleF row)
    {
        if (focus.Grid is not { } grid || RotationalSymmetry.Of(grid) is not { Enabled: true } settings)
            return;

        var gap = ui.Px(4);
        var x = row.X;
        ui.Label(new Vector2(x, row.Center.Y), "Axis", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        x += ui.Px(60);
        for (var axis = 0; axis < 3; axis++)
        {
            var width = ui.ButtonWidth("X") + ui.Px(10);
            if (ui.Button(new RectangleF(x, row.Y, width, row.Height), AxisNames[axis], settings.Axis == axis, $"Turn around the grid's {AxisNames[axis]} axis"))
                RotationalSymmetry.Change(grid, $"Rotational symmetry around {AxisNames[axis]}", settings with { Axis = axis });
            x += width + gap;
        }

        x += ui.Px(12);
        foreach (var order in new[] { 2, 4 })
        {
            var label = $"{order} copies";
            var width = ui.ButtonWidth(label);
            if (ui.Button(new RectangleF(x, row.Y, width, row.Height), label, settings.Order == order,
                    order == 2 ? "Half turns: each block has one turned copy" : "Quarter turns: each block has three turned copies"))
                RotationalSymmetry.Change(grid, $"Rotational symmetry, {label}", settings with { Order = order });
            x += width + gap;
        }
    }

    private void DrawRotationCenter(RectangleF row)
    {
        if (focus.Grid is not { } grid || RotationalSymmetry.Of(grid) is not { Enabled: true } settings)
            return;

        const string label = "Axis to selection";
        if (ui.Button(new RectangleF(row.X, row.Y, ui.ButtonWidth(label), row.Height), label, hint: "Put the axis through the middle of the selection, or of the grid"))
            RotationalSymmetry.Change(grid, "Move the rotation axis", settings with { Center = Center(grid) });
    }

    /// <summary>Twice the middle of the selection, or of the grid without a selection on it.</summary>
    private Vector3I Center(MyCubeGrid grid)
    {
        var box = selection.TryGetBounds(out var selected, out var bounds) && selected == grid ? bounds : new BoundingBoxI(grid.Min, grid.Max);
        return box.Min + box.Max;
    }

    private void DrawPlaneRow(RectangleF row, MyCubeGrid grid, int axis)
    {
        var gap = ui.Px(4);
        var doubled = Symmetry.PlaneDoubled(grid, axis);
        var x = row.X;
        var onWidth = ui.Px(150);
        var isOn = ui.Checkbox(new RectangleF(x, row.Y, onWidth, row.Height), PlaneNames[axis], doubled.HasValue, $"Mirror across the {PlaneNames[axis]} plane");
        if (isOn != doubled.HasValue)
            SetPlane(grid, axis, isOn ? Center(grid, axis) : null, null);
        x += onWidth + gap;

        if (!doubled.HasValue)
            return;

        var small = ui.ButtonWidth("+½");
        if (ui.Button(new RectangleF(x, row.Y, small, row.Height), "-½", hint: "Move the plane half a block"))
            SetPlane(grid, axis, doubled - 1, "Move");
        x += small + gap;
        if (ui.Button(new RectangleF(x, row.Y, small, row.Height), "+½", hint: "Move the plane half a block"))
            SetPlane(grid, axis, doubled + 1, "Move");
        x += small + gap;
        const string label = "To selection";
        if (ui.Button(new RectangleF(x, row.Y, ui.ButtonWidth(label), row.Height), label, hint: "Put the plane through the middle of the selection, or of the grid"))
            SetPlane(grid, axis, Center(grid, axis), "Move");
    }

    /// <summary>Twice the position of the middle of the selection on the axis, or of the grid without a selection on it.</summary>
    private int Center(MyCubeGrid grid, int axis) => Center(grid)[axis];

    /// <summary>Sets or removes a plane, as an undo step.</summary>
    private static void SetPlane(MyCubeGrid grid, int axis, int? doubled, string verb)
    {
        var before = Symmetry.PlaneDoubled(grid, axis);
        if (before == doubled)
            return;

        Symmetry.SetPlane(grid, axis, doubled);
        var name = !doubled.HasValue ? $"Remove mirror plane {AxisNames[axis]}" : $"{verb ?? "Add"} mirror plane {AxisNames[axis]}";
        UndoHistory.RecordChange(grid, name, found => Symmetry.SetPlane(found, axis, before), found => Symmetry.SetPlane(found, axis, doubled));
    }

    /// <summary>The focused grid's planes while mirror mode is on and its rotation axis while that is on (always while the menu is open).</summary>
    public void DrawPlanes(ScreenLines lines, bool menuOpen)
    {
        var grid = focus.Grid;
        if (grid == null || (!menuOpen && !showPlanes))
            return;

        var rotation = RotationalSymmetry.Of(grid);
        if (rotation.Enabled && rotation.Center.HasValue)
            Overlay.DrawRotationAxis(lines, grid, rotation.Axis, rotation.Center.Value, rotation.Order);

        if (!menuOpen && !BuilderEdits.MirrorMode)
            return;

        for (var axis = 0; axis < 3; axis++)
        {
            var doubled = Symmetry.PlaneDoubled(grid, axis);
            if (doubled.HasValue)
                Overlay.DrawMirrorPlane(lines, grid, axis, doubled.Value);
        }
    }
}
