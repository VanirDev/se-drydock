using System;
using System.Collections.Generic;
using VRageMath;

namespace ClientPlugin.UI;

/// <summary>
/// Rows stacked top to bottom, each with its height and what it draws. The height of the whole is the sum, known
/// before drawing, so a panel or menu can be sized to fit, and drawing walks the same rows. Build it again when what
/// it shows or the screen's size changes.
/// </summary>
/// <remarks>
/// One row may stretch. Drawn in more or less room than <see cref="Height"/>, it takes up the difference, and the
/// rows after it stay at the bottom, over the rows before it if there is not room for all.
/// </remarks>
public sealed class RowList
{
    private readonly List<(float Height, Action<RectangleF> Draw)> rows = new List<(float, Action<RectangleF>)>();
    private int stretch = -1;

    public float Height { get; private set; }

    public void Clear()
    {
        rows.Clear();
        stretch = -1;
        Height = 0;
    }

    /// <summary>A row; one that draws nothing is a space.</summary>
    public RowList Add(float height, Action<RectangleF> draw = null)
    {
        rows.Add((height, draw));
        Height += height;
        return this;
    }

    /// <summary>The row that stretches; <paramref name="height"/> is what it wants.</summary>
    public RowList Stretch(float height, Action<RectangleF> draw = null)
    {
        if (stretch >= 0)
            throw new InvalidOperationException("Only one row stretches");

        stretch = rows.Count;
        return Add(height, draw);
    }

    public void Draw(RectangleF area)
    {
        var after = 0f;
        for (var i = stretch + 1; stretch >= 0 && i < rows.Count; i++)
            after += rows[i].Height;

        var y = area.Y;
        for (var i = 0; i < rows.Count; i++)
        {
            var height = i == stretch ? Math.Max(0, area.Bottom - after - y) : rows[i].Height;
            rows[i].Draw?.Invoke(new RectangleF(area.X, y, area.Width, height));
            y = i == stretch ? area.Bottom - after : y + height;
        }
    }
}
