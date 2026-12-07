using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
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

    private readonly List<Row> rows = new List<Row>();

    /// <summary>A grid, or a subassembly of the grid above it.</summary>
    private readonly struct Row
    {
        public readonly MyCubeGrid Grid;
        public readonly int Depth;
        public readonly Subassembly Subassembly;
        /// <summary>The subassembly's blocks when the list was made.</summary>
        public readonly List<MySlimBlock> Blocks;

        public Row(MyCubeGrid grid, int depth, Subassembly subassembly = null, List<MySlimBlock> blocks = null)
        {
            Grid = grid;
            Depth = depth;
            Subassembly = subassembly;
            Blocks = blocks;
        }
    }

    private int framesToRefresh;
    private int subassembliesVersion = -1;
    private float scroll;
    private MyCubeGrid lastClicked;
    private Guid lastClickedSubassembly;
    private int lastClickTime;

    /// <summary>A grid row was clicked: select the grid.</summary>
    public event Action<MyCubeGrid> GridClicked;

    /// <summary>Focus was clicked, or a row double clicked: edit that grid.</summary>
    public event Action<MyCubeGrid> FocusClicked;

    /// <summary>A subassembly row was clicked: select its blocks.</summary>
    public event Action<MyCubeGrid, Subassembly> SubassemblyClicked;

    /// <summary>A subassembly row was double clicked: open it.</summary>
    public event Action<MyCubeGrid, Subassembly> SubassemblyOpened;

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

        void AddGrid(MyCubeGrid grid, int depth)
        {
            rows.Add(new Row(grid, depth));
            listed.Add(grid);
            var subassemblies = Subassemblies.Of(grid);
            if (subassemblies.Count > 0)
                AddSubassemblies(grid, subassemblies, Guid.Empty, depth + 1, new HashSet<Guid>());
        }

        // Each subassembly with the ones in it below it, a level deeper
        void AddSubassemblies(MyCubeGrid grid, IReadOnlyList<Subassembly> subassemblies, Guid parent, int depth, HashSet<Guid> added)
        {
            foreach (var subassembly in subassemblies.Where(subassembly => subassembly.Parent == parent).OrderBy(subassembly => subassembly.Name))
            {
                if (!added.Add(subassembly.Id))
                    continue;

                var blocks = Subassemblies.Blocks(grid, subassembly);
                if (blocks.Count == 0)
                    continue;

                rows.Add(new Row(grid, depth, subassembly, blocks));
                AddSubassemblies(grid, subassemblies, subassembly.Id, depth + 1, added);
            }
        }

        if (focus.Grid != null && grids.Contains(focus.Grid))
        {
            AddGrid(focus.Grid, 0);

            // The focus's subgrids (rotor heads, pistons, hinges) right under it
            foreach (var subgrid in focus.Subgrids().Where(grids.Contains).OrderBy(grid => grid.DisplayName))
                AddGrid(subgrid, 1);
        }

        var camera = MySector.MainCamera?.Position ?? Vector3D.Zero;
        foreach (var grid in grids.Where(grid => !listed.Contains(grid)).OrderBy(grid => grid.PositionComp.WorldAABB.Distance(camera)).ToList())
            AddGrid(grid, 0);
    }

    public void Draw(Ui ui, RectangleF area, EditFocus focus, Selection selection)
    {
        if (subassembliesVersion != Subassemblies.Version)
        {
            subassembliesVersion = Subassemblies.Version;
            framesToRefresh = 0;
        }

        if (--framesToRefresh <= 0 || rows.Any(row => row.Grid.MarkedForClose))
        {
            Refresh(focus);
            framesToRefresh = RefreshFrames;
        }

        ui.Panel(area);
        var padding = ui.Px(10);
        var header = new Vector2(area.X + padding, area.Y + ui.Px(17));
        ui.Label(header, "GRIDS", Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        ui.Label(new Vector2(area.Right - padding, header.Y), $"{rows.Count(row => row.Subassembly == null)}", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);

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
            foreach (var row in rows)
            {
                var rect = new RectangleF(viewport.X, y, viewport.Width - ui.Px(6), rowHeight);
                y += rowHeight;
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                if (row.Subassembly != null)
                    DrawSubassemblyRow(ui, rect, row, selection);
                else
                    DrawRow(ui, rect, row.Grid, row.Depth, row.Grid == focus.Grid, selection.ContainsGrid(row.Grid));
            }
        }
    }

    private void DrawSubassemblyRow(Ui ui, RectangleF rect, Row row, Selection selection)
    {
        var hovered = ui.IsHovered(rect);
        var selected = row.Blocks.All(selection.Contains);
        if (selected)
            ui.Fill(rect, Theme.ButtonActive);
        else if (hovered)
            ui.Fill(rect, Theme.ButtonHover);

        // The opened one has a bar on its left
        var opened = Subassemblies.OpenedGrid == row.Grid && Subassemblies.Opened?.Id == row.Subassembly.Id;
        if (opened)
            ui.Fill(new RectangleF(rect.X, rect.Y + ui.Px(3), ui.Px(3), rect.Height - ui.Px(6)), Theme.Subassembly);

        var x = rect.X + ui.Px(10) + row.Depth * ui.Px(16);
        ui.Fill(new RectangleF(x, rect.Center.Y - ui.Px(4), ui.Px(8), ui.Px(8)), Theme.Subassembly);
        x += ui.Px(14);
        var countText = row.Blocks.Count.ToString("N0");
        var right = rect.Right - ui.Px(8);
        ui.Label(new Vector2(x, rect.Center.Y), row.Subassembly.Name, selected || hovered || opened ? Theme.TextBright : Theme.Text,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, Math.Max(0, right - ui.MeasureText(countText).X - ui.Px(90) - x));
        ui.Label(new Vector2(right - ui.MeasureText(countText).X - ui.Px(10), rect.Center.Y), opened ? "open" : "subassembly", opened ? Theme.Subassembly : Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        ui.Label(new Vector2(right, rect.Center.Y), countText, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);

        if (!hovered || !MyInput.Static.IsNewLeftMousePressed())
            return;

        var now = Sandbox.MySandboxGame.TotalGamePlayTimeInMilliseconds;
        if (row.Subassembly.Id == lastClickedSubassembly && now - lastClickTime < DoubleClickMilliseconds)
        {
            lastClickedSubassembly = Guid.Empty;
            SubassemblyOpened?.Invoke(row.Grid, row.Subassembly);
            return;
        }

        lastClicked = null;
        lastClickedSubassembly = row.Subassembly.Id;
        lastClickTime = now;
        SubassemblyClicked?.Invoke(row.Grid, row.Subassembly);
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
        lastClickedSubassembly = Guid.Empty;
        lastClickTime = now;
        GridClicked?.Invoke(grid);
    }
}
