using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClientPlugin.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game.ModAPI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>A grid's rotational symmetry.</summary>
/// <param name="Enabled">The turned copies are made.</param>
/// <param name="Axis">The axis turned around: 0 X, 1 Y, 2 Z.</param>
/// <param name="Order">2 or 4 copies in all (half or quarter turns).</param>
/// <param name="Center">Twice the cell position the axis goes through (only the two other axes matter); null until set.</param>
public readonly record struct RotationSettings(bool Enabled, int Axis, int Order, Vector3I? Center)
{
    public static readonly RotationSettings Default = new RotationSettings(false, 1, 4, null);

    /// <summary>
    /// Quarter turns map cells onto cells only if the axis goes through cell centres or cell corners on both other
    /// axes alike; otherwise the centre is moved by half a cell.
    /// </summary>
    public RotationSettings Fitted()
    {
        if (Order != 4 || !Center.HasValue)
            return this;

        var (a, b) = Axis == 0 ? (1, 2) : Axis == 1 ? (0, 2) : (0, 1);
        var center = Center.Value;
        if (((center[a] ^ center[b]) & 1) == 0)
            return this;

        center[b] += 1;
        return this with { Center = center };
    }

    public override string ToString() => $"{Enabled} {Axis} {Order} {Center}";
}

/// <summary>
/// Rotational symmetry of a grid: copies turned around an axis through the grid, two (half turns) or four (quarter
/// turns) in all. Its turns are symmetric copies like the mirror planes' (<see cref="Symmetry.Of"/>), so selections,
/// moves, copies, pastes and painting take them along, and so do blocks the block builder places or removes
/// (<see cref="BuilderEdits"/>). The setting is kept in the grid's mod storage.
/// </summary>
public static class RotationalSymmetry
{
    public static readonly Guid Key = new Guid("8c1d7f4e-2a6b-4e93-b0c5-71f3d9a2e604");

    private static readonly GridStorageEntry<StrongBox> Entry = new GridStorageEntry<StrongBox>(Key, text => new StrongBox(Parse(text)), box => Serialize(box.Settings));

    // The entry cache holds classes
    private sealed class StrongBox
    {
        public readonly RotationSettings Settings;

        public StrongBox(RotationSettings settings) => Settings = settings;
    }

    public static RotationSettings Of(MyCubeGrid grid) => Entry.Get(grid).Settings;

    /// <summary>Changes the grid's symmetry, as an undo step.</summary>
    public static void Change(MyCubeGrid grid, string name, RotationSettings after)
    {
        var before = Of(grid);
        after = after.Fitted();
        if (after == before)
            return;

        Set(grid, after);
        UndoHistory.RecordChange(grid, name, found => Change(found, after, before), found => Change(found, before, after));
    }

    /// <summary>Undoes or redoes a change, false if another player changed it since.</summary>
    private static bool Change(MyCubeGrid grid, RotationSettings from, RotationSettings to)
    {
        if (SharedWorld.IsShared && Of(grid) != from)
            return false;

        Set(grid, to);
        return true;
    }

    private static void Set(MyCubeGrid grid, RotationSettings settings)
    {
        Entry.Set(grid, new StrongBox(settings));
        GridSync.SettingsChanged(grid);
    }

    /// <summary>The setting as text, null for the default.</summary>
    internal static string Snapshot(MyCubeGrid grid) => Serialize(Of(grid));

    /// <summary>Sets what a <see cref="Snapshot"/> has.</summary>
    internal static void Restore(MyCubeGrid grid, string text) => Set(grid, Parse(text));

    /// <summary>The turns that make the copies (without the identity), for <see cref="Symmetry.Of"/>.</summary>
    public static IEnumerable<MatrixI> Turns(MyCubeGrid grid)
    {
        var settings = Of(grid);
        if (!settings.Enabled || !settings.Center.HasValue)
            yield break;

        var step = settings.Order == 2 ? 2 : 1;
        for (var turns = step; turns < 4; turns += step)
            yield return CellTransform.Rotation(settings.Axis, turns, new BoundingBoxI(Vector3I.Zero, settings.Center.Value));
    }

    /// <summary>"1" for the format, enabled, axis, order and the doubled centre ("-" when not set).</summary>
    internal static string Serialize(RotationSettings settings)
    {
        if (settings == RotationSettings.Default)
            return null;

        var c = settings.Center;
        var center = c.HasValue ? string.Join(" ", c.Value.X.ToString(CultureInfo.InvariantCulture), c.Value.Y.ToString(CultureInfo.InvariantCulture), c.Value.Z.ToString(CultureInfo.InvariantCulture)) : "-";
        return string.Join(" ", "1", settings.Enabled ? "1" : "0", settings.Axis.ToString(CultureInfo.InvariantCulture), settings.Order.ToString(CultureInfo.InvariantCulture), center);
    }

    internal static RotationSettings Parse(string text)
    {
        var parts = text?.Split(' ');
        if (parts == null || parts.Length < 5 || parts[0] != "1")
            return RotationSettings.Default;

        int Int(int i) => int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
        Vector3I? center = parts.Length == 7 ? new Vector3I(Int(4), Int(5), Int(6)) : null;
        return new RotationSettings(parts[1] == "1", MathHelper.Clamp(Int(2), 0, 2), Int(3) == 2 ? 2 : 4, center).Fitted();
    }
}
