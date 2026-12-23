using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClientPlugin.Multiplayer;
using ClientPlugin.Patches;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Graphics.GUI;
using VRage.Utils;

namespace ClientPlugin.Editor;

/// <summary>What a grid that is in pieces turns into when the held split check runs.</summary>
public sealed record GridSplit(MyCubeGrid Grid, List<GridPiece> Pieces)
{
    /// <summary>The grids it becomes: its pieces that can stand alone.</summary>
    public int Grids => Pieces.Count(piece => piece.StandsAlone);

    /// <summary>The blocks in pieces with nothing that can stand alone, which the game removes.</summary>
    public int Lost => Pieces.Where(piece => !piece.StandsAlone).Sum(piece => piece.Blocks.Count);

    /// <summary>Everything but the biggest piece that can stand alone.</summary>
    public IEnumerable<MySlimBlock> LooseBlocks()
    {
        var kept = Pieces.FirstOrDefault(piece => piece.StandsAlone);
        return Pieces.Where(piece => piece != kept).SelectMany(piece => piece.Blocks);
    }
}

/// <summary>The grids that split when the editor closes.</summary>
public sealed record SplitReport(List<GridSplit> Splits)
{
    public bool IsEmpty => Splits.Count == 0;

    public List<MySlimBlock> LooseBlocks => Splits.SelectMany(split => split.LooseBlocks()).ToList();

    /// <summary>The text of the dialog that asks before leaving.</summary>
    public string Describe()
    {
        var text = new StringBuilder("Grids are not split while the editor is open. Closing it now will change these grids:\n");
        foreach (var split in Splits)
        {
            text.Append($"\n{split.Grid.DisplayName}: ");
            if (split.Grids > 1)
                text.Append($"splits into {split.Grids} grids");
            if (split.Lost > 0)
                text.Append($"{(split.Grids > 1 ? ", " : "")}{Counts.Blocks(split.Lost)} will be removed");
        }

        text.Append("\n\nClose anyway, or stay and select the loose pieces?");
        return text.ToString();
    }
}

/// <summary>
/// Grids stay in one piece while the editor is open: the game's split checks are held back
/// (<see cref="DeferSplitsPatch"/>) and run when it closes, after asking if any grid would split.
/// </summary>
public static class HeldSplits
{
    /// <summary>Split checks are held back now.</summary>
    public static bool AreHeld => DeferSplitsPatch.Active;

    /// <summary>The editor opened: hold split checks back from now on.</summary>
    public static void Begin() => DeferSplitsPatch.Active = true;

    /// <summary>
    /// The editor closed: the held checks run now, so grids in pieces split. When the world unloads they are dropped:
    /// nothing is saved after that, and no autosave ran while they were held (<see cref="HoldAutosavePatch"/>).
    /// </summary>
    public static void End(bool unloading)
    {
        DeferSplitsPatch.Active = false;
        if (unloading)
            DeferSplitsPatch.Forget();
        else
            DeferSplitsPatch.RunDeferred();
    }

    /// <summary>The held grids that are in pieces now, and what they turn into.</summary>
    public static SplitReport Check()
    {
        var splits = new List<GridSplit>();
        foreach (var grid in DeferSplitsPatch.DeferredGrids())
        {
            var pieces = GridConnectivity.Pieces(grid);
            if (pieces.Count > 1 || pieces.Any(piece => !piece.StandsAlone))
                splits.Add(new GridSplit(grid, pieces));
        }

        return new SplitReport(splits);
    }

    private static bool asking;

    /// <summary>
    /// Calls <paramref name="close"/> right away when no grid would split, or others still edit the shared world.
    /// Otherwise asks first: Leave closes, Stay hands the loose pieces to <paramref name="stay"/>. Stay has the focus,
    /// so Enter doesn't split a ship.
    /// </summary>
    public static void ConfirmClose(Action close, Action<List<MySlimBlock>> stay)
    {
        if (asking)
            return;

        if (SharedWorld.Others.Any(peer => peer.State.EditorOpen))
        {
            close();
            return;
        }

        asking = true;
        Edits.Do(new CheckSplitsEdit(), report =>
        {
            asking = false;
            if (report.Blocks == null)
                close();
            else
                Ask(report, close, stay);
        });
    }

    private static void Ask(EditResult report, Action close, Action<List<MySlimBlock>> stay)
    {
        asking = true;
        MyGuiSandbox.AddScreen(MyGuiSandbox.CreateMessageBox(MyMessageBoxStyleEnum.Info, MyMessageBoxButtonsType.YES_NO, new StringBuilder(report.Message),
            new StringBuilder("Grids will split"), yesButtonText: MyStringId.GetOrCompute("Leave"), noButtonText: MyStringId.GetOrCompute("Stay"),
            callback: result =>
            {
                asking = false;
                if (result == MyGuiScreenMessageBox.ResultEnum.YES)
                    close();
                else
                    stay(report.Blocks);
            }, focusedResult: MyGuiScreenMessageBox.ResultEnum.NO));
    }
}

/// <summary>Asks what splits when the last editor closes: a message and the loose blocks, or no blocks when nothing does.</summary>
public sealed class CheckSplitsEdit : Edit
{
    public override void Run(Action<EditResult> done)
    {
        var report = HeldSplits.Check();
        done(report.IsEmpty ? new EditResult() : new EditResult { Message = report.Describe(), Blocks = report.LooseBlocks });
    }

    public override void Write(BinaryWriter writer)
    {
    }

    public override void Read(BinaryReader reader)
    {
    }
}
