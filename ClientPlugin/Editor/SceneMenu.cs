using System;
using ClientPlugin.UI;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>The top bar's Scene menu: the backdrop, the light's direction and the ambient light.</summary>
public sealed class SceneMenu : IBarMenu
{
    private readonly Ui ui;
    private readonly OrbitCamera camera;

    public SceneMenu(Ui ui, OrbitCamera camera)
    {
        this.ui = ui;
        this.camera = camera;
    }

    public float Width => 340;

    public int Rows => 1 + 4 + 1 + 1;

    public float Spacing => 8 + 8 + 4;

    /// <summary>While the menu is open, where the light comes from.</summary>
    public void DrawWorld(bool menuOpen)
    {
        if (menuOpen && Scene.LightDirection.HasValue)
            Overlay.DrawLightDirection(camera, Scene.LightDirection.Value);
    }

    public void Draw(RectangleF area, float rowHeight)
    {
        var config = Config.Current;
        var y = area.Y;
        var gap = ui.Px(4);

        RectangleF Row()
        {
            var row = new RectangleF(area.X, y, area.Width, rowHeight);
            y += rowHeight;
            return row;
        }

        // Backdrop
        var backgroundRow = Row();
        ui.Label(new Vector2(backgroundRow.X, backgroundRow.Center.Y), "Backdrop", Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var choices = new[] { SceneBackground.World, SceneBackground.Grey, SceneBackground.White };
        var labelWidth = ui.Px(90);
        var buttonWidth = (backgroundRow.Width - labelWidth - 2 * gap) / choices.Length;
        for (var i = 0; i < choices.Length; i++)
        {
            var button = new RectangleF(backgroundRow.X + labelWidth + i * (buttonWidth + gap), backgroundRow.Y + ui.Px(1), buttonWidth, rowHeight - ui.Px(2));
            var hint = choices[i] == SceneBackground.World ? "The world's sky" : $"A plain {choices[i].ToString().ToLowerInvariant()} backdrop";
            if (ui.Button(button, choices[i] == SceneBackground.World ? "Sky" : choices[i].ToString(), config.Background == choices[i], hint))
                config.Background = choices[i];
        }

        y += ui.Px(8);

        // Light
        config.CustomLight = ui.Checkbox(Row(), "Custom light direction", config.CustomLight, "Light the ship from a direction of your choice instead of the sun");
        if (config.CustomLight)
        {
            config.LightAzimuth = (float)Math.Round(ui.Slider("scene.azimuth", Row(), "Around", config.LightAzimuth, -180f, 180f, "0'°'",
                "Angle around the up axis the light comes from"));
            config.LightElevation = (float)Math.Round(ui.Slider("scene.elevation", Row(), "Height", config.LightElevation, -90f, 90f, "0'°'",
                "Angle of the light above the horizon"));
            var follows = ui.Checkbox(Row(), "Follows the camera", config.LightFollowsCamera,
                "Keep the light at the same angle to the camera while orbiting (0° is from behind the camera)");
            if (follows != config.LightFollowsCamera)
            {
                // Keep the light where it is: Around is measured from the camera when following, from the grid otherwise
                var yaw = MathHelper.ToDegrees((float)camera.Yaw);
                var azimuth = config.LightAzimuth + (follows ? -yaw : yaw);
                config.LightAzimuth = (float)Math.Round(MathHelper.WrapAngle(MathHelper.ToRadians(azimuth)) * 180f / Math.PI);
                config.LightFollowsCamera = follows;
            }
        }
        else
        {
            ui.Label(new Vector2(area.X, y + rowHeight / 2), "Lit by the world's sun", Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
            y += 3 * rowHeight;
        }

        y += ui.Px(8);

        // Ambient
        config.AmbientIntensity = (float)Math.Round(ui.Slider("scene.ambient", Row(), "Ambient", config.AmbientIntensity, 0f, 4f, "0.0",
            "Strength of the ambient (indirect) light, 1 is the game's"), 1);

        y += ui.Px(4);
        var reset = new RectangleF(area.X, y, ui.ButtonWidth("Reset"), rowHeight);
        if (ui.Button(reset, "Reset", hint: "Back to the world's sky, sun and ambient light"))
        {
            config.Background = Config.Default.Background;
            config.CustomLight = Config.Default.CustomLight;
            config.LightAzimuth = Config.Default.LightAzimuth;
            config.LightElevation = Config.Default.LightElevation;
            config.LightFollowsCamera = Config.Default.LightFollowsCamera;
            config.AmbientIntensity = Config.Default.AmbientIntensity;
        }
    }
}
