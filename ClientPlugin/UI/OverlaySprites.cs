using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>
/// Marks drawn over the world for the grid overlays, in the look of the Build Info mod's: lines, dots and arrows
/// over soft dark shadows, so they read on any paint. The shapes are drawn once into a texture made in memory and
/// stretched to the size wanted.
/// </summary>
public static class OverlaySprites
{
    private const int Cell = 64;

    private enum Shape
    {
        LineShadow,
        Dot,
        DotShadow,
        Arrow,
        ArrowShadow,
    }

    private static readonly Color ShadowColor = Color.Black;

    private static IMyGeneratedTexture texture;
    private static bool failed;

    /// <summary>
    /// The soft shadow under a line from <paramref name="from"/> to <paramref name="to"/>, <paramref name="width"/>
    /// pixels across: a dark core a fifth of the width, fading out to the edges.
    /// </summary>
    public static void LineShadow(Ui ui, Vector2 from, Vector2 to, float width)
    {
        var delta = to - from;
        var length = delta.Length();
        if (length < 0.5f || !TryGetSource(Shape.LineShadow, out var source))
            return;

        // The band is the same all along, so the cell's middle columns are stretched and its edges, which the
        // neighbouring cells could bleed into, are left out
        source = new Rectangle(source.X + 4, source.Y, source.Width - 8, source.Height);
        ui.Sprite(texture.MaterialId, (from + to) / 2, new Vector2(length, width), source, ShadowColor, (float)Math.Atan2(delta.Y, delta.X));
    }

    /// <summary>A round dot <paramref name="diameter"/> pixels across.</summary>
    public static void Dot(Ui ui, Vector2 center, float diameter, Color color) => Draw(ui, Shape.Dot, center, diameter, 0f, color);

    /// <summary>The soft shadow under a dot: a dark disc a quarter of <paramref name="diameter"/> across, fading out.</summary>
    public static void DotShadow(Ui ui, Vector2 center, float diameter) => Draw(ui, Shape.DotShadow, center, diameter, 0f, ShadowColor);

    /// <summary>
    /// An arrow in a square <paramref name="size"/> pixels across, centred on the point between <paramref name="from"/>
    /// and <paramref name="to"/> and pointing to <paramref name="to"/>; squashed along its length as far as they are
    /// closer than <paramref name="size"/> (an arrow seen end on).
    /// </summary>
    public static void Arrow(Ui ui, Vector2 from, Vector2 to, float size, Color color) => DrawAlong(ui, Shape.Arrow, from, to, size, color);

    /// <summary>The soft shadow under an <see cref="Arrow"/>.</summary>
    public static void ArrowShadow(Ui ui, Vector2 from, Vector2 to, float size) => DrawAlong(ui, Shape.ArrowShadow, from, to, size, ShadowColor);

    /// <summary>Releases the texture. The next mark drawn makes it again.</summary>
    public static void Release()
    {
        texture?.Dispose();
        texture = null;
        failed = false;
    }

    private static void Draw(Ui ui, Shape shape, Vector2 center, float size, float rotation, Color color)
    {
        if (size >= 0.5f && TryGetSource(shape, out var source))
            ui.Sprite(texture.MaterialId, center, new Vector2(size), source, color, rotation);
    }

    private static void DrawAlong(Ui ui, Shape shape, Vector2 from, Vector2 to, float size, Color color)
    {
        var delta = to - from;
        var length = delta.Length();
        if (length < 0.5f || size < 0.5f || !TryGetSource(shape, out var source))
            return;

        ui.Sprite(texture.MaterialId, (from + to) / 2, new Vector2(length, size), source, color, (float)Math.Atan2(delta.Y, delta.X));
    }

    private static bool TryGetSource(Shape shape, out Rectangle source)
    {
        source = new Rectangle((int)shape * Cell, 0, Cell, Cell);
        if (texture != null && texture.IsValid)
            return true;

        var textures = MyAPIGateway.GeneratedTextures;
        if (failed || textures == null || !textures.IsSupported)
            return false;

        // Both sides a power of two, see Icons
        var count = Enum.GetValues(typeof(Shape)).Length;
        var width = 1;
        while (width < count * Cell)
            width *= 2;

        texture = textures.Create("DrydockOverlay", new Vector2I(width, Cell), MyGeneratedTextureFormat.Linear);
        if (texture == null)
        {
            failed = true;
            return false;
        }

        var pixels = texture.BeginUpdate();
        Array.Clear(pixels, 0, pixels.Length);
        for (var i = 0; i < count; i++)
            Rasterize((Shape)i, pixels, width, i * Cell);
        texture.EndUpdate(pixels);
        return true;
    }

    /// <summary>White pixels of the shape, as premultiplied alpha, into its cell at <paramref name="left"/>.</summary>
    private static void Rasterize(Shape shape, byte[] pixels, int stride, int left)
    {
        // The arrow fills the middle of its square, pointing to +X, as the Build Info mod's arrow texture does
        var arrow = new List<Vector2> { new Vector2(19, 8), new Vector2(46, 32), new Vector2(19, 56) };

        for (var y = 0; y < Cell; y++)
        {
            for (var x = 0; x < Cell; x++)
            {
                var point = new Vector2(x + 0.5f, y + 0.5f);
                var fromCenter = point - new Vector2(Cell / 2f);
                var alpha = shape switch
                {
                    Shape.LineShadow => LineShadowAlpha(Math.Abs(fromCenter.Y)),
                    Shape.Dot => Coverage(Cell / 2f - 1 - fromCenter.Length()),
                    Shape.DotShadow => DotShadowAlpha(fromCenter.Length()),
                    Shape.Arrow => Coverage(-SignedDistance(arrow, point)),
                    Shape.ArrowShadow => ArrowShadowAlpha(SignedDistance(arrow, point)),
                    _ => 0f,
                };

                var value = (byte)Math.Round(MathHelper.Clamp(alpha, 0f, 1f) * 255);
                var index = (y * stride + left + x) * 4;
                pixels[index] = pixels[index + 1] = pixels[index + 2] = pixels[index + 3] = value;
            }
        }
    }

    // Edges blend over a pixel
    private static float Coverage(float inside) => MathHelper.Clamp(inside + 0.5f, 0f, 1f);

    /// <summary>A solid core 12 of the 64 pixels wide, then from 38% down to nothing at the edges.</summary>
    private static float LineShadowAlpha(float distance) => Math.Max(Coverage(6 - distance), 0.38f * MathHelper.Clamp((28 - distance) / 20.5f, 0f, 1f));

    /// <summary>A solid disc 15 of the 64 pixels across, then from 58% down to nothing near the edge.</summary>
    private static float DotShadowAlpha(float distance)
    {
        var fade = MathHelper.Clamp((distance - 7.5f) / 20.5f, 0f, 1f);
        return Math.Max(Coverage(7.5f - distance), 0.58f * (float)Math.Pow(1 - fade * fade, 1.6));
    }

    /// <summary>The arrow, then from 40% down to nothing 7 pixels out.</summary>
    private static float ArrowShadowAlpha(float distance) => Math.Max(Coverage(-distance), 0.4f * MathHelper.Clamp(1 - distance / 7f, 0f, 1f));

    /// <summary>Distance from the edge of a convex polygon (clockwise on the screen), negative inside.</summary>
    private static float SignedDistance(List<Vector2> polygon, Vector2 point)
    {
        var outside = float.MinValue;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            var edge = Vector2.Normalize(b - a);
            var normal = new Vector2(edge.Y, -edge.X);
            outside = Math.Max(outside, Vector2.Dot(point - a, normal));
        }

        return outside;
    }
}
