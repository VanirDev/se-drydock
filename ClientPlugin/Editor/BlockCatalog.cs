using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Definitions;
using VRage.Game;
using VRage.Utils;

namespace ClientPlugin.Editor;

/// <summary>
/// The buildable blocks and the game's block categories (the ones shown in the G menu), for the palette.
/// </summary>
public sealed class BlockCatalog
{
    public sealed class Category
    {
        public readonly string Name;
        public readonly string DisplayName;
        private readonly MyGuiBlockCategoryDefinition definition;

        public Category(string name, string displayName, MyGuiBlockCategoryDefinition definition)
        {
            Name = name;
            DisplayName = displayName;
            this.definition = definition;
        }

        public bool Contains(Entry entry) => definition == null || definition.HasItem(entry.ItemId);
    }

    public sealed class Entry
    {
        public readonly MyCubeBlockDefinition Definition;
        public readonly string ItemId;
        public readonly string DisplayName;
        public readonly MyStringId Icon;

        public Entry(MyCubeBlockDefinition definition)
        {
            Definition = definition;
            ItemId = definition.Id.ToString();
            DisplayName = definition.DisplayNameText ?? definition.Id.SubtypeName;

            // The screen-space API resolves "TypeId/SubtypeId" to the definition's icon
            Icon = MyStringId.GetOrCompute(ItemId);
        }
    }

    public static readonly Category All = new Category("", "All blocks", null);

    private readonly List<Entry> entries = new List<Entry>();
    private readonly List<Category> categories = new List<Category>();

    public IReadOnlyList<Category> Categories => categories;

    public static BlockCatalog Load()
    {
        var catalog = new BlockCatalog();
        var definitions = MyDefinitionManager.Static;

        foreach (var definition in definitions.GetAllDefinitions().OfType<MyCubeBlockDefinition>())
        {
            if (!definition.Public || !definition.GuiVisible)
                continue;

            catalog.entries.Add(new Entry(definition));
        }

        catalog.entries.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase));

        catalog.categories.Add(All);
        var blockCategories = definitions.GetCategories().Values
            .Where(c => c.Public && c.IsBlockCategory && c.ShowInCreative && !c.IsShipCategory && !c.IsAnimationCategory && !c.IsToolCategory && c.ItemIds.Count > 0)
            .OrderBy(c => c.Name, StringComparer.Ordinal);

        foreach (var category in blockCategories)
            catalog.categories.Add(new Category(category.Name, category.DisplayNameText ?? category.Name, category));

        return catalog;
    }

    public void Filter(List<Entry> result, MyCubeSize size, Category category, string search)
    {
        result.Clear();
        var hasSearch = !string.IsNullOrWhiteSpace(search);

        foreach (var entry in entries)
        {
            if (entry.Definition.CubeSize != size)
                continue;
            if (!category.Contains(entry))
                continue;
            if (hasSearch && entry.DisplayName.IndexOf(search.Trim(), StringComparison.CurrentCultureIgnoreCase) < 0)
                continue;

            result.Add(entry);
        }
    }

    public bool HasAny(MyCubeSize size, Category category)
    {
        return entries.Any(e => e.Definition.CubeSize == size && category.Contains(e));
    }
}
