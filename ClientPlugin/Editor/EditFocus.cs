using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using VRage.Game.Entity;

namespace ClientPlugin.Editor;

/// <summary>
/// The grid being edited (the focus), with its subgrids (rotor heads, pistons, hinges). Its blocks are selected one
/// by one; another grid is selected as a whole first.
/// </summary>
public sealed class EditFocus
{
    public MyCubeGrid Grid { get; private set; }

    /// <summary>The focus moved to another grid, or went away.</summary>
    public event Action Changed;

    public void Set(MyCubeGrid grid)
    {
        if (grid == Grid || grid?.MarkedForClose == true)
            return;

        Grid = grid;
        Changed?.Invoke();
    }

    /// <summary>Once per frame: lets go of a grid that was closed.</summary>
    public void Update()
    {
        if (Grid != null && Grid.MarkedForClose)
            Set(null);
    }

    /// <summary>The grid is the focus or one of its subgrids.</summary>
    public bool Contains(MyCubeGrid grid) => grid != null && Grid != null && (grid == Grid || Subgrids().Contains(grid));

    /// <summary>The focus and its subgrids.</summary>
    public List<MyCubeGrid> Grids()
    {
        var grids = new List<MyCubeGrid>();
        if (Grid == null)
            return grids;

        grids.Add(Grid);
        grids.AddRange(Subgrids());
        return grids;
    }

    /// <summary>The grids a box selection or Ctrl + A covers: the focus with its subgrids, and the grids of the selection.</summary>
    public IEnumerable<MyCubeGrid> GridsWith(Selection selection) => Grids().Concat(selection.Blocks.Select(block => block.CubeGrid)).Distinct();

    /// <summary>The grids mechanically connected to the focus, the focus left out.</summary>
    public IEnumerable<MyCubeGrid> Subgrids()
    {
        var group = Grid == null ? null : MyCubeGridGroups.Static?.Mechanical.GetGroupNodes(Grid);
        return group == null ? Enumerable.Empty<MyCubeGrid>() : group.Where(grid => grid != Grid && !grid.MarkedForClose);
    }

    private const double SearchRange = 1000;

    /// <summary>The grid at the screen centre, or failing that the closest grid in range.</summary>
    public static MyCubeGrid FindInView()
    {
        var gameCamera = MySector.MainCamera;
        if (gameCamera == null)
            return null;

        var from = gameCamera.Position;
        var to = from + gameCamera.WorldMatrix.Forward * SearchRange;
        var hits = new List<MyPhysics.HitInfo>();
        MyPhysics.CastRay(from, to, hits, MyPhysics.CollisionLayers.CollisionLayerWithoutCharacter);
        hits.Sort((a, b) => a.HkHitInfo.HitFraction.CompareTo(b.HkHitInfo.HitFraction));

        foreach (var hit in hits)
        {
            var entity = hit.HkHitInfo.GetHitEntity() as MyEntity;
            if (entity?.GetTopMostParent() is MyCubeGrid aimed)
                return aimed;
        }

        MyCubeGrid closest = null;
        var closestDistance = SearchRange;
        foreach (var entity in MyEntities.GetEntities())
        {
            if (entity is not MyCubeGrid grid || grid.IsPreview || grid.Physics == null || grid.MarkedForClose)
                continue;

            var distance = grid.PositionComp.WorldAABB.Distance(from);
            if (distance < closestDistance)
            {
                closest = grid;
                closestDistance = distance;
            }
        }

        return closest;
    }
}
