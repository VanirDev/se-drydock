using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Sandbox.Game.Entities;
using Sandbox.Game.EntityComponents;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.ObjectBuilders.ComponentSystem;
using VRage.ObjectBuilders;
using VRage.Serialization;

namespace ClientPlugin.Editor;

/// <summary>
/// The editor's entries in a grid's mod storage. The game saves only the entries a mod's definitions claim; the keys
/// registered here are saved too (<see cref="Patches.GridStoragePatch"/>), so the entries go with the world, with
/// grids an undo brings back, and with copies, pastes and blueprints.
/// </summary>
public static class GridStorage
{
    private static readonly HashSet<Guid> Keys = new HashSet<Guid>();

    /// <summary>Claims the key, so the game saves its entries. Call when the plugin starts.</summary>
    public static void Register(Guid key) => Keys.Add(key);

    internal static IEnumerable<Guid> RegisteredKeys => Keys;

    /// <summary>Writes the entry into a grid's object builder (a copy, a grid an undo brings back), null removes it.</summary>
    public static void Write(MyObjectBuilder_CubeGrid builder, Guid key, string text)
    {
        builder.ComponentContainer ??= new MyObjectBuilder_ComponentContainer();
        var components = builder.ComponentContainer.Components ??= new List<MyObjectBuilder_ComponentContainer.ComponentData>();
        var storage = components.Select(data => data.Component).OfType<MyObjectBuilder_ModStorageComponent>().FirstOrDefault();
        if (storage == null)
        {
            if (text == null)
                return;

            storage = MyObjectBuilderSerializer.CreateNewObject<MyObjectBuilder_ModStorageComponent>();
            components.Add(new MyObjectBuilder_ComponentContainer.ComponentData { TypeId = typeof(MyModStorageComponentBase).Name, Component = storage });
        }

        storage.Storage ??= new SerializableDictionary<Guid, string>();
        if (text == null)
            storage.Storage.Dictionary.Remove(key);
        else
            storage.Storage[key] = text;
    }

    public static string Read(MyCubeGrid grid, Guid key) => grid.Storage is MyModStorageComponent storage && storage.TryGetValue(key, out var text) ? text : null;

    /// <summary>Writes the entry, null removes it.</summary>
    public static void Write(MyCubeGrid grid, Guid key, string text)
    {
        var storage = grid.Storage as MyModStorageComponent;
        if (text == null)
        {
            storage?.RemoveValue(key);
            return;
        }

        if (storage == null)
            grid.Storage = storage = new MyModStorageComponent();
        storage.SetValue(key, text);
    }
}

/// <summary>One kind of entry in grids' mod storage, read once per grid and kept as <typeparamref name="T"/>.</summary>
public sealed class GridStorageEntry<T> where T : class
{
    private readonly Func<string, T> parse;
    private readonly Func<T, string> serialize;
    private readonly ConditionalWeakTable<MyCubeGrid, T> cache = new ConditionalWeakTable<MyCubeGrid, T>();

    /// <param name="parse">Reads the stored text; null when there is no entry.</param>
    /// <param name="serialize">The text to store; null removes the entry.</param>
    public GridStorageEntry(Guid key, Func<string, T> parse, Func<T, string> serialize)
    {
        Key = key;
        this.parse = parse;
        this.serialize = serialize;
        GridStorage.Register(key);
    }

    public Guid Key { get; }

    public T Get(MyCubeGrid grid)
    {
        if (cache.TryGetValue(grid, out var value))
            return value;

        value = parse(GridStorage.Read(grid, Key));
        cache.Add(grid, value);
        return value;
    }

    public void Set(MyCubeGrid grid, T value)
    {
        cache.Remove(grid);
        cache.Add(grid, value);
        GridStorage.Write(grid, Key, serialize(value));
    }

    public string Text(T value) => serialize(value);

    public T Parse(string text) => parse(text);
}
