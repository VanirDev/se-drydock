using System;
using System.Linq;
using ClientPlugin.Multiplayer;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The other players with Drydock as their initials in their colours, next to the grids panel's tab: faded while their
/// editor is closed. A click follows the player's camera. Not there in worlds without others.
/// </summary>
public sealed class PeerBar
{
    /// <summary>More players than this are counted at the end.</summary>
    private const int MaxShown = 5;

    private readonly Ui ui;
    private readonly EditorLayout layout;

    public PeerBar(Ui ui, EditorLayout layout)
    {
        this.ui = ui;
        this.layout = layout;
    }

    /// <summary>A player was clicked.</summary>
    public event Action<Peer> Clicked;

    /// <summary>The bar's width, 0 when there is nobody to show.</summary>
    public static float Width(Ui ui)
    {
        var others = SharedWorld.Others.Count();
        return others == 0 ? 0 : ui.Px(8) + Math.Min(others, MaxShown) * ui.Px(38) + (others > MaxShown ? ui.Px(34) : 0);
    }

    /// <param name="followed">The player whose camera is followed, null for none.</param>
    public void Draw(Peer followed)
    {
        var area = layout.Peers;
        if (area.Width <= 0)
            return;

        ui.Panel(area);
        var others = SharedWorld.Others.OrderByDescending(peer => peer.State.EditorOpen).ThenBy(peer => peer.ColorIndex).ToList();
        var x = area.X + ui.Px(4);
        foreach (var peer in others.Take(MaxShown))
        {
            DrawPeer(new RectangleF(x, area.Y + ui.Px(4), ui.Px(38), area.Height - ui.Px(8)), peer, peer == followed);
            x += ui.Px(38);
        }

        if (others.Count > MaxShown)
            ui.Label(new Vector2(x + ui.Px(17), area.Center.Y), $"+{others.Count - MaxShown}", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }

    private void DrawPeer(RectangleF button, Peer peer, bool isFollowed)
    {
        var open = peer.State.EditorOpen;
        var hint = !ui.IsHovered(button) ? null
            : !open ? new Tooltip(peer.Name, null, ("", "Not in the editor"))
            : new Tooltip(peer.Name, null, ("Click", isFollowed ? "stop following their camera" : "follow their camera"));
        if (ui.ToolButton(button, (Icon?)null, isFollowed, hint, new Vector2(button.X, layout.Peers.Bottom + layout.Gap), accent: false) && open)
            Clicked?.Invoke(peer);

        var size = ui.Px(28);
        var chip = new RectangleF(button.Center.X - size / 2, button.Center.Y - size / 2, size, size);
        ui.Fill(chip, peer.Color * (open ? 1f : 0.3f));
        if (isFollowed)
            ui.Outline(chip, Theme.TextBright, 2);
        ui.Label(new Vector2(chip.Center.X, chip.Center.Y - ui.Px(1)), peer.Initials, open ? PeerOverlay.TextOnColor : Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER);
    }
}
