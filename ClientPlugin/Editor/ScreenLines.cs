using System;
using System.Collections.Generic;
using ClientPlugin.UI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The lines the editor draws over the world in a frame (outlines, boxes, the edges of planes), on the screen like the
/// rest of its UI. They are collected while the overlays are worked out and drawn together before the panels: the
/// faint ones first, then the dark edges of the lines that have them, then the lines, so no line's colour is covered
/// by another line's edge.
/// </summary>
public sealed class ScreenLines
{
    // How opaque a faint line is. Sprites are not premultiplied, so a colour times a factor also darkens it
    private const float FaintAlpha = 0.4f;

    private static readonly Color HaloColor = new Color(0, 0, 0, 150);

    private readonly Ui ui;
    private readonly List<Line> faint = new List<Line>();
    private readonly List<Line> lines = new List<Line>();
    private float opacity = 1f;

    private readonly record struct Line(Vector2 From, Vector2 To, Color Color, float Width, Color? Halo);

    public ScreenLines(Ui ui)
    {
        this.ui = ui;
    }

    /// <summary>How wide a line is drawn at the UI's scale, in pixels.</summary>
    public static float WidthAt(float scale) => Math.Max(1f, 1.5f * scale);

    /// <summary>
    /// A line in the world where the camera sees it. With a <paramref name="halo"/> it has a pixel of dark edge on each
    /// side, so it reads on things of its own colour.
    /// </summary>
    public void Add(Vector3D from, Vector3D to, Color color, float widthScale = 1f, bool halo = false)
    {
        if (Screen3D.TryProjectSegment(from, to, out var a, out var b))
            lines.Add(new Line(a, b, Theme.Fade(color, opacity), WidthAt(ui.Scale) * widthScale, halo ? Theme.Fade(HaloColor, opacity) : null));
    }

    /// <summary>A line in the world where the camera doesn't see it, at the back of a box or behind blocks: faint.</summary>
    public void AddFaint(Vector3D from, Vector3D to, Color color, float widthScale = 1f)
    {
        if (Screen3D.TryProjectSegment(from, to, out var a, out var b))
            faint.Add(new Line(a, b, Theme.Fade(color, FaintAlpha * opacity), WidthAt(ui.Scale) * widthScale, null));
    }

    public void Add(List<(Vector3D From, Vector3D To)> segments, Color color, float widthScale = 1f, bool halo = false)
    {
        foreach (var (from, to) in segments)
            Add(from, to, color, widthScale, halo);
    }

    public void AddFaint(List<(Vector3D From, Vector3D To)> segments, Color color, float widthScale = 1f)
    {
        foreach (var (from, to) in segments)
            AddFaint(from, to, color, widthScale);
    }

    /// <summary>
    /// Makes the lines added until disposed see-through by <paramref name="opacity"/>, their dark edges too, for an
    /// outline that fades out. Use as <c>using (lines.Fade(opacity)) { ... }</c>. A fade inside another multiplies it.
    /// </summary>
    public FadeScope Fade(float opacity)
    {
        var scope = new FadeScope(this, this.opacity);
        this.opacity *= opacity;
        return scope;
    }

    public readonly struct FadeScope : IDisposable
    {
        private readonly ScreenLines lines;
        private readonly float previous;

        internal FadeScope(ScreenLines lines, float previous)
        {
            this.lines = lines;
            this.previous = previous;
        }

        public void Dispose()
        {
            lines.opacity = previous;
        }
    }

    /// <summary>Draws the lines added since the last time, and forgets them. The lines run on half their width past their ends, closing the corners.</summary>
    public void Draw()
    {
        foreach (var line in faint)
            ui.Line(line.From, line.To, line.Color, line.Width, joined: true);

        var edge = Math.Max(1f, (float)Math.Round(ui.Px(1)));
        foreach (var line in lines)
        {
            if (line.Halo.HasValue)
                ui.Line(line.From, line.To, line.Halo.Value, line.Width + 2 * edge, joined: true);
        }

        foreach (var line in lines)
            ui.Line(line.From, line.To, line.Color, line.Width, joined: true);

        Clear();
    }

    /// <summary>Forgets the lines added without drawing them.</summary>
    public void Clear()
    {
        faint.Clear();
        lines.Clear();
    }
}
