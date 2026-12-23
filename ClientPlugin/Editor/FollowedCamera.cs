using System;
using ClientPlugin.Multiplayer;

namespace ClientPlugin.Editor;

/// <summary>
/// Makes the camera go where another player's goes. Whatever else moves the camera (a drag, the wheel, a key) ends it,
/// and so does the other player closing their editor.
/// </summary>
public sealed class FollowedCamera
{
    private const double Pace = 10;

    private readonly OrbitCamera camera;
    private CameraView left;
    private double lastUpdate;

    public FollowedCamera(OrbitCamera camera) => this.camera = camera;

    /// <summary>The player whose camera is followed, null for none.</summary>
    public Peer Peer { get; private set; }

    public void Start(Peer peer)
    {
        Peer = peer;
        left = camera.View;
        lastUpdate = Presence.Now;
    }

    public void Stop()
    {
        if (Peer == null)
            return;

        Peer = null;
        camera.ReturnToFrame();
    }

    /// <summary>Once per frame, after the camera's own controls.</summary>
    public void Update()
    {
        if (Peer == null)
            return;

        if (!Peer.State.EditorOpen || SharedWorld.Find(Peer.Id) != Peer || camera.View != left)
        {
            Stop();
            return;
        }

        var now = Presence.Now;
        if (Peer.Activity.Pointer is { } pointer)
            camera.Approach(pointer.View, 1 - Math.Exp(-(now - lastUpdate) * Pace));
        lastUpdate = now;
        left = camera.View;
    }
}
