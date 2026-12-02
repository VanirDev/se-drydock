using System;
using System.Text;
using System.Threading;
using Sandbox.Graphics.GUI;
using VRage;
using VRage.Input;

namespace ClientPlugin.UI;

/// <summary>
/// Editing state of one text field: caret, selection and key repeat, with the editing keys of the game's own
/// textboxes (selection with Shift and the mouse, Ctrl + A / C / X / V, word jumps and deletes with Ctrl).
/// </summary>
internal sealed class TextFieldState
{
    private readonly MyKeyThrottler keys = new MyKeyThrottler();

    public int Caret;
    public int Anchor;
    public bool Dragging;
    public int LastClickTime = int.MinValue;

    public bool HasSelection => Caret != Anchor;
    public int SelectionStart => Math.Min(Caret, Anchor);
    public int SelectionEnd => Math.Max(Caret, Anchor);

    public void Clamp(StringBuilder text)
    {
        Caret = Math.Max(0, Math.Min(Caret, text.Length));
        Anchor = Math.Max(0, Math.Min(Anchor, text.Length));
    }

    public void SelectAll(StringBuilder text)
    {
        Anchor = 0;
        Caret = text.Length;
    }

    /// <summary>Applies this frame's keyboard input. Returns true if the text changed.</summary>
    public bool HandleKeys(IMyInput input, StringBuilder text)
    {
        Clamp(text);
        var ctrl = input.IsAnyCtrlKeyPressed();
        var shift = input.IsAnyShiftKeyPressed();
        var changed = false;

        if (ctrl && input.IsNewKeyPressed(MyKeys.A))
            SelectAll(text);

        if (ctrl && (input.IsNewKeyPressed(MyKeys.C) || input.IsNewKeyPressed(MyKeys.X)) && HasSelection)
        {
            CopyToClipboard(text.ToString(SelectionStart, SelectionEnd - SelectionStart));
            if (input.IsNewKeyPressed(MyKeys.X))
                changed |= DeleteSelection(text);
        }

        if (ctrl && input.IsNewKeyPressed(MyKeys.V))
            changed |= Insert(text, PasteFromClipboard());

        if (Repeats(MyKeys.Back))
        {
            if (!DeleteSelection(text) && Caret > 0)
            {
                var from = ctrl ? WordStart(text, Caret) : Caret - 1;
                text.Remove(from, Caret - from);
                Caret = Anchor = from;
            }

            changed = true;
        }

        if (Repeats(MyKeys.Delete))
        {
            if (!DeleteSelection(text) && Caret < text.Length)
            {
                var to = ctrl ? WordEnd(text, Caret) : Caret + 1;
                text.Remove(Caret, to - Caret);
            }

            changed = true;
        }

        if (Repeats(MyKeys.Left))
            Move(!shift && HasSelection && !ctrl ? SelectionStart : ctrl ? WordStart(text, Caret) : Caret - 1, shift);
        if (Repeats(MyKeys.Right))
            Move(!shift && HasSelection && !ctrl ? SelectionEnd : ctrl ? WordEnd(text, Caret) : Caret + 1, shift);
        if (input.IsNewKeyPressed(MyKeys.Home))
            Move(0, shift);
        if (input.IsNewKeyPressed(MyKeys.End))
            Move(text.Length, shift);
        Clamp(text);

        // Typed characters replace the selection. Ctrl combinations arrive as control characters and are skipped.
        if (!ctrl)
        {
            var typed = input.TextInput;
            for (var i = 0; i < typed.Count; i++)
            {
                if (!char.IsControl(typed[i]))
                    changed |= Insert(text, typed[i].ToString());
            }
        }

        return changed;
    }

    private bool Repeats(MyKeys key) => keys.GetKeyStatus(key) == ThrottledKeyStatus.PRESSED_AND_READY;

    private void Move(int position, bool extendSelection)
    {
        Caret = Math.Max(0, position);
        if (!extendSelection)
            Anchor = Caret;
    }

    private bool Insert(StringBuilder text, string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        DeleteSelection(text);
        text.Insert(Caret, value);
        Caret = Anchor = Caret + value.Length;
        return true;
    }

    private bool DeleteSelection(StringBuilder text)
    {
        if (!HasSelection)
            return false;

        var start = SelectionStart;
        text.Remove(start, SelectionEnd - start);
        Caret = Anchor = start;
        return true;
    }

    private static int WordStart(StringBuilder text, int index)
    {
        while (index > 0 && char.IsWhiteSpace(text[index - 1]))
            index--;
        while (index > 0 && !char.IsWhiteSpace(text[index - 1]))
            index--;
        return index;
    }

    private static int WordEnd(StringBuilder text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
            index++;
        while (index < text.Length && !char.IsWhiteSpace(text[index]))
            index++;
        return index;
    }

    private static void CopyToClipboard(string value)
    {
        if (!string.IsNullOrEmpty(value))
            MyVRage.Platform.System.Clipboard = value;
    }

    /// <summary>Same as the game's textbox: the clipboard is read on an STA thread, line breaks are dropped.</summary>
    private static string PasteFromClipboard()
    {
        string value = null;
        var thread = new Thread(() =>
        {
            try
            {
                value = MyVRage.Platform.System.Clipboard;
            }
            catch (Exception)
            {
                value = null;
            }
        });

        // The clipboard needs an STA thread on Windows, other platforms don't have apartments
        if (Environment.OSVersion.Platform == PlatformID.Win32NT)
        {
#pragma warning disable CA1416
            thread.SetApartmentState(ApartmentState.STA);
#pragma warning restore CA1416
        }

        thread.Start();
        thread.Join();
        return value?.Replace("\r", "").Replace("\n", "");
    }
}
