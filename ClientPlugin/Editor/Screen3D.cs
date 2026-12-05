using System;
using ClientPlugin.UI;
using Sandbox.Game.World;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Drawing world space shapes as screen space lines, so gizmos and handles stay on top of the ship and as crisp as
/// the rest of the editor's UI.
/// </summary>
public static class Screen3D
{
    private const double NearDepth = 0.05;

    /// <summary>Screen pixel of a world position, the inverse of <c>MyCamera.WorldLineFromScreen</c>.</summary>
    public static bool TryProject(Vector3D world, out Vector2 pixel)
    {
        pixel = default;
        var camera = MySector.MainCamera;
        if (camera == null)
            return false;

        var clip = Vector4D.Transform(new Vector4D(world, 1.0), camera.ViewProjectionMatrix);
        if (clip.W <= 1e-6)
            return false;

        var x = clip.X / clip.W;
        var y = clip.Y / clip.W;
        pixel = new Vector2((float)((x + 1) * 0.5 * camera.Viewport.Width), (float)((1 - y) * 0.5 * camera.Viewport.Height));
        return true;
    }

    /// <summary>Distance of a point in front of the camera, along the view direction.</summary>
    public static double Depth(Vector3D world)
    {
        var camera = MySector.MainCamera;
        return camera == null ? 0 : Vector3D.Dot(world - camera.Position, camera.ForwardVector);
    }

    /// <summary>Size of one screen pixel in metres at the depth of <paramref name="world"/>.</summary>
    public static double WorldPerPixel(Vector3D world)
    {
        var camera = MySector.MainCamera;
        if (camera == null)
            return 0.01;

        var depth = Math.Max(Depth(world), NearDepth);
        return 2 * depth * Math.Tan(camera.FieldOfView / 2) / Math.Max(1f, camera.Viewport.Height);
    }

    /// <summary>The segment's part in front of the camera, in pixels.</summary>
    public static bool TryProjectSegment(Vector3D a, Vector3D b, out Vector2 from, out Vector2 to)
    {
        from = to = default;
        var depthA = Depth(a);
        var depthB = Depth(b);
        if (depthA < NearDepth && depthB < NearDepth)
            return false;

        if (depthA < NearDepth)
            a = Vector3D.Lerp(a, b, (NearDepth - depthA) / (depthB - depthA));
        else if (depthB < NearDepth)
            b = Vector3D.Lerp(b, a, (NearDepth - depthB) / (depthA - depthB));

        return TryProject(a, out from) && TryProject(b, out to);
    }

    public static void Line(Ui ui, Vector3D a, Vector3D b, Color color, float thickness)
    {
        if (TryProjectSegment(a, b, out var from, out var to))
            ui.Line(from, to, color, thickness);
    }

    /// <summary>The twelve edges of a box given in a local space.</summary>
    public static void Box(Ui ui, MatrixD world, BoundingBoxD localBox, Color color, float thickness)
    {
        var corners = new Vector3D[8];
        for (var i = 0; i < 8; i++)
        {
            var local = new Vector3D((i & 1) == 0 ? localBox.Min.X : localBox.Max.X, (i & 2) == 0 ? localBox.Min.Y : localBox.Max.Y,
                (i & 4) == 0 ? localBox.Min.Z : localBox.Max.Z);
            corners[i] = Vector3D.Transform(local, world);
        }

        for (var i = 0; i < 8; i++)
        {
            for (var bit = 1; bit < 8; bit <<= 1)
            {
                if ((i & bit) == 0)
                    Line(ui, corners[i], corners[i | bit], color, thickness);
            }
        }
    }

    public static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        var t = lengthSquared < 1e-6f ? 0f : MathHelper.Clamp(Vector2.Dot(point - a, ab) / lengthSquared, 0f, 1f);
        return Vector2.Distance(point, a + ab * t);
    }

    /// <summary>The camera ray through a screen pixel.</summary>
    public static bool TryGetRay(Vector2 pixel, out RayD ray)
    {
        ray = default;
        if (!BlockPicker.TryGetRay(pixel, out var from, out var to))
            return false;

        ray = new RayD(from, Vector3D.Normalize(to - from));
        return true;
    }

    /// <summary>Position along the line (origin + s * direction) closest to the ray, false if they are nearly parallel.</summary>
    public static bool ClosestOnLine(Vector3D origin, Vector3D direction, RayD ray, out double s)
    {
        var w = origin - ray.Position;
        var b = Vector3D.Dot(direction, ray.Direction);
        var d = Vector3D.Dot(direction, w);
        var e = Vector3D.Dot(ray.Direction, w);
        var denominator = 1 - b * b;
        s = 0;
        if (denominator < 1e-4)
            return false;

        s = (b * e - d) / denominator;
        return true;
    }

    /// <summary>Where the ray meets the plane, false if it runs along the plane or points away from it.</summary>
    public static bool IntersectPlane(Vector3D point, Vector3D normal, RayD ray, out Vector3D hit)
    {
        hit = default;
        var denominator = Vector3D.Dot(normal, ray.Direction);
        if (Math.Abs(denominator) < 1e-3)
            return false;

        var t = Vector3D.Dot(point - ray.Position, normal) / denominator;
        if (t < 0)
            return false;

        hit = ray.Position + ray.Direction * t;
        return true;
    }
}
