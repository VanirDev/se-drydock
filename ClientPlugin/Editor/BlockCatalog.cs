using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using VRage.Game;
using VRage.Utils;

namespace ClientPlugin.Editor;

/// <summary>
/// The buildable blocks and the game's block categories (the ones shown in the G menu), for the palette.
/// Unlike the G menu, every block variant gets its own tile instead of one tile per variant group.
/// </summary>
public sealed class BlockCatalog
{
    public sealed class Category
    {
        public readonly string Name;
        public readonly string DisplayName;

        // Mods often add their own category under a vanilla name, those are merged into one
        private readonly List<MyGuiBlockCategoryDefinition> definitions = new List<MyGuiBlockCategoryDefinition>();

        public Category(string name, string displayName)
        {
            Name = name;
            DisplayName = displayName;
        }

        public void Add(MyGuiBlockCategoryDefinition definition) => definitions.Add(definition);

        public bool Contains(Entry entry)
        {
            if (definitions.Count == 0)
                return true;

            foreach (var definition in definitions)
            {
                foreach (var key in entry.CategoryKeys)
                {
                    if (definition.HasItem(key))
                        return true;
                }
            }

            return false;
        }
    }

    public sealed class Entry
    {
        public readonly MyCubeBlockDefinition Definition;
        public readonly string ItemId;
        public readonly string DisplayName;
        public readonly MyStringId Icon;

        /// <summary>
        /// Ids a category may list this block under. Categories often list only the primary block
        /// of a variant group, or the variant group itself, so variants inherit those.
        /// </summary>
        public readonly string[] CategoryKeys;

        public Entry(MyCubeBlockDefinition definition)
        {
            Definition = definition;
            ItemId = definition.Id.ToString();
            DisplayName = definition.DisplayNameText ?? definition.Id.SubtypeName;

            // The screen-space API resolves "TypeId/SubtypeId" to the definition's icon
            Icon = MyStringId.GetOrCompute(ItemId);

            var keys = new HashSet<string> { ItemId };
            var variants = definition.BlockVariantsGroup;
            if (variants != null)
            {
                keys.Add(variants.Id.ToString());
                if (variants.PrimaryGUIBlock != null)
                    keys.Add(variants.PrimaryGUIBlock.Id.ToString());
                if (variants.Blocks != null)
                {
                    foreach (var block in variants.Blocks)
                        keys.Add(block.Id.ToString());
                }
            }

            // The same block in the other grid size
            var pair = string.IsNullOrEmpty(definition.BlockPairName) ? null : MyDefinitionManager.Static.TryGetDefinitionGroup(definition.BlockPairName);
            if (pair?.Large != null)
                keys.Add(pair.Large.Id.ToString());
            if (pair?.Small != null)
                keys.Add(pair.Small.Id.ToString());

            CategoryKeys = keys.ToArray();
        }
    }

    public static readonly Category All = new Category("", "All blocks");

    private readonly List<Entry> entries = new List<Entry>();
    private readonly List<Category> categories = new List<Category>();

    public IReadOnlyList<Category> Categories => categories;

    public static BlockCatalog Load()
    {
        var catalog = new BlockCatalog();
        var definitions = MyDefinitionManager.Static;

        foreach (var definition in definitions.GetAllDefinitions().OfType<MyCubeBlockDefinition>())
        {
            // GuiVisible is not checked: it hides every variant except the primary block of each
            // variant group, which is most blocks in the game
            if (!definition.Public || !definition.Enabled || definition.IsInventoryItem)
                continue;

            catalog.entries.Add(new Entry(definition));
        }

        catalog.entries.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));

        catalog.categories.Add(All);
        var blockCategories = definitions.GetCategories().Values
            .Where(c => c.Public && c.IsBlockCategory && c.ShowInCreative && !c.IsShipCategory && !c.IsAnimationCategory && !c.IsToolCategory && c.ItemIds.Count > 0)
            .OrderBy(c => c.Name, StringComparer.Ordinal);

        var byDisplayName = new Dictionary<string, Category>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var definition in blockCategories)
        {
            var displayName = definition.DisplayNameText ?? definition.Name;
            if (!byDisplayName.TryGetValue(displayName, out var category))
            {
                category = new Category(definition.Name, displayName);
                byDisplayName.Add(displayName, category);
                catalog.categories.Add(category);
            }

            category.Add(definition);
        }

        return catalog;
    }

    public void Filter(List<Entry> result, MyCubeSize size, Category category, string search)
    {
        result.Clear();
        var term = search?.Trim();
        var hasSearch = !string.IsNullOrEmpty(term);

        foreach (var entry in entries)
        {
            if (entry.Definition.CubeSize != size)
                continue;
            if (!category.Contains(entry))
                continue;
            if (hasSearch && entry.DisplayName.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) < 0)
                continue;

            result.Add(entry);
        }
    }

    public bool HasAny(MyCubeSize size, Category category)
    {
        return entries.Any(e => e.Definition.CubeSize == size && category.Contains(e));
    }
}
