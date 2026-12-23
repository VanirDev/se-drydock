using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Multiplayer;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// What the other players of a shared world are doing, each in their colour: the outline of what they have selected
/// (thinner than this player's own), tinted cells where something of theirs would go that isn't applied yet, and their
/// cursors with their names.
/// </summary>
public sealed class PeerOverlay
{
    private const float LineWidth = 0.7f;
    private const int MaxHaloBlocks = 400;

    // How fast a cursor follows where it was last heard of, and when one that rests fades and how far
    private const double CursorPace = 14;
    private const double RestSeconds = 8;
    private const float RestOpacity = 0.35f;

    private readonly Ui ui;

    // Where each player's cursor is drawn, on its way to where it is
    private readonly Dictionary<Peer, Vector3D> cursors = new Dictionary<Peer, Vector3D>();
    private double lastDraw;

    public PeerOverlay(Ui ui) => this.ui = ui;

    /// <summary>The text colour that reads on every player's colour.</summary>
    public static readonly Color TextOnColor = new Color(14, 18, 22);

    public void Reset() => cursors.Clear();

    /// <summary>The players whose activity shows: the others with their editor open.</summary>
    private static IEnumerable<Peer> Shown => SharedWorld.Others.Where(peer => peer.State.EditorOpen);

    /// <summary>Selections and what isn't applied yet, under this player's own.</summary>
    public void DrawWorld(ScreenLines lines)
    {
        foreach (var peer in Shown)
        {
            foreach (var part in peer.Activity.Selected)
                DrawSelected(lines, part, peer.Color);
            if (peer.Activity.Pending is { } pending)
                DrawPending(lines, pending, peer.Color);
        }
    }

    private static void DrawSelected(ScreenLines lines, SelectedPart part, Color color)
    {
        if (!TryGetGrid(part.Grid, out var grid))
            return;

        if (part.IsWhole)
        {
            Overlay.DrawGridBox(lines, grid, color);
        }
        else if (part.Mins == null)
        {
            Overlay.DrawGhostBox(lines, grid, part.Box, color);
        }
        else
        {
            var blocks = part.BlocksOn(grid);
            Overlay.DrawShell(lines, blocks, color, null, LineWidth, halo: blocks.Count <= MaxHaloBlocks);
        }
    }

    private static void DrawPending(ScreenLines lines, PendingShape pending, Color color)
    {
        foreach (var (world, box) in pending.Loose)
            Overlay.DrawLooseBox(lines, world, box, color);

        if (!TryGetGrid(pending.Grid, out var grid))
            return;

        if (pending.Cells is { } cells)
        {
            Overlay.DrawCellShell(lines, grid, cells, color, (pending.Blocked ? Overlay.RemovalColor : color) * 0.2f, LineWidth, halo: cells.Count <= MaxHaloBlocks);
            return;
        }

        foreach (var box in pending.Bounds)
            Overlay.DrawGhostBox(lines, grid, box, color);
    }

    private static bool TryGetGrid(long id, out MyCubeGrid grid)
    {
        grid = null;
        return id != 0 && MyEntities.TryGetEntityById(id, out grid) && !grid.MarkedForClose;
    }

    /// <summary>The cursors with their names, over the world and under the panels.</summary>
    public void DrawCursors()
    {
        var now = Presence.Now;
        var part = 1 - Math.Exp(-(now - lastDraw) * CursorPace);
        lastDraw = now;
        foreach (var gone in cursors.Keys.Where(peer => !SharedWorld.Peers.Contains(peer)).ToList())
            cursors.Remove(gone);

        foreach (var peer in Shown)
        {
            if (peer.Activity.Pointer?.InWorld is not { } target)
            {
                cursors.Remove(peer);
                continue;
            }

            var at = cursors.TryGetValue(peer, out var shown) ? Vector3D.Lerp(shown, target, part) : target;
            cursors[peer] = at;
            if (!Screen3D.TryProject(at, out var pixel) || !ui.Screen.Contains(pixel))
                continue;

            var rested = now - peer.Activity.PointedAt - RestSeconds;
            DrawCursor(pixel, peer, (float)MathHelper.Clamp(1 - rested, RestOpacity, 1));
        }
    }

    private void DrawCursor(Vector2 tip, Peer peer, float opacity)
    {
        var direction = Vector2.Normalize(new Vector2(0.48f, 0.88f));
        var foot = tip + direction * ui.Px(16);
        ui.Arrowhead(foot + direction * ui.Px(1.5f), tip - direction * ui.Px(2.5f), ui.Px(7.5f), TextOnColor * (0.8f * opacity));
        ui.Arrowhead(foot, tip, ui.Px(5.5f), peer.Color * opacity);

        var size = ui.MeasureText(peer.Name, Theme.SmallTextScale);
        var tag = new RectangleF(tip.X + ui.Px(13), tip.Y + ui.Px(15), size.X + ui.Px(10), size.Y + ui.Px(2));
        ui.Fill(tag, peer.Color * opacity);
        ui.Label(new Vector2(tag.Center.X, tag.Center.Y - ui.Px(1)), peer.Name, TextOnColor * opacity, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, scale: Theme.SmallTextScale);
    }
}
