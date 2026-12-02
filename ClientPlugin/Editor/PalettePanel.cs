using System;
using System.Collections.Generic;
using System.Text;
using ClientPlugin.UI;
using Sandbox.Definitions;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Left side panel listing the buildable blocks by category, with grid size toggle and search.
/// </summary>
public sealed class PalettePanel
{
    private const string SearchId = "palette.search";

    private readonly BlockCatalog catalog;
    private readonly List<BlockCatalog.Entry> visible = new List<BlockCatalog.Entry>();
    private readonly List<BlockCatalog.Category> visibleCategories = new List<BlockCatalog.Category>();
    private readonly StringBuilder search = new StringBuilder();

    private BlockCatalog.Category category = BlockCatalog.All;
    private float categoryScroll;
    private float blockScroll;
    private bool dirty = true;

    public MyCubeSize Size { get; private set; } = MyCubeSize.Large;

    /// <summary>Raised when a block tile is clicked.</summary>
    public event Action<MyCubeBlockDefinition> BlockPicked;

    /// <summary>Raised when the grid size toggle changes.</summary>
    public event Action<MyCubeSize> SizeChanged;

    public PalettePanel(BlockCatalog catalog)
    {
        this.catalog = catalog;
    }

    public void SetSize(MyCubeSize size)
    {
        if (Size == size)
            return;

        Size = size;
        dirty = true;
    }

    private void ChangeSize(MyCubeSize size)
    {
        if (Size == size)
            return;

        SetSize(size);
        blockScroll = 0;
        SizeChanged?.Invoke(size);
    }

    public void Draw(Ui ui, RectangleF area, MyCubeBlockDefinition selected)
    {
        if (dirty)
            Refresh();

        ui.Panel(area);

        var padding = ui.Px(10);
        var rowHeight = ui.Px(28);
        var gap = ui.Px(6);
        var x = area.X + padding;
        var width = area.Width - 2 * padding;
        var y = area.Y + padding;

        // Header: title and grid size toggle
        ui.Label(new Vector2(x, y + rowHeight / 2), "BLOCKS", Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        ui.Label(new Vector2(x + ui.MeasureText("BLOCKS").X + ui.Px(10), y + rowHeight / 2), visible.Count.ToString(), Theme.TextDim,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var sizeWidth = ui.ButtonWidth("Small");
        if (ui.Button(new RectangleF(x + width - sizeWidth, y, sizeWidth, rowHeight), "Small", Size == MyCubeSize.Small, "Small grid blocks"))
            ChangeSize(MyCubeSize.Small);
        if (ui.Button(new RectangleF(x + width - 2 * sizeWidth - gap, y, sizeWidth, rowHeight), "Large", Size == MyCubeSize.Large, "Large grid blocks"))
            ChangeSize(MyCubeSize.Large);
        y += rowHeight + gap;

        // Search
        if (ui.TextBox(SearchId, new RectangleF(x, y, width, rowHeight), search, "Search blocks"))
        {
            blockScroll = 0;
            dirty = true;
        }
        y += rowHeight + gap;

        // Categories, about a third of the remaining height
        var remaining = area.Bottom - padding - y;
        var categoryHeight = (float)Math.Floor(remaining * 0.33f);
        DrawCategories(ui, new RectangleF(x, y, width, categoryHeight));
        y += categoryHeight + gap;

        // Block tiles
        DrawBlocks(ui, new RectangleF(x, y, width, area.Bottom - padding - y), selected);

        if (dirty)
            Refresh();
    }

    private void DrawCategories(Ui ui, RectangleF viewport)
    {
        var itemHeight = ui.Px(24);
        ui.Fill(viewport, Theme.Button * 0.5f);

        categoryScroll = ui.Scroll(viewport, categoryScroll, visibleCategories.Count * itemHeight, itemHeight * 3);
        using (ui.Clip(viewport))
        {
            var y = viewport.Y - categoryScroll;
            foreach (var item in visibleCategories)
            {
                var rect = new RectangleF(viewport.X, y, viewport.Width - ui.Px(6), itemHeight);
                y += itemHeight;
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                if (ui.ListItem(rect, item.DisplayName, item == category) && item != category)
                {
                    category = item;
                    blockScroll = 0;
                    dirty = true;
                }
            }
        }
    }

    private void DrawBlocks(Ui ui, RectangleF viewport, MyCubeBlockDefinition selected)
    {
        var tile = ui.Px(64);
        var gap = ui.Px(6);
        var usableWidth = viewport.Width - ui.Px(8);
        var columns = Math.Max(1, (int)((usableWidth + gap) / (tile + gap)));
        var rows = (visible.Count + columns - 1) / columns;
        var contentHeight = rows * (tile + gap);

        if (visible.Count == 0)
        {
            ui.Label(new Vector2(viewport.X, viewport.Y + gap), "No blocks match", Theme.TextDim);
            return;
        }

        blockScroll = ui.Scroll(viewport, blockScroll, contentHeight, tile + gap);
        using (ui.Clip(viewport))
        {
            for (var i = 0; i < visible.Count; i++)
            {
                var row = i / columns;
                var column = i % columns;
                var rect = new RectangleF(viewport.X + column * (tile + gap), viewport.Y + row * (tile + gap) - blockScroll, tile, tile);
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                // Click to pick the block, or drag it onto a toolbar slot
                var entry = visible[i];
                if (ui.IconButton(rect, entry.Icon, entry.Definition == selected, entry.DisplayName))
                    ui.OfferDrag(entry.Definition, entry.Icon);
                if (ui.WasClicked(entry.Definition))
                    BlockPicked?.Invoke(entry.Definition);
            }
        }
    }

    private void Refresh()
    {
        dirty = false;

        visibleCategories.Clear();
        foreach (var item in catalog.Categories)
        {
            if (item == BlockCatalog.All || catalog.HasAny(Size, item))
                visibleCategories.Add(item);
        }

        if (!visibleCategories.Contains(category))
            category = BlockCatalog.All;

        catalog.Filter(visible, Size, category, search.ToString());
    }
}
