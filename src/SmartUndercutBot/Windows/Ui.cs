using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Windows;

/// <summary>
/// The dashboard's building blocks: one set of colors, spacing, tiles and small charts,
/// so every tab reads the same way.
/// </summary>
internal static class Ui
{
    // Chart colors, always used in this order. Checked for color-blind separation and for
    // contrast against the panel color.
    public static readonly Vector4 Blue = Rgb(0x338CED);
    public static readonly Vector4 Orange = Rgb(0xE76624);
    public static readonly Vector4 Aqua = Rgb(0x00A888);
    // A loss is the opposite pole of a gain, never just another series.
    public static readonly Vector4 Loss = Rgb(0xEB6263);
    // State. Never shown without words next to it.
    public static readonly Vector4 Good = Rgb(0x53C556);
    public static readonly Vector4 Warning = Rgb(0xFBB315);
    public static readonly Vector4 Critical = Rgb(0xF0787A);
    public static readonly Vector4 Text = Rgb(0xEFEFEF);
    public static readonly Vector4 Muted = Rgb(0xA6A6A6);
    private static readonly Vector4 PanelColor = new(1f, 1f, 1f, 0.045f);
    public static readonly Vector4 Line = Rgb(0x474747);

    public static float Scale => ImGuiHelpers.GlobalScale;

    private static Vector4 Rgb(uint value) =>
        new((value >> 16 & 255) / 255f, (value >> 8 & 255) / 255f, (value & 255) / 255f, 1f);

    // ---- Text ----------------------------------------------------------------

    public static string Gil(long value) => value.ToString("N0", CultureInfo.CurrentCulture);
    public static string Gil(ulong value) => value.ToString("N0", CultureInfo.CurrentCulture);
    public static string Gil(decimal value) => decimal.Truncate(value).ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>Short form for charts and tight places: 1.24M, 312K, 940.</summary>
    public static string Short(long value) => Math.Abs((double)value) switch
    {
        >= 999_500_000 => (value / 1e9).ToString("0.##", CultureInfo.CurrentCulture) + "B",
        >= 999_500 => (value / 1e6).ToString("0.##", CultureInfo.CurrentCulture) + "M",
        >= 10_000 => (value / 1e3).ToString("0", CultureInfo.CurrentCulture) + "K",
        _ => value.ToString("N0", CultureInfo.CurrentCulture),
    };

    /// <summary>A length of time in its two largest units at most: 3 d 4 h, 42 min.</summary>
    public static string Span(TimeSpan span) => span < TimeSpan.FromMinutes(1) ? "under a minute"
        : span.TotalHours < 1 ? $"{span.TotalMinutes:N0} min"
        : span.TotalDays < 1 ? span.Minutes == 0 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalHours} h {span.Minutes} min"
        : span.Hours == 0 ? $"{(int)span.TotalDays} d" : $"{(int)span.TotalDays} d {span.Hours} h";

    public static string Ago(DateTimeOffset at, DateTimeOffset now) =>
        now - at < TimeSpan.FromMinutes(1) ? "just now" : $"{Span(now - at)} ago";

    public static string Until(DateTimeOffset at, DateTimeOffset now) =>
        at <= now ? "now" : at - now < TimeSpan.FromMinutes(1) ? $"in {(at - now).TotalSeconds:N0} s" : $"in {Span(at - now)}";

    /// <summary>Date and time, without the year: 21 Dec 3:40 PM.</summary>
    public static string When(DateTimeOffset at) => $"{at.LocalDateTime:d MMM} {at.LocalDateTime:t}";

    public static string Days(decimal? days) => days is not { } value ? "-" : value >= 100 ? "100+ d" : $"{value:N1} d";
    public static string Item(string name, bool highQuality) => highQuality ? name + " HQ" : name;

    /// <summary>A length of time counted in days: hours and minutes while it is short, then 3.2 d.</summary>
    public static string Age(decimal days) => days < 2 ? Span(TimeSpan.FromDays((double)days)) : Days(days);

    public static void Wrapped(string text, Vector4? color = null) =>
        ImGui.TextColored(color ?? Text, Broken(text, ImGui.GetContentRegionAvail().X));

    // ImGui also breaks lines after a comma, which would tear 602,710 in two.
    private static readonly Dictionary<(string Text, int Width), string> BrokenLines = [];

    /// <summary>The text with line breaks at spaces, so that no line is wider than this.</summary>
    public static string Broken(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
            return text;
        if (BrokenLines.TryGetValue((text, (int)width), out var known))
            return known;
        var made = new System.Text.StringBuilder(text.Length + 8);
        foreach (var line in text.Split('\n'))
        {
            var start = made.Append(made.Length > 0 ? "\n" : string.Empty).Length;
            foreach (var word in line.Split(' '))
            {
                var before = made.Length;
                made.Append(before > start ? " " : string.Empty).Append(word);
                if (before == start || ImGui.CalcTextSize(made.ToString(start, made.Length - start)).X <= width)
                    continue;
                made[before] = '\n';
                start = before + 1;
            }
        }
        if (BrokenLines.Count > 300)
            BrokenLines.Clear();
        return BrokenLines[(text, (int)width)] = made.ToString();
    }

    /// <summary>A hint on the last drawn item, wrapped to a readable width.</summary>
    public static void Tip(string text)
    {
        if (text.Length == 0 || !ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            return;
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(Broken(text, 420 * Scale));
        ImGui.EndTooltip();
    }

    /// <summary>A small question mark that explains what stands before it.</summary>
    public static void Help(string text)
    {
        ImGui.SameLine();
        ImGui.TextColored(Muted, "(?)");
        Tip(text);
    }

    /// <summary>Starts a group: its name, and a thin line that runs as far as the group is wide.</summary>
    public static void Heading(string text, string? help = null, float width = 0)
    {
        ImGui.Dummy(new Vector2(0, 5 * Scale));
        var start = ImGui.GetCursorScreenPos().X;
        var end = start + (width > 0 ? width : ImGui.GetContentRegionAvail().X);
        ImGui.TextColored(Text, text);
        if (help is not null)
            Help(help);
        ImGui.SameLine();
        var at = ImGui.GetCursorScreenPos() + new Vector2(2 * Scale, MathF.Round(ImGui.GetTextLineHeight() / 2));
        if (at.X < end)
            ImGui.GetWindowDrawList().AddLine(at, at with { X = end }, ImGui.GetColorU32(Line), Scale);
        ImGui.NewLine();
    }

    /// <summary>A colored dot and the words that say what it means.</summary>
    public static void State(Vector4 color, string text, bool wrap = true)
    {
        var height = ImGui.GetTextLineHeight();
        var at = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddCircleFilled(at + new Vector2(5 * Scale, height / 2 + Scale), 4 * Scale, ImGui.GetColorU32(color));
        ImGui.Dummy(new Vector2(10 * Scale, height));
        ImGui.SameLine();
        if (wrap)
            Wrapped(text);
        else
            ImGui.TextUnformatted(text);
    }

    // ---- Fields --------------------------------------------------------------

    // What is being typed counts once the field is left: half a number is not a setting.
    // The field left last is remembered as well, because a click can enter a field that is
    // drawn before the one it leaves.
    private static (uint Id, double Number, string Text) draft, left;

    /// <summary>A whole number, with its unit written after it. True once it has been changed.</summary>
    public static bool Whole(string label, int value, int least, int most, string unit, out int result)
    {
        var id = ImGui.GetID(label);
        var shown = (int)Drafted(id, value);
        ImGui.InputInt(label, ref shown, 1, 10, unit.Length == 0 ? "%d" : $"%d {unit}", ImGuiInputTextFlags.AutoSelectAll);
        result = Math.Clamp(shown, least, most);
        return Finished(id, shown, string.Empty) && result != value;
    }

    /// <summary>A number that may have decimals. The format may add a unit, such as "%g d".</summary>
    public static bool Decimal(string label, decimal value, decimal least, decimal most, float step, string format, out decimal result)
    {
        var id = ImGui.GetID(label);
        var shown = (float)Drafted(id, (double)value);
        ImGui.InputFloat(label, ref shown, step, step * 5, format, ImGuiInputTextFlags.AutoSelectAll);
        result = float.IsFinite(shown) ? Math.Clamp(Math.Round((decimal)Math.Clamp(shown, (float)least, (float)most), 2), least, most) : value;
        return Finished(id, shown, string.Empty) && result != value;
    }

    /// <summary>An amount of gil, shown as 1,500,000 and typed in any of the usual ways, 1.5m included.</summary>
    public static bool Amount(string label, uint value, uint least, uint most, out uint result)
    {
        var id = ImGui.GetID(label);
        var shown = draft.Id == id ? draft.Text : left.Id == id ? left.Text : Gil((long)value);
        ImGui.InputText(label, ref shown, 24, ImGuiInputTextFlags.AutoSelectAll);
        result = AmountText.TryRead(shown, out var typed) ? (uint)Math.Clamp(typed, least, most) : value;
        return Finished(id, 0, shown) && result != value;
    }

    public static bool Words(string label, string value, int most, string hint, out string result)
    {
        var id = ImGui.GetID(label);
        result = draft.Id == id ? draft.Text : left.Id == id ? left.Text : value;
        ImGui.InputTextWithHint(label, hint, ref result, most, ImGuiInputTextFlags.AutoSelectAll);
        return Finished(id, 0, result) && result != value;
    }

    public static bool Choice<T>(string label, T value, IReadOnlyList<(T Value, string Name)> choices, out T result)
    {
        result = value;
        var at = 0;
        for (var i = 0; i < choices.Count; i++)
            if (EqualityComparer<T>.Default.Equals(choices[i].Value, value))
                at = i;
        if (!ImGui.BeginCombo(label, choices[at].Name))
            return false;
        for (var i = 0; i < choices.Count; i++)
            if (ImGui.Selectable(choices[i].Name, i == at))
                result = choices[i].Value;
        ImGui.EndCombo();
        return !EqualityComparer<T>.Default.Equals(result, value);
    }

    private static double Drafted(uint id, double value) => draft.Id == id ? draft.Number : left.Id == id ? left.Number : value;

    private static bool Finished(uint id, double number, string text)
    {
        if (ImGui.IsItemActive())
        {
            if (draft.Id != id)
                left = draft;
            draft = (id, number, text);
            return false;
        }
        if (draft.Id == id)
            draft = default;
        else if (left.Id == id)
            left = default;
        else
            return false;
        return ImGui.IsItemDeactivatedAfterEdit();
    }

    // ---- Panels --------------------------------------------------------------

    // Panels in one row are as tall as the tallest of them needed on the previous frame.
    private static readonly Dictionary<string, (float Height, float Needed)> Rows = [];
    private static string row = string.Empty;
    private static float stretched;

    public static void BeginRow(string id)
    {
        row = id;
        Rows[id] = (Rows.TryGetValue(id, out var last) && last.Needed > 0 ? last.Needed : 150 * Scale, 0);
    }

    public static void BeginPanel(string title, float width, string? help = null)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, PanelColor);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 6 * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 10) * Scale);
        ImGui.BeginChild($"{row}/{title}", new Vector2(width, Rows[row].Height), false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysUseWindowPadding);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();
        ImGui.TextColored(Muted, title);
        if (help is not null)
            Help(help);
        ImGui.Dummy(new Vector2(0, 2 * Scale));
    }

    public static void EndPanel()
    {
        var needed = ImGui.GetCursorPosY() + 8 * Scale - stretched;
        stretched = 0;
        Rows[row] = (Rows[row].Height, Math.Max(Rows[row].Needed, needed));
        ImGui.EndChild();
    }

    /// <summary>
    /// The height for the last thing in a panel that may be as tall as there is room for. The panel
    /// itself asks for no more than the least, or its row could never become smaller again.
    /// </summary>
    public static float Rest(float least)
    {
        var rest = Rows[row].Height - ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y - 8 * Scale;
        stretched = Math.Max(0, rest - least);
        return least + stretched;
    }

    /// <summary>Small buttons in a row, one of them pressed.</summary>
    public static void Switch(IReadOnlyList<string> names, ref int chosen)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (i > 0)
                ImGui.SameLine(0, 2 * Scale);
            ImGui.PushStyleColor(ImGuiCol.Button, i == chosen ? Line : Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.Text, i == chosen ? Text : Muted);
            if (ImGui.SmallButton(names[i]))
                chosen = i;
            ImGui.PopStyleColor(2);
        }
    }

    /// <summary>The same on the title line of the panel that was just begun, against its right edge.</summary>
    public static void PanelSwitch(IReadOnlyList<string> names, ref int chosen)
    {
        var next = ImGui.GetCursorPos();
        var width = names.Sum(x => ImGui.CalcTextSize(x).X + ImGui.GetStyle().FramePadding.X * 2) + 2 * Scale * (names.Count - 1);
        ImGui.SetCursorPos(new Vector2(next.X + ImGui.GetContentRegionAvail().X - width, 10 * Scale));
        Switch(names, ref chosen);
        ImGui.SetCursorPos(next);
    }

    /// <summary>The width of one of several equal columns in the space that is left.</summary>
    public static float Column(int columns) =>
        (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X * (columns - 1)) / columns;

    // ---- Figures -------------------------------------------------------------

    /// <summary>One headline figure: what it is, the number, and a line that puts it in context.</summary>
    public static void Tile(string label, string value, string note, string tip, float width, bool lead = false, Vector4? color = null)
    {
        var scale = Scale;
        var font = ImGui.GetFontSize();
        var size = new Vector2(width, font * (lead ? 4.6f : 4.1f) + 18 * scale);
        var at = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton($"##tile-{label}", size);
        Tip(tip);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(at, at + size, ImGui.GetColorU32(PanelColor), 6 * scale);
        draw.PushClipRect(at, at + size, true);
        var text = at + new Vector2(12, 9) * scale;
        ImGui.AddText(draw, text, ImGui.GetColorU32(Muted), label);
        // Shrink a figure that would not fit instead of cutting off its digits.
        var large = font * (lead ? 1.9f : 1.45f);
        var room = width - 24 * scale;
        var needed = ImGui.CalcTextSize(value).X * large / font;
        if (needed > room)
            large *= room / needed;
        ImGui.AddText(draw, ImGui.GetFont(), large, text + new Vector2(0, font * 1.25f), ImGui.GetColorU32(color ?? Text), value);
        ImGui.AddText(draw, new Vector2(text.X, at.Y + size.Y - font - 9 * scale), ImGui.GetColorU32(Muted), note);
        draw.PopClipRect();
    }

    /// <summary>A large figure, with a few words beside it or, where there is no room, below it.</summary>
    public static void Headline(string value, string note, Vector4? noteColor = null)
    {
        var font = ImGui.GetFontSize();
        var large = font * 1.6f;
        var at = ImGui.GetCursorScreenPos();
        var width = ImGui.CalcTextSize(value).X * large / font;
        var beside = width + 10 * Scale + ImGui.CalcTextSize(note).X <= ImGui.GetContentRegionAvail().X;
        ImGui.Dummy(new Vector2(width, large));
        ImGui.AddText(ImGui.GetWindowDrawList(), ImGui.GetFont(), large, at, ImGui.GetColorU32(Text), value);
        if (note.Length == 0)
            return;
        if (beside)
        {
            ImGui.SameLine(0, 10 * Scale);
            // On one base line with the figure.
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (large - font) * 0.8f);
        }
        Wrapped(note, noteColor ?? Muted);
    }

    public readonly record struct Part(string Name, ulong Value, string Detail);

    /// <summary>
    /// How one amount splits up: a thin bar, and under it every part with its name and
    /// figure, so the colors never have to carry the meaning alone.
    /// </summary>
    public static void Split(IReadOnlyList<Part> parts)
    {
        ReadOnlySpan<Vector4> colors = [Blue, Orange, Aqua];
        var scale = Scale;
        var total = parts.Sum(x => (double)x.Value);
        var width = ImGui.GetContentRegionAvail().X;
        var at = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var height = 10 * scale;
        ImGui.Dummy(new Vector2(width, height + 4 * scale));
        var shown = parts.Count(x => x.Value > 0);
        var x0 = at.X;
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].Value == 0 || total <= 0)
                continue;
            var length = (float)(parts[i].Value / total) * (width - 2 * scale * (shown - 1));
            draw.AddRectFilled(new(x0, at.Y), new(x0 + Math.Max(length, scale), at.Y + height), ImGui.GetColorU32(colors[i % colors.Length]), 3 * scale);
            x0 += length + 2 * scale;
        }
        for (var i = 0; i < parts.Count; i++)
        {
            Key(parts[i].Name, colors[i % colors.Length]);
            if (parts[i].Detail.Length > 0)
                Tip(parts[i].Detail);
            Right($"{Gil(parts[i].Value)}   {(total <= 0 ? 0 : parts[i].Value / total * 100):N0}%");
        }
    }

    /// <summary>The name of something that is drawn in a color, with that color before it.</summary>
    public static void Key(string name, Vector4 color)
    {
        var at = ImGui.GetCursorScreenPos();
        var font = ImGui.GetTextLineHeight();
        ImGui.GetWindowDrawList().AddRectFilled(at + new Vector2(0, font * 0.25f), at + new Vector2(font * 0.6f, font * 0.85f),
            ImGui.GetColorU32(color), 2 * Scale);
        ImGui.Dummy(new Vector2(font * 0.6f, font));
        ImGui.SameLine();
        ImGui.TextUnformatted(name);
    }

    /// <summary>Text against the right edge of the line that was just started.</summary>
    public static void Right(string text, Vector4? color = null)
    {
        ImGui.SameLine();
        Figure(text, color);
    }

    /// <summary>Text against the right edge of the column.</summary>
    public static void Figure(string text, Vector4? color = null)
    {
        var free = ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X;
        if (free > 0)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + free);
        ImGui.TextColored(color ?? Text, text);
    }

    public readonly record struct Bar(string Label, long? Value, string Tip);

    /// <summary>Gains and losses by day around one baseline. A day without a value stays empty.</summary>
    public static void Bars(string id, IReadOnlyList<Bar> bars, float height)
    {
        var scale = Scale;
        var font = ImGui.GetTextLineHeight();
        var size = new Vector2(Math.Max(120 * scale, ImGui.GetContentRegionAvail().X), height);
        var at = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        var values = bars.Where(x => x.Value is not null).Select(x => x.Value!.Value).ToArray();
        if (values.Length == 0 || bars.Count == 0)
        {
            ImGui.AddText(draw, at + new Vector2(0, height / 2 - font), ImGui.GetColorU32(Muted), "Fills in as sales are recorded.");
            return;
        }
        var step = ChartScale.Step(Math.Max(Math.Max(0, values.Max()) - (double)Math.Min(0, values.Min()), 3));
        var top = Math.Ceiling(Math.Max(0, values.Max()) / step) * step;
        var bottom = Math.Floor(Math.Min(0, values.Min()) / step) * step;
        if (top <= bottom)
            top = bottom + step;
        var axis = ImGui.CalcTextSize(Short((long)top)).X;
        for (var tick = bottom; tick <= top + step / 2; tick += step)
            axis = Math.Max(axis, ImGui.CalcTextSize(Short((long)tick)).X);
        var left = at.X + axis + 8 * scale;
        var plotTop = at.Y + font / 2;
        var plotHeight = height - font * 2;
        float Y(double value) => plotTop + (float)((top - value) / (top - bottom)) * plotHeight;
        for (var tick = bottom; tick <= top + step / 2; tick += step)
        {
            var y = MathF.Round(Y(tick));
            draw.AddLine(new(left, y), new(at.X + size.X, y), ImGui.GetColorU32(Math.Abs(tick) < step / 2 ? Line : Line with { W = 0.45f }), scale);
            var label = Short((long)tick);
            ImGui.AddText(draw, new(at.X + axis - ImGui.CalcTextSize(label).X, y - font / 2), ImGui.GetColorU32(Muted), label);
        }
        var slot = (at.X + size.X - left) / bars.Count;
        var thick = Math.Min(slot - 2 * scale, 24 * scale);
        var mouse = ImGui.GetMousePos().X;
        var every = Math.Max(1, (int)MathF.Ceiling((ImGui.CalcTextSize(bars[0].Label).X + 10 * scale) / slot));
        for (var i = 0; i < bars.Count; i++)
        {
            var middle = left + slot * (i + 0.5f);
            var over = hovered && mouse >= left + slot * i && mouse < left + slot * (i + 1);
            if (over)
                draw.AddRectFilled(new(left + slot * i, plotTop), new(left + slot * (i + 1), plotTop + plotHeight), ImGui.GetColorU32(PanelColor));
            if (bars[i].Value is { } value && value != 0)
            {
                var edge = Y(value);
                var zero = Y(0);
                // Never thinner than a pixel, so a small day is not mistaken for an empty one.
                if (Math.Abs(edge - zero) < 1.5f * scale)
                    edge = zero - Math.Sign(value) * 1.5f * scale;
                draw.AddRectFilled(new(middle - thick / 2, Math.Min(edge, zero)), new(middle + thick / 2, Math.Max(edge, zero)),
                    ImGui.GetColorU32(value > 0 ? Blue : Loss), 3 * scale,
                    value > 0 ? ImDrawFlags.RoundCornersTop : ImDrawFlags.RoundCornersBottom);
            }
            if ((bars.Count - 1 - i) % every == 0)
                ImGui.AddText(draw, new(middle - ImGui.CalcTextSize(bars[i].Label).X / 2, at.Y + height - font), ImGui.GetColorU32(Muted), bars[i].Label);
            if (over)
                ImGui.SetTooltip(bars[i].Tip);
        }
    }

    /// <summary>How full something is, with the figure written on it.</summary>
    public static void Meter(float share, string text) =>
        ImGui.ProgressBar(Math.Clamp(share, 0f, 1f), new Vector2(-1, 0), text);
}
