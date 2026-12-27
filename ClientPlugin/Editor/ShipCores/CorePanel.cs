using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.UI;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace ClientPlugin.Editor.ShipCores;

/// <summary>
/// The Ship Core Framework's core and limits of the focused grid's group, in a panel under the grids panel while the
/// editor is open on a world that runs the mod, with what the block in hand would add (<see cref="HandCheck"/>).
/// Admins can turn the limits off for themselves with the game's Ignore PCU limits setting (<see cref="IgnorePcu"/>).
/// Nothing shows without the mod.
/// </summary>
public sealed class CorePanel
{
    private readonly Ui ui;
    private readonly Selection selection;
    private readonly Action<string, Color, int> showMessage;

    private CoreState state;
    private CoreCheck check;
    private readonly List<Row> pinned = new List<Row>();
    private readonly List<Row> rest = new List<Row>();
    private readonly List<CoreLimit> banned = new List<CoreLimit>();
    private float scroll;
    private MyCubeGrid classGrid;
    private bool classHadCore;

    // The limit whose row is under the cursor, by name, as each read of the group makes its limits again
    private string hoveredLimit;
    private List<(MySlimBlock Block, ScfBlockType Match)> hoveredMembers;
    private List<MySlimBlock> hoveredBlocks = new List<MySlimBlock>();
    private readonly Dictionary<string, Vector2> weightSizes = new Dictionary<string, Vector2>();
    private static readonly Color WeightBack = new Color(16, 20, 24, 200);

    private sealed class Row
    {
        public CoreLimit Limit;
        public Touch Touch;
        public double After => Limit.Current + (Touch?.Accepted ?? 0);
    }

    private sealed class Cap
    {
        public readonly string Name;
        public readonly double Current;
        public readonly double Max;
        public readonly double Added;
        public readonly double Accepted;
        public readonly int Failed;
        private readonly Func<double, string> format;

        public Cap(string name, double current, double max, double added, double accepted, int failed, Func<double, string> format = null)
        {
            Name = name;
            Current = current;
            Max = max;
            Added = added;
            Accepted = accepted;
            Failed = failed;
            this.format = format ?? (value => value.ToString("N0"));
        }

        public double After => Current + Accepted;
        public string Value => Max > 0 ? $"{format(After)} / {format(Max)}" : format(After);
        public string Delta => $"+{format(Added)}";
    }

    public CorePanel(Ui ui, Selection selection, Action<string, Color, int> showMessage)
    {
        this.ui = ui;
        this.selection = selection;
        this.showMessage = showMessage;
    }

    private static readonly Color Track = new Color(16, 20, 24, 200);

    /// <summary>Once per frame, before anything is drawn.</summary>
    public void Update(MyCubeGrid focus)
    {
        state = CoreLimits.Of(focus);
        BlockMarks.Update(state);
        check = HandCheck.Current;
        if (state == null || check == null || !state.GroupGrids.Contains(check.Grid))
            check = null;

        pinned.Clear();
        rest.Clear();
        banned.Clear();
        if (state == null)
            return;

        foreach (var limit in state.Limits)
        {
            var touch = check?.TouchOf(limit);
            if (touch != null)
            {
                pinned.Add(new Row { Limit = limit, Touch = touch });
                continue;
            }

            if (limit.Hidden)
                continue;
            if (limit.State == LimitState.None)
            {
                banned.Add(limit);
                continue;
            }

            if (limit.OnlyNearLimit && limit.Current < limit.Max * 0.8)
                continue;
            rest.Add(new Row { Limit = limit });
        }

        rest.Sort((a, b) => Urgency(a.Limit).CompareTo(Urgency(b.Limit)) is var order && order != 0 ? order : Ratio(b.Limit).CompareTo(Ratio(a.Limit)));

        // A core placed on a grid without one makes it that class
        if (classGrid == focus && !classHadCore && state.HasCore)
            showMessage($"{focus.DisplayName} is now {CoreText.Article(state.ClassName)}", Theme.Accent, 4000);
        classGrid = focus;
        classHadCore = state.HasCore;
    }

    private static int Urgency(CoreLimit limit) => limit.State switch
    {
        LimitState.Over => 0,
        LimitState.Full => 1,
        LimitState.Used => 2,
        _ => 3,
    };

    private static double Ratio(CoreLimit limit) => limit.Max > 0 ? limit.Current / limit.Max : 0;

    private static Color ColorOf(LimitState limitState) => limitState switch
    {
        LimitState.Over => Theme.Bad,
        LimitState.Full => Theme.Warning,
        _ => Theme.Text,
    };

    private static Color CapColor(double value, double max) => max <= 0 ? Theme.Text : value > max ? Theme.Bad : value >= max * 0.9 ? Theme.Warning : Theme.Text;

    private static Color FillColor(LimitState limitState) => limitState switch
    {
        LimitState.Over => Theme.Bad,
        LimitState.Full => Theme.Warning,
        _ => Theme.AccentDim,
    };

    /// <summary>How full a limit is, with what a placement adds over it in a lighter colour.</summary>
    private void Bar(RectangleF rect, double current, double added, double max)
    {
        ui.Fill(rect, Track);
        if (max <= 0)
        {
            if (current + added > 1e-6)
                ui.Fill(rect, Theme.Bad);
            return;
        }

        var now = (float)(Math.Min(current, max) / max);
        var after = (float)(Math.Min(current + added, max) / max);
        ui.Fill(new RectangleF(rect.X, rect.Y, rect.Width * now, rect.Height), FillColor(CoreLimits.StateOf(current, max)));
        if (after > now)
            ui.Fill(new RectangleF(rect.X + rect.Width * now, rect.Y, rect.Width * (after - now), rect.Height), FillColor(CoreLimits.StateOf(current + added, max)) * 0.55f);
        if (current + added > max + 1e-6)
            ui.Fill(new RectangleF(rect.Right - ui.Px(2), rect.Y - ui.Px(2), ui.Px(2), rect.Height + ui.Px(4)), Theme.Bad);
    }

    private static string Value(double current, double max) => $"{CoreText.Number(current)} / {CoreText.Number(max)}";

    private static string Delta(double added) => $"+{CoreText.Number(added)}";

    /// <summary>The widths of the value and added columns of the limit rows, to line them up.</summary>
    private (float Value, float Delta) ColumnsOf(IEnumerable<Row> rows)
    {
        float value = 0, delta = 0;
        foreach (var row in rows)
        {
            value = Math.Max(value, ui.MeasureText(Value(row.After, row.Limit.Max)).X);
            if (row.Touch != null)
                delta = Math.Max(delta, ui.MeasureText(Delta(row.Touch.Added)).X);
        }

        return (value, delta);
    }

    /// <summary>"1 over · 3 full", right-aligned at <paramref name="right"/>, or "within limits".</summary>
    private void Tally(Vector2 right)
    {
        var over = state.Over;
        var full = state.Full;
        const MyGuiDrawAlignEnum align = MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER;
        if (over == 0 && full == 0)
        {
            ui.Label(right, "within limits", Theme.TextFaint, align);
            return;
        }

        var x = right.X;
        if (full > 0)
        {
            var text = $"{full} full";
            ui.Label(new Vector2(x, right.Y), text, Theme.Warning, align);
            x -= ui.MeasureText(text).X;
        }

        if (over > 0 && full > 0)
        {
            ui.Label(new Vector2(x, right.Y), " · ", Theme.TextFaint, align);
            x -= ui.MeasureText(" · ").X;
        }

        if (over > 0)
            ui.Label(new Vector2(x, right.Y), $"{over} over", Theme.Bad, align);
    }

    private float SmallLine => ui.MeasureText("Ag", Theme.SmallTextScale).Y + ui.Px(4);

    /// <summary>
    /// The messages about the whole group: no core, limits off, what the placement makes of the grid. An admin's own
    /// bypass shows in the Ignore limits box instead.
    /// </summary>
    private List<(string Text, Color Color)> Messages()
    {
        var messages = new List<(string, Color)>();
        if (!state.HasCore)
            messages.Add(($"Grids without a core get the {state.ClassName} limits.", Theme.TextDim));
        if (state.Deactivated)
            messages.Add(("Limits are off: the group is deactivated.", Theme.Warning));
        if (state.MinBlocks > 0 && state.Blocks < state.MinBlocks && state.Punishes)
            messages.Add(($"Below {state.MinBlocks:N0} blocks, the core shuts off the blocks its limits cover.", Theme.Warning));
        if (check?.MakesClass != null && state.Enforced)
            messages.Add(($"Placing it makes this grid {CoreText.Article(check.MakesClass)}.", Theme.Accent));

        var core = check?.CoreRefusal ?? Refusal.None;
        if (core.Kind == RefusalKind.CoreTurn)
            messages.Add(("Must be turned the same way as the main core", Theme.Bad));
        else if (core.Kind == RefusalKind.CoreClass)
            messages.Add(($"Won't be placed: the grid has {CoreText.Article(core.Other)} core", Theme.Bad));
        else if (core.Kind == RefusalKind.BackupCores)
            messages.Add(($"Won't be placed: limit of {core.Max:N0} backup cores reached", Theme.Bad));
        return messages;
    }

    /// <summary>Words wrapped to lines no wider than <paramref name="width"/>.</summary>
    private List<string> Wrap(string text, float width, float scale)
    {
        var lines = new List<string>();
        var line = string.Empty;
        foreach (var word in text.Split(' '))
        {
            var candidate = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && ui.MeasureText(candidate, scale).X > width)
            {
                lines.Add(line);
                line = word;
            }
            else
            {
                line = candidate;
            }
        }

        if (line.Length > 0)
            lines.Add(line);
        return lines;
    }

    private CoreState tipState;
    private string classTip;

    /// <summary>The class's own numbers, for the class box's tooltip: speed limit, minimum blocks, backups, stat changes.</summary>
    private string ClassTip()
    {
        if (tipState == state)
            return classTip;

        tipState = state;
        var lines = new List<string>();
        if (ScfApi.TryGetMaxSpeed(state.Grid.EntityId) is { } speed && speed > 0)
            lines.Add($"Speed limit: {speed:0} m/s");
        if (state.MinBlocks > 0)
            lines.Add($"At least {state.MinBlocks:N0} blocks");
        if (state.HasCore && state.MaxBackupCores > 0)
            lines.Add($"Up to {state.MaxBackupCores:N0} backup cores");
        if (state.Mobility == 0)
            lines.Add("Stations only");
        else if (state.Mobility == 1)
            lines.Add("Ships only");

        if (ScfApi.TryGetModifiers(state.Grid.EntityId) is { } modifiers)
        {
            foreach (var (name, value) in new[]
                     {
                         ("Thruster force", modifiers.ThrusterForce), ("Thruster efficiency", modifiers.ThrusterEfficiency), ("Gyro force", modifiers.GyroForce),
                         ("Gyro efficiency", modifiers.GyroEfficiency), ("Power output", modifiers.PowerProducersOutput), ("Assembler speed", modifiers.AssemblerSpeed),
                         ("Refinery speed", modifiers.RefineSpeed), ("Refinery yield", modifiers.RefineEfficiency), ("Drill yield", modifiers.DrillHarvestMultiplier),
                     })
            {
                if (value > 0 && Math.Abs(value - 1f) > 1e-3f)
                    lines.Add($"{name} \u00d7{CoreText.Number(value)}");
            }
        }

        classTip = string.Join("\n", lines);
        return classTip;
    }

    private string BannedText => banned.Count == 0 ? null : $"Not allowed on {CoreText.Article(state.ClassName)}: {string.Join(", ", banned.Select(limit => limit.Name))}";

    private string Tip(CoreLimit limit)
    {
        var lines = new List<string> { limit.Name };
        if (limit.HasDirections)
            lines.Add($"Must face {CoreText.Directions(limit.Directions)}, as the main core faces");
        if (limit.HasBudgets)
            lines.Add(BudgetText(limit));
        lines.Add($"Over the limit, extra blocks are {limit.PunishmentText}");
        lines.Add("Click: select these blocks");
        return string.Join("\n", lines);
    }

    private string OverNote(CoreLimit limit) => $"Over by {CoreText.Number(limit.Current - limit.Max)}: extra blocks are {limit.PunishmentText}";

    /// <summary>"Facing one way: at most 4", or each direction's own most with what faces it now.</summary>
    private static string BudgetText(CoreLimit limit)
    {
        var directions = Enum.GetValues(typeof(CoreDirection)).Cast<CoreDirection>().Where(direction => direction != CoreDirection.Any && limit.MaxFor(direction) >= 0).ToList();
        if (limit.Budgets.Count == 0)
            return $"Facing one way: at most {CoreText.Number(limit.MaxPerDirection)}";
        return "Facing: " + string.Join(", ", directions.Select(direction =>
            $"{CoreText.Direction(direction)} {CoreText.Number(limit.PerDirection[(int)direction])} / {CoreText.Number(limit.MaxFor(direction))}"));
    }

    /// <summary>Outlines the blocks that count toward the limit whose row is under the cursor.</summary>
    public void DrawWorld(ScreenLines lines)
    {
        if (HoveredBlocks().Count > 0)
            Overlay.DrawFound(lines, hoveredBlocks, 1f);
    }

    /// <summary>
    /// Over each block of the hovered limit, what it counts toward the limit. Nearer marks go first, and a mark that
    /// would overlap one already drawn is left out.
    /// </summary>
    public void DrawWeights()
    {
        if (HoveredBlocks().Count == 0)
            return;

        var marks = new List<(Vector2 At, double Depth, string Text)>();
        var screen = ui.Screen;
        foreach (var (block, match) in hoveredMembers)
        {
            if (!SlimBlocks.IsLive(block))
                continue;

            block.ComputeWorldCenter(out var center);
            var depth = Screen3D.Depth(center);
            if (depth <= 0 || !Screen3D.TryProject(center, out var at) || at.X < screen.X || at.Y < screen.Y || at.X > screen.Right || at.Y > screen.Bottom)
                continue;
            marks.Add((at, depth, "+" + CoreText.Number(match.CountWeight)));
        }

        marks.Sort((a, b) => a.Depth.CompareTo(b.Depth));
        var drawn = new List<RectangleF>();
        var pad = ui.Px(3);
        foreach (var (at, _, text) in marks)
        {
            if (!weightSizes.TryGetValue(text, out var size))
                weightSizes[text] = size = ui.MeasureText(text, Theme.SmallTextScale);

            var rect = new RectangleF(at.X - size.X / 2 - pad, at.Y - size.Y / 2, size.X + 2 * pad, size.Y);
            if (drawn.Any(each => each.X < rect.Right && rect.X < each.Right && each.Y < rect.Bottom && rect.Y < each.Bottom))
                continue;

            drawn.Add(rect);
            ui.Fill(rect, WeightBack);
            ui.Label(at, text, Overlay.FindColor, MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, float.PositiveInfinity, Theme.SmallTextScale);
        }
    }

    private List<MySlimBlock> HoveredBlocks()
    {
        var limit = hoveredLimit == null ? null : state?.Limits.FirstOrDefault(each => each.Name == hoveredLimit);
        var members = limit == null ? null : CorePass.Members(state, limit);
        if (members != hoveredMembers)
        {
            hoveredMembers = members;
            hoveredBlocks = members?.Select(member => member.Block).ToList() ?? new List<MySlimBlock>();
        }

        hoveredBlocks.RemoveAll(block => !SlimBlocks.IsLive(block));
        return hoveredBlocks;
    }

    private void SelectBlocksOf(CoreLimit limit)
    {
        var blocks = state.GroupGrids.SelectMany(grid => grid.GetBlocks()).Where(block => limit.WeightOf(block.BlockDefinition.Id) > 0).ToList();
        if (blocks.Count == 0)
        {
            showMessage($"No blocks count toward {limit.Name}", Theme.Accent, 2500);
            return;
        }

        selection.Set(blocks);
        showMessage($"Selected {Counts.Blocks(blocks.Count)} that count toward {limit.Name}", Theme.Accent, 2500);
    }

    private static bool Clicked => MyInput.Static.IsNewLeftMousePressed();

    private float RowHeight => ui.Px(24);
    private float ToggleHeight => ui.Px(26);
    private float NoteHeight => SmallLine;
    private const int MaxListRows = 12;

    /// <summary>The panel's height for a width, 0 while it doesn't show: without the mod or a grid in focus.</summary>
    public float Height(float width)
    {
        if (state == null)
            return 0;

        var pad = ui.Px(10);
        var height = ui.Px(30) + ui.Px(34) + (IgnorePcu.Shown ? ToggleHeight : 0) + Messages().Count * SmallLine + Caps().Count * ui.Px(26) + CapNotes() * SmallLine + ui.Px(30);
        height += Math.Min(ListHeight(), MaxListRows * RowHeight);
        if (BannedText != null)
            height += ui.Px(6) + Wrap(BannedText, width - 2 * pad, Theme.SmallTextScale).Count * SmallLine;
        return height + pad;
    }

    private int CapNotes() => check == null || !state.Enforced ? 0 : (check.BlocksFailed > 0 ? 1 : 0) + (check.PcuFailed > 0 ? 1 : 0) + (check.MassFailed > 0 ? 1 : 0);

    /// <summary>Blocks and PCU, and mass when the class has a mass cap.</summary>
    private List<Cap> Caps()
    {
        var accepted = check?.Attempts.Where(attempt => !attempt.Result.Refused).ToList();
        var caps = new List<Cap>
        {
            new Cap("Blocks", state.Blocks, state.MaxBlocks, check?.AddBlocks ?? 0, accepted?.Count ?? 0, check?.BlocksFailed ?? 0),
            new Cap("PCU", state.Pcu, state.MaxPcu, check?.AddPcu ?? 0, accepted?.Sum(attempt => attempt.Definition.PCU) ?? 0, check?.PcuFailed ?? 0),
        };
        if (state.MaxMass > 0)
            caps.Add(new Cap("Mass", state.Mass, state.MaxMass, check?.AddMass ?? 0, accepted?.Sum(attempt => (double)attempt.Definition.Mass) ?? 0, check?.MassFailed ?? 0, CoreText.Mass));
        return caps;
    }

    private float ListHeight() => pinned.Concat(rest).Sum(row => RowHeight + (RowNote(row).Text.Length > 0 ? NoteHeight : 0));

    private (string Text, Color Color) RowNote(Row row)
    {
        if (row.Touch != null && state.Enforced)
        {
            var note = row.Touch.Note(state, check.Total);
            if (note.Length > 0)
                return (note, Theme.Bad);
        }

        return row.Touch == null && row.Limit.State == LimitState.Over ? (OverNote(row.Limit), Theme.Bad) : (string.Empty, Theme.Text);
    }

    public void Draw(RectangleF area)
    {
        hoveredLimit = null;
        if (state == null || area.Height <= 0)
            return;

        ui.Panel(area);
        var pad = ui.Px(10);
        var left = area.X + pad;
        var right = area.Right - pad;
        ui.Caption(new Vector2(left, area.Y + ui.Px(17)), "Ship core");

        // The class, and how many cores the group has
        var y = area.Y + ui.Px(30);
        var classBox = new RectangleF(left, y, right - left, ui.Px(30));
        ui.Fill(classBox, Theme.Pane);
        ui.Label(new Vector2(classBox.X + ui.Px(8), classBox.Center.Y), state.ClassName, Theme.TextBright, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER,
            classBox.Width * 0.6f, Theme.TextScale * 1.15f);
        ui.Label(new Vector2(classBox.Right - ui.Px(8), classBox.Center.Y), state.CoreText, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        if (ui.IsHovered(classBox) && ClassTip().Length > 0)
            ui.Hint(ClassTip());
        y += ui.Px(34);

        if (IgnorePcu.Shown)
        {
            var on = IgnorePcu.On;
            var hint = IgnorePcu.Allowed
                ? "Uses Ignore PCU limits to toggle limit enforcement"
                : "Uses Ignore PCU limits to toggle limit enforcement. Offline worlds allow it in experimental mode only";
            var toggled = ui.Checkbox(new RectangleF(left, y, right - left, ToggleHeight - ui.Px(4)), "Ignore limits", on, hint, IgnorePcu.Allowed, on ? Theme.Warning : null);
            if (toggled != on)
                IgnorePcu.Set(toggled);
            y += ToggleHeight;
        }

        foreach (var (text, color) in Messages())
        {
            ui.Label(new Vector2(left + ui.Px(2), y + SmallLine / 2), text, color, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, right - left, Theme.SmallTextScale);
            y += SmallLine;
        }

        var caps = Caps();
        var nameWidth = caps.Max(cap => ui.MeasureText(cap.Name).X) + ui.Px(10);
        var valueWidth = caps.Max(cap => ui.MeasureText(cap.Value).X);
        var deltaWidth = check == null ? 0 : caps.Max(cap => ui.MeasureText(cap.Delta).X) + ui.Px(12);
        foreach (var cap in caps)
            y = CapRow(left, right, y, cap, nameWidth, valueWidth, deltaWidth);

        // The block limits: what the placement touches first, then by how close each is to its limit
        var header = y + ui.Px(15);
        ui.Caption(new Vector2(left, header), "Block limits");
        Tally(new Vector2(right, header));
        y += ui.Px(30);

        var rows = pinned.Concat(rest).ToList();
        var columns = ColumnsOf(rows);
        var listHeight = Math.Min(ListHeight(), MaxListRows * RowHeight);
        var viewport = new RectangleF(area.X + ui.Px(4), y, area.Width - ui.Px(8), listHeight);
        scroll = ui.Scroll(viewport, scroll, ListHeight(), RowHeight * 2);
        using (ui.Clip(viewport))
        {
            var rowY = viewport.Y - scroll;
            foreach (var row in rows)
            {
                var note = RowNote(row);
                var height = RowHeight + (note.Text.Length > 0 ? NoteHeight : 0);
                if (rowY + height >= viewport.Y && rowY <= viewport.Bottom)
                    LimitRow(new RectangleF(viewport.X, rowY, viewport.Width, height), row, note, left, right, columns);
                rowY += height;
            }
        }

        y += listHeight;
        if (BannedText == null)
            return;

        y += ui.Px(6);
        foreach (var line in Wrap(BannedText, right - left, Theme.SmallTextScale))
        {
            ui.Label(new Vector2(left, y + SmallLine / 2), line, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, float.PositiveInfinity, Theme.SmallTextScale);
            y += SmallLine;
        }
    }

    private float CapRow(float left, float right, float y, Cap cap, float nameWidth, float valueWidth, float deltaWidth)
    {
        var center = y + ui.Px(13);
        ui.Label(new Vector2(left, center), cap.Name, Theme.TextDim, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER);
        var barLeft = left + nameWidth;
        var barRight = right - valueWidth - deltaWidth - ui.Px(8);
        Bar(new RectangleF(barLeft, center - ui.Px(3), barRight - barLeft, ui.Px(6)), cap.Current, cap.Accepted, cap.Max);
        if (check != null)
            ui.Label(new Vector2(right - valueWidth - ui.Px(12), center), cap.Delta, Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        ui.Label(new Vector2(right, center), cap.Value, CapColor(cap.After, cap.Max), MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        y += ui.Px(26);
        if (cap.Failed > 0 && state.Enforced)
        {
            var note = check.Total == 1 ? "Won't be placed" : $"{cap.Failed} of {check.Total} won't be placed";
            ui.Label(new Vector2(barLeft, y + SmallLine / 2 - ui.Px(4)), note, Theme.Bad, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, float.PositiveInfinity, Theme.SmallTextScale);
            y += SmallLine;
        }

        return y;
    }

    private void LimitRow(RectangleF rect, Row row, (string Text, Color Color) note, float left, float right, (float Value, float Delta) columns)
    {
        var hovered = ui.IsHovered(rect);
        if (hovered)
            ui.Fill(rect, Theme.ButtonHover);
        if (row.Touch != null)
            ui.Fill(new RectangleF(rect.X, rect.Y, ui.Px(2), rect.Height), Theme.Accent);

        var limit = row.Limit;
        var center = rect.Y + RowHeight / 2;
        var barRight = right - columns.Value - ui.Px(8);
        var barLeft = barRight - ui.Px(64);
        var deltaRight = barLeft - ui.Px(8);
        var nameRight = row.Touch != null ? deltaRight - columns.Delta - ui.Px(8) : deltaRight;
        var nameColor = row.Touch == null && limit.State == LimitState.Over ? Theme.Bad : row.Touch == null && limit.State == LimitState.Unused ? Theme.TextDim : Theme.Text;
        ui.Label(new Vector2(left, center), limit.Name, nameColor, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, nameRight - left);
        if (row.Touch != null)
            ui.Label(new Vector2(deltaRight, center), Delta(row.Touch.Added), Theme.Accent, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        Bar(new RectangleF(barLeft, center - ui.Px(3), barRight - barLeft, ui.Px(6)), limit.Current, row.Touch?.Accepted ?? 0, limit.Max);
        ui.Label(new Vector2(right, center), Value(row.After, limit.Max), ColorOf(CoreLimits.StateOf(row.After, limit.Max)), MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        if (note.Text.Length > 0)
            ui.Label(new Vector2(left + ui.Px(8), rect.Y + RowHeight + NoteHeight / 2 - ui.Px(3)), note.Text, note.Color, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER,
                right - left - ui.Px(8), Theme.SmallTextScale);

        if (!hovered)
            return;

        hoveredLimit = limit.Name;
        ui.Hint(Tip(limit));
        if (Clicked)
            SelectBlocksOf(limit);
    }
}
