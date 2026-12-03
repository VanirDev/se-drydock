using ClientPlugin.Editor;
using HarmonyLib;
using VRageRender;

namespace ClientPlugin.Patches;

/// <summary>
/// The gameplay screen rebuilds the render environment (sky, sun, ambient light) from the sector every frame and sends
/// it with this call. While the editor is open the editor's scene settings are applied on top.
/// </summary>
[HarmonyPatch(typeof(MyRenderProxy), nameof(MyRenderProxy.UpdateRenderEnvironment))]
public static class SceneEnvironmentPatch
{
    // ReSharper disable once UnusedMember.Local
    private static void Prefix(ref MyEnvironmentData data, ref bool resetEyeAdaptation)
    {
        if (!ShipyardController.IsOpen)
            return;

        if (Scene.Apply(ref data))
            resetEyeAdaptation = true;
    }
}

/// <summary>
/// The sun's glare is a separate light the sector moves to the sun every frame. While the editor is open it is
/// hidden on a plain backdrop, and moved to the custom light's direction when the sky is shown.
/// </summary>
[HarmonyPatch(typeof(Sandbox.Game.World.MySector), nameof(Sandbox.Game.World.MySector.UpdateSunLight))]
public static class SunFlarePatch
{
    private static readonly AccessTools.FieldRef<Sandbox.Game.Lights.MyLight> SunFlare =
        AccessTools.StaticFieldRefAccess<Sandbox.Game.Lights.MyLight>(AccessTools.Field(typeof(Sandbox.Game.World.MySector), "m_sunFlare"));

    // ReSharper disable once UnusedMember.Local
    private static void Postfix()
    {
        if (!ShipyardController.IsOpen)
            return;

        var flare = SunFlare();
        var camera = Sandbox.Game.World.MySector.MainCamera;
        if (flare == null || camera == null)
            return;

        var config = Config.Current;
        if (config.Background != SceneBackground.World)
            flare.GlareIntensity = 0f;
        else if (config.CustomLight && Scene.LightDirection.HasValue)
            flare.Position = camera.Position + Scene.LightDirection.Value * 1000000.0;
        else
            return;

        flare.UpdateLight();
    }
}

/// <summary>
/// Eye adaptation exposes for the average brightness on screen, which pulls a white backdrop down to grey and the
/// ship with it. On a plain backdrop the editor uses a fixed exposure instead. The game's own settings are passed by
/// reference and kept, so an adjusted copy is sent right after them; the renderer applies the last one.
/// </summary>
[HarmonyPatch(typeof(MyRenderProxy), nameof(MyRenderProxy.SwitchPostprocessSettings))]
public static class BackdropExposurePatch
{
    private static bool sending;

    // ReSharper disable once UnusedMember.Local
    private static void Postfix(ref MyPostprocessSettings settings)
    {
        if (sending || !ShipyardController.IsOpen || Config.Current.Background == SceneBackground.World || !settings.EnableEyeAdaptation)
            return;

        var copy = settings;
        copy.EnableEyeAdaptation = false;
        sending = true;
        try
        {
            MyRenderProxy.SwitchPostprocessSettings(ref copy);
        }
        finally
        {
            sending = false;
        }
    }
}
