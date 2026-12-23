using System;
using System.Collections.Generic;
using ClientPlugin.Multiplayer;
using ClientPlugin.UI;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The other players in the editor: shows what they do (<see cref="PeerOverlay"/>, <see cref="PeerBar"/>), follows their
/// cameras (<see cref="FollowedCamera"/>), and tells them what this player does (<see cref="Presence"/>). Does nothing in
/// a world without others.
/// </summary>
public sealed class SharedView
{
    private readonly Ui ui;
    private readonly OrbitCamera camera;
    private readonly Selection selection;
    private readonly TransformTool transform;
    private readonly BlockPicker picker;
    private readonly MouseRayPlacementProvider placement;
    private readonly Action<string, Color, int> showMessage;
    private readonly PeerOverlay overlay;
    private readonly PeerBar bar;
    private readonly FollowedCamera followed;

    private IReadOnlyList<SelectedPart> selected = Array.Empty<SelectedPart>();
    private int selectedVersion = -1;
    private PointerState pointer;

    public SharedView(Ui ui, EditorLayout layout, OrbitCamera camera, Selection selection, TransformTool transform, BlockPicker picker,
        MouseRayPlacementProvider placement, Action<string, Color, int> showMessage)
    {
        this.ui = ui;
        this.camera = camera;
        this.selection = selection;
        this.transform = transform;
        this.picker = picker;
        this.placement = placement;
        this.showMessage = showMessage;
        overlay = new PeerOverlay(ui);
        bar = new PeerBar(ui, layout);
        followed = new FollowedCamera(camera);
        bar.Clicked += Follow;
    }

    public void Close()
    {
        followed.Stop();
        overlay.Reset();
        Presence.Hide();
    }

    private void Follow(Peer peer)
    {
        if (followed.Peer == peer)
        {
            followed.Stop();
            return;
        }

        followed.Start(peer);
        showMessage($"Following {peer.Name}. Move the camera to stop", Theme.Accent, 3000);
    }

    /// <summary>Once per frame, before the camera is applied.</summary>
    /// <param name="cameraDragged">The mouse drags the camera, so the cursor points at nothing new.</param>
    public void Update(bool cameraDragged)
    {
        followed.Update();
        if (SharedWorld.Peers.Count < 2)
            return;

        if (selectedVersion != selection.Version)
        {
            selectedVersion = selection.Version;
            selected = SelectedPart.Of(selection);
        }

        pointer = cameraDragged ? pointer with { View = camera.View } : Pointer();
        Presence.Show(pointer, selected, transform.Pending != null ? transform.Pending.Shape() : CopyPaste.IsPasting ? PasteGhosts.Shape() : BuilderEdits.Shape());
    }

    private PointerState Pointer()
    {
        if (ui.MouseOverUi)
            return new PointerState(camera.View, false, 0, Vector3D.Zero);
        if (picker.HasBlock && picker.Grid is { MarkedForClose: false } grid)
            return new PointerState(camera.View, true, grid.EntityId, Vector3D.Transform(picker.HitPosition, grid.PositionComp.WorldMatrixNormalizedInv));
        return new PointerState(camera.View, true, 0, placement.RayStart + placement.RayDirection * camera.Distance);
    }

    /// <summary>What the others have selected and are about to do, under this player's own.</summary>
    public void DrawWorld(ScreenLines lines) => overlay.DrawWorld(lines);

    /// <summary>The others' cursors, over the world and under the panels.</summary>
    public void DrawCursors() => overlay.DrawCursors();

    /// <summary>The players, and a frame in the colour of the one who is followed.</summary>
    public void Draw()
    {
        if (followed.Peer is { } peer)
            ui.Outline(ui.Screen, peer.Color, 3);
        bar.Draw(followed.Peer);
    }
}
