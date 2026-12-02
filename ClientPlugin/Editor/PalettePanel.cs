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
/// Left side panel with the contents of the game's G menu: Home, the categories in the game's order, and the same
/// tiles in the same order, ten to a row. Large / Small picks which size of a block pair is taken from a tile, the
/// way the size buttons of the G menu do. Tiles can be clicked to build with them or dragged onto the toolbar.
/// </summary>
public sealed class PalettePanel
{
    private const string SearchId = "palette.search";

    private readonly BlockCatalog catalog;
    private readonly StringBuilder search = new StringBuilder();
    private List<BlockCatalog.Tile> tiles = new List<BlockCatalog.Tile>();

    private BlockCatalog.Category category;
    private float categoryScroll;
    private float blockScroll;
    private bool dirty = true;

    public MyCubeSize Size { get; private set; } = MyCubeSize.Large;

    /// <summary>Raised when a block tile is clicked, with the block in the chosen grid size.</summary>
    public event Action<MyCubeBlockDefinition> BlockPicked;

    /// <summary>Raised when the grid size toggle changes.</summary>
    public event Action<MyCubeSize> SizeChanged;

    public PalettePanel(BlockCatalog catalog)
    {
        this.catalog = catalog;
        category = catalog.Categories.Count > 0 ? catalog.Categories[0] : null;
    }

    public void SetSize(MyCubeSize size)
    {
        Size = size;
    }

    private void ChangeSize(MyCubeSize size)
    {
        if (Size == size)
            return;

        Size = size;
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

        // Header: title and grid size choice
        ui.Label(new Vector2(x, y + rowHeight / 2), "BLOCKS", Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var sizeWidth = ui.ButtonWidth("Small");
        if (ui.Button(new RectangleF(x + width - sizeWidth, y, sizeWidth, rowHeight), "Small", Size == MyCubeSize.Small, "Build small grid blocks"))
            ChangeSize(MyCubeSize.Small);
        if (ui.Button(new RectangleF(x + width - 2 * sizeWidth - gap, y, sizeWidth, rowHeight), "Large", Size == MyCubeSize.Large, "Build large grid blocks"))
            ChangeSize(MyCubeSize.Large);
        y += rowHeight + gap;

        // Search: typing goes back to Home, like the G menu
        if (ui.TextBox(SearchId, new RectangleF(x, y, width, rowHeight), search, "Search"))
        {
            category = catalog.Categories.Count > 0 ? catalog.Categories[0] : null;
            blockScroll = 0;
            dirty = true;
        }
        y += rowHeight + gap;

        // Categories, about a third of the remaining height
        var remaining = area.Bottom - padding - y;
        var categoryHeight = (float)Math.Floor(remaining * 0.33f);
        DrawCategories(ui, new RectangleF(x, y, width, categoryHeight));
        y += categoryHeight + gap;

        DrawTiles(ui, new RectangleF(x, y, width, area.Bottom - padding - y), selected);

        if (dirty)
            Refresh();
    }

    private void DrawCategories(Ui ui, RectangleF viewport)
    {
        var itemHeight = ui.Px(24);
        ui.Fill(viewport, Theme.Button * 0.5f);

        var categories = catalog.Categories;
        categoryScroll = ui.Scroll(viewport, categoryScroll, categories.Count * itemHeight, itemHeight * 3);
        using (ui.Clip(viewport))
        {
            var y = viewport.Y - categoryScroll;
            foreach (var item in categories)
            {
                var rect = new RectangleF(viewport.X, y, viewport.Width - ui.Px(6), itemHeight);
                y += itemHeight;
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                var isCurrent = item == category && search.Length == 0;
                if (ui.ListItem(rect, item.DisplayName, isCurrent, item.NewContent?.IsNewContent() == true) && !isCurrent)
                {
                    category = item;
                    search.Clear();
                    blockScroll = 0;
                    dirty = true;
                }
            }
        }
    }

    private void DrawTiles(Ui ui, RectangleF viewport, MyCubeBlockDefinition selected)
    {
        const int columns = BlockCatalog.HomeColumns;
        var gap = ui.Px(3);
        var usableWidth = viewport.Width - ui.Px(8);
        var tile = (usableWidth - (columns - 1) * gap) / columns;
        var rows = (tiles.Count + columns - 1) / columns;
        var contentHeight = rows * (tile + gap);

        if (tiles.Count == 0)
        {
            ui.Label(new Vector2(viewport.X, viewport.Y + gap), "Nothing found", Theme.TextDim);
            return;
        }

        blockScroll = ui.Scroll(viewport, blockScroll, contentHeight, tile + gap);
        using (ui.Clip(viewport))
        {
            for (var i = 0; i < tiles.Count; i++)
            {
                var entry = tiles[i];
                if (entry == null)
                    continue; // An empty cell of the Home layout

                var row = i / columns;
                var column = i % columns;
                var rect = new RectangleF(viewport.X + column * (tile + gap), viewport.Y + row * (tile + gap) - blockScroll, tile, tile);
                if (rect.Bottom < viewport.Y || rect.Y > viewport.Bottom)
                    continue;

                var isSelected = entry.Block != null && selected != null && IsSamePair(entry.Block, selected);
                var hint = entry.Definition.DisplayNameText;
                if (entry.Block == null)
                    hint += " (not usable in Shipyard)";

                // Click to build with the block, or drag the tile onto a toolbar slot
                var isNew = entry.NewContent?.IsNewContent() == true;
                if (ui.TextureTile(rect, entry.Icons, entry.SubIcon, entry.DlcIcon, entry.Enabled, isSelected, hint, isNew))
                    ui.OfferDrag(entry.Definition, entry.Icons);

                // Like the G menu: hovering a tile without variants marks it as seen, a click marks the whole group
                if (isNew && !entry.NewContent.HasBlockVariants && !ui.IsDragging && ui.IsHovered(rect))
                    entry.NewContent.MarkAsViewedContent();

                if (ui.WasClicked(entry.Definition))
                {
                    entry.NewContent?.MarkAsViewedContent();
                    if (entry.Block != null && entry.Enabled)
                        BlockPicked?.Invoke(InChosenSize(entry.Block));
                }
            }
        }
    }

    /// <summary>The block of the tile's pair in the chosen grid size, or the tile's own block if there is none.</summary>
    private MyCubeBlockDefinition InChosenSize(MyCubeBlockDefinition block)
    {
        var pair = string.IsNullOrEmpty(block.BlockPairName) ? null : MyDefinitionManager.Static.TryGetDefinitionGroup(block.BlockPairName);
        var sized = pair?[Size];
        return sized != null && sized.Public && sized.Enabled ? sized : block;
    }

    private static bool IsSamePair(MyCubeBlockDefinition a, MyCubeBlockDefinition b)
    {
        return a == b || (!string.IsNullOrEmpty(a.BlockPairName) && a.BlockPairName == b.BlockPairName);
    }

    private void Refresh()
    {
        dirty = false;

        var text = search.ToString();
        if (!string.IsNullOrWhiteSpace(text))
            tiles = catalog.GetSearchResults(text);
        else if (category == null || category.IsHome)
            tiles = catalog.GetHomePage();
        else
            tiles = catalog.GetCategoryPage(category);
    }
}
