using System;
using System.Collections.Generic;
using Sandbox.ModAPI;
using VRage.Game.ModAPI;
using VRageMath;

namespace ClientPlugin.UI;

public enum Icon
{
    Panel,
    PanelOpen,

    /// <summary><see cref="Panel"/> mirrored, for a panel at the right.</summary>
    PanelRight,
    PanelRightOpen,
    Build,
    Select,
    Move,
    Rotate,
    Paint,
    Undo,
    Redo,
    Symmetry,
    View,

    /// <summary>Layers: a square seen from above, two more under it.</summary>
    Overlays,
    Scene,
    Close,
    Eyedropper,
    Settings,

    /// <summary>A link that opens outside the game: an arrow out of the corner of a box.</summary>
    ExternalLink,

    /// <summary>A filled triangle filling the square, pointing right: drawn stretched and turned by <see cref="Icons.DrawArrowhead"/>.</summary>
    Arrowhead,
}

/// <summary>
/// Line icons designed on a 24 unit square. They are drawn once, with smooth edges, into a texture made in memory
/// for each size they are shown at, and drawn from it one texel to a pixel in the colour they are given. Each icon
/// also has a halo, the same shape grown by a pixel or two, for a dark edge under it.
/// </summary>
public static class Icons
{
    // The stroke of the lines, in units: 1.6 pixels at 1080p on a 20 pixel icon
    private const float Stroke = 1.9f;

    // The icons; their halos follow in the same order
    private static readonly int SlotCount = Enum.GetValues(typeof(Icon)).Length;

    private static readonly Color CursorEdge = new Color(0, 0, 0, 200);

    private static readonly Dictionary<int, Atlas> Atlases = new Dictionary<int, Atlas>();
    private static readonly HashSet<int> FailedSizes = new HashSet<int>();

    /// <summary>The icon centred in the rectangle, as wide as the rectangle rounded to whole pixels.</summary>
    public static void Draw(Ui ui, Icon icon, RectangleF rect, Color color)
    {
        var size = Math.Max(4, (int)Math.Round(rect.Width));
        var cell = Cell(size);
        DrawSlot(ui, size, (int)icon, new Vector2(rect.Center.X - cell / 2f, rect.Center.Y - cell / 2f), color);
    }

    /// <summary>
    /// A cursor in place of the mouse pointer: the icon in white over its dark halo, so it reads on anything, with
    /// the point it acts on at <paramref name="hotspot"/>.
    /// </summary>
    public static void DrawCursor(Ui ui, Icon icon, Vector2 hotspot)
    {
        var size = (int)Math.Round(ui.Px(22));
        var unit = size / 24f;
        var topLeft = hotspot - new Vector2(Padding(size)) - Hotspot(icon) * unit;
        DrawSlot(ui, size, SlotCount + (int)icon, topLeft, CursorEdge);
        DrawSlot(ui, size, (int)icon, topLeft, Color.White);
    }

    /// <summary>
    /// A marker in the world: the icon in <paramref name="color"/> over its dark halo, so it reads on anything, centred
    /// on <paramref name="center"/>.
    /// </summary>
    public static void DrawMarker(Ui ui, Icon icon, Vector2 center, float size, Color color)
    {
        var pixels = Math.Max(4, (int)Math.Round(size));
        var topLeft = center - new Vector2(Cell(pixels) / 2f);
        DrawSlot(ui, pixels, SlotCount + (int)icon, topLeft, CursorEdge);
        DrawSlot(ui, pixels, (int)icon, topLeft, color);
    }

    /// <summary>
    /// A filled triangle pointing from <paramref name="baseCenter"/> to <paramref name="tip"/>, with smooth edges: the
    /// <see cref="Icon.Arrowhead"/> texture stretched to the length and turned along it. False when there is no texture
    /// to draw it from.
    /// </summary>
    public static bool DrawArrowhead(Ui ui, Vector2 baseCenter, Vector2 tip, float halfWidth, Color color)
    {
        var size = Math.Max(4, (int)Math.Round(2 * halfWidth));
        if (!TryGetAtlas(size, out var atlas))
            return false;

        // The triangle fills the icon's square; the cell's clear padding around it keeps the sprite's own hard
        // edges off the triangle's, and is stretched with it
        var axis = tip - baseCenter;
        var cell = Cell(size);
        var slot = (int)Icon.Arrowhead;
        var source = new Rectangle(slot % atlas.Columns * cell, slot / atlas.Columns * cell, cell, cell);
        var stretch = new Vector2(axis.Length() / size, 2 * halfWidth / size);
        ui.Sprite(atlas.Texture.MaterialId, baseCenter + axis / 2, cell * stretch, source, color, (float)Math.Atan2(axis.Y, axis.X));
        return true;
    }

    /// <summary>Releases the textures. The next icon drawn makes its texture again.</summary>
    public static void Release()
    {
        foreach (var atlas in Atlases.Values)
            atlas.Texture.Dispose();
        Atlases.Clear();
        FailedSizes.Clear();
    }

    /// <summary>Where a cursor icon acts, in units.</summary>
    private static Vector2 Hotspot(Icon icon) => icon == Icon.Eyedropper ? P(2.5f, 21.5f) : P(12, 12);

    // How far the halo reaches past the icon, and the clear pixels around each icon in the texture, which leave room
    // for it and keep the edges of one icon from bleeding into the next
    private static float HaloWidth(int size) => Math.Max(1f, size / 18f);

    private static int Padding(int size) => (int)Math.Ceiling(HaloWidth(size)) + 1;

    private static int Cell(int size) => size + 2 * Padding(size);

    private static void DrawSlot(Ui ui, int size, int slot, Vector2 topLeft, Color color)
    {
        if (!TryGetAtlas(size, out var atlas))
            return;

        var cell = Cell(size);
        ui.Image(atlas.Texture.MaterialId, topLeft, new Rectangle(slot % atlas.Columns * cell, slot / atlas.Columns * cell, cell, cell), color);
    }

    private static bool TryGetAtlas(int size, out Atlas atlas)
    {
        if (Atlases.TryGetValue(size, out atlas) && atlas.Texture.IsValid)
            return true;

        var textures = MyAPIGateway.GeneratedTextures;
        if (FailedSizes.Contains(size) || textures == null || !textures.IsSupported)
            return false;

        atlas?.Texture.Dispose();
        Atlases.Remove(size);

        // The game asks for one mip level too many when the larger side of a generated texture is not a power of two,
        // and crashes when it uploads it, so both sides are rounded up to one
        var limit = FloorPowerOfTwo(textures.MaxTextureSide);
        var cell = Cell(size);
        var padding = Padding(size);
        var count = 2 * SlotCount;
        var columns = Math.Min(count, limit / cell);
        var rows = columns > 0 ? (count + columns - 1) / columns : 0;
        var textureSize = new Vector2I(CeilingPowerOfTwo(columns * cell), CeilingPowerOfTwo(rows * cell));
        var texture = columns > 0 && textureSize.Y <= limit
            ? textures.Create("DrydockIcons", textureSize, MyGeneratedTextureFormat.Linear)
            : null;
        if (texture == null)
        {
            FailedSizes.Add(size);
            return false;
        }

        var pixels = texture.BeginUpdate();
        Array.Clear(pixels, 0, pixels.Length);
        for (var slot = 0; slot < count; slot++)
        {
            var shapes = Shapes((Icon)(slot % SlotCount));
            var grow = slot < SlotCount ? 0 : HaloWidth(size);
            Rasterize(shapes, pixels, texture.Size.X, slot % columns * cell + padding, slot / columns * cell + padding, size, grow, padding);
        }

        texture.EndUpdate(pixels);
        atlas = new Atlas(texture, columns);
        Atlases[size] = atlas;
        return true;
    }

    private static int CeilingPowerOfTwo(int value)
    {
        var power = 1;
        while (power < value)
            power *= 2;
        return power;
    }

    private static int FloorPowerOfTwo(int value)
    {
        var power = 1;
        while (power * 2 <= value)
            power *= 2;
        return power;
    }

    /// <summary>
    /// White pixels of the icon, as premultiplied alpha, into the square of <paramref name="size"/> pixels at
    /// (<paramref name="left"/>, <paramref name="top"/>) and the <paramref name="margin"/> around it, with its shapes
    /// grown by <paramref name="grow"/> pixels. Each pixel is covered by as much as the nearest shape edge allows, so
    /// edges blend over about one pixel.
    /// </summary>
    private static void Rasterize(List<Shape> shapes, byte[] pixels, int stride, int left, int top, int size, float grow, int margin)
    {
        var unit = size / 24f;
        for (var y = -margin; y < size + margin; y++)
        {
            for (var x = -margin; x < size + margin; x++)
            {
                var point = new Vector2((x + 0.5f) / unit, (y + 0.5f) / unit);
                var alpha = 0f;
                foreach (var shape in shapes)
                {
                    var coverage = MathHelper.Clamp(0.5f + grow - shape.Distance(point) * unit, 0f, 1f) * shape.Opacity;
                    alpha = Math.Max(alpha, coverage);
                }

                var value = (byte)Math.Round(alpha * 255);
                var index = ((top + y) * stride + left + x) * 4;
                pixels[index] = pixels[index + 1] = pixels[index + 2] = pixels[index + 3] = value;
            }
        }
    }

    private static List<Shape> Shapes(Icon icon)
    {
        var shapes = new List<Shape>();

        switch (icon)
        {
            case Icon.Panel:
            case Icon.PanelOpen:
                shapes.AddRange(Polyline(true, P(3, 5), P(21, 5), P(21, 19), P(3, 19)));
                shapes.Add(new Segment(P(9, 5), P(9, 19), Stroke, round: false));
                if (icon == Icon.PanelOpen)
                    // Coverage blends in linear light, where this little reads as a faint fill
                    shapes.Add(new Polygon(0.06f, P(3, 5), P(9, 5), P(9, 19), P(3, 19)));
                break;

            case Icon.PanelRight:
            case Icon.PanelRightOpen:
                shapes.AddRange(Polyline(true, P(3, 5), P(21, 5), P(21, 19), P(3, 19)));
                shapes.Add(new Segment(P(15, 5), P(15, 19), Stroke, round: false));
                if (icon == Icon.PanelRightOpen)
                    shapes.Add(new Polygon(0.06f, P(15, 5), P(21, 5), P(21, 19), P(15, 19)));
                break;

            case Icon.Build:
                shapes.AddRange(Polyline(true, P(12, 3), P(20, 7.5f), P(20, 16.5f), P(12, 21), P(4, 16.5f), P(4, 7.5f)));
                shapes.Add(new Segment(P(12, 12), P(4, 7.5f), Stroke));
                shapes.Add(new Segment(P(12, 12), P(20, 7.5f), Stroke));
                shapes.Add(new Segment(P(12, 12), P(12, 21), Stroke));
                break;

            case Icon.Select:
                shapes.Add(Arrowhead(P(13.5f, 16), P(6.5f, 3), 5.2f));
                shapes.Add(new Segment(P(12.5f, 15), P(16, 21), 2.2f, round: false));
                break;

            case Icon.Move:
                shapes.Add(new Segment(P(12, 5), P(12, 19), Stroke, round: false));
                shapes.Add(new Segment(P(5, 12), P(19, 12), Stroke, round: false));
                shapes.Add(Arrowhead(P(12, 6.5f), P(12, 2.5f), 3.2f));
                shapes.Add(Arrowhead(P(12, 17.5f), P(12, 21.5f), 3.2f));
                shapes.Add(Arrowhead(P(6.5f, 12), P(2.5f, 12), 3.2f));
                shapes.Add(Arrowhead(P(17.5f, 12), P(21.5f, 12), 3.2f));
                break;

            case Icon.Rotate:
                AddArcArrow(shapes, P(12, 12.5f), 7, MathHelper.ToRadians(125), MathHelper.ToRadians(400));
                break;

            case Icon.Paint:
                shapes.AddRange(Polyline(true, P(4, 4), P(17, 4), P(17, 9.5f), P(4, 9.5f)));
                shapes.AddRange(Polyline(false, P(17, 6.75f), P(20, 6.75f), P(20, 12.5f), P(12, 12.5f), P(12, 14.5f)));
                shapes.Add(new Polygon(1f, P(10.6f, 14.5f), P(13.4f, 14.5f), P(13.4f, 21), P(10.6f, 21)));
                break;

            case Icon.Undo:
                AddArcArrow(shapes, P(12.5f, 13.5f), 6.5f, MathHelper.ToRadians(30), MathHelper.ToRadians(-180));
                break;

            case Icon.Redo:
                AddArcArrow(shapes, P(11.5f, 13.5f), 6.5f, MathHelper.ToRadians(150), MathHelper.ToRadians(360));
                break;

            case Icon.Symmetry:
                for (var y = 4f; y < 21f; y += 4.5f)
                    shapes.Add(new Segment(P(12, y), P(12, y + 2.5f), Stroke, round: false));
                // About two units clear of the dashed mirror line on each side
                shapes.Add(Arrowhead(P(9, 12), P(2.5f, 12), 5.8f));
                shapes.AddRange(Polyline(true, P(15.9f, 6.6f), P(21.4f, 12), P(15.9f, 17.4f)));
                break;

            case Icon.View:
            {
                const float arm = 4.5f;
                shapes.AddRange(Polyline(false, P(4, 5 + arm), P(4, 5), P(4 + arm, 5)));
                shapes.AddRange(Polyline(false, P(20 - arm, 5), P(20, 5), P(20, 5 + arm)));
                shapes.AddRange(Polyline(false, P(20, 19 - arm), P(20, 19), P(20 - arm, 19)));
                shapes.AddRange(Polyline(false, P(4 + arm, 19), P(4, 19), P(4, 19 - arm)));
                shapes.Add(new Polygon(1f, P(10.5f, 10.5f), P(13.5f, 10.5f), P(13.5f, 13.5f), P(10.5f, 13.5f)));
                break;
            }

            case Icon.Overlays:
                shapes.AddRange(Polyline(true, P(12, 3.5f), P(20.5f, 8), P(12, 12.5f), P(3.5f, 8)));
                shapes.AddRange(Polyline(false, P(3.5f, 12.5f), P(12, 17), P(20.5f, 12.5f)));
                shapes.AddRange(Polyline(false, P(3.5f, 16.5f), P(12, 21), P(20.5f, 16.5f)));
                break;

            case Icon.Scene:
            {
                var center = P(12, 12);
                shapes.Add(new Arc(center, 3.8f, 0, MathHelper.TwoPi, Stroke));
                for (var i = 0; i < 8; i++)
                {
                    var angle = i * MathHelper.PiOver4;
                    var direction = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
                    shapes.Add(new Segment(center + direction * 6.6f, center + direction * 9.2f, Stroke, round: false));
                }

                break;
            }

            case Icon.Settings:
            {
                // A cog: a ring with six square teeth
                var center = P(12, 12);
                shapes.Add(new Arc(center, 6.2f, 0, MathHelper.TwoPi, Stroke));
                for (var i = 0; i < 6; i++)
                {
                    var angle = i * MathHelper.Pi / 3 + MathHelper.Pi / 6;
                    var direction = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
                    shapes.Add(new Segment(center + direction * 6.2f, center + direction * 9.4f, 3.4f, round: false));
                }

                break;
            }

            case Icon.Close:
                shapes.Add(new Segment(P(6.5f, 6.5f), P(17.5f, 17.5f), Stroke, round: false));
                shapes.Add(new Segment(P(6.5f, 17.5f), P(17.5f, 6.5f), Stroke, round: false));
                break;

            case Icon.ExternalLink:
                shapes.AddRange(Polyline(false, P(10, 5), P(5, 5), P(5, 19), P(19, 19), P(19, 14)));
                shapes.Add(new Segment(P(11.5f, 12.5f), P(19, 5), Stroke));
                shapes.AddRange(Polyline(false, P(13, 5), P(19, 5), P(19, 11)));
                break;

            case Icon.Arrowhead:
                shapes.Add(new Polygon(1f, P(0, 0), P(24, 12), P(0, 24)));
                break;

            case Icon.Eyedropper:
                // A solid pipette from its tip at the bottom left up to the bulb at the top right
                shapes.Add(new Segment(P(2.5f, 21.5f), P(5.5f, 18.5f), 1.7f));
                shapes.Add(new Segment(P(5, 19), P(13.5f, 10.5f), 3.4f));
                shapes.Add(new Segment(P(11.2f, 8.2f), P(15.8f, 12.8f), 2.4f));
                shapes.Add(new Segment(P(15.5f, 8.5f), P(18.5f, 5.5f), 5.2f));
                break;
        }

        return shapes;
    }

    private static Vector2 P(float x, float y) => new Vector2(x, y);

    /// <summary>Lines from point to point, round where they meet.</summary>
    private static IEnumerable<Shape> Polyline(bool closed, params Vector2[] points)
    {
        for (var i = 1; i < points.Length; i++)
            yield return new Segment(points[i - 1], points[i], Stroke);
        if (closed && points.Length > 2)
            yield return new Segment(points[points.Length - 1], points[0], Stroke);
    }

    /// <summary>A filled triangle pointing from <paramref name="baseCenter"/> to <paramref name="tip"/>.</summary>
    private static Shape Arrowhead(Vector2 baseCenter, Vector2 tip, float halfWidth)
    {
        var axis = Vector2.Normalize(tip - baseCenter);
        var side = new Vector2(-axis.Y, axis.X) * halfWidth;
        return new Polygon(1f, baseCenter - side, tip, baseCenter + side);
    }

    /// <summary>An arc (0 points right, angles grow clockwise) with an arrowhead at its end, pointing the way it runs.</summary>
    private static void AddArcArrow(List<Shape> shapes, Vector2 center, float radius, float from, float to)
    {
        shapes.Add(new Arc(center, radius, from, to, Stroke));
        var sign = Math.Sign(to - from);
        var direction = new Vector2(-(float)Math.Sin(to) * sign, (float)Math.Cos(to) * sign);
        var tip = center + radius * new Vector2((float)Math.Cos(to), (float)Math.Sin(to));
        shapes.Add(Arrowhead(tip - direction, tip + direction * 4, 3.4f));
    }

    /// <summary>The icons and halos of one size, in rows of <see cref="Columns"/> cells from the top left.</summary>
    private sealed class Atlas
    {
        public readonly IMyGeneratedTexture Texture;
        public readonly int Columns;

        public Atlas(IMyGeneratedTexture texture, int columns)
        {
            Texture = texture;
            Columns = columns;
        }
    }

    /// <summary>A shape of an icon, by its signed distance in units: negative inside.</summary>
    private abstract class Shape
    {
        public float Opacity { get; protected set; } = 1f;

        public abstract float Distance(Vector2 point);
    }

    /// <summary>A straight stroke, with round ends or ends cut square at its points.</summary>
    private sealed class Segment : Shape
    {
        private readonly Vector2 from;
        private readonly Vector2 to;
        private readonly float halfWidth;
        private readonly bool round;

        public Segment(Vector2 from, Vector2 to, float width, bool round = true)
        {
            this.from = from;
            this.to = to;
            halfWidth = width / 2;
            this.round = round;
        }

        public override float Distance(Vector2 point)
        {
            var along = to - from;
            var length = along.Length();
            if (length < 1e-4f)
                return Vector2.Distance(point, from) - halfWidth;

            var direction = along / length;
            var relative = point - from;
            var t = Vector2.Dot(relative, direction);
            if (round)
                return Vector2.Distance(point, from + direction * MathHelper.Clamp(t, 0, length)) - halfWidth;

            // A box along the segment
            var outsideAlong = Math.Abs(t - length / 2) - length / 2;
            var outsideAcross = Math.Abs(direction.X * relative.Y - direction.Y * relative.X) - halfWidth;
            var outside = new Vector2(Math.Max(outsideAlong, 0), Math.Max(outsideAcross, 0)).Length();
            return outside + Math.Min(Math.Max(outsideAlong, outsideAcross), 0);
        }
    }

    /// <summary>A circular stroke from one angle to another (0 points right, angles grow clockwise), with round ends.</summary>
    private sealed class Arc : Shape
    {
        private readonly Vector2 center;
        private readonly float radius;
        private readonly float from;
        private readonly float span;
        private readonly float halfWidth;
        private readonly Vector2 start;
        private readonly Vector2 end;

        public Arc(Vector2 center, float radius, float from, float to, float width)
        {
            this.center = center;
            this.radius = radius;
            this.from = from;
            span = to - from;
            halfWidth = width / 2;
            start = center + radius * new Vector2((float)Math.Cos(from), (float)Math.Sin(from));
            end = center + radius * new Vector2((float)Math.Cos(to), (float)Math.Sin(to));
        }

        public override float Distance(Vector2 point)
        {
            var relative = point - center;
            var onArc = Math.Abs(span) >= MathHelper.TwoPi;
            if (!onArc)
            {
                // How far round from the start the point lies, the way the arc runs
                var turned = ((float)Math.Atan2(relative.Y, relative.X) - from) * Math.Sign(span) % MathHelper.TwoPi;
                if (turned < 0)
                    turned += MathHelper.TwoPi;
                onArc = turned <= Math.Abs(span);
            }

            if (onArc)
                return Math.Abs(relative.Length() - radius) - halfWidth;

            return Math.Min(Vector2.Distance(point, start), Vector2.Distance(point, end)) - halfWidth;
        }
    }

    /// <summary>A filled polygon.</summary>
    private sealed class Polygon : Shape
    {
        private readonly Vector2[] points;

        public Polygon(float opacity, params Vector2[] points)
        {
            Opacity = opacity;
            this.points = points;
        }

        public override float Distance(Vector2 point)
        {
            var nearest = float.MaxValue;
            var inside = false;
            for (int i = 0, j = points.Length - 1; i < points.Length; j = i++)
            {
                var a = points[j];
                var b = points[i];
                var edge = b - a;
                var t = MathHelper.Clamp(Vector2.Dot(point - a, edge) / edge.LengthSquared(), 0, 1);
                nearest = Math.Min(nearest, Vector2.Distance(point, a + edge * t));

                if (a.Y > point.Y != b.Y > point.Y && point.X < a.X + (point.Y - a.Y) / (b.Y - a.Y) * edge.X)
                    inside = !inside;
            }

            return inside ? -nearest : nearest;
        }
    }
}
