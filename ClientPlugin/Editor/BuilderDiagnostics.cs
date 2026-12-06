#if DEBUG
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>The block builder's state as a line of text, to diagnose placement problems in debug builds.</summary>
public static class BuilderDiagnostics
{
    public static void Draw(Ui ui, Vector2 position, MouseRayPlacementProvider placement)
    {
        var builder = MyCubeBuilder.Static;
        if (builder == null)
            return;

        var state = HarmonyLib.Traverse.Create(builder);
        var space = state.Field("m_gizmo").Property("SpaceDefault");
        var currentGrid = state.Property("CurrentGrid").GetValue<MyCubeGrid>();
        var text = $"builder active={builder.IsActivated} dynamic={builder.DynamicMode} grid={currentGrid?.DisplayName ?? "none"} " +
                   $"provider={(MyBlockBuilderBase.PlacementProvider == placement ? "mouse" : "other")} dist={MyBlockBuilderBase.IntersectionDistance:0.0} " +
                   $"remove={(space.Field("m_removeBlock").GetValue() != null ? "yes" : "no")} start={space.Field("m_startBuild").GetValue() ?? "-"} " +
                   $"startRemove={space.Field("m_startRemove").GetValue() ?? "-"} " +
                   $"continue={space.Field("m_continueBuild").GetValue() ?? "-"} placementMode={builder.CubePlacementMode}";

        ui.Label(position, text, Theme.Accent);
    }
}
#endif
