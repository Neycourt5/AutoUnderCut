using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

/// <summary>
/// How shopping uses the durable price memory. Three things only:
/// <list type="number">
/// <item>every live board read is remembered, on whatever world it was taken;</item>
/// <item>after a reload, what the last circuit saw within the configured
/// "remember away-world prices" window is restored instead of re-read;</item>
/// <item>worlds holding cheap stock in memory are scored, so the circuit opens
/// where the stock is.</item>
/// </list>
/// None of it can buy anything. Purchases still need the live board, a fresh home
/// price and every guard; a remembered row only decides where to look.
/// </summary>
public sealed partial class ProcurementController
{
    /// <summary>How old cached (Universalis) readings may be to steer a route.</summary>
    private static readonly TimeSpan CachedRouteEvidenceAge = TimeSpan.FromHours(3);

    private IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), decimal>? measuredShares;
    private DateTimeOffset measuredSharesAt;

    /// <summary>
    /// The configured economics, with each line's capture share replaced by the one our
    /// own listings have shown wherever they have shown one, and less stock bought at the
    /// usual margin while plenty waits in the bags.
    /// </summary>
    private ProcurementEconomicPolicy Economics
    {
        get
        {
            var policy = configuration.Current.EconomicPolicy;
            if (PlentyWaits)
                policy = policy.WhilePlentyWaits();
            var (ends, now) = (configuration.Current.ConsumableSeasonEnds, timeProvider.GetUtcNow());
            return policy with
            {
                MeasuredCaptureShares = MeasuredCaptureShares(),
                AllStockKnown = configuration.Current.ProcessAllRetainers && repricing.LastKnownFreeSaleSlots is not null,
                PreferredCoverageDays = ConsumableSeasonPolicy.CoverageDays(policy.PreferredCoverageDays, ends, now),
                // A great offer may be stocked for longer, but not past the day nobody wants it any more.
                MaximumConsumableCoverageDays = ConsumableSeasonPolicy.CoverageDays(
                    Math.Max(policy.PreferredCoverageDays, policy.MaximumCoverageDays), ends, now),
            };
        }
    }

    /// <summary>
    /// The preferred lines of which more is only bought at a better margin than usual, the
    /// deepest first: how long what is held lasts at our own pace, the margin it takes now, and
    /// the best one on offer.
    /// </summary>
    public IReadOnlyList<StockDepth> DeepLines()
    {
        var policy = Economics;
        var deep = new List<StockDepth>();
        foreach (var held in CollectOwnedStock().Where(x => x.Tier == PortfolioTier.Core).GroupBy(x => (x.ItemId, x.IsHighQuality)))
        {
            var ((item, quality), units) = (held.Key, held.Sum(x => (long)x.Quantity));
            var perDay = SoldAtHomePerDay(item, quality);
            if (perDay <= 0 || configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == item && MayBuy(x)) is not { } rule)
                continue;
            var days = units / (perDay * policy.CaptureShareFor(item, quality));
            var usual = PortfolioPolicy.UsualRoiPercent(policy, rule, perDay, KnownUnitPrice(item, quality), (uint)Math.Max(1, rule.TargetStackSize));
            var needed = days >= policy.MaximumConsumableCoverageDays ? null : policy.MarginToHoldMoreThan(days, PortfolioTier.Core, usual);
            if (days >= policy.CoverageDaysFor(PortfolioTier.Core))
                deep.Add(new(item, quality, days, needed, BestOffer(rule, quality)));
        }
        return deep.OrderByDescending(x => x.Days).ToArray();
    }

    /// <summary>
    /// The best margin a lot of a line promises on another world, by the prices last read. Lots
    /// that would earn too little for a sale slot do not count. Null when there is none.
    /// </summary>
    private decimal? BestOffer(ProcurementRule rule, bool quality)
    {
        var (config, now) = (configuration.Current, timeProvider.GetUtcNow());
        if (priceMemory?.Invoke() is not { } memory || HomeLine(memory, rule, quality, now, freshQuoteOnly: true) is not { } home)
            return null;
        return memory.FreshWorlds(rule.ItemId, quality, now, ScoutKnowledgeLife).Where(x => CanVisit(x.World, now))
            .SelectMany(x => x.Cheapest)
            .Select(x => (Cost: config.Fees.LandedCost(x.PricePerUnit, x.Quantity), Brings: config.Fees.NetProceeds(home.ResalePrice, x.Quantity)))
            .Where(x => x.Brings >= x.Cost + config.ProcurementMinimumProfitPerSaleSlot)
            .Max(x => (decimal?)FeeModel.NetRoiPercent(x.Brings, x.Cost));
    }

    /// <summary>The part of a line's market-wide sales our own listings are expected to win.</summary>
    public decimal CaptureShareFor(uint itemId, bool highQuality) =>
        // Not from the full economics: those ask what is in the bags, and that is counted with this.
        (configuration.Current.EconomicPolicy with { MeasuredCaptureShares = MeasuredCaptureShares() }).CaptureShareFor(itemId, highQuality);

    /// <summary>
    /// Our share of each line we have had on sale, learned from the trade ledger and set
    /// against the home market's own rate. Recomputed every few minutes: the planner
    /// asks for it on every check.
    /// </summary>
    public IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), decimal> MeasuredCaptureShares()
    {
        var now = timeProvider.GetUtcNow();
        // Asked first, because a new size of our listings makes the shares out of date.
        _ = ListingValueTarget;
        if (measuredShares is not null && now - measuredSharesAt < TimeSpan.FromMinutes(5))
            return measuredShares;
        // Set first: the listing sizes below count the bags, which asks for shares again.
        measuredSharesAt = now;
        measuredShares ??= new Dictionary<(uint, bool), decimal>();
        var shares = new Dictionary<(uint, bool), decimal>();
        if (priceMemory?.Invoke() is { } memory)
        {
            var config = configuration.Current;
            var assumed = config.EconomicPolicy.CaptureShare;
            var books = tradeLedger?.Books;
            var ownRecord = books is null ? [] : books.Listings.Select(x => (x.ItemId, x.IsHighQuality))
                .Concat(books.SalesSince(now - CaptureShareEstimator.Window).Select(x => (x.ItemId, x.IsHighQuality)))
                .ToHashSet();
            foreach (var rule in config.ProcurementRules.Where(x => x.ItemId != 0).DistinctBy(x => x.ItemId))
                foreach (var quality in new[] { false, true })
                {
                    var recorded = ownRecord.Contains((rule.ItemId, quality));
                    if (!recorded && (!rule.Enabled || rule.LiquidateOnly ||
                            !ResaleStockPolicy.BuyableQuality(rule, quality, config.BuyHighQualityOnly)) ||
                        memory.LatestHome(rule.ItemId, quality, now, TimeSpan.FromDays(2)) is not { } home)
                        continue;
                    var size = ListingUnits(rule, rule.ItemId, quality, rule.ItemName, KnownUnitPrice(rule.ItemId, quality));
                    var expected = ListingSizePolicy.ExpectedShare(rule,
                        memory.LatestPurchases(rule.ItemId, quality, now)?.Purchases, size, assumed);
                    var share = (recorded ? CaptureShareEstimator.Estimate(
                        books!.Exposure(rule.ItemId, quality, now, CaptureShareEstimator.Window),
                        home.UnitsPerDay, (uint)size, expected) : null) ?? expected;
                    if (share != assumed)
                        shares[(rule.ItemId, quality)] = share;
                }
        }
        return measuredShares = shares;
    }

    /// <summary>Remember a live board reading of one item on the current world.</summary>
    /// <param name="seenAt">When the board was read; now, unless it is being looked at again.</param>
    private void RememberLiveRead(uint itemId, IReadOnlyList<ProcurementMarketListing> rows, bool atHome, bool boardEmpty,
        DateTimeOffset? seenAt = null)
    {
        // An empty home board cannot be told from a read that went wrong, and a resale
        // price must never be built on that. On an away world it only decides where not to
        // travel, and keeping yesterday's rows instead sent trips back to a cleared board.
        // The same goes for a home board of which not every offer arrived.
        if (priceMemory?.Invoke() is not { } memory || atHome && (boardEmpty || market.IsListingBoardPartial(itemId)) ||
            string.IsNullOrWhiteSpace(WorldName))
            return;
        var rule = configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == itemId && x.Enabled);
        var now = seenAt ?? timeProvider.GetUtcNow();
        var owned = retainerListings.OwnedRetainerIds;
        foreach (var quality in new[] { false, true })
        {
            if (rule is not null && !ResaleStockPolicy.BuyableQuality(rule, quality, configuration.Current.BuyHighQualityOnly))
                continue;
            var competing = rows.Where(x => x.IsHighQuality == quality && !owned.Contains(x.RetainerId)).ToArray();
            memory.RecordWorld(WorldName, itemId, quality, PriceSource.LiveBoard, now, competing);
            if (!atHome || competing.Length == 0)
                continue;
            var sales = priorityDemand.FirstOrDefault(x => x.ItemId == itemId)?.RecentSales
                .Where(s => s.IsHighQuality == quality && s.PricePerUnit > 0 && s.Quantity > 0 &&
                            s.SoldAt >= now.AddDays(-7) && s.SoldAt <= now)
                .ToArray() ?? [];
            var spanDays = sales.Length == 0 ? 0m : (decimal)Math.Max(1d / 24d, (now - sales.Min(s => s.SoldAt)).TotalDays);
            var perDay = HomeSalesPerDay(itemId, quality);
            memory.RecordHome(new(itemId, quality, PriceSource.LiveBoard, now,
                competing.Min(x => x.PricePerUnit), competing.Length,
                competing.Aggregate(0UL, (sum, x) => sum + x.Quantity),
                perDay, spanDays > 0 ? sales.Length / spanDays : 0m,
                Median(sales.Select(s => s.PricePerUnit)), Median(sales.Select(s => s.Quantity)),
                HomePriceReference.DepthAdjustedLowest(competing, perDay, Economics.AnchorAbsorptionDays),
                sales.Length, sales.Aggregate(0UL, (sum, x) => sum + x.Quantity),
                ListingSizePolicy.CountSizes(sales.Select(s => s.Quantity))));
        }
    }

    /// <summary>
    /// Put remembered live readings back into the circuit's knowledge after a
    /// reload, within the same lifetime the circuit itself honours. Only live board
    /// readings qualify, because only they describe rows the planner may compare.
    /// </summary>
    private void RestoreScoutKnowledge()
    {
        if (priceMemory?.Invoke() is not { } memory)
            return;
        var now = timeProvider.GetUtcNow();
        var restored = 0;
        var items = stockHuntRules.Select(x => x.ItemId).ToHashSet();
        foreach (var snapshot in memory.AllFresh(now, ScoutKnowledgeLife, PriceSource.LiveBoard))
        {
            if (!items.Contains(snapshot.ItemId) ||
                // Someone has reported this board since; what we saw is out of date.
                memory.LastSeen(snapshot.ItemId, snapshot.IsHighQuality).GetValueOrDefault(snapshot.World) >
                    snapshot.ObservedAt.AddMinutes(1) ||
                snapshot.World.Equals(homeWorld, StringComparison.OrdinalIgnoreCase) ||
                !IsShoppingWorld(snapshot.World, homeWorld) ||
                scoutObservedAt.ContainsKey((snapshot.World, snapshot.ItemId)) ||
                scoutListings.Any(x => x.ItemId == snapshot.ItemId && x.IsHighQuality == snapshot.IsHighQuality &&
                                       x.WorldName.Equals(snapshot.World, StringComparison.OrdinalIgnoreCase)))
                continue;
            var world = worlds.Canonical(snapshot.World) ?? snapshot.World;
            scoutListings.AddRange(snapshot.Cheapest.Select(x => new ProcurementMarketListing(snapshot.ItemId,
                x.ListingId, x.RetainerId, world, 0, x.PricePerUnit, x.Quantity, snapshot.IsHighQuality)));
            // Stamp the reading's own time, so it ages out exactly as if it had
            // never left memory.
            if (!scoutObservedAt.TryGetValue((world, snapshot.ItemId), out var have) || have < snapshot.ObservedAt)
                scoutObservedAt[(world, snapshot.ItemId)] = snapshot.ObservedAt;
            restored++;
        }
        if (restored > 0)
            log.Add(AutomationLogLevel.Information,
                $"PRICE MEMORY: restored {restored} live price reading(s) younger than {ScoutKnowledgeLife.TotalHours:N0}h " +
                "from before the reload; those boards are not re-read this circuit.");
    }

    /// <summary>
    /// Expected profit sitting on each world according to memory: for every traded
    /// line, the remembered rows below what the home market would pay, after both
    /// taxes. Live readings count within the scout lifetime, cached ones for three
    /// hours. Used only to order the route.
    /// </summary>
    private Dictionary<string, decimal> MemoryRouteScores()
    {
        var scores = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        if (priceMemory?.Invoke() is not { } memory)
            return scores;
        var config = configuration.Current;
        var fees = config.Fees;
        var now = timeProvider.GetUtcNow();
        foreach (var rule in stockHuntRules)
        {
            foreach (var quality in new[] { false, true })
            {
                if (!ResaleStockPolicy.BuyableQuality(rule, quality, config.BuyHighQualityOnly))
                    continue;
                var reference = RouteReferencePrice(memory, rule, quality, now);
                if (reference == 0)
                    continue;
                var stack = (uint)Math.Max(1, rule.TargetStackSize);
                foreach (var snapshot in memory.FreshWorlds(rule.ItemId, quality, now,
                             ScoutKnowledgeLife > CachedRouteEvidenceAge ? ScoutKnowledgeLife : CachedRouteEvidenceAge))
                {
                    if (snapshot.Source != PriceSource.LiveBoard && now - snapshot.ObservedAt > CachedRouteEvidenceAge ||
                        snapshot.World.Equals(homeWorld, StringComparison.OrdinalIgnoreCase))
                        continue;
                    // Count at most a few stacks per world: depth beyond what one
                    // trip can absorb does not make a world more worth visiting.
                    var units = 0UL;
                    var score = 0m;
                    foreach (var row in snapshot.Cheapest)
                    {
                        var margin = fees.NetUnitProceeds(reference) - (decimal)fees.LandedUnitCost(row.PricePerUnit);
                        if (margin <= 0 || units >= stack * 4UL)
                            break;
                        var take = Math.Min(row.Quantity, stack * 4UL - units);
                        units += take;
                        score += margin * take;
                    }
                    if (score > 0)
                        scores[snapshot.World] = scores.GetValueOrDefault(snapshot.World) + score;
                }
            }
        }
        return scores;
    }

    /// <summary>
    /// The home price a remembered row is scored against: the live home reference
    /// when shopping has one, otherwise the lower of the remembered floor and the
    /// remembered median sale price, so a route is never steered by an optimistic
    /// resale price.
    /// </summary>
    private uint RouteReferencePrice(PriceMemory memory, ProcurementRule rule, bool quality, DateTimeOffset now)
    {
        if (homePrices.TryGetValue(rule.ItemId, out var listings) && listings.Length > 0)
        {
            var reference = HomePriceReference.Summarize(rule.ItemId, rule.ItemName, quality, listings
                .Where(x => !retainerListings.OwnedRetainerIds.Contains(x.RetainerId)).ToArray()).Reference;
            if (reference > 0)
                return reference;
        }
        if (memory.LatestHome(rule.ItemId, quality, now, TimeSpan.FromHours(6)) is not { } home)
            return 0;
        var prices = new[] { home.LowestCompetitor, home.MedianSalePrice }.Where(x => x > 0).ToArray();
        return prices.Length == 0 ? 0 : prices.Min();
    }

    private static uint Median(IEnumerable<uint> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0)
            return 0;
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (uint)(((ulong)sorted[middle - 1] + sorted[middle]) / 2);
    }
}
