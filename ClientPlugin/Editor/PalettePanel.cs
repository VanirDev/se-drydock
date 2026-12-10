using System;
using System.Collections.Generic;
using System.Text;
using ClientPlugin.UI;
using Sandbox.Definitions;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Left side panel with the contents of the game's G menu: Home, the categories in the game's order, and the same
/// tiles in the same order, ten to a row. Tiles can be clicked to build with that block or dragged onto the toolbar.
/// Enter puts the keyboard in the search box, and Enter there takes the first block found.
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

    /// <summary>
    /// Raised when a block tile is clicked, or taken from the search with Enter. The flag is false for Enter: a click on
    /// the tile of the block in hand switches its size, Enter leaves it as it is.
    /// </summary>
    public event Action<MyCubeBlockDefinition, bool> BlockPicked;

    public PalettePanel(BlockCatalog catalog)
    {
        this.catalog = catalog;
        category = catalog.Categories.Count > 0 ? catalog.Categories[0] : null;
    }

    /// <summary>The search box has the keyboard.</summary>
    public bool IsSearching(Ui ui) => ui.IsFocused(SearchId);

    /// <summary>Puts the keyboard in the search box, with what was searched last selected, so typing replaces it.</summary>
    public void FocusSearch(Ui ui) => ui.Focus(SearchId);

    /// <summary>
    /// Enter in the search box puts the first block found in hand and lets go of the keyboard. With nothing found it
    /// keeps the keyboard, to fix the typing; with nothing typed it only lets go.
    /// </summary>
    public void HandleKeys(Ui ui, IMyInput input)
    {
        if (!IsSearching(ui) || !input.IsNewKeyPressed(MyKeys.Enter))
            return;

        if (search.ToString().Trim().Length > 0)
        {
            if (dirty)
                Refresh();

            var first = tiles.Find(entry => entry?.Block != null && entry.Enabled);
            if (first == null)
                return;

            first.NewContent?.MarkAsViewedContent();
            BlockPicked?.Invoke(first.Block, false);
        }

        ui.ClearFocus();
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

        ui.Caption(new Vector2(x, y + rowHeight / 2), "Blocks");
        y += rowHeight + gap;

        // Search: typing goes back to Home, like the G menu
        if (ui.TextBox(SearchId, new RectangleF(x, y, width, rowHeight), search, "Search (Enter)"))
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
        ui.Fill(viewport, Theme.Pane);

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
                    hint += " (not usable in Drydock)";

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
                        BlockPicked?.Invoke(entry.Block, true);
                }
            }
        }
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
