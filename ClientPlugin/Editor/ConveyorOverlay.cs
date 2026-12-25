using System;
using System.Collections.Generic;
using ClientPlugin.UI;
using Sandbox;
using Sandbox.Game.Entities;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>What the Overlays menu draws over the grid being edited.</summary>
public enum GridOverlay
{
    None,

    /// <summary>The conveyor networks (<see cref="ConveyorOverlay"/>).</summary>
    Conveyors,
}

/// <summary>
/// The Conveyors overlay: the conveyor networks of the focused grid and the grids attached to it
/// (<see cref="ConveyorNetworks"/>), drawn over everything as the Build Info mod's conveyor view (<c>/bi cn</c>) draws
/// them, and their legend (<see cref="ConveyorLegend"/>).
/// </summary>
public sealed class ConveyorOverlay
{
    // The Build Info mod's sizes, in metres. Marks of a large port are based on 0.4, of a small port on 0.15:
    // lines are 0.32 of that wide over a shadow twice as wide, dots 1.125 across over a shadow 3.75 across, and arrows
    // fill a square 3 across
    private const float LargePort = 0.4f;
    private const float SmallPort = 0.15f;
    private const float LineWidth = 0.32f;
    private const float LineShadowWidth = 2f;
    private const float DotSize = 1.125f;
    private const float DotShadowSize = 3.75f;
    private const float ArrowSize = 3f;

    /// <summary>Inventory boxes are see-through; this is how much of their colour shows.</summary>
    public const float BoxOpacity = 0.45f;

    // The networks are found again when a grid has a block added, removed or built further, and this often for what
    // that misses (a sorter turned off, a connector locked)
    private const int RefreshMilliseconds = 1000;

    private readonly Ui ui;
    private readonly EditFocus focus;
    private readonly ConveyorLegend legend;
    private readonly ConveyorNetworks.PortCache ports = new ConveyorNetworks.PortCache();
    private readonly List<MyCubeGrid> grids = new List<MyCubeGrid>();
    private ConveyorNetworks networks;
    private long foundFor;
    private int foundAt;

    // The marks of a frame on the screen, drawn far to near
    private readonly List<LineMark> lineMarks = new List<LineMark>();
    private readonly List<ArrowMark> arrowMarks = new List<ArrowMark>();
    private readonly List<DotMark> dotMarks = new List<DotMark>();
    private readonly List<BoxMark> boxMarks = new List<BoxMark>();
    private readonly List<Vector2> corners = new List<Vector2>(8);
    private readonly List<Vector2> hull = new List<Vector2>(9);

    private readonly record struct LineMark(Vector2 From, Vector2 To, float Width, float ShadowWidth, Color Color, double Depth);

    private readonly record struct ArrowMark(Vector2 From, Vector2 To, float Size, Color Color, double Depth);

    private readonly record struct DotMark(Vector2 Center, float Size, float ShadowSize, Color Color, double Depth);

    private readonly record struct BoxMark(Vector3D Center, Vector3D X, Vector3D Y, Vector3D Z, Color Color, double Depth);

    public ConveyorOverlay(Ui ui, EditFocus focus)
    {
        this.ui = ui;
        this.focus = focus;
        legend = new ConveyorLegend(ui, focus);
    }

    public static bool IsOn => Config.Current.GridOverlay == GridOverlay.Conveyors;

    /// <summary>The networks over the world, under the editor's outlines and panels. Call before the outlines are drawn.</summary>
    public void DrawWorld()
    {
        if (!IsOn)
        {
            networks = null;
            return;
        }

        Refresh();
        if (networks == null)
            return;

        Collect();
        DrawMarks();
    }

    /// <summary>The legend at the top left of the view (<see cref="ConveyorLegend"/>), while the overlay is on.</summary>
    public void DrawLegend(RectangleF free)
    {
        if (IsOn)
            legend.Draw(free, networks);
    }

    /// <summary>Drops the networks found, so the next frame finds them again.</summary>
    public void Clear()
    {
        networks = null;
        grids.Clear();
    }

    #region Finding

    private void Refresh()
    {
        var grid = focus.Grid;
        if (grid == null || grid.MarkedForClose)
        {
            Clear();
            return;
        }

        grids.Clear();
        MyCubeGridGroups.Static?.Physical.GetGroupNodes(grid, grids);
        grids.RemoveAll(found => found.MarkedForClose);

        var key = GridRevisions.Fingerprint(grids, GridRevisions.ModelsOf);
        var now = Environment.TickCount;
        if (networks != null && key == foundFor && unchecked(now - foundAt) < RefreshMilliseconds)
            return;

        networks = ConveyorNetworks.Find(grids, ports);
        foundFor = key;
        foundAt = now;
    }

    #endregion

    #region Drawing the networks

    /// <summary>Projects the marks of the grids in view to the screen.</summary>
    private void Collect()
    {
        lineMarks.Clear();
        arrowMarks.Clear();
        dotMarks.Clear();
        boxMarks.Clear();

        var pulse = Pulse();
        foreach (var marks in networks.Grids)
        {
            var grid = marks.Grid;
            if (grid.MarkedForClose)
                continue;

            var world = Overlay.WorldOf(grid);
            foreach (var line in marks.Lines)
                AddLine(Vector3D.Transform(line.From, world), Vector3D.Transform(line.To, world), line.Color, line.Marks, pulse);

            foreach (var arrow in marks.Arrows)
            {
                var at = Vector3D.Transform(arrow.At, world);
                var half = PortSize(arrow.Marks, pulse) * ArrowSize / 2;
                var direction = Vector3D.TransformNormal(Base6Directions.GetVector(arrow.Direction), world);
                if (Screen3D.TryProjectSegment(at - direction * half, at + direction * half, out var from, out var to) && OnScreen(from, to, 0))
                    arrowMarks.Add(new ArrowMark(from, to, (float)(2 * half / Screen3D.WorldPerPixel(at)), arrow.Color, Screen3D.Depth(at)));
            }

            foreach (var dot in marks.Dots)
            {
                var at = Vector3D.Transform(dot.At, world);
                if (Screen3D.Depth(at) <= 0 || !Screen3D.TryProject(at, out var center))
                    continue;

                var size = PortSize(dot.Marks, pulse) / Screen3D.WorldPerPixel(at);
                if (OnScreen(center, center, (float)(size * DotShadowSize)))
                    dotMarks.Add(new DotMark(center, (float)(size * DotSize), (float)(size * DotShadowSize), dot.Color, Screen3D.Depth(at)));
            }

            var boxHalf = (grid.GridSizeEnum == MyCubeSize.Large ? ConveyorNetworks.BoxSizeLarge : ConveyorNetworks.BoxSizeSmall) / 2;
            foreach (var box in marks.Boxes)
            {
                var at = Vector3D.Transform(box.At, world);
                boxMarks.Add(new BoxMark(at, Vector3D.Normalize(world.Right) * boxHalf, Vector3D.Normalize(world.Up) * boxHalf,
                    Vector3D.Normalize(world.Backward) * boxHalf, box.Color, Screen3D.Depth(at)));
            }
        }

        foreach (var link in networks.Links)
        {
            if (link.From.MarkedForClose || link.To.MarkedForClose)
                continue;

            AddLine(CenterOf(link.From), CenterOf(link.To), link.Color, link.Marks, pulse);
        }

        lineMarks.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        arrowMarks.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        dotMarks.Sort((a, b) => b.Depth.CompareTo(a.Depth));
        boxMarks.Sort((a, b) => b.Depth.CompareTo(a.Depth));
    }

    private void AddLine(Vector3D from, Vector3D to, Color color, ConveyorMarks marks, float pulse)
    {
        if (!Screen3D.TryProjectSegment(from, to, out var a, out var b))
            return;

        var middle = (from + to) / 2;
        var size = PortSize(marks, pulse) / Screen3D.WorldPerPixel(middle);
        var shadow = (float)(size * LineShadowWidth);
        if (OnScreen(a, b, shadow / 2))
            lineMarks.Add(new LineMark(a, b, (float)(size * LineWidth), shadow, color, Screen3D.Depth(middle)));
    }

    /// <summary>Where the overlay's lines to and from a block meet: the middle of the block's main cell.</summary>
    private static Vector3D CenterOf(MyCubeBlock block) =>
        Vector3D.Transform((Vector3D)block.Position * block.CubeGrid.GridSize, Overlay.WorldOf(block.CubeGrid));

    private static float PortSize(ConveyorMarks marks, float pulse) =>
        ((marks & ConveyorMarks.Small) != 0 ? SmallPort : LargePort) * ((marks & ConveyorMarks.Pulse) != 0 ? pulse : 1f);

    /// <summary>The thickness of what is not working or not connected swells and shrinks by half, a bit faster than once a second.</summary>
    private static float Pulse()
    {
        var seconds = MySandboxGame.TotalGamePlayTimeInMilliseconds / 1000.0;
        return 1f + 0.5f * (float)Math.Sin(2 * Math.PI * 1.2 * seconds);
    }

    private bool OnScreen(Vector2 a, Vector2 b, float margin)
    {
        var screen = ui.Screen;
        return Math.Max(a.X, b.X) >= screen.X - margin && Math.Min(a.X, b.X) <= screen.Right + margin
            && Math.Max(a.Y, b.Y) >= screen.Y - margin && Math.Min(a.Y, b.Y) <= screen.Bottom + margin;
    }

    /// <summary>The shadows, then the lines and arrows, then the boxes, then the dots, as the Build Info mod draws them.</summary>
    private void DrawMarks()
    {
        foreach (var line in lineMarks)
            OverlaySprites.LineShadow(ui, line.From, line.To, line.ShadowWidth);
        foreach (var dot in dotMarks)
            OverlaySprites.DotShadow(ui, dot.Center, dot.ShadowSize);
        foreach (var arrow in arrowMarks)
            OverlaySprites.ArrowShadow(ui, arrow.From, arrow.To, arrow.Size);

        foreach (var line in lineMarks)
            ui.Line(line.From, line.To, line.Color, line.Width);
        foreach (var arrow in arrowMarks)
            OverlaySprites.Arrow(ui, arrow.From, arrow.To, arrow.Size, arrow.Color);

        foreach (var box in boxMarks)
            DrawBox(box);

        foreach (var dot in dotMarks)
            OverlaySprites.Dot(ui, dot.Center, dot.Size, dot.Color);
    }

    /// <summary>A see-through box: the outline it has on the screen, filled.</summary>
    private void DrawBox(BoxMark box)
    {
        corners.Clear();
        for (var i = 0; i < 8; i++)
        {
            var corner = box.Center + ((i & 1) == 0 ? -box.X : box.X) + ((i & 2) == 0 ? -box.Y : box.Y) + ((i & 4) == 0 ? -box.Z : box.Z);
            if (Screen3D.Depth(corner) <= 0 || !Screen3D.TryProject(corner, out var pixel))
                return;

            corners.Add(pixel);
        }

        ConvexPolygon.Hull(corners, hull);
        ConvexPolygon.Fill(ui, hull, Theme.Fade(box.Color, BoxOpacity));
    }

    #endregion
}
