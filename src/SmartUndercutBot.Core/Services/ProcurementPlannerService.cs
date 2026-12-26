using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

public interface IProcurementPlannerService
{
    ProcurementPlan BuildPlan(ProcurementPlanRequest request);
    ProcurementPlan BuildLiveMarketPlan(LiveMarketPlanRequest request);

    /// <summary>
    /// What <see cref="BuildPlan"/> would buy if the remembered prices still stood.
    /// The same filters and limits, so a trip is only ever sent for stock that would
    /// then be bought. <see cref="ProcurementPlanRequest.Markets"/> is not used.
    /// </summary>
    /// <param name="explain">Off when nobody will read why a lot was left out; the plan is the same.</param>
    ProcurementPlan BuildRememberedPlan(
        ProcurementPlanRequest request, IReadOnlyList<RememberedMarket> markets, bool explain = true);
}

/// <summary>
/// Turns market observations into a shopping list.
///
/// The objective is long-run realised gil, not percentage return. ROI is a safety
/// floor that answers "is this deal worth doing"; it never answers "which deal is
/// best". Once a listing clears its margin bar, candidates compete on how much gil
/// they generate per day of sale-slot occupancy, how much absolute profit they
/// carry, and whether the position is one the market's own demand can support.
/// </summary>
public sealed class ProcurementPlannerService : IProcurementPlannerService
{
    public ProcurementPlan BuildPlan(ProcurementPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fees = new FeeModel(request.MarketTaxPercent, request.BuyerFeePercent);
        if (request.GilBudget == 0 || request.FreeSaleSlots <= 0 || request.FreeInventorySlots <= 0 ||
            !fees.IsValid || request.MinimumRoiPercent is < 0 or > 1_000 ||
            request.MaximumWeeklySalesSharePercent is <= 0 or > 100)
            return ProcurementPlan.Empty;

        var gates = request.Portfolio ?? PortfolioGates.Unrestricted;
        var policy = request.Economics ?? ProcurementEconomicPolicy.Flat(request.MinimumRoiPercent);
        var rules = EnabledRules(request.Rules);
        var context = new PlanningContext(fees, policy, gates, rules)
        {
            NonPreferredGilBudget = request.NonPreferredGilBudget,
            NonPreferredSaleSlots = request.NonPreferredSaleSlots,
            GoodDealsNeedNoRoom = request.GoodDealsNeedNoRoom,
        };

        foreach (var market in request.Markets)
        {
            if (!rules.TryGetValue(market.ItemId, out var rule))
                continue;

            foreach (var quality in EligibleQualities(rule, request.HighQualityOnly))
            {
                var sales = RecentSales(market, quality, request.Now);
                if (sales.Sum(x => (long)x.Quantity) < rule.MinimumWeeklyUnitsSold)
                    continue;

                var salesPerDay = SalesVelocityPolicy.DailyUnits(market, quality);
                var ownedUnits = (ulong)(request.OwnedStock ?? []).Where(x =>
                    x.ItemId == market.ItemId && x.IsHighQuality == quality).Sum(x => (long)x.Quantity);

                // The weekly-share cap remains as a backstop for markets with no
                // usable velocity, where demand coverage cannot size a position.
                var observedLimit = Math.Max(
                    (ulong)Math.Max(1, rule.TargetStackSize),
                    (ulong)decimal.Floor(sales.Sum(x => (decimal)x.Quantity) *
                        request.MaximumWeeklySalesSharePercent / 100m));
                var shareKey = (market.ItemId, quality);
                var remainingShare = observedLimit > ownedUnits ? observedLimit - ownedUnits : 0;
                // Two market entries can name the same item. The limit is a cap on a
                // single position, so the tighter of the two is the honest answer;
                // letting the last one seen win could silently raise it.
                context.WeeklyShareLimits[shareKey] = context.WeeklyShareLimits.TryGetValue(shareKey, out var existing)
                    ? Math.Min(existing, remainingShare)
                    : remainingShare;
                context.OwnedUnits[(market.ItemId, quality)] = ownedUnits;

                var targetSalePrice = Median(sales.Select(x => x.PricePerUnit));
                if (!string.IsNullOrWhiteSpace(request.HomeWorld))
                {
                    var homeListings = (request.ResaleListings ?? market.Listings)
                        .Where(x => x.ItemId == market.ItemId && x.IsHighQuality == quality &&
                                    x.Quantity > 0 && x.PricePerUnit > 0 &&
                                    string.Equals(x.WorldName, request.HomeWorld, StringComparison.OrdinalIgnoreCase) &&
                                    request.OwnedRetainerIds?.Contains(x.RetainerId) != true)
                        .ToArray();
                    // Depth-aware: a handful of cheap units in a market that sells
                    // hundreds a day is absorbed long before our stack is reached,
                    // and must not redefine what the stack is worth. Real volume of
                    // cheap stock still moves the anchor.
                    var homeLowest = HomePriceReference.DepthAdjustedLowest(
                        homeListings, salesPerDay, policy.AnchorAbsorptionDays);
                    targetSalePrice = Math.Min(targetSalePrice, homeLowest > 1 ? homeLowest - 1 : 0);
                }
                if (targetSalePrice == 0)
                    continue;

                CollectCandidates(context, market.ItemId, market.ItemName, market.Listings, sales.Length >= 3,
                    rule, quality, targetSalePrice, salesPerDay, ownedUnits,
                    request.MinimumProfitPerUnit, request.OwnedRetainerIds);
            }
        }

        return Allocate(context, request.GilBudget, request.FreeSaleSlots, request.FreeInventorySlots,
            request.OwnedStock ?? [], request.PortfolioCapacitySlots, useWeeklyShare: true);
    }

    public ProcurementPlan BuildRememberedPlan(
        ProcurementPlanRequest request, IReadOnlyList<RememberedMarket> markets, bool explain = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(markets);
        var fees = new FeeModel(request.MarketTaxPercent, request.BuyerFeePercent);
        if (request.GilBudget == 0 || request.FreeSaleSlots <= 0 || request.FreeInventorySlots <= 0 ||
            !fees.IsValid || request.MinimumRoiPercent is < 0 or > 1_000 ||
            request.MaximumWeeklySalesSharePercent is <= 0 or > 100)
            return ProcurementPlan.Empty;

        var rules = EnabledRules(request.Rules);
        var context = new PlanningContext(fees,
            request.Economics ?? ProcurementEconomicPolicy.Flat(request.MinimumRoiPercent),
            request.Portfolio ?? PortfolioGates.Unrestricted, rules)
        {
            NonPreferredGilBudget = request.NonPreferredGilBudget,
            NonPreferredSaleSlots = request.NonPreferredSaleSlots,
            GoodDealsNeedNoRoom = request.GoodDealsNeedNoRoom,
            Explain = explain,
        };
        foreach (var market in markets)
        {
            if (!rules.TryGetValue(market.ItemId, out var rule) || market.ResalePrice == 0 ||
                !ResaleStockPolicy.BuyableQuality(rule, market.IsHighQuality, request.HighQualityOnly) ||
                (market.WeekUnits > 0 ? market.WeekUnits : market.UnitsPerDay * 7m) < rule.MinimumWeeklyUnitsSold)
                continue;
            var key = (market.ItemId, market.IsHighQuality);
            var ownedUnits = (ulong)(request.OwnedStock ?? []).Where(x =>
                x.ItemId == market.ItemId && x.IsHighQuality == market.IsHighQuality).Sum(x => (long)x.Quantity);
            var weekly = Math.Max((ulong)Math.Max(1, rule.TargetStackSize),
                (ulong)decimal.Floor(market.UnitsPerDay * 7m * request.MaximumWeeklySalesSharePercent / 100m));
            context.WeeklyShareLimits[key] = weekly > ownedUnits ? weekly - ownedUnits : 0;
            context.OwnedUnits[key] = ownedUnits;
            CollectCandidates(context, market.ItemId, market.ItemName, market.Listings, market.ReliableHistory,
                rule, market.IsHighQuality, market.ResalePrice, market.UnitsPerDay, ownedUnits,
                request.MinimumProfitPerUnit, request.OwnedRetainerIds);
        }
        return Allocate(context, request.GilBudget, request.FreeSaleSlots, request.FreeInventorySlots,
            request.OwnedStock ?? [], request.PortfolioCapacitySlots, useWeeklyShare: true);
    }

    public ProcurementPlan BuildLiveMarketPlan(LiveMarketPlanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var fees = new FeeModel(request.MarketTaxPercent, request.BuyerFeePercent);
        if (request.GilBudget == 0 || request.FreeSaleSlots <= 0 || request.FreeInventorySlots <= 0 ||
            string.IsNullOrWhiteSpace(request.HomeWorld) || !fees.IsValid ||
            request.MinimumRoiPercent is < 0 or > 1_000)
            return ProcurementPlan.Empty;

        var gates = request.Portfolio ?? PortfolioGates.Unrestricted;
        var policy = request.Economics ?? ProcurementEconomicPolicy.Flat(request.MinimumRoiPercent);
        var rules = EnabledRules(request.Rules);
        var context = new PlanningContext(fees, policy, gates, rules)
        {
            NonPreferredGilBudget = request.NonPreferredGilBudget,
            NonPreferredSaleSlots = request.NonPreferredSaleSlots,
            GoodDealsNeedNoRoom = request.GoodDealsNeedNoRoom,
        };

        foreach (var market in request.Markets)
        {
            if (!rules.TryGetValue(market.ItemId, out var rule))
                continue;

            foreach (var quality in EligibleQualities(rule, request.HighQualityOnly))
            {
                // The fallback tour deliberately ignores Universalis. Its resale anchor is
                // live in-game home-world stock, excluding the player's own retainers so a
                // self-listing cannot manufacture a deal.
                var homeListings = market.Listings
                    .Where(x => x.ItemId == market.ItemId && x.Quantity > 0 && x.IsHighQuality == quality)
                    .Where(x => string.Equals(x.WorldName, request.HomeWorld, StringComparison.OrdinalIgnoreCase))
                    .Where(x => x.PricePerUnit > 0 && !request.OwnedRetainerIds.Contains(x.RetainerId))
                    .ToArray();
                var salesPerDay = SalesVelocityPolicy.DailyUnits(market, quality);
                var targetSalePrice = HomePriceReference.DepthAdjustedLowest(
                    homeListings, salesPerDay, policy.AnchorAbsorptionDays);
                // What buyers have paid lately bounds what the board asks, as it does for
                // a compared plan. Without recent sales the board is all there is.
                var sold = RecentSales(market, quality);
                if (sold.Length >= 3)
                    targetSalePrice = Math.Min(targetSalePrice, Median(sold.Select(x => x.PricePerUnit)));
                if (targetSalePrice == 0)
                    continue;

                var ownedUnits = (ulong)(request.OwnedStock ?? []).Where(x =>
                    x.ItemId == market.ItemId && x.IsHighQuality == quality).Sum(x => (long)x.Quantity);
                context.OwnedUnits[(market.ItemId, quality)] = ownedUnits;

                CollectCandidates(context, market.ItemId, market.ItemName, market.Listings, sold.Length >= 3,
                    rule, quality, targetSalePrice, salesPerDay, ownedUnits,
                    request.MinimumProfitPerUnit, request.OwnedRetainerIds);
            }
        }

        return Allocate(context, request.GilBudget, request.FreeSaleSlots, request.FreeInventorySlots,
            request.OwnedStock ?? [], request.PortfolioCapacitySlots, useWeeklyShare: false);
    }

    private static ProcurementSale[] RecentSales(ProcurementMarketItem market, bool quality, DateTimeOffset? at = null)
    {
        var now = at ?? DateTimeOffset.UtcNow;
        return market.RecentSales.Where(x => x.IsHighQuality == quality && x.PricePerUnit > 0 && x.Quantity > 0 &&
            x.SoldAt >= now.AddDays(-7) && x.SoldAt <= now).ToArray();
    }

    /// <summary>
    /// Price ceiling, then per-listing filtering, then costing. The margin bar is
    /// derived from what kind of market this is, and is applied as a maximum price -
    /// so ROI is enforced once, by the filter, and never re-derived downstream.
    /// </summary>
    private static void CollectCandidates(
        PlanningContext context, uint itemId, string itemName, IReadOnlyList<ProcurementMarketListing> listings,
        bool reliableHistory, ProcurementRule rule, bool quality,
        uint targetSalePrice, decimal salesPerDay, ulong ownedUnits, uint minimumProfitPerUnit,
        IReadOnlySet<ulong>? ownedRetainerIds)
    {
        // A slow market is counted on for what its worse weeks paid, not for what it asks today.
        if (rule.Steady)
            targetSalePrice = Math.Min(targetSalePrice, rule.PlanPrice);
        var stackSize = (uint)Math.Max(1, rule.TargetStackSize);
        var captureShare = context.Policy.CaptureShareFor(itemId, quality);

        // Which bar applies follows from what the lot is worth, and there are only a few
        // bars, so the price ceiling is worked out once for each of them.
        var ceilings = new Dictionary<decimal, uint>();
        (decimal Roi, uint Ceiling) BarFor(uint quantity)
        {
            var roi = PortfolioPolicy.UsualRoiPercent(context.Policy, rule, salesPerDay, targetSalePrice, quantity);
            roi = !reliableHistory && context.Policy.AbsoluteMinimumRoiPercent > 0
                ? Math.Max(roi, context.Policy.StandardRoiPercent)
                : PortfolioPolicy.RoiPercentFor(context.Policy, roi,
                    PortfolioPolicy.MarginalDaysToClear(ownedUnits, quantity, salesPerDay * captureShare));
            if (!ceilings.TryGetValue(roi, out var highest))
            {
                highest = context.Fees.MaximumUnitPrice(targetSalePrice, roi, minimumProfitPerUnit);
                if (rule.MaximumUnitPrice > 0)
                    highest = Math.Min(highest, rule.MaximumUnitPrice);
                ceilings[roi] = highest;
            }
            return (roi, highest);
        }

        foreach (var listing in listings)
        {
            if (listing.ItemId != itemId || listing.PricePerUnit == 0 || listing.PricePerUnit >= targetSalePrice ||
                ownedRetainerIds?.Contains(listing.RetainerId) == true ||
                string.IsNullOrWhiteSpace(listing.WorldName) ||
                listing.Quantity == 0 || listing.IsHighQuality != quality ||
                listing.Quantity > stackSize)
                continue;
            var (requiredRoi, ceiling) = BarFor(listing.Quantity);
            if (listing.PricePerUnit > ceiling)
                continue;

            var landedCost = context.Fees.LandedCost(listing.PricePerUnit, listing.Quantity);
            var netProceeds = context.Fees.NetProceeds(targetSalePrice, listing.Quantity);
            if (landedCost > uint.MaxValue || netProceeds <= landedCost)
                continue;
            if (FeeModel.NetRoiPercent(netProceeds, landedCost) < requiredRoi ||
                netProceeds - landedCost < (ulong)minimumProfitPerUnit * listing.Quantity)
                continue;
            var expectedProfit = (uint)Math.Min(uint.MaxValue, netProceeds - landedCost);

            AddCandidate(context, rule, new(
                itemId,
                string.IsNullOrWhiteSpace(rule.ItemName) ? itemName : rule.ItemName,
                listing.ListingId,
                listing.RetainerId,
                listing.WorldName,
                listing.WorldId,
                listing.PricePerUnit,
                listing.Quantity,
                listing.IsHighQuality,
                targetSalePrice,
                ceiling,
                expectedProfit,
                1,
                SalesPerDay: salesPerDay,
                LandedCost: landedCost,
                RequiredRoiPercent: requiredRoi,
                OwnedUnitsBefore: ownedUnits,
                TargetUnits: InventoryCoveragePolicy.TargetUnits(
                    salesPerDay * captureShare, context.Policy.CoverageDaysFor(PortfolioTier.Core)),
                CaptureShare: captureShare));
        }
    }

    /// <summary>
    /// Tier the candidate, apply the per-slot value gate, and score it. ROI is already
    /// enforced by the price ceiling; this is the separate question of whether the deal
    /// deserves a whole retainer slot, which is what stops a 300% margin on a trinket.
    /// </summary>
    private static void AddCandidate(PlanningContext context, ProcurementRule rule, ProcurementOrder candidate)
    {
        var tier = rule.Steady ? PortfolioTier.Steady : PortfolioPolicy.ClassifyCandidate(rule.PreferredStock, candidate.SalesPerDay,
            candidate.ResaleValuePerSaleSlot, candidate.ExpectedProfitPerSaleSlot, context.Gates, context.Policy);
        var tiered = candidate with { Tier = tier };
        tiered = tiered with
        {
            TargetUnits = InventoryCoveragePolicy.TargetUnits(
                candidate.OwnSalesPerDay, PortfolioPolicy.CoverageDaysFor(context.Policy, rule, tiered)),
        };
        // Core stock is held to the profit floor too: a twenty-unit lot of popcorn
        // is the same wasted purchase as a twenty-unit lot of anything else.
        if (tiered.ExpectedProfitPerSaleSlot < context.Gates.MinimumProfitPerSaleSlot)
        {
            if (context.Explain)
                context.Rejected.Add(Describe(tiered, false,
                    $"would earn {tiered.ExpectedProfitPerSaleSlot:N0} gil, and a lot has to earn {context.Gates.MinimumProfitPerSaleSlot:N0}"));
            return;
        }
        // No score is stored here. What a stack is worth depends on the inventory it
        // will land behind, and that is only known during allocation - so the score
        // is computed there, per candidate, per iteration.
        context.Candidates.Add(tiered);
    }

    private static PortfolioDecision Describe(ProcurementOrder order, bool selected, string reason) => new(
        order.ItemId, order.ItemName, order.IsHighQuality, order.Tier, selected, reason,
        order.SalesPerDay, order.ExpectedProfit, order.NetRoiPercent, order.EstimatedDaysToSell,
        order.ExpectedResaleValue, order.CapitalAtRisk, order.ExpectedNetProceeds,
        order.ExpectedGilPerDay, order.InventoryCoverageDays, order.CoverageDaysAfterPurchase, order.Quantity,
        order.MarginalGilPerDay, order.MarginalDaysToClear, order.AllocationScore);

    /// <summary>
    /// Bounded search budget for the constrained-capital improvement pass. Greedy is
    /// still the allocator; this only re-runs it a handful of times.
    /// </summary>
    private const int MaximumImprovementDrops = 8;
    private const int MaximumImprovementRounds = 3;
    // Really good deals can make a basket of many more lots than a trip has listings for. One lot
    // of so many hardly matters, and trying them all took half a second of the game's own thread.
    private const int MaximumImprovedLots = 24;

    /// <summary>
    /// Choose the basket.
    ///
    /// Greedy selection on marginal value, then a small bounded repair step for the
    /// one case greedy is known to get wrong: a tight gil budget where one expensive
    /// stack crowds out two cheaper ones that are together worth more. Both are done
    /// for each order of picking, and the basket worth most is used.
    /// </summary>
    private static ProcurementPlan Allocate(
        PlanningContext context, uint budget, int saleSlots, int inventorySlots,
        IReadOnlyList<StockExposure> owned, int capacitySlots, bool useWeeklyShare)
    {
        var ownedSlots = PortfolioPolicy.ListingsByTier(owned);
        var opening = PortfolioPolicy.Summarize(
            ownedSlots, Math.Min(saleSlots, inventorySlots), capacitySlots, context.Gates);
        if (context.Candidates.Count == 0)
            return new(DateTimeOffset.UtcNow, [], 0, 0, 0, opening, context.Rejected);

        // Several ways through the same offers, judged by the same score: the best lot first, the
        // most for each slot it takes, and, when the gil runs out, the most for each gil it costs.
        // The first spends ten slots on one good lot of small listings, or all the gil on one
        // expensive lot; each of the others passes over a good lot for the small ones in its
        // place. All are repaired before they are compared: the one that starts behind can end ahead.
        var offers = new Offers(context, new(saleSlots, inventorySlots), budget, owned, ownedSlots, opening, useWeeklyShare);
        AllocationOutcome? best = null;
        var gilRanOut = false;
        foreach (var order in new[] { PickBy.Worth, PickBy.WorthPerSlot, PickBy.WorthPerGil })
        {
            if (order == PickBy.WorthPerGil && !gilRanOut)
                continue;
            var start = SelectGreedily(offers, null, order);
            gilRanOut |= start.BudgetBlocked;
            var basket = ImproveUnderConstrainedCapital(offers, start);
            if (best is null || basket.Objective > best.Objective)
                best = basket;
        }
        // The reasons are only written down for the basket that is used.
        var outcome = context.Explain ? SelectGreedily(offers, best!.Caps, best.PickedBy, explain: true) : best!;

        return new(DateTimeOffset.UtcNow, outcome.Orders,
            (uint)Math.Min(outcome.Spent, uint.MaxValue),
            (uint)Math.Min(outcome.Profit, uint.MaxValue), outcome.Orders.Sum(x => x.Listings),
            PortfolioPolicy.Summarize(outcome.TierSlots, 0, capacitySlots, context.Gates),
            context.Rejected.Concat(outcome.Notes).ToArray());
    }

    /// <summary>
    /// Repeated best-choice selection.
    ///
    /// Each iteration re-scores every surviving candidate against the inventory that
    /// now exists - including everything selected earlier in this same pass - and
    /// takes the best one. That is the whole of the marginal model: the second stack
    /// of a market is scored over the days it will actually take to clear behind the
    /// first, so a market's attractiveness decays as the position fills and other
    /// opportunities overtake it without any category quota saying that they must.
    ///
    /// Every rejection below is a capacity or concentration limit, and all of them
    /// are monotone - holdings, spend and slots only ever grow - so a candidate that
    /// fails one can never become feasible later and is dropped for good. Each
    /// improvement trial starts afresh from all the offers, so dropped candidates
    /// are available again when a trial frees capital or coverage.
    ///
    /// This runs up to a hundred times for one plan, on the game's own thread, so the
    /// loop works on numbers alone: orders are only made of the lots it picks.
    /// </summary>
    private static AllocationOutcome SelectGreedily(
        Offers offers, IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), int>? caps, PickBy pickBy, bool explain = false)
    {
        var context = offers.Context;
        var policy = context.Policy;
        var budget = offers.Budget;
        var opening = offers.Opening;
        var tierSlots = new Dictionary<PortfolioTier, int>(offers.OwnedTierSlots);
        var opportunisticSlots = tierSlots.GetValueOrDefault(PortfolioTier.Opportunistic);
        var orders = new List<ProcurementOrder>();
        var notes = new List<PortfolioDecision>();
        ulong spent = 0, profit = 0, opportunisticSpent = 0;
        ulong nonPreferredSpent = 0, steadySpent = 0;
        var steadySlots = tierSlots.GetValueOrDefault(PortfolioTier.Steady);
        var steadyCapital = SteadyGoodsPolicy.GilLeft(budget, context.Gates);
        var nonPreferredSlots = 0;
        // Two different limits. A lot takes a bag slot, and it fills as many retainer
        // listings as its units make: a 99-lot of popcorn sold in fifties fills two,
        // while three small lots of one item may share a single listing.
        var listingsAdded = 0;
        decimal objective = 0;
        var budgetBlocked = false;

        var opportunisticCapital = budget * context.Gates.OpportunisticMaximumPercent / 100m;
        var remaining = offers.StartAfresh();
        var left = remaining.Length;

        // The last open sale slot may take a lot that fills more than one listing; the
        // rest of it waits in the bags as the next refill.
        while (orders.Count < offers.Limits.InventorySlots && left > 0)
        {
            // From then on only really good deals come along. They used to stay behind for a trip's
            // worth of ordinary potions, with millions of gil left over.
            var full = listingsAdded >= offers.Limits.SaleSlots;
            if (full && !context.GoodDealsNeedNoRoom)
                break;
            Lot? best = null;
            var kept = 0;

            for (var i = 0; i < left; i++)
            {
                var lot = remaining[i];
                var market = lot.Market;
                var item = market.Item;
                // What a lot is worth depends on the stock of its own item and nothing
                // else, so it is only worked out again after that item was picked, and only
                // once no limit is in its way. Doing it for every lot on every pick took a
                // visible part of a frame.
                var isNew = lot.SeenAt != item.Picks;
                if (isNew)
                {
                    lot.PlaceBehind();
                    if (explain)
                        lot.Score(pickBy);
                }

                if (full && !(lot.IsGoodDeal && lot.Tier is PortfolioTier.Core or PortfolioTier.Secondary))
                {
                    if (explain) notes.Add(Describe(lot.AsScored(), false, NoRoom));
                    continue;
                }
                // Counts stock already listed, so a retainer full of trinkets
                // actively blocks buying more of them.
                if (lot.Tier == PortfolioTier.Opportunistic)
                {
                    if (opportunisticSlots + lot.ConcentrationSlots > opening.OpportunisticCap)
                    {
                        if (explain)
                            notes.Add(Describe(lot.AsScored(), false,
                                $"opportunistic goods already take {opportunisticSlots} of their {opening.OpportunisticCap} listings"));
                        continue;
                    }
                    if (opportunisticSpent + lot.Cost > opportunisticCapital)
                    {
                        if (explain) notes.Add(Describe(lot.AsScored(), false, "the gil for opportunistic goods is used up"));
                        continue;
                    }
                }
                // Slow goods have listings and gil of their own: they neither take what the busy
                // lines need nor wait for the bags to run out of those.
                if (lot.Tier == PortfolioTier.Steady)
                {
                    if (steadySlots + lot.TierSlots > opening.SteadyCap)
                    {
                        if (explain)
                            notes.Add(Describe(lot.AsScored(), false,
                                $"steady goods already take {steadySlots} of their {opening.SteadyCap} listings"));
                        continue;
                    }
                    if (steadySpent + lot.Cost > steadyCapital)
                    {
                        if (explain)
                            notes.Add(Describe(lot.AsScored(), false,
                                $"steady goods may take {steadyCapital:N0} gil more, and {steadySpent:N0} of it is planned"));
                        continue;
                    }
                }
                // The limits on one item, unchanged until it is picked again.
                if (isNew)
                {
                    if (caps is not null && caps.TryGetValue(market.Key, out var cap) && market.Lots >= cap)
                    {
                        if (explain) notes.Add(Describe(lot.AsScored(), false, "held back so cheaper stock could use the gil"));
                        continue;
                    }
                    // The lots picked before it may have moved this one past a quick sale.
                    if (policy.QuickSaleRoiPercent > 0 && lot.DaysToClear > policy.QuickSaleDays &&
                        lot.Order.NetRoiPercent < PortfolioPolicy.UsualRoiPercent(
                            policy, lot.Rule, lot.Order.SalesPerDay, lot.Order.TargetSalePrice, lot.Order.Quantity))
                    {
                        if (explain)
                            notes.Add(Describe(lot.AsScored(), false,
                                $"a {lot.Order.NetRoiPercent:N0}% margin is only taken on stock that sells within " +
                                $"{policy.QuickSaleDays:N1} day(s), and this would take {lot.DaysToClear:N1}"));
                        continue;
                    }
                    if (item.Slots >= lot.MaximumSlots)
                    {
                        if (explain)
                            notes.Add(Describe(lot.AsScored(), false,
                                $"{item.Slots} of at most {lot.MaximumSlots} listings of it are taken"));
                        continue;
                    }
                    if (lot.Long is { } tooLong && !tooLong.MayBeBought(market.Held, policy.AllStockKnown))
                    {
                        if (explain) notes.Add(Describe(lot.AsScored(), false, tooLong.WhyNot(market.Held, policy.AllStockKnown)));
                        continue;
                    }
                    if (lot.CoverageDays > 0)
                    {
                        if (!lot.Room.CanAdd(market.Held, lot.Order.Quantity))
                        {
                            if (explain)
                                notes.Add(Describe(lot.AsScored(), false,
                                    lot.Long is { } tooMany ? tooMany.WhyNot(market.Held, policy.AllStockKnown) :
                                    lot.Order.SalesPerDay <= 0
                                        ? "too few sales to know how much of it is enough"
                                        : $"{InventoryCoveragePolicy.CoverageDays(market.Held, lot.OwnSalesPerDay):N1} days of it are held, and " +
                                          (policy.MarginPointsPerDay > 0 && lot.Tier != PortfolioTier.Steady
                                              ? $"at a {lot.Order.NetRoiPercent:N0}% margin " : string.Empty) +
                                          $"{lot.CoverageDays:N1} are the most"));
                            continue;
                        }
                    }
                    else if (offers.UseWeeklyShare && market.Bought + lot.Order.Quantity > market.WeeklyShare)
                    {
                        if (explain) notes.Add(Describe(lot.AsScored(), false, "weekly market-share limit reached for this item"));
                        continue;
                    }
                }
                if (lot.IsSpareStock)
                {
                    var noGil = context.NonPreferredGilBudget is { } otherBudget && nonPreferredSpent + lot.Cost > otherBudget;
                    budgetBlocked |= noGil;
                    if (context.NonPreferredSaleSlots is { } otherSlots && nonPreferredSlots >= otherSlots)
                    {
                        if (explain) notes.Add(Describe(lot.AsScored(), false, NoListingForOtherGoods(otherSlots)));
                        continue;
                    }
                    if (noGil)
                    {
                        if (explain) notes.Add(Describe(lot.AsScored(), false, NoGilForOtherGoods));
                        continue;
                    }
                }
                if (spent + lot.Cost > budget)
                {
                    // Spending only grows in this pass. A trial starts afresh, so
                    // there is no need to reconsider or log this rejection on every pick.
                    budgetBlocked = true;
                    if (explain) notes.Add(Describe(lot.AsScored(), false, "not enough gil left for it on this trip"));
                    continue;
                }

                if (isNew)
                    lot.Score(pickBy);
                remaining[kept++] = lot;
                if (best is null || IsBetter(lot, best))
                    best = lot;
            }
            left = kept;

            if (best is null)
                break;

            var chosen = best.AsScored();
            var held = best.Market;
            var filled = best.SlotsTaken;
            orders.Add(chosen with { Listings = filled });
            if (explain)
                notes.Add(Describe(chosen, true, SelectionReason(chosen, best.CoverageDays, best.Long)));
            // Counted in the retainer listings the lot will fill, the unit owned
            // stock and the per-item limit are both measured in.
            tierSlots[best.Tier] = tierSlots.GetValueOrDefault(best.Tier) + best.TierSlots;
            listingsAdded += filled;
            spent += best.Cost;
            if (best.Tier == PortfolioTier.Steady)
            {
                steadySpent += best.Cost;
                steadySlots += best.TierSlots;
            }
            else if (best.IsSpareStock)
            {
                nonPreferredSpent += best.Cost;
                nonPreferredSlots += Math.Max(1, filled);
            }
            if (best.Tier == PortfolioTier.Opportunistic)
            {
                opportunisticSpent += best.Cost;
                opportunisticSlots += best.ConcentrationSlots;
            }
            profit += chosen.ExpectedProfit;
            objective += best.Worth;
            held.Take(best);

            // Only the chosen listing leaves the pool.
            kept = 0;
            for (var i = 0; i < left; i++)
                if (!SameListing(remaining[i].Order, chosen))
                    remaining[kept++] = remaining[i];
            left = kept;
        }

        if (explain)
            for (var i = 0; i < left; i++)
            {
                remaining[i].PlaceBehind();
                remaining[i].Score(pickBy);
                notes.Add(Describe(remaining[i].AsScored(), false, NoRoom));
            }

        return new(orders, notes, spent, profit, objective, tierSlots, budgetBlocked, caps, pickBy);
    }

    private const string NoRoom = "no room for another listing on this trip";

    /// <summary>Why an ordinary lot of a line that is not preferred is left: its part of the gil.</summary>
    public const string NoGilForOtherGoods = "the part of the gil for other spare stock is used up; the rest is for preferred lines";

    /// <summary>The same, for the listings such goods may fill.</summary>
    public static string NoListingForOtherGoods(int listings) => listings <= 0
        ? "enough waits in the bags, so of goods that are not preferred only a really good deal is bought"
        : $"the {listings} listing(s) for goods that are not preferred are taken; past them only a really good deal is bought";

    /// <summary>
    /// The repair step for constrained capital.
    ///
    /// Greedy takes the highest-scoring stack it can afford, which under a tight
    /// budget can spend on one candidate worth 300k what would have bought two worth
    /// 200k each. Rather than build an optimiser, drop one selected stack at a time -
    /// the expensive ones first, since those are what crowd the rest out - and re-run
    /// the same greedy selection without it. A replacement basket is adopted only if
    /// the total objective strictly improves, and it is produced by that same
    /// routine, so every budget, slot, coverage, concentration, opportunistic and
    /// rule constraint is enforced identically.
    ///
    /// Bounded at 2 x MaximumImprovementRounds x MaximumImprovementDrops re-runs for each
    /// order of picking, and skipped entirely unless the budget actually stopped
    /// something - so a large wallet pays nothing for it.
    /// </summary>
    private static AllocationOutcome ImproveUnderConstrainedCapital(Offers offers, AllocationOutcome current)
    {
        var caps = new Dictionary<(uint, bool), int>();
        for (var round = 0; round < MaximumImprovementRounds; round++)
        {
            if (!current.BudgetBlocked || current.Orders.Count == 0 ||
                current.Orders.Count > Math.Max(MaximumImprovedLots, offers.Limits.SaleSlots))
                break;

            AllocationOutcome? bestAlternative = null;
            (uint, bool) bestKey = default;
            var bestCap = 0;

            // The neighbourhood: for each market in the basket, what if it were
            // allowed one fewer stack, or none at all? Expressed as a slot cap
            // rather than as a banned listing, because banning one listing of a
            // market that has identical siblings changes nothing - the sibling
            // simply takes its place, and the trial is wasted.
            var groups = current.Orders
                .GroupBy(x => (x.ItemId, x.IsHighQuality))
                .Select(g => (Key: g.Key, Stacks: g.Count(), Capital: g.Sum(x => (decimal)x.CapitalAtRisk)))
                .OrderByDescending(g => g.Capital)
                .ThenBy(g => g.Key.ItemId)
                .ThenBy(g => g.Key.IsHighQuality)
                .Take(MaximumImprovementDrops)
                .ToArray();

            foreach (var group in groups)
            {
                foreach (var cap in group.Stacks > 1 ? new[] { group.Stacks - 1, 0 } : [0])
                {
                    if (caps.TryGetValue(group.Key, out var standing) && standing <= cap)
                        continue;
                    var trial = new Dictionary<(uint, bool), int>(caps) { [group.Key] = cap };
                    var alternative = SelectGreedily(offers, trial, current.PickedBy);
                    if (alternative.Objective <= current.Objective)
                        continue;
                    if (bestAlternative is null || IsBetterBasket(alternative, bestAlternative))
                    {
                        bestAlternative = alternative;
                        bestKey = group.Key;
                        bestCap = cap;
                    }
                }
            }

            if (bestAlternative is null)
                break;
            caps[bestKey] = bestCap;
            current = bestAlternative;
        }
        return current;
    }

    /// <summary>Total order over lots, so selection is deterministic.</summary>
    private static bool IsBetter(Lot x, Lot y)
    {
        // Settles nearly every comparison, and takes a fraction of the time a decimal does.
        if (Math.Abs(x.RoughRank - y.RoughRank) > y.RoughRank * 1e-9) return x.RoughRank > y.RoughRank;
        if (x.Rank != y.Rank) return x.Rank > y.Rank;
        if (x.Worth != y.Worth) return x.Worth > y.Worth;
        if (x.Order.ExpectedProfit != y.Order.ExpectedProfit) return x.Order.ExpectedProfit > y.Order.ExpectedProfit;
        if (x.DaysToClear != y.DaysToClear) return x.DaysToClear < y.DaysToClear;
        // Deploying more capital productively is a late tie-break, never a reason.
        if (x.Cost != y.Cost) return x.Cost > y.Cost;
        if (x.Rule.TourPriority != y.Rule.TourPriority) return x.Rule.TourPriority < y.Rule.TourPriority;
        if (x.Order.ItemId != y.Order.ItemId) return x.Order.ItemId < y.Order.ItemId;
        if (x.Order.IsHighQuality != y.Order.IsHighQuality) return !x.Order.IsHighQuality;
        if (x.Order.ListingId != y.Order.ListingId) return x.Order.ListingId < y.Order.ListingId;
        return string.CompareOrdinal(x.Order.WorldName, y.Order.WorldName) < 0;
    }

    private static bool SameListing(ProcurementOrder x, ProcurementOrder y) =>
        x.ItemId == y.ItemId && x.IsHighQuality == y.IsHighQuality && x.ListingId == y.ListingId &&
        string.Equals(x.WorldName, y.WorldName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Total order over complete baskets, so the repair step is deterministic.</summary>
    private static bool IsBetterBasket(AllocationOutcome x, AllocationOutcome y)
    {
        if (x.Objective != y.Objective) return x.Objective > y.Objective;
        if (x.Profit != y.Profit) return x.Profit > y.Profit;
        if (x.Spent != y.Spent) return x.Spent < y.Spent;
        return x.Orders.Count > y.Orders.Count;
    }

    /// <summary>What one plan may choose from, and the limits it is held to.</summary>
    private sealed class Offers
    {
        private readonly Lot[] lots;
        private readonly Lot[] pool;
        private readonly HeldMarket[] markets;

        public Offers(
            PlanningContext context, SlotLimits limits, uint budget, IReadOnlyList<StockExposure> owned,
            IReadOnlyDictionary<PortfolioTier, int> ownedTierSlots, PortfolioAllocationSummary opening, bool useWeeklyShare)
        {
            (Context, Limits, Budget, OwnedTierSlots, Opening, UseWeeklyShare) =
                (context, limits, budget, ownedTierSlots, opening, useWeeklyShare);
            var items = new Dictionary<uint, HeldItem>();
            var held = new Dictionary<(uint, bool), HeldMarket>();
            lots = new Lot[context.Candidates.Count];
            pool = new Lot[lots.Length];
            for (var i = 0; i < lots.Length; i++)
            {
                var order = context.Candidates[i];
                var key = (order.ItemId, order.IsHighQuality);
                if (!held.TryGetValue(key, out var market))
                {
                    if (!items.TryGetValue(order.ItemId, out var item))
                        items[order.ItemId] = item = new(owned.Where(x => x.ItemId == order.ItemId).Sum(x => x.SaleSlots));
                    held[key] = market = new(key, item, context.OwnedUnits.GetValueOrDefault(key),
                        context.WeeklyShareLimits.GetValueOrDefault(key));
                }
                lots[i] = new(order, context.Rules[order.ItemId], market, context.Policy, context.Gates.MinimumProfitPerSaleSlot);
            }
            markets = [.. held.Values];
        }

        public PlanningContext Context { get; }
        public SlotLimits Limits { get; }
        public uint Budget { get; }
        public IReadOnlyDictionary<PortfolioTier, int> OwnedTierSlots { get; }
        public PortfolioAllocationSummary Opening { get; }
        public bool UseWeeklyShare { get; }

        /// <summary>Every lot on offer again, and nothing held but the stock there was before the plan.</summary>
        public Lot[] StartAfresh()
        {
            foreach (var market in markets)
                market.StartAfresh();
            foreach (var lot in lots)
                lot.SeenAt = -1;
            lots.CopyTo(pool, 0);
            return pool;
        }
    }

    /// <summary>What is held of one item while a basket is chosen, both qualities together.</summary>
    private sealed class HeldItem(int ownedSlots)
    {
        public readonly int OwnedSlots = ownedSlots;
        public int Slots;
        /// <summary>How often it was picked so far. Its lots are scored again after each time.</summary>
        public int Picks;
    }

    /// <summary>What is held of one item in one quality while a basket is chosen.</summary>
    private sealed class HeldMarket((uint ItemId, bool IsHighQuality) key, HeldItem item, ulong ownedUnits, ulong weeklyShare)
    {
        public readonly (uint ItemId, bool IsHighQuality) Key = key;
        public readonly HeldItem Item = item;
        public readonly ulong WeeklyShare = weeklyShare;
        /// <summary>Units owned before the plan and picked in it.</summary>
        public ulong Held;
        public ulong Bought;
        /// <summary>Lots picked, so a trial can say "one fewer of this" whichever listing it was.</summary>
        public int Lots;

        public void StartAfresh()
        {
            (Held, Bought, Lots) = (ownedUnits, 0, 0);
            (Item.Slots, Item.Picks) = (Item.OwnedSlots, 0);
        }

        public void Take(Lot lot)
        {
            Held += lot.Order.Quantity;
            Bought += lot.Order.Quantity;
            Lots++;
            Item.Slots += lot.ConcentrationSlots;
            Item.Picks++;
        }
    }

    /// <summary>
    /// One lot on offer. What no purchase changes is worked out once; the rest is what the
    /// lot was worth when it was last scored.
    /// </summary>
    private sealed class Lot(
        ProcurementOrder order, ProcurementRule rule, HeldMarket market, ProcurementEconomicPolicy policy, uint leastProfit)
    {
        public readonly ProcurementOrder Order = order;
        public readonly ProcurementRule Rule = rule;
        public readonly HeldMarket Market = market;
        public readonly PortfolioTier Tier = order.Tier;
        public readonly ulong Cost = order.CapitalAtRisk;
        public readonly decimal OwnSalesPerDay = order.OwnSalesPerDay;
        public readonly decimal CoverageDays = PortfolioPolicy.CoverageDaysFor(policy, rule, order);
        public readonly CoverageRoom Room = InventoryCoveragePolicy.RoomFor(order.SalesPerDay, order.CaptureShare,
            PortfolioPolicy.CoverageDaysFor(policy, rule, order), policy.OvershootDaysFor(order.Tier));
        public readonly int MaximumSlots = EffectiveMaximumSlots(policy, rule, order);
        /// <summary>Set when it takes longer to sell than a first lot usually may.</summary>
        public readonly LongLot? Long = PortfolioPolicy.LongLotOf(
            policy, rule, order, order.Quantity, order.CapitalAtRisk, order.ExpectedNetProceeds, leastProfit);
        private readonly decimal weight = policy.ScoreWeightFor(order.Tier);
        private readonly int listingSize = ResaleStockPolicy.ListingQuantity(rule, rule.ItemName, order.TargetSalePrice);
        private readonly bool isOtherStock = !rule.PreferredStock && order.Tier != PortfolioTier.Steady;
        // Worked out once: most lots are none, and need no second look each time stock is placed.
        private readonly bool hasGoodMargin = policy.IsGoodDeal(order.NetRoiPercent, decimal.MaxValue);
        private ulong heldBefore;
        private (PickBy PickedBy, decimal Worth, decimal Rank, double RoughRank)? first;

        /// <summary>How often its item had been picked when it was last looked at.</summary>
        public int SeenAt = -1;

        /// <summary>
        /// Retainer listings it adds once the units already chosen in the same plan are pooled
        /// with it, at the size they will be listed in at the resale price. Zero when it only
        /// tops up a listing the earlier lots left part-filled.
        /// </summary>
        public int Listings;

        /// <summary>
        /// A high margin that also earns enough a day, until enough of it is held to make the next lot
        /// wait. Or one that has paid for itself several times over long before all of it is sold, and
        /// has earned what makes its slots worth it by then.
        /// </summary>
        public bool IsGoodDeal;

        /// <summary>Held to the part of the gil and the listings that other spare stock may take. A really good deal is not.</summary>
        public bool IsSpareStock => isOtherStock && !IsGoodDeal;

        // Next to nothing of its line is in stock when a long lot is bought, and it counts for all its days.
        public decimal DaysToClear => Long?.Days ?? PortfolioPolicy.MarginalDaysToClear(heldBefore, Order.Quantity, OwnSalesPerDay);

        /// <summary>
        /// What one more stack is worth right now: gil per day of committed capital given
        /// the units already queued in front of it, weighted by the market's class.
        ///
        /// Preference is a weight on the economics, never a bypass of them - an
        /// outstanding non-core opportunity can still beat a poor core one.
        /// </summary>
        public decimal Worth;

        /// <summary>What it is picked by: its worth, alone or for each sale slot or gil it takes.</summary>
        public decimal Rank;
        public double RoughRank;

        // Limits on concentration count every lot as at least one slot, so a line cannot
        // slip past them by being bought in crumbs that share a listing.
        public int ConcentrationSlots => Math.Max(1, Listings);

        /// <summary>
        /// What it adds to the listings its tier may take. A steady line has one listing and no
        /// more, so only the first lot of it counts.
        /// </summary>
        public int TierSlots => Tier != PortfolioTier.Steady ? ConcentrationSlots : Market.Item.Slots == 0 ? 1 : 0;

        /// <summary>
        /// Open sale slots it takes. What the item may not list at once waits in the bags for its
        /// next free slot, and leaves the other open ones to other goods.
        /// </summary>
        public int SlotsTaken => Tier == PortfolioTier.Steady ? TierSlots
            : Math.Min(Listings, Math.Max(1, MaximumSlots - Market.Item.Slots));

        /// <summary>Puts it behind the stock there is now.</summary>
        public void PlaceBehind()
        {
            SeenAt = Market.Item.Picks;
            heldBefore = Market.Held;
            Listings = ListingSizePolicy.Count(Market.Bought + Order.Quantity, listingSize) -
                       ListingSizePolicy.Count(Market.Bought, listingSize);
            IsGoodDeal = hasGoodMargin && (Long is { } slow && policy.IsGoodDeal(slow) ||
                policy.IsGoodDeal(Order.NetRoiPercent, Order.GilPerDayOver(DaysToClear) / ConcentrationSlots));
        }

        /// <summary>What it is worth where it was last placed.</summary>
        public void Score(PickBy pickBy)
        {
            // Before anything of its item is picked that is the same in every pass.
            if (SeenAt == 0 && first is { } known && known.PickedBy == pickBy)
            {
                (Worth, Rank, RoughRank) = (known.Worth, known.Rank, known.RoughRank);
                return;
            }
            Worth = Order.GilPerDayOver(DaysToClear) * weight;
            Rank = pickBy switch
            {
                PickBy.WorthPerGil => Worth / Math.Max(1, Cost),
                // A lot that only tops up a listing takes no slot at all, so it comes first.
                PickBy.WorthPerSlot => SlotsTaken == 0 ? decimal.MaxValue : Worth / SlotsTaken,
                _ => Worth,
            };
            RoughRank = (double)Rank;
            if (SeenAt == 0)
                first = (pickBy, Worth, Rank, RoughRank);
        }

        /// <summary>The order for it, with what it was last found to be worth.</summary>
        public ProcurementOrder AsScored() =>
            Order with { OwnedUnitsBefore = heldBefore, Listings = Listings, AllocationScore = Worth };
    }

    /// <summary>One complete candidate basket and what it is worth.</summary>
    private sealed record AllocationOutcome(
        IReadOnlyList<ProcurementOrder> Orders,
        IReadOnlyList<PortfolioDecision> Notes,
        ulong Spent,
        ulong Profit,
        // Sum of the marginal, class-weighted gil per day of every selected stack,
        // evaluated in the order it was selected. This is what the repair step
        // maximises, so the two passes optimise the same quantity.
        decimal Objective,
        IReadOnlyDictionary<PortfolioTier, int> TierSlots,
        bool BudgetBlocked,
        // How it was chosen, so the same basket can be chosen again with its reasons.
        IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), int>? Caps,
        PickBy PickedBy);

    /// <summary>What the next lot is picked by. Whole baskets are always compared by their worth.</summary>
    private enum PickBy { Worth, WorthPerSlot, WorthPerGil }

    /// <summary>
    /// How many retainer listings one item may occupy. The fixed per-rule number is a
    /// floor, not a ceiling: a market whose own demand supports more inventory is
    /// allowed more, up to a hard emergency limit that no amount of demand can exceed.
    /// Measured in listings, like the owned stock it is compared with, so a line
    /// listed smaller than it is bought is not refused while demand still has room.
    /// </summary>
    public static int EffectiveMaximumSlots(
        ProcurementEconomicPolicy policy, ProcurementRule rule, ProcurementOrder candidate)
    {
        if (rule.Steady)
            return SteadyGoodsPolicy.MaximumListingsHeld(rule.IsSoldSingly(), candidate.SalesPerDay);
        if (policy.UsesBulkStockTarget(rule.PreferredStock, candidate.SalesPerDay,
                (ulong)candidate.TargetSalePrice * (uint)Math.Max(1, rule.TargetStackSize)))
            return int.MaxValue;
        var days = PortfolioPolicy.CoverageDaysFor(policy, rule, candidate);
        if (days <= 0)
            return rule.MaximumSaleSlots;
        var demandSlots = InventoryCoveragePolicy.DemandJustifiedSlots(
            candidate.OwnSalesPerDay, days + policy.CoverageOvershootDays,
            ResaleStockPolicy.ListingQuantity(rule, rule.ItemName, candidate.TargetSalePrice),
            policy.EmergencyMaximumSlotsPerItem);
        return Math.Min(policy.EmergencyMaximumSlotsPerItem, Math.Max(rule.MaximumSaleSlots, demandSlots));
    }

    /// <summary>Open retainer sale slots, and the bag slots left to carry lots home in.</summary>
    private readonly record struct SlotLimits(int SaleSlots, int InventorySlots);

    private static string SelectionReason(ProcurementOrder order, decimal coverageDays, LongLot? longLot)
    {
        var basis = order.Tier switch
        {
            PortfolioTier.Core => "a preferred line",
            PortfolioTier.Secondary => "a busy market",
            PortfolioTier.Steady => "slow stock whose price has held for weeks",
            _ => "a small deal, and there is room for one",
        };
        return longLot is { } slow ? $"{basis}; {slow.WhyBought}"
            : coverageDays > 0
            ? $"{basis}; {order.InventoryCoverageDays:N1} days of it are held and {coverageDays:N1} are the most at its margin"
            : basis;
    }

    private static Dictionary<uint, ProcurementRule> EnabledRules(IReadOnlyList<ProcurementRule> rules) =>
        rules.Where(x => x.Enabled && x.ItemId != 0 && !x.LiquidateOnly && !x.ReserveHeldUnits)
            .GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => x.First());

    private static IEnumerable<bool> EligibleQualities(ProcurementRule rule, bool highQualityOnly)
    {
        foreach (var quality in new[] { false, true })
            if (ResaleStockPolicy.BuyableQuality(rule, quality, highQualityOnly))
                yield return quality;
    }

    private static uint Median(IEnumerable<uint> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0)
            return 0;
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 0
            ? (uint)(((ulong)sorted[middle - 1] + sorted[middle]) / 2)
            : sorted[middle];
    }

    /// <summary>Everything one planning run accumulates, so the two entry points share a shape.</summary>
    private sealed class PlanningContext(
        FeeModel fees, ProcurementEconomicPolicy policy, PortfolioGates gates,
        IReadOnlyDictionary<uint, ProcurementRule> rules)
    {
        public FeeModel Fees { get; } = fees;
        public ProcurementEconomicPolicy Policy { get; } = policy;
        public PortfolioGates Gates { get; } = gates;
        public IReadOnlyDictionary<uint, ProcurementRule> Rules { get; } = rules;
        public uint? NonPreferredGilBudget { get; init; }
        public int? NonPreferredSaleSlots { get; init; }
        public bool GoodDealsNeedNoRoom { get; init; }
        /// <summary>Whether to keep the reason for every lot left out.</summary>
        public bool Explain { get; init; } = true;
        public List<ProcurementOrder> Candidates { get; } = [];
        public List<PortfolioDecision> Rejected { get; } = [];
        public Dictionary<(uint, bool), ulong> WeeklyShareLimits { get; } = [];
        public Dictionary<(uint, bool), ulong> OwnedUnits { get; } = [];
    }
}
