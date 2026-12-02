using System;
using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRageMath;

namespace ClientPlugin.Patches;

/// <summary>
/// CAD-style end point for the builder's Ctrl + drag (line) and Ctrl + Shift + drag (plane) while the editor is open.
/// <para>
/// The game ends a drag on the first cell along the view ray that lines up with the start cell, which works when
/// standing next to the hull in first person. From an orbiting camera it picks planes perpendicular to the face,
/// so the rectangle grows towards the camera.
/// </para>
/// <list type="bullet">
/// <item>Plane: the rectangle stays in the layer of the face the drag started on, and its corner is where the
/// cursor ray meets that layer.</item>
/// <item>Line: the line runs along the grid axis through the start cell that passes closest to the cursor ray,
/// which includes straight out from the face.</item>
/// </list>
/// </summary>
[HarmonyPatch]
public static class DragFillPatch
{
    // The builder accepts at most 255 cells along an axis and fewer than 2048 cells in a plane
    private const int MaxCellsPerAxis = 255;
    private const int MaxCellsInPlane = 2047;

    // How much further than the start cell a plane's corner may be from the camera
    private const double MaxReachFactor = 3.0;

    private static readonly AccessTools.FieldRef<MyCubeBuilder, MyCubeBuilderGizmo> Gizmo =
        AccessTools.FieldRefAccess<MyCubeBuilder, MyCubeBuilderGizmo>("m_gizmo");

    private static readonly Func<MyBlockBuilderBase, MyCubeGrid> GetCurrentGrid =
        AccessTools.MethodDelegate<Func<MyBlockBuilderBase, MyCubeGrid>>(AccessTools.PropertyGetter(typeof(MyBlockBuilderBase), "CurrentGrid"));

    /// <summary>Grid axis (0 = X, 1 = Y, 2 = Z) normal to the face the current drag started on, -1 if unknown.</summary>
    private static int faceAxis = -1;

    /// <summary>
    /// The last valid end of the current drag, held while there is no new one: past a plane's horizon line
    /// the cursor ray never meets the layer, and a drag can run into the builder's size limits.
    /// </summary>
    private static Vector3I? lastEnd;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.StartBuilding), new Type[0])]
    // ReSharper disable once UnusedMember.Local
    private static void StartBuildingPostfix(MyCubeBuilder __instance)
    {
        if (!ShipyardController.IsOpen)
            return;

        // The new block goes into the empty cell in front of the clicked face, m_addDir points out of that face
        var space = Gizmo(__instance).SpaceDefault;
        faceAxis = space.m_startBuild.HasValue ? DominantAxis(space.m_addDir) : -1;
        lastEnd = null;
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeBuilder), "StartRemoving", new Type[0])]
    // ReSharper disable once UnusedMember.Local
    private static void StartRemovingPostfix(MyCubeBuilder __instance)
    {
        if (!ShipyardController.IsOpen)
            return;

        faceAxis = -1;
        lastEnd = null;
        var grid = GetCurrentGrid(__instance);
        var hit = __instance.HitInfo;
        if (grid == null || !hit.HasValue)
            return;

        var localNormal = Vector3D.TransformNormal(hit.Value.HkHitInfo.Normal, grid.PositionComp.WorldMatrixNormalizedInv);
        faceAxis = DominantAxis(localNormal);
    }

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.ContinueBuilding), typeof(bool))]
    // ReSharper disable once UnusedMember.Local
    private static void ContinueBuildingPostfix(MyCubeBuilder __instance, bool planeBuild)
    {
        if (!ShipyardController.IsOpen)
            return;

        var grid = GetCurrentGrid(__instance);
        if (grid == null)
            return; // Building on voxels or in empty space, leave it to the game

        var space = Gizmo(__instance).SpaceDefault;
        var start = space.m_startBuild ?? space.m_startRemove;
        if (!start.HasValue)
            return;

        // The cursor ray in grid cell coordinates: cell (i, j, k) spans i - 0.5 .. i + 0.5 on each axis
        var toLocal = grid.PositionComp.WorldMatrixNormalizedInv;
        var origin = Vector3D.Transform(MyBlockBuilderBase.IntersectionStart, toLocal) / grid.GridSize;
        var direction = Vector3D.Normalize(Vector3D.TransformNormal(MyBlockBuilderBase.IntersectionDirection, toLocal));

        // Hold the last valid end rather than letting the game's own end cell show through
        var end = planeBuild
            ? PlaneEnd(start.Value, origin, direction)
            : LineEnd(start.Value, origin, direction);

        if (end.HasValue && WithinLimits(start.Value, end.Value, planeBuild))
            lastEnd = end;
        else
            end = lastEnd ?? start.Value;

        space.m_continueBuild = end;
    }

    /// <summary>Where the cursor ray meets the layer of cells the drag started in.</summary>
    private static Vector3I? PlaneEnd(Vector3I start, Vector3D origin, Vector3D direction)
    {
        var axis = faceAxis >= 0 ? faceAxis : DominantAxis(direction);
        var along = direction.GetDim(axis);
        if (Math.Abs(along) < 1e-4)
            return null; // Looking exactly along the layer

        var distance = (start[axis] - origin.GetDim(axis)) / along;
        if (distance <= 0)
            return null; // The layer is behind the camera

        // Near the horizon line the corner races away, hundreds of cells per pixel. Stop following the
        // cursor once the corner is much further away than the start, the last rectangle is held instead.
        var startDistance = ((Vector3D)start - origin).Length();
        if (distance > MaxReachFactor * startDistance)
            return null;

        var end = Vector3D.Round(origin + direction * distance);
        end[axis] = start[axis];
        return end;
    }

    /// <summary>The cell on the grid axis through the start cell that passes closest to the cursor ray.</summary>
    private static Vector3I? LineEnd(Vector3I start, Vector3D origin, Vector3D direction)
    {
        Vector3I? best = null;
        var bestDistance = double.MaxValue;
        var startCenter = (Vector3D)start;

        for (var axis = 0; axis < 3; axis++)
        {
            var axisDirection = Vector3D.Zero;
            axisDirection.SetDim(axis, 1);

            // Closest points of the ray (origin + t * direction) and the axis line (startCenter + u * axisDirection)
            var cosine = Vector3D.Dot(direction, axisDirection);
            var denominator = 1 - cosine * cosine;
            if (denominator < 1e-3)
                continue; // The axis points almost straight at the camera, it can't be aimed along

            var offset = origin - startCenter;
            var rayOffset = Vector3D.Dot(direction, offset);
            var axisOffset = Vector3D.Dot(axisDirection, offset);
            var t = (cosine * axisOffset - rayOffset) / denominator;
            var u = (axisOffset - cosine * rayOffset) / denominator;
            if (t <= 0)
                continue;

            var gap = (origin + direction * t - (startCenter + axisDirection * u)).Length();
            if (gap >= bestDistance)
                continue;

            bestDistance = gap;
            var end = start;
            end[axis] = start[axis] + (int)Math.Round(u);
            best = end;
        }

        return best;
    }

    private static bool WithinLimits(Vector3I start, Vector3I end, bool plane)
    {
        var size = Vector3I.Abs(end - start) + Vector3I.One;
        if (size.AbsMax() > MaxCellsPerAxis)
            return false;

        return !plane || size.Size <= MaxCellsInPlane;
    }

    private static int DominantAxis(Vector3D vector)
    {
        var x = Math.Abs(vector.X);
        var y = Math.Abs(vector.Y);
        var z = Math.Abs(vector.Z);
        if (x >= y && x >= z)
            return 0;
        return y >= z ? 1 : 2;
    }
}
