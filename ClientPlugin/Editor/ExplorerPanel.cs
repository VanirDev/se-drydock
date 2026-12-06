using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The grids in the world as a list, like a solution explorer: the grid being edited (the focus) and its subgrids
/// first, then the others by distance. Clicking a grid selects it as one thing, Focus (or a double click) makes it
/// the grid being edited and centres the camera on it.
/// </summary>
public sealed class ExplorerPanel
{
    private const int RefreshFrames = 30;
    private const int MaxVisibleRows = 9;
    private const int DoubleClickMilliseconds = 400;

    private readonly List<(MyCubeGrid Grid, int Depth)> rows = new List<(MyCubeGrid, int)>();
    private int framesToRefresh;
    private float scroll;
    private MyCubeGrid lastClicked;
    private int lastClickTime;

    /// <summary>A grid row was clicked: select the grid.</summary>
    public event Action<MyCubeGrid> GridClicked;

    /// <summary>Focus was clicked, or a row double clicked: edit that grid.</summary>
    public event Action<MyCubeGrid> FocusClicked;

    /// <summary>The height the panel needs at the current UI scale.</summary>
    public float Height(Ui ui) => ui.Px(34) + Math.Max(1, Math.Min(rows.Count, MaxVisibleRows)) * RowHeight(ui) + ui.Px(10);

    private static float RowHeight(Ui ui) => ui.Px(26);

    /// <summary>Lists the grids again soon, after grids appeared, went away or the focus changed.</summary>
    public void Invalidate() => framesToRefresh = 0;

    private void Refresh(EditFocus focus)
    {
        rows.Clear();
        var grids = new List<MyCubeGrid>();
        foreach (var entity in MyEntities.GetEntities())
        {
            if (entity is MyCubeGrid grid && !grid.IsPreview && grid.Physics != null && !grid.MarkedForClose && grid.InScene)
                grids.Add(grid);
        }

        var listed = new HashSet<MyCubeGrid>();
        if (focus.Grid != null && grids.Contains(focus.Grid))
        {
            rows.Add((focus.Grid, 0));
            listed.Add(focus.Grid);

            // The focus's subgrids (rotor heads, pistons, hinges) right under it
            foreach (var subgrid in focus.Subgrids().Where(grids.Contains).OrderBy(grid => grid.DisplayName))
            {
                rows.Add((subgrid, 1));
                listed.Add(subgrid);
            }
        }

        var camera = MySector.MainCamera?.Position ?? Vector3D.Zero;
        foreach (var grid in grids.Where(grid => !listed.Contains(grid)).OrderBy(grid => grid.PositionComp.WorldAABB.Distance(camera)))
            rows.Add((grid, 0));
    }

    public void Draw(Ui ui, RectangleF area, EditFocus focus, Selection selection)
    {
        if (--framesToRefresh <= 0 || rows.Any(row => row.Grid.MarkedForClose))
        {
            Refresh(focus);
            framesToRefresh = RefreshFrames;
        }

        ui.Panel(area);
        var padding = ui.Px(10);
        var header = new Vector2(area.X + padding, area.Y + ui.Px(17));
        ui.Label(header, "GRIDS", Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        ui.Label(new Vector2(area.Right - padding, header.Y), $"{rows.Count}", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);

        var rowHeight = RowHeight(ui);
        var viewport = new RectangleF(area.X + ui.Px(4), area.Y + ui.Px(34), area.Width - ui.Px(8), area.Bottom - ui.Px(6) - (area.Y + ui.Px(34)));
        if (rows.Count == 0)
        {
            ui.Label(new Vector2(viewport.X + padding, viewport.Y + rowHeight / 2), "No grids", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            return;
        }

        scroll = ui.Scroll(viewport, scroll, rows.Count * rowHeight, rowHeight * 2);
        using (ui.Clip(viewport))
        {
            var y = viewport.Y - scroll;
            foreach (var (grid, depth) in rows)
            {
                var rect = new RectangleF(viewport.X, y, viewport.Width - ui.Px(6), rowHeight);
                y += rowHeight;
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                DrawRow(ui, rect, grid, depth, grid == focus.Grid, selection.ContainsGrid(grid));
            }
        }
    }

    private void DrawRow(Ui ui, RectangleF rect, MyCubeGrid grid, int depth, bool focused, bool selected)
    {
        var hovered = ui.IsHovered(rect);
        if (selected)
            ui.Fill(rect, Theme.ButtonActive);
        else if (hovered)
            ui.Fill(rect, Theme.ButtonHover);

        // The grid being edited has a bar on its left
        if (focused)
            ui.Fill(new RectangleF(rect.X, rect.Y + ui.Px(3), ui.Px(3), rect.Height - ui.Px(6)), Theme.Accent);

        var focusLabel = focused ? "Frame" : "Focus";
        var buttonWidth = ui.ButtonWidth(focusLabel);
        var button = new RectangleF(rect.Right - buttonWidth - ui.Px(2), rect.Y + ui.Px(2), buttonWidth, rect.Height - ui.Px(4));

        var x = rect.X + ui.Px(10) + depth * ui.Px(16);
        var size = grid.GridSizeEnum == MyCubeSize.Large ? "L" : "S";
        var kind = grid.IsStatic ? "station" : "ship";
        var textColor = focused ? Theme.TextBright : selected || hovered ? Theme.TextBright : Theme.Text;
        var countText = grid.BlocksCount.ToString("N0");
        var countWidth = ui.MeasureText(countText).X;
        var right = hovered ? button.X - ui.Px(6) : rect.Right - ui.Px(8);
        ui.Label(new Vector2(x, rect.Center.Y), (depth > 0 ? "+ " : "") + grid.DisplayName, textColor,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, Math.Max(0, right - countWidth - ui.Px(60) - x));
        ui.Label(new Vector2(right - countWidth - ui.Px(10), rect.Center.Y), $"{size} {kind}", Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        ui.Label(new Vector2(right, rect.Center.Y), countText, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);

        if (hovered)
        {
            var hint = focused ? "Centre the camera on the grid you are editing" : "Edit this grid: it becomes the focus and the camera centres on it";
            if (ui.Button(button, focusLabel, hint: hint))
            {
                FocusClicked?.Invoke(grid);
                return;
            }
        }

        if (!hovered || !MyInput.Static.IsNewLeftMousePressed())
            return;

        var now = Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds;
        if (grid == lastClicked && now - lastClickTime < DoubleClickMilliseconds)
        {
            lastClicked = null;
            FocusClicked?.Invoke(grid);
            return;
        }

        lastClicked = grid;
        lastClickTime = now;
        GridClicked?.Invoke(grid);
    }
}
