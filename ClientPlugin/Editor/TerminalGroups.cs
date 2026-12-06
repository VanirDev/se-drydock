using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;

namespace ClientPlugin.Editor;

/// <summary>
/// A grid's terminal groups. Taking a block out of its grid also takes it out of its groups (and drops groups left
/// empty), so blocks that are moved or brought back are put back into theirs here.
/// </summary>
public static class TerminalGroups
{
    private static readonly AccessTools.FieldRef<MyCubeGrid, List<MyBlockGroup>> BlockGroups =
        AccessTools.FieldRefAccess<MyCubeGrid, List<MyBlockGroup>>("BlockGroups");

    private static readonly AccessTools.FieldRef<MyBlockGroup, HashSet<MyTerminalBlock>> GroupBlocks =
        AccessTools.FieldRefAccess<MyBlockGroup, HashSet<MyTerminalBlock>>("Blocks");

    // Adding the group again also updates the terminal system's own copy of it
    private static readonly Action<MyCubeGrid, MyBlockGroup, bool> AddGroup =
        AccessTools.MethodDelegate<Action<MyCubeGrid, MyBlockGroup, bool>>(AccessTools.Method(typeof(MyCubeGrid), "AddGroup", new[] { typeof(MyBlockGroup), typeof(bool) }));

    /// <summary>The groups the blocks are in, to put them back with <see cref="Restore"/>.</summary>
    public static List<(MyBlockGroup Group, List<MyTerminalBlock> Blocks)> Memberships(MyCubeGrid grid, ICollection<MySlimBlock> blocks)
    {
        var result = new List<(MyBlockGroup, List<MyTerminalBlock>)>();
        foreach (var group in BlockGroups(grid))
        {
            var members = GroupBlocks(group).Where(block => blocks.Contains(block.SlimBlock)).ToList();
            if (members.Count > 0)
                result.Add((group, members));
        }

        return result;
    }

    public static void Restore(MyCubeGrid grid, List<(MyBlockGroup Group, List<MyTerminalBlock> Blocks)> memberships)
    {
        foreach (var (group, members) in memberships)
        {
            GroupBlocks(group).UnionWith(members);
            AddGroup(grid, group, true);
        }
    }

    /// <summary>The names of the groups the block is in, null if none.</summary>
    public static List<string> Of(MyCubeGrid grid, MySlimBlock block)
    {
        if (block.FatBlock is not MyTerminalBlock terminal)
            return null;

        List<string> names = null;
        foreach (var group in BlockGroups(grid))
        {
            if (GroupBlocks(group).Contains(terminal))
                (names ??= new List<string>()).Add(group.Name.ToString());
        }

        return names;
    }

    /// <summary>Puts the block into the groups with these names, making groups that are gone.</summary>
    public static void Add(MyCubeGrid grid, MySlimBlock block, List<string> names)
    {
        if (names == null || block.FatBlock is not MyTerminalBlock terminal)
            return;

        foreach (var name in names)
        {
            var group = BlockGroups(grid).FirstOrDefault(existing => existing.Name.ToString() == name);
            if (group == null)
            {
                group = (MyBlockGroup)Activator.CreateInstance(typeof(MyBlockGroup), true);
                group.Name.Append(name);
            }

            GroupBlocks(group).Add(terminal);
            AddGroup(grid, group, true);
        }
    }
}
