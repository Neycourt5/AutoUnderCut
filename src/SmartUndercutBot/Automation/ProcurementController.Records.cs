using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

/// <summary>The trip under way: its route, how far it got and what it has bought.</summary>
/// <param name="Buying">False while it is still comparing prices.</param>
public sealed record TripProgress(DateTimeOffset StartedAt, bool Buying, IReadOnlyList<string> Worlds, int WorldIndex,
    int LotsBought, ulong Spent, decimal ForecastProfit);

/// <summary>A line with more than its usual days of stock.</summary>
/// <param name="Days">How long what is held lasts at our own pace.</param>
/// <param name="MarginNeeded">The margin that more of it has to have now. Null: none is bought at any price.</param>
/// <param name="BestOffer">The best margin another world has on offer now. Null when no lot is worth a sale slot.</param>
public sealed record StockDepth(uint ItemId, bool IsHighQuality, decimal Days, decimal? MarginNeeded, decimal? BestOffer);

/// <summary>
/// What shopping reports to the trade ledger: each trip with its worlds, spending and
/// outcome, and the stock held for trade. Bookkeeping only; no decision reads it back.
/// </summary>
public sealed partial class ProcurementController
{
    /// <summary>A teleport costs a thousand gil at most, and a trip needs a few of them.</summary>
    private const uint MostTravelCosts = 20_000;

    private readonly TradeLedgerService? tradeLedger;
    private readonly List<string> tripWorlds = [];
    private long tripId;
    private uint tripStartGil;

    /// <summary>When the trip now under way left, or null at home.</summary>
    public DateTimeOffset? TripStartedAt { get; private set; }
    /// <summary>What the trip now under way was expected to find, from remembered prices.</summary>
    public decimal TripForecastProfit { get; private set; }
    public IReadOnlyList<string> TripWorldsVisited => tripWorlds;

    public TripProgress? CurrentTrip => TripStartedAt is not { } started ? null : stockHuntScanning
        ? new(started, false, stockHuntWorlds.ToArray(), stockHuntWorldIndex, confirmedPurchases, gilSpent, TripForecastProfit)
        : new(started, true, worldGroups.Select(x => x.Key).ToArray(), worldIndex, confirmedPurchases, gilSpent, TripForecastProfit);

    private void BeginTripRecord(TripKind kind, IEnumerable<string> worlds, decimal forecastProfit)
    {
        tripWorlds.Clear();
        failedWalks = 0;
        tripStartGil = market.Gil;
        leftWithPlenty = PlentyWaits;
        TripStartedAt = timeProvider.GetUtcNow();
        TripForecastProfit = Math.Max(0m, forecastProfit);
        tripId = tradeLedger?.TripStarted(kind, worlds, (ulong)TripForecastProfit, tripStartGil) ?? 0;
        log.Add(AutomationLogLevel.Information,
            $"LEAVING with {tripStartGil:N0} gil, of which {ShoppingBudget:N0} can be spent." +
            (!manualTripRequested && configuration.Current.ShoppingTripMinimumGil is var chosen && ShoppingBudget < chosen
                ? $" That is less than the {chosen:N0} gil set for a trip, which only counts while enough waits in the bags to keep the sale slots full." : string.Empty) +
            $" {FreeSaleSlots} sale slot(s) are open, and {ResaleBagSlots} listing(s) wait in the bags." +
            (OrdinaryPurchaseSlots() is > 0 and var ordinary
                ? $" Goods that are not preferred may take {NonPreferredSpendableGil(newTrip: true):N0} gil in {ordinary} listing(s); really good deals and " +
                  "slow goods do not count toward that."
                : " Of goods that are not preferred, only really good deals and slow goods are bought.") +
            (leftWithPlenty ? $" With so much waiting, only {Economics.PreferredCoverageDays:0.#} days of a preferred line are bought at its usual margin."
                : string.Empty));
    }

    private void NoteWorldReached(string world)
    {
        NoteWorldHasRoom(world);
        if (TripStartedAt is not null && !world.Equals(homeWorld, StringComparison.OrdinalIgnoreCase) &&
            !tripWorlds.Contains(world, StringComparer.OrdinalIgnoreCase))
            tripWorlds.Add(world);
    }

    private void EndTripRecord(string outcome)
    {
        if (TripStartedAt is null)
            return;
        TripStartedAt = null;
        // The next forecast has to see what this trip bought, spent and found out.
        nextTrip = null;
        if (confirmedPurchases > 0) tripsWithoutPurchase = 0;
        else if (tripWorlds.Count > 0) tripsWithoutPurchase++;
        // A circuit that never got anywhere has found nothing out, so it does not hold
        // the next one back for hours.
        if (tripWorlds.Count == 0 && (surveyTrip || !aimedTrip) && configuration.Current.LastFullCircuitAt is { } started &&
            FullCircuitInterval > TimeSpan.FromHours(1) && timeProvider.GetUtcNow() - started < FullCircuitInterval)
        {
            configuration.Current.LastFullCircuitAt = timeProvider.GetUtcNow() - FullCircuitInterval + TimeSpan.FromHours(1);
            configuration.Save();
        }
        if (tripId == 0)
            return;
        // Whatever left the wallet beyond the stock bought went on travel. A purchase
        // still waiting to be confirmed has been paid for but not counted yet.
        var unconfirmed = pendingPurchase is { } open && open.MayBePaid(market.Gil) ? open.Cost : 0;
        var expected = (long)tripStartGil - gilSpent - (long)Math.Min(unconfirmed, long.MaxValue);
        var other = playerState.IsLoaded && market.Gil > 0 && market.Gil < expected ? (ulong)(expected - market.Gil) : 0;
        if (other > MostTravelCosts)
            log.Add(AutomationLogLevel.Warning,
                $"GIL WITHOUT A PURCHASE: {other:N0} gil left the wallet on this trip that nothing on record explains. Unless you " +
                "spent it yourself, a stack arrived too late to be counted: check its price before listing it.");
        tradeLedger?.TripEnded(tripId, outcome, other, tripWorlds);
        tripId = 0;
    }

    // How long the average unit of a purchase should be held: everything already owned
    // sells first, then half of the lot itself.
    private static decimal ExpectedDaysToSell(PendingPurchase bought)
    {
        var perDay = bought.SalesPerDay * bought.CaptureShare;
        return perDay <= 0 ? 0m : Math.Min(365m, (bought.PositionUnitsBefore + bought.Quantity / 2m) / perDay);
    }

    /// <summary>
    /// Units of every traded line that are ours right now, listed or in the bags,
    /// personal reserve included: stock kept back is still stock that was paid for.
    /// Null while the bags or the listings are not fully known.
    /// </summary>
    public IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), HeldStock>? HeldTradeStock()
    {
        if (!repricing.LastKnownFreeSaleSlots.HasValue || !configuration.Current.ProcessAllRetainers ||
            !retainerListings.IsPlayerInventoryReady)
            return null;
        var names = configuration.Current.ProcurementRules.Where(x => x.ItemId != 0)
            .DistinctBy(x => x.ItemId).ToDictionary(x => x.ItemId, x => x.ItemName);
        var traded = names.Keys.Concat(repricing.ListedStock.Select(x => x.ItemId))
            .Concat(tradeLedger?.Books.Positions().Select(x => x.ItemId) ?? []).ToHashSet();
        var bags = retainerListings.ReadBagListingCandidates().Where(x => traded.Contains(x.ItemId)).ToArray();
        foreach (var item in bags)
            names[item.ItemId] = item.ItemName;
        return repricing.ListedStock.Select(x => (Key: (x.ItemId, x.IsHighQuality), Units: (long)x.Quantity))
            .Concat(bags.Select(x => (Key: (x.ItemId, x.IsHighQuality), Units: (long)x.Quantity)))
            .GroupBy(x => x.Key)
            .ToDictionary(x => x.Key, x =>
            {
                var name = names.GetValueOrDefault(x.Key.ItemId, $"Item #{x.Key.ItemId}");
                return new HeldStock(name, x.Sum(y => y.Units), ResaleStockPolicy.BagReserve(configuration.Current.ProcurementRules
                    .FirstOrDefault(y => y.ItemId == x.Key.ItemId), name, (uint)Math.Max(0, configuration.Current.BagListingReservePerItem)));
            });
    }

    /// <summary>Average costs tracked before the ledger existed, for opening its books.</summary>
    public IReadOnlyDictionary<uint, (uint UnitCost, uint Units)> SavedPositionCosts() => OwnsPositionCosts
        ? configuration.Current.PerItemRules.Where(x => x.Value is { CostBasis: > 0, CostBasisUnits: > 0 })
            .ToDictionary(x => x.Key, x => (x.Value.CostBasis, x.Value.CostBasisUnits))
        : new Dictionary<uint, (uint, uint)>();
}
