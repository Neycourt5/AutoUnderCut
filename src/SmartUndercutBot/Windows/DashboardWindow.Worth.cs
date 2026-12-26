using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Windows;

/// <summary>Net worth over time, drawn alike on the Overview and under Results.</summary>
public sealed partial class DashboardWindow
{
    private const string WorthMeaning =
        "Your gil plus what your stock cost you. Buying stock does not change it, because gil only turns into stock. A sale moves it by " +
        "what it earned, and gil you spend on yourself lowers it. Stock of unknown cost counts at today's price.";

    private static readonly (string Name, TimeSpan Window)[] WorthRanges =
    [
        ("24 h", TimeSpan.FromHours(24)),
        ("7 days", TimeSpan.FromDays(7)),
        ("30 days", TimeSpan.FromDays(30)),
        ("All", TimeSpan.Zero),
    ];

    private static readonly string[] WorthRangeNames = WorthRanges.Select(x => x.Name).ToArray();
    private int worthRange = 1;

    private WealthGraph worthGraph = new();
    private (WealthHistory? History, WealthSample? Newest, int Range, bool AtPrices, int Moments, long Minute) worthGraphOf;

    // Worked out again only when something about it has changed, not on every frame.
    private WealthGraph WorthGraph(bool atPrices, int moments)
    {
        var history = wealthHistory.History;
        var wanted = (history, history.Samples.LastOrDefault(), worthRange, atPrices, moments, now.Ticks / TimeSpan.TicksPerMinute);
        if (wanted == worthGraphOf)
            return worthGraph;
        worthGraphOf = wanted;
        return worthGraph = WealthGraph.Build(history.Samples, WorthRanges[worthRange].Window, now, atPrices, moments);
    }

    /// <summary>The figure, how far it has moved, and the line that got it there.</summary>
    /// <param name="atPrices">Also draw what everything would be worth at today's prices.</param>
    private void DrawWorth(string id, bool atPrices)
    {
        var width = Math.Max(160 * Ui.Scale, ImGui.GetContentRegionAvail().X);
        var graph = WorthGraph(atPrices, (int)(width / (ImGui.CalcTextSize("24 Dec").X * 2.2f)));
        if (graph.Worth.Count == 0)
            Ui.Wrapped(wealthHistory.History.Samples.Any(x => x.Worth is not null) ? "Nothing was recorded in this time."
                : "The line starts with the next complete retainer check.", Ui.Muted);
        else
            Ui.Headline(Ui.Gil(graph.Worth[^1].Value), WorthChange(graph), graph.Change is { Gil: < 0 } ? Ui.Critical : null);
        if (atPrices)
        {
            Ui.Key("Stock at what it cost you", Ui.Blue);
            ImGui.SameLine(0, 18 * Ui.Scale);
            Ui.Key("Stock at that day's prices", Ui.Muted);
        }
        if (graph.Worth.Count + graph.AtPrices.Count > 0)
            DrawWorthLines(id, new Vector2(width, atPrices ? 220 * Ui.Scale : Ui.Rest(150 * Ui.Scale)), graph);
    }

    private string WorthChange(WealthGraph graph)
    {
        var at = graph.Worth[^1].Sample.At;
        var last = now - at > TimeSpan.FromHours(1) ? $"Last checked {Ui.When(at)}." : string.Empty;
        if (graph.Change is not { } change)
            return last.Length > 0 ? last : "The line grows from here with every full retainer check.";
        var (name, window) = WorthRanges[worthRange];
        var time = window > TimeSpan.Zero && change.Time > window * 0.98 ? name : Ui.Span(change.Time);
        var text = $"{(change.Gil >= 0 ? "+" : string.Empty)}{Ui.Short(change.Gil)} in {time}";
        // An hour says nothing about a day.
        if (change.Time >= TimeSpan.FromDays(1))
            text += $", about {Ui.Short((long)(change.Gil / change.Time.TotalDays))} a day";
        return $"{text}. {last}".TrimEnd();
    }

    private static void DrawWorthLines(string id, Vector2 size, WealthGraph graph)
    {
        var scale = Ui.Scale;
        var font = ImGui.GetTextLineHeight();
        var at = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        var muted = ImGui.GetColorU32(Ui.Muted);
        var axis = graph.Amounts.Max(x => ImGui.CalcTextSize(Ui.Short(x.Gil)).X);
        var corner = at + new Vector2(axis + 8 * scale, font / 2);
        var room = size - new Vector2(axis + 13 * scale, font * 2);
        Vector2 Place(double x, double y) => corner + new Vector2((float)x * room.X, (float)(1 - y) * room.Y);

        foreach (var (height, gil) in graph.Amounts)
        {
            var y = MathF.Round(Place(0, height).Y);
            draw.AddLine(new(corner.X, y), new(corner.X + room.X, y), ImGui.GetColorU32(Ui.Line with { W = height == 0 ? 1f : 0.45f }), scale);
            var label = Ui.Short(gil);
            ImGui.AddText(draw, new(at.X + axis - ImGui.CalcTextSize(label).X, y - font / 2), muted, label);
        }
        var used = at.X;
        foreach (var (x, text) in graph.Moments)
        {
            var mark = Place(x, 0);
            var wide = ImGui.CalcTextSize(text).X;
            var left = Math.Min(mark.X - wide / 2, at.X + size.X - wide);
            if (left < used)
                continue;
            draw.AddLine(mark, mark + new Vector2(0, 4 * scale), ImGui.GetColorU32(Ui.Line), scale);
            ImGui.AddText(draw, new(left, at.Y + size.Y - font), muted, text);
            used = left + wide + 10 * scale;
        }

        Line(graph.AtPrices, Ui.Muted, 1.2f);
        Line(graph.Worth, Ui.Blue, 2f);
        if (!hovered)
            return;
        var mouse = (ImGui.GetMousePos().X - corner.X) / room.X;
        var points = graph.Worth.Count > 0 ? graph.Worth : graph.AtPrices;
        var near = points.MinBy(x => Math.Abs(x.X - mouse));
        draw.AddLine(Place(near.X, 0), Place(near.X, 1), ImGui.GetColorU32(Ui.Line), scale);
        draw.AddCircleFilled(Place(near.X, near.Y), 4 * scale, ImGui.GetColorU32(graph.Worth.Count > 0 ? Ui.Blue : Ui.Muted));
        var sample = near.Sample;
        ImGui.SetTooltip(Ui.When(sample.At) +
            (sample is { Worth: { } worth, StockCost: { } cost }
                ? $"\nNet worth {Ui.Gil(worth)}\nGil {Ui.Gil(sample.Gil)}\nStock at what it cost {Ui.Gil(cost)}" : $"\nGil {Ui.Gil(sample.Gil)}") +
            $"\nAll of it at that day's prices {Ui.Gil(sample.Total)}");

        void Line(IReadOnlyList<WealthGraph.Point> line, Vector4 color, float thick)
        {
            for (var i = 1; i < line.Count; i++)
                // Nobody was watching for a long time: only a hint of where it went.
                draw.AddLine(Place(line[i - 1].X, line[i - 1].Y), Place(line[i].X, line[i].Y),
                    ImGui.GetColorU32(line[i].AfterGap ? color with { W = 0.4f } : color), (line[i].AfterGap ? 1f : thick) * scale);
            if (line.Count > 0)
                draw.AddCircleFilled(Place(line[^1].X, line[^1].Y), (thick + 1.5f) * scale, ImGui.GetColorU32(color));
        }
    }
}
