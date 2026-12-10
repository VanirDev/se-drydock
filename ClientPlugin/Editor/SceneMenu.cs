using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>The top bar's Scene menu: the backdrop, the light's direction, the sun's brightness and the ambient light.</summary>
public sealed class SceneMenu : IBarMenu
{
    private readonly Ui ui;
    private readonly OrbitCamera camera;

    // What the rows were built for
    private bool builtCustomLight;

    public SceneMenu(Ui ui, OrbitCamera camera)
    {
        this.ui = ui;
        this.camera = camera;
    }

    public float Width => 340;

    /// <summary>While the menu is open, where the light comes from: a line from the pivot to a sun.</summary>
    public void DrawWorld(bool menuOpen)
    {
        if (!menuOpen || !Scene.LightDirection.HasValue)
            return;

        var end = Overlay.DrawLightDirection(camera, Scene.LightDirection.Value);
        if (Screen3D.TryProject(end, out var sun) && Screen3D.Depth(end) > 0)
            Icons.DrawMarker(ui, Icon.Scene, sun, ui.Px(26), Overlay.LightColor);
    }

    /// <summary>The custom light direction was turned on or off.</summary>
    public bool Outdated => Config.Current.CustomLight != builtCustomLight;

    public void Build(RowList rows, float rowHeight)
    {
        builtCustomLight = Config.Current.CustomLight;

        rows.Add(rowHeight, DrawBackdrop)
            .Add(ui.Px(8))
            .Add(rowHeight, row => Config.Current.CustomLight = ui.Checkbox(row, "Custom light direction", Config.Current.CustomLight,
                "Light the ship from a direction of your choice instead of the sun"));
        if (builtCustomLight)
            rows.Add(rowHeight, DrawLightAzimuth)
                .Add(rowHeight, DrawLightElevation)
                .Add(rowHeight, DrawLightFollowsCamera);
        else
            rows.Add(rowHeight, DrawSunLight);

        rows.Add(ui.Px(8))
            .Add(rowHeight, row => Config.Current.SunIntensity = (float)Math.Round(ui.Slider("scene.sun", row, "Sun", Config.Current.SunIntensity, 0f, 4f,
                "0.0", "Brightness of the sun, or of the custom light. 1 matches the game"), 1))
            .Add(rowHeight, row => Config.Current.AmbientIntensity = (float)Math.Round(ui.Slider("scene.ambient", row, "Ambient", Config.Current.AmbientIntensity, 0f, 4f,
                "0.0", "Strength of the ambient (indirect) light. 1 matches the game"), 1))
            .Add(ui.Px(4))
            .Add(rowHeight, DrawReset);
    }

    private void DrawBackdrop(RectangleF row)
    {
        var config = Config.Current;
        var gap = ui.Px(4);
        ui.Label(new Vector2(row.X, row.Center.Y), "Backdrop", Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var choices = new[] { SceneBackground.World, SceneBackground.Grey, SceneBackground.White };
        var labelWidth = ui.Px(90);
        var buttonWidth = (row.Width - labelWidth - 2 * gap) / choices.Length;
        for (var i = 0; i < choices.Length; i++)
        {
            var button = new RectangleF(row.X + labelWidth + i * (buttonWidth + gap), row.Y + ui.Px(1), buttonWidth, row.Height - ui.Px(2));
            var hint = choices[i] == SceneBackground.World ? "The world's sky" : $"A plain {choices[i].ToString().ToLowerInvariant()} backdrop";
            if (ui.Button(button, choices[i] == SceneBackground.World ? "Sky" : choices[i].ToString(), config.Background == choices[i], hint))
                config.Background = choices[i];
        }
    }

    // Where the light comes from: the sun, or a direction of the user's choice. In the frame the custom light is turned
    // on or off, the rows built for the old state still draw, so the menu changes in one step on the next frame.

    private void DrawSunLight(RectangleF row)
    {
        ui.Label(new Vector2(row.X, row.Center.Y), "Lit by the world's sun", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
    }

    private void DrawLightAzimuth(RectangleF row)
    {
        var config = Config.Current;
        config.LightAzimuth = (float)Math.Round(ui.Slider("scene.azimuth", row, "Around", config.LightAzimuth, -180f, 180f, "0'°'",
            "Angle around the up axis the light comes from"));
    }

    private void DrawLightElevation(RectangleF row)
    {
        var config = Config.Current;
        config.LightElevation = (float)Math.Round(ui.Slider("scene.elevation", row, "Height", config.LightElevation, -90f, 90f, "0'°'",
            "Angle of the light above the horizon"));
    }

    private void DrawLightFollowsCamera(RectangleF row)
    {
        var config = Config.Current;
        var follows = ui.Checkbox(row, "Follows the camera", config.LightFollowsCamera,
            "Keep the light at the same angle to the camera while orbiting (0° is from behind the camera)");
        if (follows == config.LightFollowsCamera)
            return;

        // Keep the light where it is: Around is measured from the camera when following, from the grid otherwise
        var yaw = MathHelper.ToDegrees((float)camera.Yaw);
        var azimuth = config.LightAzimuth + (follows ? -yaw : yaw);
        config.LightAzimuth = (float)Math.Round(MathHelper.WrapAngle(MathHelper.ToRadians(azimuth)) * 180f / Math.PI);
        config.LightFollowsCamera = follows;
    }

    private void DrawReset(RectangleF row)
    {
        if (!ui.Button(new RectangleF(row.X, row.Y, ui.ButtonWidth("Reset"), row.Height), "Reset", hint: "Back to the world's sky, sun and ambient light"))
            return;

        var config = Config.Current;
        config.Background = Config.Default.Background;
        config.CustomLight = Config.Default.CustomLight;
        config.LightAzimuth = Config.Default.LightAzimuth;
        config.LightElevation = Config.Default.LightElevation;
        config.LightFollowsCamera = Config.Default.LightFollowsCamera;
        config.SunIntensity = Config.Default.SunIntensity;
        config.AmbientIntensity = Config.Default.AmbientIntensity;
    }
}
