using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Sandbox.Definitions;
using Sandbox.Engine.Networking;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRage.GameServices;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>An armour skin the colour picker offers.</summary>
/// <param name="Id">The skin's subtype, empty for no skin.</param>
/// <param name="Usable">The player owns it (and its DLC).</param>
public sealed record ArmorSkin(string Id, string Name, string Icon, bool Usable);

/// <summary>
/// What the game's colour picker edits, for the editor's own picker: the player's build colour slots, the selected
/// slot, and the armour skin to build and paint with. Colours are HSV offsets, as blocks and the player keep them
/// (<see cref="MyColorPickerConstants"/>); <see cref="ToHsv"/> and <see cref="FromHsv"/> convert to and from the
/// hue, saturation and value the picker's sliders show.
/// </summary>
public static class ColorPalette
{
    private const string NoSkinIcon = "Textures\\Sprites\\Cross.dds";

    private static List<ArmorSkin> skins;
    private static MySession skinsSession;

    private static MyPlayer Player => MySession.Static?.LocalHumanPlayer;

    public static bool Available => Player != null;

    public static int SlotCount => Player?.BuildColorSlots.Count ?? 0;

    public static Vector3 Slot(int index) => Player.BuildColorSlots[index];

    public static int SelectedSlot
    {
        get => Player?.SelectedBuildColorSlot ?? 0;
        set
        {
            if (Player != null && Player.SelectedBuildColorSlot != value)
                Player.SelectedBuildColorSlot = value;
        }
    }

    public static Vector3 SelectedColor => Player?.SelectedBuildColor ?? Vector3.Zero;

    /// <summary>
    /// Sets the selected slot's colour. A change that isn't <paramref name="final"/> (a slider being dragged) only
    /// changes the slot; the final one is also saved to the game's config and sent, as the picker's OK does.
    /// </summary>
    public static void SetSelectedColor(Vector3 hsvOffset, bool final)
    {
        var player = Player;
        if (player == null)
            return;

        if (!final)
        {
            player.BuildColorSlots[player.SelectedBuildColorSlot] = hsvOffset;
            return;
        }

        player.SelectedBuildColor = hsvOffset;
        Sync.Players.RequestPlayerColorsChanged(player.Id.SerialId, player.BuildColorSlots.ToList());
    }

    /// <summary>The skin to build and paint with, empty for none.</summary>
    public static string Skin
    {
        get => Player?.BuildArmorSkin ?? string.Empty;
        set
        {
            if (Player != null && Player.BuildArmorSkin != (value ?? string.Empty))
                Player.BuildArmorSkin = value ?? string.Empty;
        }
    }

    /// <summary>Takes a block's colour and skin to build and paint with: a slot with that colour is selected, or the selected slot gets it.</summary>
    public static void Take(Vector3 hsvOffset, MyStringHash skin)
    {
        var player = Player;
        if (player == null)
            return;

        player.ChangeOrSwitchToColor(hsvOffset);
        Skin = skin == MyStringHash.NullOrEmpty ? string.Empty : skin.String;
    }

    /// <summary>Lets go of the skins listed for the session, when the world unloads.</summary>
    public static void Forget()
    {
        skins = null;
        skinsSession = null;
    }

    /// <summary>The skins the colour picker lists: no skin first, then the armour skins by name.</summary>
    public static IReadOnlyList<ArmorSkin> Skins()
    {
        if (skins != null && skinsSession == MySession.Static)
            return skins;

        skinsSession = MySession.Static;
        skins = new List<ArmorSkin> { new ArmorSkin(string.Empty, "No skin", NoSkinIcon, true) };
        var inventory = MySession.Static?.GetComponent<MySessionComponentGameInventory>();
        var dlcs = MySession.Static?.GetComponent<MySessionComponentDLC>();
        var items = MyGameService.GetDefinitionsForSlot(MyGameInventoryItemSlot.Armor);
        if (items == null)
            return skins;

        foreach (var item in items.OrderBy(item => item.Name))
        {
            var definition = Definition(MyStringHash.GetOrCompute(item.AssetModifierId));
            if (definition == null)
                continue;

            var icon = definition.Icons != null && definition.Icons.Length > 0 ? definition.Icons[0] : item.IconTexture;
            var usable = inventory != null && inventory.HasItem(MyStringHash.GetOrCompute(item.AssetModifierId), Sync.MyId);
            if (definition.DLCs != null && definition.DLCs.Length > 0 && dlcs?.GetFirstMissingDefinitionDLC(definition, Sync.MyId) != null)
                usable = false;

            skins.Add(new ArmorSkin(item.AssetModifierId, item.Name, icon, usable));
        }

        return skins;
    }

    /// <summary>The skin's name, "No skin" for none.</summary>
    public static string SkinName(MyStringHash skin)
    {
        if (skin == MyStringHash.NullOrEmpty)
            return "No skin";

        var listed = Skins().FirstOrDefault(item => item.Id == skin.String);
        return listed?.Name ?? Definition(skin)?.DisplayNameText ?? skin.String;
    }

    /// <summary>The skin's icon, null if it has none.</summary>
    public static string SkinIcon(MyStringHash skin)
    {
        if (skin == MyStringHash.NullOrEmpty)
            return NoSkinIcon;

        var listed = Skins().FirstOrDefault(item => item.Id == skin.String);
        if (listed != null)
            return listed.Icon;

        var icons = Definition(skin)?.Icons;
        return icons != null && icons.Length > 0 ? icons[0] : null;
    }

    private static MyAssetModifierDefinition Definition(MyStringHash skin) =>
        MyDefinitionManager.Static.GetAssetModifierDefinition(new MyDefinitionId(typeof(MyObjectBuilder_AssetModifierDefinition), skin));

    #region Colours

    /// <summary>Hue, saturation and value (0 to 1 each) as the picker's sliders show them.</summary>
    public static Vector3 ToHsv(Vector3 hsvOffset) => MyColorPickerConstants.HSVOffsetToHSV(hsvOffset);

    public static Vector3 FromHsv(Vector3 hsv) => MyColorPickerConstants.HSVToHSVOffset(hsv);

    /// <summary>The colour a block painted with the offset shows, as the picker draws it.</summary>
    public static Color ToColor(Vector3 hsvOffset) => ToHsv(hsvOffset).HSVtoColor();

    /// <summary>The colour as painting leaves it on a block (painting sends it packed into an integer).</summary>
    public static Vector3 Packed(Vector3 hsvOffset) => ColorExtensions.UnpackHSVFromUint(hsvOffset.PackHSVToUint());

    public static string Hex(Vector3 hsvOffset)
    {
        var color = ToColor(hsvOffset);
        return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    /// <summary>Reads "#RRGGBB" or "RRGGBB" as an HSV offset.</summary>
    public static bool TryParseHex(string text, out Vector3 hsvOffset)
    {
        hsvOffset = Vector3.Zero;
        text = text?.Trim().TrimStart('#');
        if (text == null || text.Length != 6 || !int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return false;

        var color = new Color((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
        hsvOffset = FromHsv(color.ColorToHSV());
        return true;
    }

    #endregion
}
