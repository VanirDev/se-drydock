using ClientPlugin.Editor;
using HarmonyLib;
using Sandbox.Game.World;

namespace ClientPlugin.Patches;

/// <summary>The Paint tool's preview colours are never saved: they are taken off before the world is saved.</summary>
[HarmonyPatch(typeof(MySession), nameof(MySession.Save),
    new[] { typeof(MySessionSnapshot), typeof(string), typeof(System.Action<SaveProgress>) },
    new[] { ArgumentType.Out, ArgumentType.Normal, ArgumentType.Normal })]
public static class RestorePaintPreviewPatch
{
    // ReSharper disable once UnusedMember.Local
    private static void Prefix() => PaintTool.RestorePreview();
}
