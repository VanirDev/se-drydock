using System;

namespace ClientPlugin.Editor;

/// <summary>Tells the second click of a double click on the same thing from a click of its own.</summary>
public sealed class DoubleClick
{
    private const int Milliseconds = 450;

    private object last;
    private int at;

    /// <summary>A click on <paramref name="target"/> (null: on nothing). True if it is the second of a double click.</summary>
    public bool Click(object target)
    {
        var now = Environment.TickCount;
        var second = target != null && target.Equals(last) && unchecked(now - at) < Milliseconds;
        last = second ? null : target;
        at = now;
        return second;
    }
}
