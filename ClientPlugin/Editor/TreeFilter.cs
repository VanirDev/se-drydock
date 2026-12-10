using System;
using System.Collections.Generic;

namespace ClientPlugin.Editor;

/// <summary>
/// Narrows a tree, listed top to bottom with each item's depth (its children follow it, a level deeper), to the items
/// that match, what is under them, and what they are under: a match keeps its children and its parents.
/// </summary>
public static class TreeFilter
{
    /// <summary>The items to show, in their order.</summary>
    public static List<T> Apply<T>(IReadOnlyList<T> items, Func<T, int> depth, Func<T, bool> matches)
    {
        var keep = new bool[items.Count];

        // The items above the current one, nearest last, and whether each matches or is under a match
        var path = new List<(int Index, int Depth, bool Matched)>();
        for (var i = 0; i < items.Count; i++)
        {
            var itemDepth = depth(items[i]);
            while (path.Count > 0 && path[path.Count - 1].Depth >= itemDepth)
                path.RemoveAt(path.Count - 1);

            var underMatch = path.Count > 0 && path[path.Count - 1].Matched;
            var match = matches(items[i]);
            keep[i] = underMatch || match;
            path.Add((i, itemDepth, underMatch || match));

            if (!match)
                continue;

            // The parents of a match stay. A kept parent's own parents are kept already.
            for (var p = path.Count - 2; p >= 0 && !keep[path[p].Index]; p--)
                keep[path[p].Index] = true;
        }

        var shown = new List<T>();
        for (var i = 0; i < items.Count; i++)
        {
            if (keep[i])
                shown.Add(items[i]);
        }

        return shown;
    }
}
