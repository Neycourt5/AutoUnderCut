using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Windows;

/// <summary>What the plugin did and why: every price decision, the check under way, and the log.</summary>
public sealed partial class DashboardWindow
{
    private readonly DataTable priceTable = new("price-checks", 0, true,
        new("Time", 48),
        new("Item"),
        new("Units", 46, true),
        new("Price", 74, true),
        new("New price", 74, true),
        new("Cheapest rival", 92, true, "The cheapest listing of the same quality that is not yours."),
        new("Result", 124),
        new("Why", -1.1f));

    private readonly DataTable queueTable = new("queue", 0, false,
        new("#", 26, true),
        new("Item"),
        new("Price", 78, true),
        new("Cheapest rival", 88, true),
        new("New price", 78, true),
        new("State", -1));

    private static readonly string[] CheckFilters = ["Everything", "Changed or listed", "Left as it was"];
    private int checkFilter;
    private static readonly string[] LogFilters = ["Everything", "Without details", "Problems"];
    private int logFilter = 1;
    private (string Text, Vector4 Color)[] shownLog = [];
    private DateTimeOffset shownLogAt;

    private void DrawActivity()
    {
        if (!ImGui.BeginTabBar("ActivityTabs"))
            return;
        if (ImGui.BeginTabItem("Price checks"))
        {
            DrawPriceChecks();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("This check"))
        {
            DrawQueue();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Log"))
        {
            DrawLog();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawPriceChecks()
    {
        ImGui.SetNextItemWidth(170 * Ui.Scale);
        if (ImGui.Combo("Show##checks", ref checkFilter, CheckFilters, CheckFilters.Length))
            Refill(priceTable);
        if (IsDue(priceTable))
            priceTable.Fill(automation.PriceChecks
                .Where(x => checkFilter == 0 || x.Outcome is "Changed" or "Listed" == (checkFilter == 1))
                .Select(x => new Cell[]
                {
                    new($"{x.At.LocalDateTime:t}", x.At), Ui.Item(x.ItemName, x.IsHighQuality), new($"{x.Quantity:N0}", x.Quantity),
                    Cell.Gil(x.Before), x.After == x.Before ? Cell.Unknown("Not changed.") : Cell.Gil(x.After),
                    x.LowestRival is { } rival ? Cell.Gil(rival) : Cell.Unknown("No other seller was found, or the board was not read."),
                    new(x.Outcome, x.Outcome, x.Outcome is "Changed" or "Listed" ? Ui.Good
                        : x.Outcome.StartsWith("Held", StringComparison.Ordinal) || x.Outcome is "No usable prices" ? Ui.Warning : Ui.Muted),
                    x.Reason,
                }));
        priceTable.Draw("Nothing has been checked since the plugin was loaded.",
            height: priceTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private void DrawQueue()
    {
        var status = automation.Status;
        Ui.Wrapped($"{status.Detail}{(status.UpdatesSubmitted > 0 ? $" {Count(status.UpdatesSubmitted, "change")} made in this check." : string.Empty)}", Ui.Muted);
        if (IsDue(queueTable))
            queueTable.Fill(automation.QueueSnapshot().Select(x => new Cell[]
            {
                new($"{x.Index + 1}", x.Index), Ui.Item(x.Listing.ItemName, x.Listing.IsHighQuality), Cell.Gil(x.Listing.CurrentPrice),
                x.Decision?.LowestMarketPrice is { } lowest ? Cell.Gil(lowest) : Cell.Unknown(),
                x.Decision?.TargetPrice is { } target ? Cell.Gil(target) : Cell.Unknown(), x.Status,
            }));
        queueTable.Draw("No check is under way.", height: queueTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private void DrawLog()
    {
        ImGui.SetNextItemWidth(150 * Ui.Scale);
        if (ImGui.Combo("Show##log", ref logFilter, LogFilters, LogFilters.Length))
            shownLogAt = default;
        ImGui.SameLine();
        if (ImGui.Button("Copy"))
            ImGui.SetClipboardText(string.Join(Environment.NewLine, LogEntries().Select(LogLine)));
        Ui.Tip("Copies the lines shown here.");
        if (log.SessionFilePath is { } file)
        {
            ImGui.SameLine();
            if (ImGui.Button("Copy the file's location"))
                ImGui.SetClipboardText(file);
            Ui.Tip($"The whole session, details included, is kept in\n{file}");
        }
        ImGui.BeginChild("log", Vector2.Zero, true);
        // Follow the newest line unless the player scrolled back to read.
        var follow = ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 1;
        if (now - shownLogAt > TimeSpan.FromSeconds(0.5))
        {
            var width = ImGui.GetContentRegionAvail().X;
            shownLog = LogEntries().Select(x => (Ui.Broken(LogLine(x), width), x.Level switch
            {
                AutomationLogLevel.Error => Ui.Critical,
                AutomationLogLevel.Warning => Ui.Warning,
                AutomationLogLevel.Debug => Ui.Muted,
                _ => Ui.Text,
            })).ToArray();
            shownLogAt = now;
        }
        if (shownLog.Length == 0)
            ImGui.TextColored(Ui.Muted, "Nothing to show.");
        foreach (var (text, color) in shownLog)
            ImGui.TextColored(color, text);
        if (follow)
            ImGui.SetScrollHereY(1);
        ImGui.EndChild();
    }

    private IEnumerable<AutomationLogEntry> LogEntries()
    {
        var least = logFilter switch { 0 => AutomationLogLevel.Debug, 1 => AutomationLogLevel.Information, _ => AutomationLogLevel.Warning };
        return log.Snapshot().Where(x => x.Level >= least);
    }

    private static string LogLine(AutomationLogEntry entry) => $"{entry.Timestamp:HH:mm:ss}  {(entry.Level switch
    {
        AutomationLogLevel.Error => "Error: ",
        AutomationLogLevel.Warning => "Warning: ",
        _ => string.Empty,
    })}{entry.Message}";
}
