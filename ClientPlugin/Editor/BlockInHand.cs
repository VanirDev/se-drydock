using Sandbox.Game.Entities;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using VRage.Game;

namespace ClientPlugin.Editor;

/// <summary>
/// Picking a block from the toolbar goes through the game, which also puts the block placer into the character's
/// hand. Putting the block away has to undo both, like the game's 0 key does.
/// </summary>
public static class BlockInHand
{
    private static readonly MyDefinitionId CubePlacer = new MyDefinitionId(typeof(MyObjectBuilder_CubePlacer));

    public static bool IsPlacerEquipped => MySession.Static?.LocalCharacter?.CurrentWeapon?.DefinitionId == CubePlacer;

    /// <summary>Stops placing and empties the character's hand if it holds the block placer.</summary>
    public static void PutAway()
    {
        var builder = MyCubeBuilder.Static;
        if (builder?.IsActivated == true)
            builder.Deactivate();

        if (IsPlacerEquipped)
            MySession.Static.ControlledEntity?.SwitchToWeapon((MyToolbarItemWeapon)null);
    }
}
