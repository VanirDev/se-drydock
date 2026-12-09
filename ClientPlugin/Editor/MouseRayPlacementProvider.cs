using System.Collections.Generic;
using Sandbox.Engine.Physics;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Aims the game's block builder along the ray under the mouse cursor instead of the crosshair.
/// Assigned to <c>MyBlockBuilderBase.PlacementProvider</c> while the editor is open. Mirrors
/// <c>MyDefaultPlacementProvider</c> apart from where the ray comes from and how far it reaches.
/// </summary>
public sealed class MouseRayPlacementProvider : IMyPlacementProvider
{
    // Hit detection reaches this far regardless of the builder's intersection distance,
    // which the editor uses for where a block floats when nothing is under the cursor.
    private const float RaycastRange = 5000f;

    private readonly List<MyPhysics.HitInfo> hits = new List<MyPhysics.HitInfo>();

    private int lastUpdate = -1;
    private MyPhysics.HitInfo? hitInfo;
    private MyCubeGrid closestGrid;
    private MyVoxelBase closestVoxelMap;

    public Vector3D RayStart { get; private set; }
    public Vector3D RayDirection { get; private set; } = Vector3D.Forward;

    public float IntersectionDistance { get; set; } = 20f;

    public bool CanChangePlacementObjectSize => false;

    public MyPhysics.HitInfo? HitInfo
    {
        get
        {
            EnsureUpdated();
            return hitInfo;
        }
    }

    public MyCubeGrid ClosestGrid
    {
        get
        {
            EnsureUpdated();
            return closestGrid;
        }
    }

    public MyVoxelBase ClosestVoxelMap
    {
        get
        {
            EnsureUpdated();
            return closestVoxelMap;
        }
    }

    public void SetRay(Vector3D start, Vector3D direction)
    {
        RayStart = start;
        RayDirection = direction;
        lastUpdate = -1;
    }

    public void RayCastGridCells(MyCubeGrid grid, List<Vector3I> outHitPositions, Vector3I gridSizeInflate, float maxDist)
    {
        grid.RayCastCells(RayStart, RayStart + RayDirection * maxDist, outHitPositions, gridSizeInflate);
    }

    public void UpdatePlacement()
    {
        lastUpdate = MySession.Static.GameplayFrameCounter;
        hitInfo = null;
        closestGrid = null;
        closestVoxelMap = null;

        var range = MathHelper.Max(IntersectionDistance, RaycastRange + ProjectionView.ExtraDistance);
        hits.Clear();
        MyPhysics.CastRay(RayStart, RayStart + RayDirection * range, hits, MyPhysics.CollisionLayers.CollisionLayerWithoutCharacter);
        if (hits.Count == 0)
            return;

        // The physics raycast does not promise any order, the closest hit decides
        hits.Sort((a, b) => a.HkHitInfo.HitFraction.CompareTo(b.HkHitInfo.HitFraction));

        var hit = hits[0];
        var entity = hit.HkHitInfo.GetHitEntity();
        closestGrid = entity?.GetTopMostParent() as MyCubeGrid;
        if (closestGrid != null)
        {
            hitInfo = hit;
            if (!closestGrid.Editable)
                closestGrid = null;
            return;
        }

        closestVoxelMap = entity as MyVoxelBase;
        if (closestVoxelMap != null)
            hitInfo = hit;
    }

    private void EnsureUpdated()
    {
        if (lastUpdate != MySession.Static.GameplayFrameCounter)
            UpdatePlacement();
    }
}
