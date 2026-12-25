using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Windows;

/// <summary>
/// What is known about the markets: where the traded lines are cheapest, which slow goods
/// hold their price, and what else sells at home and could be traded. All of it is information; every purchase still reads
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

    private readonly DataTable steadyTable = new("steady", 7, true,
        new("Item"),
        new("Kind", 124),
        new("Sells for", 78, true, "What it is planned to sell for: a price it has held for weeks, never its best day. No more is counted on when one is bought."),
        new("Sold / day", 66, true, "Units your home world bought a day over the last two weeks."),
        new("Buyers", 52, true, "Different buyers in the last two weeks."),
        new("Listed in", 58, true, "Units in one listing, going by how many its buyers take at a time."),
        new("Cheapest elsewhere", 132, false, "From Universalis, asked for every hour. Only the board on that world counts when it is bought."),
        new("Earns / day", 76, true, "What one listing of it should earn a day, after both fees. It counts on a fifth of the sales for goods listed one " +
            "at a time, and on your expected share for the rest. An estimate."),
        new("State", 88));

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
        if (ImGui.BeginTabItem("Steady sellers"))
        {
            DrawSteadyGoods();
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
        // Steady sellers are bought by a planned price of their own and have a list of their own.
        var steady = config.ProcurementRules.Where(x => x.Steady).Select(x => x.ItemId).ToHashSet();
        foreach (var (itemId, quality) in MarketScanService.TrackedItems(config).Where(x => !steady.Contains(x.ItemId)))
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
                home is null ? Cell.Unknown() : home.UnitsPerDay == 0 ? Cell.Unknown("No sale of the last week is known.") : new($"{home.UnitsPerDay:N0}", home.UnitsPerDay),
                best.Length == 0 ? Cell.Unknown("No price of the last six hours is known.")
                    : new(string.Join(", ", best), worlds[0].Lowest, Tip: string.Join("\n", worlds.Take(8).Select(x =>
                        $"{x.World}: {x.Lowest:N0} gil, {x.UnitsAtOrBelow(ceiling):N0} units cheap enough, seen {Ui.Ago(x.ObservedAt, now)}"))),
                ceiling == 0 ? Cell.Unknown() : Cell.Gil(ceiling),
                ceiling == 0 || worlds.Count == 0 ? Cell.Unknown() : new($"{units:N0}", units, units > 0 ? Ui.Good : null),
                home is null ? Cell.Unknown() : new(Ui.Span(now - home.ObservedAt), now - home.ObservedAt),
            ];
        }
    }

    private void DrawSteadyGoods()
    {
        var config = configuration.Current;
        if (!config.MayBuySteadyGoods(now))
            Ui.State(Ui.Muted, (!config.SteadyGoodsEnabled ? "Switched off under Settings > Markets."
                : config.SteadyGoodsMaximumPercent <= 0 ? "Not bought: the most they may take is set to 0% under Settings > Markets."
                : "No longer bought: their last day has passed.") + " What you hold is sold off.");
        else if (!config.ProcessAllRetainers)
            Ui.State(Ui.Warning, "Not bought while \"Check every retainer\" is off: without it nobody can tell which pieces are yours.");
        else
        {
            Ui.State(steadyGoods.IsLooking ? Ui.Good : Ui.Muted, steadyGoods.Status, wrap: false);
            if (steadyGoods.LookedAt is { } looked)
                Ui.Tip($"Everything your home world buys was last gone through {Ui.Ago(looked, now)}. That happens once a day.");
        }
        ImGui.TextColored(Ui.Muted, "Goods that sell slowly but at a price that has held for weeks. The best of those cheap enough elsewhere are looked for on trips.");
        if (IsDue(steadyTable))
        {
            var offers = steadyGoods.Offers.ToDictionary(x => (x.Good.ItemId, x.Good.IsHighQuality));
            var rules = config.ProcurementRules.DistinctBy(x => x.ItemId).ToDictionary(x => x.ItemId);
            var gil = procurement.SteadyGilForATrip;
            steadyTable.Fill(steadyGoods.Goods.Select(x => SteadyRow(x, offers.GetValueOrDefault((x.ItemId, x.IsHighQuality)), rules.GetValueOrDefault(x.ItemId), gil)));
        }
        steadyTable.Draw(steadyGoods.LookedAt is null ? "The first look takes some minutes." : "Nothing held its price well enough.",
            height: steadyTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private Cell[] SteadyRow(SteadyGood good, SteadyOffer? offer, ProcurementRule? rule, decimal gil) =>
    [
        Ui.Item(good.ItemName, good.IsHighQuality),
        good.Category,
        Cell.Gil(good.Market.PlanPrice, $"Sold at about that or more in {good.Market.WeeksHeld} of the last four weeks."),
        new($"{good.Market.UnitsPerDay:0.#}", good.Market.UnitsPerDay, null, $"{good.Market.Sales:N0} sales in the last two weeks."),
        new($"{good.Market.Buyers:N0}", good.Market.Buyers, null, $"The largest took {good.Market.LargestBuyerPercent:N0}% of the units."),
        new($"{good.Market.ListingUnits:N0}", good.Market.ListingUnits),
        offer is null ? Cell.Unknown(steadyGoods.OffersKnown ? "Nowhere cheap enough at the last look." : "Not looked up yet.") : new($"{offer.CheapestPrice:N0} {offer.World}", offer.CheapestPrice),
        offer is null ? Cell.Unknown() : Cell.Gil((long)offer.GilPerDay),
        rule switch
        {
            { Steady: false } => new("Your line", null, Ui.Muted, "On your own list, under your own limits."),
            { Enabled: false } => new("Off", null, Ui.Muted, "Switched off under Settings > Items."),
            null when configuration.Current.DismissedDiscoveries.Contains(good.ItemId) => new("Taken off", null, Ui.Muted, "You took it off the list."),
            _ when procurement.Holds(good.ItemId) => new("Held", null, Ui.Good,
                SteadyGoodsPolicy.MaximumListingsHeld(good.Market.ListingUnits <= 1, good.Market.UnitsPerDay) > 1
                    ? "On sale or waiting for a slot. At most one more listing of it is kept in your bags to follow that one."
                    : "One is on sale or waiting for a slot. No second one is bought before it sells."),
            { LiquidateOnly: false } when offer is not null && offer.CostOfOne(configuration.Current.Fees) > gil => new("Too costly", null, Ui.Muted,
                $"One costs more than the {gil:N0} gil steady sellers may take on the next trip. That grows with your gil."),
            { LiquidateOnly: false } when offer is not null || !steadyGoods.OffersKnown => new("Looked for", null, null, "Trips look for it where it is cheap."),
            null when offer is not null => new("Next in line", null, Ui.Muted, $"Cheap enough, but {SteadyGoodsService.MaximumLines} others should earn more."),
            _ when !steadyGoods.OffersKnown => new("Not known yet", null, Ui.Muted, "Where it is cheap has not been looked up yet."),
            _ => new("Too dear", null, Ui.Muted, "Steady, but nowhere cheap enough to buy right now."),
        },
    ];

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
