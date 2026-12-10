// The G menu still uses BlockStages for variants, parity needs the same
#pragma warning disable CS0618

using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Gui;
using Sandbox.Game.Localization;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.Screens;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using VRage;
using VRage.Game;
using VRage.Game.News.NewContentNotification;
using VRage.Game.GUI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The contents of the game's G menu (MyGuiScreenToolbarConfigBase), rebuilt from the same definitions with the same
/// rules, so the palette lists the same categories, pages, tiles and order. Matching uses the game's own search
/// conditions. Only the creative, on-foot view is reproduced, which is where the editor runs.
/// </summary>
public sealed class BlockCatalog
{
    /// <summary>Columns of the G menu's block grid, the Home layout is computed for this width.</summary>
    public const int HomeColumns = 10;

    // MyGuiScreenToolbarConfigBase.m_forcedCategoryOrder
    private static readonly string[] ForcedCategoryOrder =
        { "ShipWeapons", "ShipTools", "Weapons", "Tools", "CharacterWeapons", "CharacterTools", "CharacterAnimations", "Groups" };

    public sealed class Category
    {
        /// <summary>The category definition, null for Home.</summary>
        public readonly MyGuiBlockCategoryDefinition Definition;

        /// <summary>As shown by the game, sub-categories are indented with leading spaces in their names.</summary>
        public readonly string DisplayName;

        /// <summary>The game's "new content" flag of the category (the marker on the right of the row), null for Home.</summary>
        public readonly IMyNewContentNotificator NewContent;

        public Category(MyGuiBlockCategoryDefinition definition, string displayName)
        {
            Definition = definition;
            DisplayName = displayName;
            NewContent = definition?.CreateNewContentNotificator();
        }

        public bool IsHome => Definition == null;
    }

    public sealed class Tile
    {
        public MyDefinitionBase Definition;

        /// <summary>The block for block tiles, null for tools, consumables, emotes and the like.</summary>
        public MyCubeBlockDefinition Block;

        public string[] Icons;

        /// <summary>The variant marker ("+"), when the tile stands for several variants.</summary>
        public string SubIcon;

        /// <summary>The DLC icon of a DLC block.</summary>
        public string DlcIcon;

        public bool Enabled = true;

        /// <summary>The game's "new content" flag of a block tile (lighter background until viewed), null otherwise.</summary>
        public IMyNewContentNotificator NewContent;
    }

    private readonly List<Category> categories = new List<Category>();

    public IReadOnlyList<Category> Categories => categories;

    public static BlockCatalog Load()
    {
        var catalog = new BlockCatalog();
        catalog.categories.Add(new Category(null, MyTexts.GetString(MySpaceTexts.DisplayName_Category_AllBlocks)));

        // RecreateBlockCategories + SortCategoriesToDisplayList: the forced keys first, then by Name
        var sorted = new SortedDictionary<string, MyGuiBlockCategoryDefinition>();
        foreach (var pair in MyDefinitionManager.Static.GetCategories())
        {
            if (IsCategoryShown(pair.Key, pair.Value))
                sorted[pair.Key] = pair.Value;
        }

        foreach (var key in ForcedCategoryOrder)
        {
            if (sorted.TryGetValue(key, out var forced))
            {
                catalog.categories.Add(new Category(forced, forced.DisplayNameText));
                sorted.Remove(key);
            }
        }

        foreach (var category in sorted.Values)
            catalog.categories.Add(new Category(category, category.DisplayNameText));

        return catalog;
    }

    private static bool IsCategoryShown(string key, MyGuiBlockCategoryDefinition category)
    {
        var session = MySession.Static;
        if (!category.IsBlockCategory)
            return false;
        if (session.CreativeMode && !category.ShowInCreative)
            return false;
        if (session.SurvivalMode && !category.AvailableInSurvival && !session.IsUserAdmin(Sync.MyId))
            return false;
        if (key == "VoxelHands" && !session.GetVoxelHandAvailable(session.LocalCharacter))
            return false;

        // GroupMode.HideEmpty
        return category.IsAnimationCategory || category.IsToolCategory || category.ItemIds.Count > 0;
    }

    /// <summary>
    /// The Home page, as the G menu lays it out: one tile per block pair or variant group, placed by the game's
    /// BlockPositions definitions, then packed. Row major with <see cref="HomeColumns"/> columns, null for empty cells.
    /// </summary>
    public List<Tile> GetHomePage()
    {
        var grid = new HomeGrid(HomeColumns);
        var offsets = CalculateBlockOffsets();

        foreach (var pairName in MyDefinitionManager.Static.GetDefinitionPairNames())
        {
            var group = MyDefinitionManager.Static.GetDefinitionGroup(pairName);
            if (!IsValidItem(group) || !IsVisibleOnHome(group))
                continue;

            var position = MyDefinitionManager.Static.GetCubeBlockScreenPosition(group);
            if (position.Y > 0 && position.Y < offsets.Count)
            {
                position.Y += offsets[position.Y - 1];
                position.Y += position.X / HomeColumns;
                position.X %= HomeColumns;
            }

            var tile = CreateHomeTile(group);
            if (tile != null)
                grid.Place(tile, position);
        }

        return grid.Pack();
    }

    /// <summary>A category page: its blocks (and their variants unless the category is strict), then its other items.</summary>
    public List<Tile> GetCategoryPage(Category category)
    {
        if (category.IsHome)
        {
            var home = GetHomePage();
            home.RemoveAll(t => t == null);
            return home;
        }

        var definition = category.Definition;
        var condition = new MySearchByCategoryCondition
        {
            SelectedCategories = new List<MyGuiBlockCategoryDefinition> { definition },
            StrictSearch = definition.StrictSearch,
        };

        var items = new List<Tile>();
        AddOtherItems(items, condition);

        var blocks = new List<Tile>();
        if (definition.SearchBlocks)
            AddBlocks(blocks, condition);

        return PlaceBlocksOverItems(items, blocks);
    }

    /// <summary>Search results: every block pair whose name contains all the words, then matching other items.</summary>
    public List<Tile> GetSearchResults(string text)
    {
        var condition = new MySearchByStringCondition { SearchName = text };
        var items = new List<Tile>();
        AddOtherItems(items, condition);

        var blocks = new List<Tile>();
        AddBlocks(blocks, condition);
        return PlaceBlocksOverItems(items, blocks);
    }

    /// <summary>
    /// The G menu adds a page's other items first, then puts block n into cell n, moving whatever was in that cell to
    /// the first free cell (SetOrReplaceItemOnPosition). Blocks end up first and the other items after them, rotated.
    /// </summary>
    private static List<Tile> PlaceBlocksOverItems(List<Tile> items, List<Tile> blocks)
    {
        var cells = new List<Tile>(items);
        for (var i = 0; i < blocks.Count; i++)
        {
            if (i < cells.Count)
            {
                var displaced = cells[i];
                cells[i] = blocks[i];
                cells.Add(displaced);
            }
            else
            {
                cells.Add(blocks[i]);
            }
        }

        return cells;
    }

    #region Blocks (UpdateGridBlocksBySearchCondition, AddCubeDefinitionsToBlocks)

    private static void AddBlocks(List<Tile> result, IMySearchCondition condition)
    {
        condition.CleanDefinitionGroups();
        foreach (var pairName in MyDefinitionManager.Static.GetDefinitionPairNames())
        {
            var group = MyDefinitionManager.Static.GetDefinitionGroup(pairName);
            if (GetFirstUsableBlock(group) != null && GroupMatches(group, condition))
                condition.AddDefinitionGroup(group);
        }

        var groups = condition.GetSortedBlocks();
        var expandVariants = condition is MySearchByCategoryCondition { StrictSearch: false };
        foreach (var group in groups)
        {
            var block = GetFirstUsableBlock(group);
            if (block != null)
                AddBlockTile(result, block, HasVariantMarker(block) ? VariantMarker : null, null);

            // A non-strict category also lists the other variants of a group, unless they have a tile of their own
            var representative = group.AnyPublic;
            if (!expandVariants || representative?.BlockStages == null)
                continue;

            foreach (var stageId in representative.BlockStages)
            {
                if (!MyDefinitionManager.Static.TryGetCubeBlockDefinition(stageId, out var stage))
                    continue;

                var listedElsewhere = false;
                foreach (var other in groups)
                {
                    if (other != group && (other.Small == stage || other.Large == stage))
                    {
                        listedElsewhere = true;
                        break;
                    }
                }

                if (!listedElsewhere)
                    AddBlockTile(result, stage, null, null);
            }
        }
    }

    private static bool GroupMatches(MyCubeBlockDefinitionGroup group, IMySearchCondition condition)
    {
        for (var i = 0; i < group.SizeCount; i++)
        {
            var block = group[(MyCubeSize)i];
            if (block == null || !block.Public || !block.Enabled)
                continue;

            var matches = condition.MatchesCondition(block);

            // MyFakes.ENABLE_GUI_HIDDEN_CUBEBLOCKS is on in the game
            if (matches && (block.GuiVisible || condition is MySearchByStringCondition))
                return true;

            if (condition is not MySearchByCategoryCondition categoryCondition)
                continue;

            if (categoryCondition.StrictSearch)
            {
                if (matches)
                    return true;
            }
            else if (block.BlockStages != null && block.BlockStages.Length != 0)
            {
                foreach (var stageId in block.BlockStages)
                {
                    if (MyDefinitionManager.Static.TryGetCubeBlockDefinition(stageId, out var stage) && condition.MatchesCondition(stage))
                        return true;
                }
            }
            else if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private static Tile CreateHomeTile(MyCubeBlockDefinitionGroup group)
    {
        var block = GetGroupRepresentative(group);
        if (block == null)
            return null;

        var variants = block.BlockVariantsGroup;
        bool marker;
        string[] icons = null;
        if (variants == null)
        {
            marker = block.BlockStages != null && block.BlockStages.Length != 0;
        }
        else
        {
            marker = IsVariantGroupTile(block);
            if (marker)
                icons = variants.Icons;
        }

        var tiles = new List<Tile>(1);
        AddBlockTile(tiles, block, marker ? VariantMarker : null, icons);
        return tiles.Count > 0 ? tiles[0] : null;
    }

    /// <summary>AddDefinitionAtPosition: the filters and the tile of one block.</summary>
    private static void AddBlockTile(List<Tile> result, MyCubeBlockDefinition block, string subIcon, string[] icons)
    {
        if (block == null || !block.Public || block.IsInventoryItem)
            return;
        if (MySession.Static.SurvivalMode && !block.AvailableInSurvival)
            return;

        string dlcIcon = null;
        if (block.DLCs != null && block.DLCs.Length > 0 && MyDLCs.TryGetDLC(block.DLCs[0], out var dlc))
            dlcIcon = dlc.Icon;

        var pair = string.IsNullOrEmpty(block.BlockPairName) ? null : MyDefinitionManager.Static.TryGetDefinitionGroup(block.BlockPairName);
        result.Add(new Tile
        {
            Definition = block,
            Block = block,
            Icons = icons ?? block.Icons,
            SubIcon = subIcon,
            DlcIcon = dlcIcon,
            Enabled = HasDlc(block) && (MySandboxGame.Config.SubscriptionReward || !block.NewsletterSubscriptionNeeded),
            NewContent = pair?.CreateNewContentNotificator(block.BlockStages != null && block.BlockStages.Length != 0),
        });
    }

    private static string VariantMarker => MyGuiTextures.Static.GetTexture(MyHud.HudDefinition.Toolbar.ItemStyle.VariantTexture)?.Path;

    private static bool HasVariantMarker(MyCubeBlockDefinition block)
    {
        return (block.BlockVariantsGroup == null && block.BlockStages != null && block.BlockStages.Length != 0)
               || IsVariantGroupTile(block);
    }

    /// <summary>The block's tile stands for its whole variant group: it is the group's primary block, shown with the variant marker.</summary>
    public static bool IsVariantGroupTile(MyCubeBlockDefinition block)
    {
        var variants = block.BlockVariantsGroup;
        return variants != null && variants.BlockGroups.Length > 1 && variants.PrimaryGUIBlock == block;
    }

    /// <summary>GetFirstResearchedBlock: the first public, enabled block of the pair, large before small.</summary>
    private static MyCubeBlockDefinition GetFirstUsableBlock(MyCubeBlockDefinitionGroup group)
    {
        if (group == null)
            return null;

        for (var i = 0; i < group.SizeCount; i++)
        {
            var block = group[(MyCubeSize)i];
            if (block != null && block.Public && block.Enabled)
                return block;
        }

        return null;
    }

    private static bool IsValidItem(MyCubeBlockDefinitionGroup group)
    {
        if (GetFirstUsableBlock(group) != null)
            return true;

        var variants = group?.AnyPublic?.BlockVariantsGroup;
        if (variants == null)
            return false;

        foreach (var other in variants.BlockGroups)
        {
            if (other != group && GetFirstUsableBlock(other) != null)
                return true;
        }

        return false;
    }

    /// <summary>IsResearchedItemVisible: a variant group shows only its primary block on Home.</summary>
    private static bool IsVisibleOnHome(MyCubeBlockDefinitionGroup group)
    {
        var block = group?.AnyPublic;
        if (block == null)
            return false;

        return block.BlockVariantsGroup == null || block.BlockVariantsGroup.PrimaryGUIBlock == block;
    }

    private static MyCubeBlockDefinition GetGroupRepresentative(MyCubeBlockDefinitionGroup group)
    {
        if (group?.AnyPublic == null)
            return null;

        return group.AnyPublic.BlockVariantsGroup?.PrimaryGUIBlock ?? group.AnyPublic;
    }

    private static bool HasDlc(MyDefinitionBase definition)
    {
        if (definition.DLCs == null || definition.DLCs.Length == 0)
            return true;

        var dlc = MySession.Static.GetComponent<MySessionComponentDLC>();
        return dlc == null || dlc.HasDefinitionDLC(definition, Sync.MyId);
    }

    /// <summary>CalculateBlockOffsets: extra rows each Home row needs when it holds more blocks than fit in a row.</summary>
    private static List<int> CalculateBlockOffsets()
    {
        var offsets = new List<int>();
        foreach (var pairName in MyDefinitionManager.Static.GetDefinitionPairNames())
        {
            var group = MyDefinitionManager.Static.GetDefinitionGroup(pairName);
            var position = MyDefinitionManager.Static.GetCubeBlockScreenPosition(group);
            if (!IsValidItem(group) || !IsVisibleOnHome(group))
                continue;

            while (offsets.Count <= position.Y)
                offsets.Add(0);

            if (position.Y >= 0)
                offsets[position.Y]++;
        }

        var total = 0;
        for (var i = 0; i < offsets.Count; i++)
        {
            total += (offsets[i] - 1) / HomeColumns;
            offsets[i] = total;
        }

        return offsets;
    }

    /// <summary>The G menu's block grid for the Home layout: placement with displacement, then packing.</summary>
    private sealed class HomeGrid
    {
        private readonly int columns;
        private readonly List<Tile> cells = new List<Tile>();

        public HomeGrid(int columns)
        {
            this.columns = columns;
        }

        public void Place(Tile tile, Vector2I position)
        {
            // No position: the first free cell (MyGuiControlGrid.Add)
            if (position.Y < 0)
            {
                Add(tile, (-position.Y - 1) * 6);
                return;
            }

            if (position.X < 0 || position.X >= columns)
                return;

            // SetOrReplaceItemOnPosition: the tile takes the cell, whatever was there moves to the next free cell
            var index = position.Y * columns + position.X;
            EnsureSize(index + 1);
            var displaced = cells[index];
            cells[index] = tile;
            if (displaced != null)
                Add(displaced, position.Y);
        }

        private void Add(Tile tile, int startRow)
        {
            var index = Math.Max(0, startRow * columns);
            while (true)
            {
                EnsureSize(index + 1);
                if (cells[index] == null)
                {
                    cells[index] = tile;
                    return;
                }

                index++;
            }
        }

        private void EnsureSize(int count)
        {
            var rounded = (count + columns - 1) / columns * columns;
            while (cells.Count < rounded)
                cells.Add(null);
        }

        /// <summary>Packs each row to the left and drops empty rows, as the G menu does after placing.</summary>
        public List<Tile> Pack()
        {
            var result = new List<Tile>();
            for (var row = 0; row * columns < cells.Count; row++)
            {
                var rowTiles = new List<Tile>();
                for (var column = 0; column < columns; column++)
                {
                    var tile = cells[row * columns + column];
                    if (tile != null)
                        rowTiles.Add(tile);
                }

                if (rowTiles.Count == 0)
                    continue;

                result.AddRange(rowTiles);
                for (var i = rowTiles.Count; i < columns; i++)
                    result.Add(null);
            }

            return result;
        }
    }

    #endregion

    #region Other items (AddToolsAndAnimations, AddSeeds)

    private static void AddOtherItems(List<Tile> result, IMySearchCondition condition)
    {
        var definitions = MyDefinitionManager.Static;
        foreach (var weapon in definitions.GetWeaponDefinitions())
            AddOtherItem(result, weapon, condition);
        foreach (var consumable in definitions.GetConsumableDefinitions())
            AddOtherItem(result, consumable, condition);
        foreach (var animation in definitions.GetAnimationDefinitions())
            AddOtherItem(result, animation, condition);
        foreach (var emote in definitions.GetEmoteDefinitions())
            AddOtherItem(result, emote, condition);
        foreach (var seed in definitions.GetSeedDefinitions())
            AddOtherItem(result, seed, condition);
    }

    private static void AddOtherItem(List<Tile> result, MyDefinitionBase definition, IMySearchCondition condition)
    {
        if (definition == null || !definition.Public || !condition.MatchesCondition(definition))
            return;

        // Shown enabled like in the G menu in creative. They can go onto the toolbar but not be built with.
        result.Add(new Tile
        {
            Definition = definition,
            Icons = definition.Icons,
            Enabled = MySession.Static.CreativeMode,
            NewContent = new MyNewContentNotificatorSingle(definition.Id),
        });
    }

    #endregion
}
