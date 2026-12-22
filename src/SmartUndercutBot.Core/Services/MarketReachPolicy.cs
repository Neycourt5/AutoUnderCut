using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// What a market the player does not trade yet would earn today.
///
/// A sales ranking says what is popular and the cheapest listing elsewhere says there is
/// a gap, but neither says how much can be bought in it: the gap is often one unit. So
/// the region's cheapest listings go through the planner that decides real purchases,
/// with the configured margins, profit floor and demand limits, and only what it would
/// buy counts. Still intelligence only: nothing here can lead to a purchase by itself.
/// </summary>
public static class MarketReachPolicy
{
    /// <summary>Markets looked into per scan. Three requests' worth for each quality.</summary>
    public const int MaximumChecks = 60;

    /// <summary>Profit in reach that makes a line worth adding without being asked: a trip of its own, three times over.</summary>
    public const decimal MinimumProfitToAdd = 75_000m;

    /// <summary>
    /// The candidates worth a closer look: not traded yet, in the quality that would be
    /// bought, and with a gap to the cheapest listing elsewhere. What the whole home
    /// market could earn on that gap ranks them. The gap is one listing and may be an
    /// oddity, so it counts for no more than doubling the money.
    /// </summary>
    public static IReadOnlyList<MarketCandidate> Shortlist(
        IReadOnlyList<MarketCandidate> candidates, IReadOnlySet<uint> traded, FeeModel fees, bool highQualityOnly,
        Func<uint, MarketItemFacts?> lookup, decimal minimumRoiPercent, int maximum = MaximumChecks)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(traded);
        ArgumentNullException.ThrowIfNull(fees);
        ArgumentNullException.ThrowIfNull(lookup);
        return candidates.Where(x => !traded.Contains(x.ItemId) && IsBuyable(x, lookup(x.ItemId), highQualityOnly))
            .Select(x => (Candidate: x, Roi: x.NetRoiPercent(fees.MarketTaxPercent, fees.BuyerFeePercent) ?? 0m))
            .Where(x => x.Roi >= minimumRoiPercent)
            .OrderByDescending(x => x.Candidate.HomeGilPerDay * Math.Min(x.Roi, 100m))
            .ThenBy(x => x.Candidate.ItemId)
            .Take(Math.Max(0, maximum)).Select(x => x.Candidate).ToArray();
    }

    /// <summary>
    /// Whether this item could be traded in this quality at all. An item marked unique
    /// can only be held once, so it can never be stocked.
    /// </summary>
    public static bool IsBuyable(MarketCandidate candidate, MarketItemFacts? facts, bool highQualityOnly) =>
        facts is { IsTradable: true, IsUnique: false } && (candidate.IsHighQuality
            ? facts.CanBeHighQuality : !facts.CanBeHighQuality || !highQualityOnly);

    /// <summary>The rule such a line would be traded under, whoever adds it.</summary>
    public static ProcurementRule RuleFor(MarketCandidate candidate, MarketItemFacts facts)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(facts);
        return new()
        {
            ItemId = candidate.ItemId,
            ItemName = string.IsNullOrWhiteSpace(facts.Name) ? candidate.ItemName : facts.Name,
            TargetStackSize = Math.Clamp(facts.StackSize, 1, ListingSizePolicy.GameMaximum),
            // Food is listed the way its buyers take it, anything else by what a listing is worth.
            ListingStackSize = facts.IsFoodOrMedicine ? MarketDiscoveryPolicy.BuyerListingSize(candidate.UnitsPerSale) : 0,
            ListByValue = !facts.IsFoodOrMedicine,
            // A floor, not a ceiling: demand decides how many listings it may hold.
            MaximumSaleSlots = 1,
            MinimumWeeklyUnitsSold = 20,
            AllowHighQuality = candidate.IsHighQuality,
            RequireHighQuality = candidate.IsHighQuality,
            ListFromBags = true,
            BagReserveQuantity = 0,
            // What the player already holds of it was not bought to be sold.
            ReserveHeldUnits = true,
            HuntOnTour = true,
            TourPriority = 3,
            Consumable = facts.IsFoodOrMedicine,
            PreferredStock = false,
            Confidence = MarketConfidence.Candidate,
            LastObservedUnitPrice = candidate.HomePrice,
            LastObservedSalesPerDay = candidate.UnitsPerDay,
        };
    }

    /// <summary>
    /// What the planner would buy of this line today, given gil and sale slots to spare.
    /// </summary>
    /// <param name="limits">The configured limits. Rules, markets and stock in it are ignored.</param>
    /// <param name="worlds">What the region was last seen to offer.</param>
    /// <param name="listingValue">What one listing should be worth, from <see cref="ListingSizePolicy.TargetValue"/>.</param>
    public static MarketReach Measure(
        IProcurementPlannerService planner, ProcurementPlanRequest limits, ProcurementRule rule,
        HomeMarketSnapshot home, IReadOnlyList<WorldPriceSnapshot> worlds, uint listingValue, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(worlds);
        var asked = home.DepthFloor > 0 ? home.DepthFloor : home.LowestCompetitor;
        if (home.MedianSalePrice == 0 || asked <= 1)
            return MarketReach.Nothing;
        var price = Math.Min(home.MedianSalePrice, asked - 1);
        var trial = rule.Clone();
        trial.ReserveHeldUnits = false;
        trial.LiquidateOnly = false;
        trial.MarketListingUnits = ListingSizePolicy.Units(trial, trial.ItemName, price, listingValue,
            ListingSizePolicy.LargestWanted(home.Purchases, home.CoveredDays));
        var economics = limits.Economics ?? ProcurementEconomicPolicy.Flat(limits.MinimumRoiPercent);
        var share = ListingSizePolicy.ExpectedShare(trial, home.Purchases, trial.MarketListingUnits, economics.CaptureShare);
        var forecast = TripPlanner.Forecast(planner, limits with
            {
                Markets = [],
                Rules = [trial],
                OwnedStock = null,
                Economics = economics with
                {
                    MeasuredCaptureShares = new Dictionary<(uint, bool), decimal> { [(rule.ItemId, home.IsHighQuality)] = share },
                },
            },
            [new(rule.ItemId, rule.ItemName, home.IsHighQuality, price, home.UnitsPerDay, home.WeekSales >= 3, [], home.WeekUnits)],
            worlds.Select(x => new RememberedOffers(rule.ItemId, home.IsHighQuality, x.World, x.ObservedAt, x.Cheapest)).ToArray(),
            new(int.MaxValue, 0m, 0m), now);
        return forecast.Stops.Count == 0 ? MarketReach.Nothing : new(
            forecast.ExpectedProfit, forecast.Cost, forecast.Stops.Sum(x => x.Lots), forecast.Stops.Count,
            forecast.Stops[0].World, forecast.Stops[0].ExpectedProfit, price, trial.MarketListingUnits);
    }
}
