using System;
using System.Text;
using ClientPlugin.UI;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor;

/// <summary>
/// The box above the toolbar while an array of copies waits (<see cref="PendingCopy"/>): how many copies it makes
/// (typed, - and +, the wheel over the number, or the - and + keys), what applying would do, Confirm (Enter) and
/// Cancel (Esc).
/// </summary>
public sealed class ArrayBox
{
    private const string CountId = "array.count";

    private readonly Ui ui;
    private readonly StringBuilder countText = new StringBuilder();

    public ArrayBox(Ui ui)
    {
        this.ui = ui;
    }

    /// <summary>The - and + keys change the count. True if one was pressed.</summary>
    public static bool HandleKeys(IMyInput input, PendingCopy copy)
    {
        var step = input.IsNewKeyPressed(MyKeys.OemPlus) || input.IsNewKeyPressed(MyKeys.Add) ? 1
            : input.IsNewKeyPressed(MyKeys.OemMinus) || input.IsNewKeyPressed(MyKeys.Subtract) ? -1
            : 0;
        if (step == 0)
            return false;

        copy.SetCopies(copy.Copies + step);
        return true;
    }

    /// <summary>
    /// Draws the box with its bottom centre at <paramref name="bottomCenter"/>, and returns its top. Enter in the
    /// count field takes the number typed.
    /// </summary>
    public float Draw(PendingCopy copy, Vector2 bottomCenter, Action confirm, Action cancel)
    {
        var padding = ui.Px(4);
        var rowHeight = ui.Px(26);
        var gap = ui.Px(4);
        var stepWidth = rowHeight;
        var fieldWidth = ui.Px(48);
        var confirmWidth = ui.ToolButtonWidth("Confirm");
        var cancelWidth = ui.ToolButtonWidth("Cancel");
        var label = "Array";
        var labelWidth = ui.MeasureText(label).X;
        var symmetric = copy.SymmetricCount > 0 ? $" (+{copy.SymmetricCount} symmetric)" : "";
        var status = $"{Counts.Blocks(copy.Blocks.Count)}{symmetric} each: {copy.Status}";
        var statusWidth = ui.MeasureText(status).X;

        var width = 2 * padding + ui.Px(14) + labelWidth + ui.Px(10) + 2 * stepWidth + fieldWidth + 2 * gap + ui.Px(14) + statusWidth + ui.Px(16)
                    + confirmWidth + gap + cancelWidth;
        var height = rowHeight + 2 * padding;
        var rect = new RectangleF(bottomCenter.X - width / 2, bottomCenter.Y - height, width, height);
        ui.Panel(rect);
        ui.Fill(new RectangleF(rect.X, rect.Y, ui.Px(2), rect.Height), copy.Color);

        var x = rect.X + padding + ui.Px(10);
        var y = rect.Y + padding;
        ui.Label(new Vector2(x, rect.Center.Y), label, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        x += labelWidth + ui.Px(10);

        if (ui.ToolButton(new RectangleF(x, y, stepWidth, rowHeight), "-", hint: "One copy less (-)"))
            copy.SetCopies(copy.Copies - 1);
        x += stepWidth + gap;

        DrawCount(copy, new RectangleF(x, y, fieldWidth, rowHeight));
        x += fieldWidth + gap;

        if (ui.ToolButton(new RectangleF(x, y, stepWidth, rowHeight), "+", hint: $"One copy more (+), up to {copy.CopyLimit}"))
            copy.SetCopies(copy.Copies + 1);
        x += stepWidth + ui.Px(14);

        ui.Label(new Vector2(x, rect.Center.Y), status, Theme.Text, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);

        x = rect.Right - padding - cancelWidth - gap - confirmWidth;
        var confirmHint = copy.CanApply ? "Add the copies (Enter)" : $"Can't add them: {copy.Status}";
        if (ui.ToolButton(new RectangleF(x, y, confirmWidth, rowHeight), "Confirm", copy.CanApply, confirmHint))
            confirm();
        x += confirmWidth + gap;

        if (ui.ToolButton(new RectangleF(x, y, cancelWidth, rowHeight), "Cancel", hint: "Leave everything as it is (Esc)"))
            cancel();

        return rect.Y;
    }

    /// <summary>The number of copies: typed, or stepped with the wheel over it.</summary>
    private void DrawCount(PendingCopy copy, RectangleF field)
    {
        // While it doesn't have the keyboard, the field shows the count
        if (!ui.IsFocused(CountId))
        {
            countText.Clear().Append(copy.Copies);
        }
        else if (MyInput.Static.IsNewKeyPressed(MyKeys.Enter))
        {
            ui.ClearFocus();
            countText.Clear().Append(copy.Copies);
        }

        if (ui.TextBox(CountId, field, countText, "1", clearButton: false) && int.TryParse(countText.ToString(), out var typed) && typed >= 1)
            copy.SetCopies(typed);

        var wheel = Ui.WheelNotches;
        if (wheel != 0 && ui.IsHovered(field))
            copy.SetCopies(copy.Copies + Math.Sign(wheel));

        if (ui.IsHovered(field))
            ui.Hint($"How many copies, each moved and turned like the first from the one before (up to {copy.CopyLimit}). The wheel steps it");
    }
}
