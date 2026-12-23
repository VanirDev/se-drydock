using System;
using System.Collections.Generic;
using System.Linq;

namespace ClientPlugin.Editor;

public static partial class Overlay
{
    /// <summary>
    /// Shells kept by what they were made of (blocks, or cells of a grid) while they are drawn, and made again once a
    /// grid they are on has a block added or removed.
    /// </summary>
    private sealed class ShellCache<T>
    {
        // Enough for everything drawn in a frame: the selection, the hovered blocks and their copies, ghosts, and what
        // the other players of a shared world have selected and are about to do
        private const int Capacity = 48;

        private sealed class Entry
        {
            public object Owner;
            public ulong Fingerprint;
            public HashSet<T> Items;
            public List<Shell> Shells;
            public long Used;
        }

        private readonly List<Entry> entries = new List<Entry>();
        private readonly List<T> items = new List<T>();
        private long uses;

        public List<Shell> Get(object owner, IEnumerable<T> source, Func<HashSet<T>, List<Shell>> make)
        {
            items.Clear();
            items.AddRange(source);

            // Order doesn't matter, so the items' hashes are summed, after spreading each over all the bits
            var comparer = EqualityComparer<T>.Default;
            var fingerprint = (ulong)items.Count;
            foreach (var item in items)
                fingerprint += Spread((uint)comparer.GetHashCode(item));

            Entry stale = null;
            foreach (var entry in entries)
            {
                if (entry.Owner != owner || entry.Fingerprint != fingerprint || !entry.Items.SetEquals(items))
                    continue;

                if (entry.Shells.TrueForAll(shell => shell.IsCurrent))
                {
                    entry.Used = ++uses;
                    return entry.Shells;
                }

                stale = entry;
                break;
            }

            var set = new HashSet<T>(items);
            var made = new Entry { Owner = owner, Fingerprint = fingerprint, Items = set, Shells = make(set), Used = ++uses };
            if (stale != null)
                entries.Remove(stale);
            else if (entries.Count >= Capacity)
                entries.Remove(entries.OrderBy(entry => entry.Used).First());
            entries.Add(made);
            return made.Shells;
        }

        public void Clear()
        {
            entries.Clear();
            items.Clear();
        }

        private static ulong Spread(ulong x)
        {
            x += 0x9E3779B97F4A7C15UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            return x ^ (x >> 31);
        }
    }
}
