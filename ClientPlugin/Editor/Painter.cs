using System;
using System.Collections.Generic;
using HarmonyLib;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GUI;
using Sandbox.Game.Gui;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using Sandbox.Game;
using VRage.Audio;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// Painting with the colour and skin chosen in the game's colour picker, with its "apply colour" and "apply skin"
/// switches, the same call the block builder makes when painting (MyCubeGrid.SkinBlocks).
/// </summary>
public static class Painter
{
    private static readonly Type ColorPickerType = AccessTools.TypeByName("Sandbox.Game.Gui.MyGuiScreenColorPicker");
    private static readonly Func<bool> GetApplyColor = Getter("ApplyColor");
    private static readonly Func<bool> GetApplySkin = Getter("ApplySkin");
    private static readonly Action<bool> SetApplyColor = Setter("ApplyColor");
    private static readonly Action<bool> SetApplySkin = Setter("ApplySkin");

    public static bool ApplyColor
    {
        get => GetApplyColor?.Invoke() ?? true;
        set => SetApplyColor?.Invoke(value);
    }

    public static bool ApplySkin
    {
        get => GetApplySkin?.Invoke() ?? true;
        set => SetApplySkin?.Invoke(value);
    }

    /// <summary>The colour blocks are painted and built with, as an RGB colour.</summary>
    public static Color CurrentColor => MyColorPickerConstants.HSVOffsetToHSV(MyPlayer.SelectedColor).HSVtoColor();

    /// <summary>Opens the game's colour picker over the editor, like its colour picker key does.</summary>
    public static void OpenColorPicker()
    {
        if (ColorPickerType == null || MyGuiScreenGamePlay.ActiveGameplayScreen != null)
            return;

        MyGuiAudio.PlaySound(MyGuiSounds.HudClick);
        var screen = (MyGuiScreenBase)Activator.CreateInstance(ColorPickerType, true);
        MyGuiSandbox.AddScreen(MyGuiScreenGamePlay.ActiveGameplayScreen = screen);
    }

    /// <summary>
    /// Paints the blocks. Returns how many changed (blocks that already have the colour and skin are left alone),
    /// -1 if the colour picker applies neither colour nor skin.
    /// </summary>
    public static int Paint(IEnumerable<MySlimBlock> blocks)
    {
        var applyColor = ApplyColor;
        var applySkin = ApplySkin;
        if (!applyColor && !applySkin)
            return -1;

        Vector3? color = applyColor ? MyPlayer.SelectedColor : null;
        MyStringHash? skin = applySkin ? MyStringHash.GetOrCompute(MyPlayer.SelectedArmorSkin) : null;

        var count = 0;
        foreach (var block in blocks)
        {
            var grid = block.CubeGrid;
            if (grid == null || grid.MarkedForClose)
                continue;

            if ((!color.HasValue || SameColor(block.ColorMaskHSV, color.Value)) && (!skin.HasValue || block.SkinSubtypeId == skin.Value))
                continue;

            var position = block.Position;
            grid.SkinBlocks(position, position, color, skin, playSound: count == 0);
            count++;
        }

        return count;
    }

    /// <summary>Colours compared loosely: blocks keep them converted (a hue of 0.3333333 is stored as exactly 1/3).</summary>
    public static bool SameColor(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-6f;

    private static Func<bool> Getter(string property)
    {
        var getter = ColorPickerType == null ? null : AccessTools.PropertyGetter(ColorPickerType, property);
        return getter == null ? null : AccessTools.MethodDelegate<Func<bool>>(getter);
    }

    private static Action<bool> Setter(string property)
    {
        var setter = ColorPickerType == null ? null : AccessTools.PropertySetter(ColorPickerType, property);
        return setter == null ? null : AccessTools.MethodDelegate<Action<bool>>(setter);
    }
}
