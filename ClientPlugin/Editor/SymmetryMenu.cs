using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The toolbar's Symmetry menu: mirror mode on or off (the builder's symmetry switch, so placing blocks mirrors
/// too), and the focused grid's three mirror planes: each on or off, moved by half a cell, or put through the middle
/// of the selection. Plane changes are undo steps. The planes are drawn in the world while mirror mode is on.
/// </summary>
public sealed class SymmetryMenu
{
    private static readonly string[] AxisNames = { "X", "Y", "Z" };
    private static readonly string[] PlaneNames = { "X (left / right)", "Y (up / down)", "Z (front / back)" };

    private readonly Ui ui;
    private readonly EditFocus focus;
    private readonly Selection selection;
    private bool showPlanes = true;

    public SymmetryMenu(Ui ui, EditFocus focus, Selection selection)
    {
        this.ui = ui;
        this.focus = focus;
        this.selection = selection;
    }

    /// <summary>For the toolbar button.</summary>
    public string Label => Symmetry.MirrorMode ? "Symmetry: on" : "Symmetry";

    /// <summary>The rows the menu needs.</summary>
    public int Rows => 7;

    public void Draw(RectangleF area, float rowHeight)
    {
        var y = area.Y;
        var gap = ui.Px(4);
        var grid = focus.Grid;
        var enabled = Symmetry.MirrorMode;
        var toggled = ui.Checkbox(new RectangleF(area.X, y, area.Width, rowHeight), "Mirror mode", enabled,
            "Placing, removing, selecting, moving, turning, copying, pasting and painting also do it mirrored across the planes");
        if (toggled != enabled)
        {
            Symmetry.MirrorMode = toggled;
            if (toggled && grid != null && Enumerable.Range(0, 3).All(axis => Symmetry.PlaneDoubled(grid, axis) == null))
                SetPlane(grid, 0, Center(grid, 0), null);
        }

        y += rowHeight + ui.Px(6);
        if (grid == null)
        {
            ui.Label(new Vector2(area.X, y + rowHeight / 2), "Focus a grid to set its planes", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            return;
        }

        ui.Label(new Vector2(area.X, y + rowHeight / 2), $"Planes of {grid.DisplayName}", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, area.Width);
        y += rowHeight;

        for (var axis = 0; axis < 3; axis++)
        {
            DrawPlaneRow(new RectangleF(area.X, y, area.Width, rowHeight), grid, axis);
            y += rowHeight + gap;
        }

        y += ui.Px(4);
        showPlanes = ui.Checkbox(new RectangleF(area.X, y, area.Width, rowHeight), "Show planes", showPlanes, "Draw the mirror planes in the world");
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
    private int Center(MyCubeGrid grid, int axis)
    {
        var box = selection.TryGetBounds(out var selected, out var bounds) && selected == grid ? bounds : new BoundingBoxI(grid.Min, grid.Max);
        return (box.Min + box.Max)[axis];
    }

    /// <summary>Sets or removes a plane, as an undo step.</summary>
    private static void SetPlane(MyCubeGrid grid, int axis, int? doubled, string verb)
    {
        var before = Symmetry.PlaneDoubled(grid, axis);
        if (before == doubled)
            return;

        Symmetry.SetPlane(grid, axis, doubled);
        var gridId = grid.EntityId;
        void Set(int? value)
        {
            if (MyEntities.TryGetEntityById(gridId, out MyCubeGrid found))
                Symmetry.SetPlane(found, axis, value);
        }

        var name = !doubled.HasValue ? $"Remove mirror plane {AxisNames[axis]}" : $"{verb ?? "Add"} mirror plane {AxisNames[axis]}";
        UndoHistory.RecordChange(name, () => Set(before), () => Set(doubled));
    }

    /// <summary>The focused grid's planes, while mirror mode is on (and always while the menu is open).</summary>
    public void DrawPlanes(bool menuOpen)
    {
        var grid = focus.Grid;
        if (grid == null || (!menuOpen && (!showPlanes || !Symmetry.MirrorMode)))
            return;

        for (var axis = 0; axis < 3; axis++)
        {
            var doubled = Symmetry.PlaneDoubled(grid, axis);
            if (doubled.HasValue)
                Overlay.DrawMirrorPlane(grid, axis, doubled.Value);
        }
    }
}
