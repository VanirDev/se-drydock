using System.Text;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using VRage.Input;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The name of a subassembly as a text box. Typing ends with Enter or a click elsewhere, then the subassembly is
/// renamed as one undo step. If the selection changes while typing, what was typed is kept.
/// </summary>
public sealed class SubassemblyNameField
{
    private const string Id = "properties.subassembly";

    private readonly StringBuilder text = new StringBuilder();
    private MyCubeGrid editedGrid;
    private Subassembly edited;

    /// <summary>Draws the field for the subassembly, or ends the typing when there is none to show (null).</summary>
    public void Draw(Ui ui, RectangleF rect, MyCubeGrid grid, Subassembly subassembly)
    {
        var focused = ui.IsFocused(Id);
        if (focused && (subassembly == null || subassembly.Id != edited?.Id || MyInput.Static.IsNewKeyPressed(MyKeys.Enter)))
        {
            ui.ClearFocus();
            focused = false;
        }

        if (edited != null && !focused)
            Finish();

        if (subassembly == null)
            return;

        if (!focused)
        {
            text.Clear();
            text.Append(subassembly.Name);
        }

        ui.TextBox(Id, rect, text, "Name");
        if (edited == null && ui.IsFocused(Id))
        {
            edited = subassembly;
            editedGrid = grid;
        }
    }

    private void Finish()
    {
        var name = text.ToString();
        if (editedGrid != null && !editedGrid.MarkedForClose && name != edited.Name)
            Edits.Do(new ChangeSubassembliesEdit(editedGrid, new[] { edited }, name));
        edited = null;
        editedGrid = null;
    }
}
