using System;
using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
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
/// <item>Plane: the rectangle lies in the grid plane (XY, YZ or XZ) through the start cell that faces the camera
/// most squarely, and its corner is where the cursor ray meets that plane.</item>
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

    /// <summary>
    /// Grid axis (0 = X, 1 = Y, 2 = Z) normal to the plane of the current plane drag: the one most aligned with the
    /// camera's view direction when the drag started. -1 until known.
    /// </summary>
    private static int planeAxis = -1;

    /// <summary>
    /// The last valid end of the current drag, held while there is no new one: past a plane's horizon line
    /// the cursor ray never meets the layer, and a drag can run into the builder's size limits.
    /// </summary>
    private static Vector3I? lastEnd;

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeBuilder), nameof(MyCubeBuilder.StartBuilding), new Type[0])]
    // ReSharper disable once UnusedMember.Local
    private static void StartBuildingPostfix(MyCubeBuilder __instance) => BeginDrag(__instance);

    [HarmonyPostfix]
    [HarmonyPatch(typeof(MyCubeBuilder), "StartRemoving", new Type[0])]
    // ReSharper disable once UnusedMember.Local
    private static void StartRemovingPostfix(MyCubeBuilder __instance) => BeginDrag(__instance);

    private static void BeginDrag(MyCubeBuilder builder)
    {
        if (!ShipyardController.IsOpen)
            return;

        lastEnd = null;
        planeAxis = -1;

        // Chosen once per drag, so the plane can't switch while dragging
        var grid = GetCurrentGrid(builder);
        var camera = MySector.MainCamera;
        if (grid == null || camera == null)
            return;

        var forward = Vector3D.TransformNormal(camera.ForwardVector, grid.PositionComp.WorldMatrixNormalizedInv);
        planeAxis = DominantAxis(forward);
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

    /// <summary>Where the cursor ray meets the grid plane through the start cell that faces the camera.</summary>
    private static Vector3I? PlaneEnd(Vector3I start, Vector3D origin, Vector3D direction)
    {
        var axis = planeAxis >= 0 ? planeAxis : DominantAxis(direction);
        var along = direction.GetDim(axis);
        if (Math.Abs(along) < 1e-4)
            return null; // Looking exactly along the layer

        var distance = (start[axis] - origin.GetDim(axis)) / along;
        if (distance <= 0)
            return null; // The layer is behind the camera

        // The plane faces the camera within about 55 degrees, but near its edges the corner can still race away.
        // Stop following the cursor once the corner is much further away than the start, the last rectangle is
        // held instead.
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
            // An axis within about 13 degrees of the view ray can't be aimed along: tiny cursor moves would
            // send its end far towards or away from the camera
            if (denominator < 0.05)
                continue;

            var offset = origin - startCenter;
            var rayOffset = Vector3D.Dot(direction, offset);
            var axisOffset = Vector3D.Dot(axisDirection, offset);
            var t = (cosine * axisOffset - rayOffset) / denominator;
            var u = (axisOffset - cosine * rayOffset) / denominator;

            // The closest point has to be out near the start cell. When the camera sits on the axis line, the
            // ray always meets that axis right at the camera, which would send the line towards the camera.
            if (t < 0.5 * offset.Length())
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
