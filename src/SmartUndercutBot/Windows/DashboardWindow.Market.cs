using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Windows;

/// <summary>
/// What is known about the markets: where the traded lines are cheapest, and what else
/// sells at home and could be traded. All of it is information; every purchase still reads
/// the board live.
/// </summary>
public sealed partial class DashboardWindow
{
    private readonly DataTable cheapestTable = new("cheapest", 5, true,
        new("Item"),
        new("Home price", 78, true, "What a unit should resell for: the lower of what buyers paid this week and just under the cheapest stock on offer."),
        new("Sold / day", 66, true, "Units the home market buys in a day."),
        new("Cheapest worlds", -1.25f),
        new("Pays up to", 74, true, "The highest price elsewhere that still leaves the lowest margin you accept, after both fees."),
        new("Units under it", 88, true, "Units on offer at that price or less, over all worlds."),
        new("Seen", 74, true, "When the home price was last read."));

    private readonly DataTable candidateTable = new("candidates", 2, true,
        new("Item"),
        new("Kind", 92),
        new("In reach now", 90, true, "What your own buying rules would earn from what is on offer today. A dash: not worked out, or nothing passes."),
        new("Would cost", 82, true),
        new("Home price", 78, true),
        new("Cheapest", 78, true, "The cheapest listing reported on another world. It may be a single unit."),
        new("Sold / day", 66, true),
        new("Trend", 72),
        new("Yours", 70, false, "Whether you trade it. Trade adds it with the usual limits; you can remove it again under Settings > Items."));

    private static readonly string[] CandidateFilters = ["Worth buying now", "Everything not traded", "All"];
    private int candidateFilter;
    private string candidateMessage = string.Empty;
    private bool candidateAdded;

    private void DrawMarkets()
    {
        var memory = priceMemory.Memory;
        Ui.State(marketScan.IsScanning ? Ui.Good : Ui.Muted, marketScan.IsScanning ? "Reading the markets now."
            : marketScan.LastTrackedScanAt is { } scanned
                ? $"Prices of your lines were read {Ui.Ago(scanned, now)}" +
                  (configuration.Current.MarketScanEnabled ? $", next {Ui.Until(marketScan.NextTrackedScanAt, now)}." : ".")
                : "Prices of your lines have not been read yet.", wrap: false);
        Ui.Tip($"{marketScan.Status} Remembered: {memory.WorldSnapshotCount:N0} readings of other worlds, {memory.HomeSnapshotCount:N0} of home.");
        ImGui.SameLine();
        ImGui.BeginDisabled(marketScan.IsScanning);
        if (ImGui.SmallButton("Read now"))
            marketScan.Update(force: true);
        ImGui.EndDisabled();
        Ui.Tip("Asks Universalis for today's prices and Saddlebag for what sold at home this week. Nobody travels.");

        if (!ImGui.BeginTabBar("MarketTabs"))
            return;
        if (ImGui.BeginTabItem("Your lines"))
        {
            if (IsDue(cheapestTable))
                cheapestTable.Fill(CheapestRows(memory));
            cheapestTable.Draw("No lines are being traded. Add some under Settings > Items.",
                height: cheapestTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Other markets"))
        {
            DrawCandidates(memory);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private IEnumerable<Cell[]> CheapestRows(PriceMemory memory)
    {
        var config = configuration.Current;
        var fees = config.Fees;
        // The thinnest margin any line may be bought at; most lines have to clear more.
        var margin = config.ProcurementQuickSaleRoiPercent > 0
            ? Math.Min(config.ProcurementQuickSaleRoiPercent, config.ProcurementAbsoluteMinimumRoiPercent)
            : config.ProcurementAbsoluteMinimumRoiPercent;
        foreach (var (itemId, quality) in MarketScanService.TrackedItems(config))
        {
            var home = memory.LatestHome(itemId, quality, now, TimeSpan.FromDays(2));
            var worlds = memory.FreshWorlds(itemId, quality, now, TimeSpan.FromHours(6));
            var asked = home is null ? 0 : home.DepthFloor > 0 ? home.DepthFloor : home.LowestCompetitor;
            var resale = home is null ? 0 : home.MedianSalePrice > 0 && asked > 0 ? Math.Min(home.MedianSalePrice, asked) : Math.Max(home.MedianSalePrice, asked);
            var ceiling = resale == 0 ? 0u
                : (uint)decimal.Floor(fees.NetUnitProceeds(resale) / (1m + fees.BuyerFeePercent / 100m) / (1m + margin / 100m));
            var units = worlds.Aggregate(0UL, (sum, x) => sum + x.UnitsAtOrBelow(ceiling));
            var best = worlds.Take(3).Select(x => $"{x.World} {x.Lowest:N0}").ToArray();
            yield return
            [
                Ui.Item(ItemName(itemId), quality),
                resale == 0 ? Cell.Unknown("No home price is known yet.") : Cell.Gil(resale),
                home is null ? Cell.Unknown() : new($"{home.UnitsPerDay:N0}", home.UnitsPerDay),
                best.Length == 0 ? Cell.Unknown("No price of the last six hours is known.")
                    : new(string.Join(", ", best), worlds[0].Lowest, Tip: string.Join("\n", worlds.Take(8).Select(x =>
                        $"{x.World}: {x.Lowest:N0} gil, {x.UnitsAtOrBelow(ceiling):N0} units cheap enough, seen {Ui.Ago(x.ObservedAt, now)}"))),
                ceiling == 0 ? Cell.Unknown() : Cell.Gil(ceiling),
                ceiling == 0 || worlds.Count == 0 ? Cell.Unknown() : new($"{units:N0}", units, units > 0 ? Ui.Good : null),
                home is null ? Cell.Unknown() : new(Ui.Span(now - home.ObservedAt), now - home.ObservedAt),
            ];
        }
    }

    private void DrawCandidates(PriceMemory memory)
    {
        if (memory.Candidates.Count == 0)
        {
            Ui.Wrapped("The daily look at what sells on your home world has not run yet.", Ui.Muted);
            return;
        }
        ImGui.SetNextItemWidth(190 * Ui.Scale);
        if (ImGui.Combo("Show##candidates", ref candidateFilter, CandidateFilters, CandidateFilters.Length))
            Refill(candidateTable);
        Ui.Help("The busiest markets of your home world over the last seven days, from Saddlebag Exchange, and what each would earn under your own " +
            "buying rules, from Universalis. Only food and medicine are ever added on their own, unless you allow more under Settings > Items.");
        if (memory.CandidatesObservedAt is { } ranked)
        {
            ImGui.SameLine();
            ImGui.TextColored(Ui.Muted, $"Worked out {Ui.Ago(ranked, now)}.");
        }
        // Always one line, so that the table does not move under the pointer after a click.
        if (candidateMessage.Length > 0)
            Ui.State(candidateAdded ? Ui.Good : Ui.Warning, candidateMessage);
        else
            ImGui.TextColored(Ui.Muted, "Trade puts one on your list. Settings > Items takes it off again.");
        if (IsDue(candidateTable))
            candidateTable.Fill(memory.Candidates.Select(CandidateRow).OfType<Cell[]>());
        candidateTable.Draw(candidateFilter == 0 ? "Nothing outside your own lines passes your buying rules right now." : "Nothing to show.",
            height: candidateTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private Cell[]? CandidateRow(MarketCandidate candidate)
    {
        var rule = configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == candidate.ItemId);
        var traded = rule is { Enabled: true, LiquidateOnly: false };
        var reach = candidate.Reach is { Profit: > 0 } found ? found : null;
        if (candidateFilter == 0 && (traded || reach is null) || candidateFilter == 1 && traded)
            return null;
        return
        [
            Ui.Item(candidate.ItemName, candidate.IsHighQuality),
            candidate.Category,
            reach is null ? Cell.Unknown() : Cell.Gil((long)reach.Profit,
                $"{Count(reach.Lots, "lot")} on {Count(reach.Worlds, "world")}, best on {reach.BestWorld} ({Ui.Gil(reach.BestWorldProfit)}). Listed {reach.ListingUnits} at a time for about {reach.ResalePrice:N0} each."),
            reach is null ? Cell.Unknown() : Cell.Gil(reach.Cost),
            candidate.HomePrice == 0 ? Cell.Unknown() : Cell.Gil(candidate.HomePrice),
            candidate.CheapestElsewhere == 0 ? Cell.Unknown() : Cell.Gil(candidate.CheapestElsewhere, $"On {candidate.CheapestWorld}."),
            new($"{candidate.UnitsPerDay:N0}", candidate.UnitsPerDay, null, $"{candidate.SalesPerDay:N1} sales a day, {candidate.UnitsPerSale:N0} units each."),
            candidate.Trend,
            traded ? new(rule!.PreferredStock ? "Preferred" : "Traded", null, Ui.Muted)
                : new(rule is null ? "Trade" : "Buy too", null, null,
                    rule is { LiquidateOnly: true } ? "You only sell this one off now. This buys it as well."
                    : rule is not null ? "You switched this line off. This switches it on again."
                    : "Buy and sell it from now on, whenever the margin and demand rules allow it.", () => Trade(candidate)),
        ];
    }

    private void Trade(MarketCandidate candidate)
    {
        candidateMessage = marketDiscovery.Trade(candidate);
        candidateAdded = configuration.Current.ProcurementRules.Any(x => x.ItemId == candidate.ItemId && x is { Enabled: true, LiquidateOnly: false });
        Refill(candidateTable);
    }
}
