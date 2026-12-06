using System.Collections.Generic;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game.Entity;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Finds the grid and block under the mouse cursor by casting a ray from the camera through the cursor.
/// </summary>
public sealed class BlockPicker
{
    private const double MaxDistance = 5000;

    private readonly List<MyPhysics.HitInfo> hits = new List<MyPhysics.HitInfo>();

    public MyCubeGrid Grid { get; private set; }
    public MySlimBlock Block { get; private set; }
    public Vector3D HitPosition { get; private set; }

    /// <summary>The world normal of the surface the ray hit.</summary>
    public Vector3 HitNormal { get; private set; }

    public bool HasBlock => Block != null;

    /// <summary>The block under the cursor for the status bar, null if there is none.</summary>
    public string Describe()
    {
        if (Block == null)
            return null;

        var size = Grid.GridSizeEnum == VRage.Game.MyCubeSize.Large ? "Large" : "Small";
        var position = Block.Position;
        return $"{Block.BlockDefinition.DisplayNameText}   {size} grid \"{Grid.DisplayName}\"   ({position.X}, {position.Y}, {position.Z})";
    }

    public void Clear()
    {
        Grid = null;
        Block = null;
        HitPosition = Vector3D.Zero;
        HitNormal = Vector3.Zero;
    }

    public void Update(Vector2 cursorPixels)
    {
        Clear();

        if (!TryGetRay(cursorPixels, out var from, out var to))
            return;

        hits.Clear();
        MyPhysics.CastRay(from, to, hits, MyPhysics.CollisionLayers.CollisionLayerWithoutCharacter);
        hits.Sort((a, b) => a.HkHitInfo.HitFraction.CompareTo(b.HkHitInfo.HitFraction));

        foreach (var hit in hits)
        {
            var entity = hit.HkHitInfo.GetHitEntity() as MyEntity;
            var grid = entity as MyCubeGrid ?? entity?.GetTopMostParent() as MyCubeGrid;

            // The first thing hit that is not a grid (asteroid, planet) hides everything behind it
            if (grid == null)
                return;

            var cell = grid.RayCastBlocks(from, to);
            if (!cell.HasValue)
                continue;

            var block = grid.GetCubeBlock(cell.Value);
            if (block == null)
                continue;

            Grid = grid;
            Block = block;
            HitPosition = hit.Position;
            HitNormal = hit.HkHitInfo.Normal;
            return;
        }
    }

    /// <summary>World space ray through a screen pixel, clamped to a sane length.</summary>
    public static bool TryGetRay(Vector2 cursorPixels, out Vector3D from, out Vector3D to)
    {
        var camera = MySector.MainCamera;
        if (camera == null)
        {
            from = to = Vector3D.Zero;
            return false;
        }

        var line = camera.WorldLineFromScreen(cursorPixels);
        from = line.From;
        to = from + line.Direction * MaxDistance;
        return line.Direction.IsValid() && line.Length > 0;
    }
}
