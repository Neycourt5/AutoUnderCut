using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

public sealed partial class ProcurementController
{
    // The regional comparison chooses which bargain to visit. Once there, a liquid
    // preferred market can supply a bulk holding, even when its small part-stacks
    // were counted as whole sale slots by the original basket.
    private bool CanSweepBargains(ProcurementOrder order)
    {
        var config = configuration.Current;
        var policy = Economics;
        return priorityShopping && !stockHuntScanning && config.ContinueShoppingWhenStocked &&
            !order.IsFillOrder && order.Tier == PortfolioTier.Core && IsPreferredStock(order.ItemId) &&
            policy.UsesBulkStockTarget(true, order.SalesPerDay,
                (ulong)order.TargetSalePrice * (uint)PreferredStackSize(order.ItemId)) &&
            (priorityDemand.FirstOrDefault(m => m.ItemId == order.ItemId)?.RecentSales.Count(s =>
                s.IsHighQuality == order.IsHighQuality && s.PricePerUnit > 0 && s.Quantity > 0 &&
                s.SoldAt >= timeProvider.GetUtcNow().AddDays(-7) && s.SoldAt <= timeProvider.GetUtcNow()) ?? 0) >= 3;
    }

    /// <summary>
    /// Why an order of the plan is turned down before its board is even read, or null. The
    /// bags are only read when the answer depends on them: this runs while a board loads.
    /// </summary>
    private string? RuledOut(ProcurementOrder order, IReadOnlyList<StockExposure>? owned = null)
    {
        if (priorityShopping && !HomePriceIsFresh(order.ItemId))
            return "home reference expired; refresh it next retainer pass.";
        if (order.IsFillOrder && ListableBagSlots >= Math.Min(repricing.LastKnownFreeSaleSlots ?? 0, TargetSaleSlots))
            return "empty retainer slots are already covered; the lower fill margin no longer applies.";
        // The lower fill margin exists to keep good stock flowing, not to occupy a
        // slot. Opportunistic stock never reaches it, even through a stale plan.
        if (order.IsFillOrder && order.Tier == PortfolioTier.Opportunistic)
            return "opportunistic stock cannot use the lower fill margin.";
        // An opportunistic buy planned before other stock was listed must not push
        // the portfolio past its cap.
        if (order.Tier == PortfolioTier.Opportunistic && PortfolioSummary is { OpportunisticHeadroom: <= 0 } portfolio)
            return $"{portfolio}. The opportunistic cap is reached.";
        var rule = RuleFor(order);
        return rule is null || !rule.Enabled || rule.LiquidateOnly || rule.ReserveHeldUnits ||
            !ResaleStockPolicy.BuyableQuality(rule, order.IsHighQuality, configuration.Current.BuyHighQualityOnly) ||
            !CanSweepBargains(order) &&
                (owned ?? CollectOwnedStock()).Where(x => x.ItemId == order.ItemId).Sum(x => x.SaleSlots) >=
                    ProcurementPlannerService.EffectiveMaximumSlots(Economics, rule, order)
            ? "its current rule no longer permits this order." : null;
    }

    private ProcurementRule? RuleFor(ProcurementOrder order) => ShoppingRules(configuration.Current.ProcurementRules
        .Where(x => x.ItemId == order.ItemId).Take(1).ToArray()).FirstOrDefault();

    /// <summary>
    /// Why an order would be refused whatever its board shows, or null while it can still be
    /// bought. Asked before travelling: a world used to be visited for stock that a sweep on
    /// an earlier one had already covered.
    /// </summary>
    private string? NoLongerWanted(ProcurementOrder order, IReadOnlyList<StockExposure> owned)
    {
        if (RuledOut(order, owned) is { } reason)
            return reason;
        return WhyNoMore(order, 1, order.NetRoiPercent,
            (ulong)owned.Where(x => x.ItemId == order.ItemId && x.IsHighQuality == order.IsHighQuality).Sum(x => (long)x.Quantity));
    }

    /// <summary>
    /// Why no more of a line is bought at this margin, or null. How much of it may be held
    /// depends on how good the offer is, so what counts here is the price that is really asked.
    /// </summary>
    private string? WhyNoMore(ProcurementOrder order, uint units, decimal marginPercent, ulong held)
    {
        var policy = PolicyFor(order);
        // An order whose rule is gone is turned down by the other checks.
        var days = RuleFor(order) is { } rule ? PortfolioPolicy.CoverageDaysFor(policy, rule, order, marginPercent) : policy.CoverageDaysFor(order.Tier);
        return InventoryCoveragePolicy.CanAdd(held, units, order.SalesPerDay, order.CaptureShare, days, policy.OvershootDaysFor(order.Tier))
            ? null
            : $"{InventoryCoveragePolicy.CoverageDays(held, order.OwnSalesPerDay):0.#} days of stock are held already, and at a margin of " +
              $"{marginPercent:0}% no more than {days:0.#} are bought.";
    }

    /// <summary>
    /// The other purchases of the plan that are still to come. A sweep buys more than the
    /// plan asked for, so it only gets what these leave over: materia a trip was also made
    /// for was refused at its board because nineteen stacks of potions had taken its place.
    /// </summary>
    private ProcurementOrder[] StillPlannedBesides(ProcurementOrder swept)
    {
        var owned = CollectOwnedStock();
        return worldGroups.Skip(worldIndex).SelectMany((orders, i) => i == 0 ? orders.Skip(orderIndex) : orders)
            // A line whose sweep has ended on a world is not asked for again there.
            .Where(x => (x.ItemId, x.IsHighQuality) != (swept.ItemId, swept.IsHighQuality) &&
                !finishedBargainSweeps.Contains((x.WorldName, x.ItemId, x.IsHighQuality)) && NoLongerWanted(x, owned) is null)
            .ToArray();
    }

    private bool RefreshBargainOrder(ProcurementRule sourceRule)
    {
        var template = currentOrder!;
        var config = configuration.Current;
        var others = StillPlannedBesides(template);
        var kept = others.Aggregate(0UL, (sum, x) => sum + x.CapitalAtRisk);
        var budget = (uint)Math.Max(0m, (decimal)SpendableGil() - kept);
        // The comparison chose each lot on this board on its own merits and allows it at the
        // price it was seen at, so the sweep goes up to the dearest of them. It used to stop
        // at the price of the first, which dropped the rest of the plan and still counted
        // the market as done.
        var maximumPrice = (worldIndex < worldGroups.Count ? worldGroups[worldIndex] : Enumerable.Empty<ProcurementOrder>())
            .Where(x => x.ItemId == template.ItemId && x.IsHighQuality == template.IsHighQuality)
            .Append(template)
            .Max(x => Math.Min(x.PricePerUnit, x.MaximumAcceptableUnitPrice));
        var rule = sourceRule.Clone();
        rule.MaximumUnitPrice = rule.MaximumUnitPrice > 0
            ? Math.Min(rule.MaximumUnitPrice, maximumPrice) : maximumPrice;
        // A purchase lot is not a permanent retainer listing: 97 lots of 25 can be
        // sold as 25 lots of 99. Bound this holding by units/demand and actual bag
        // space, rather than the normal per-item or replacement-buffer slot cap.
        var demand = priorityDemand.First(m => m.ItemId == template.ItemId);
        var live = market.ReadLiveListings(template.ItemId).Where(x =>
            x.IsHighQuality == template.IsHighQuality &&
            !goneListingIds.Contains((WorldName, x.ListingId)) &&
            !excludedListingIds.Contains(x.ListingId) &&
            GetPurchaseCost(x) <= budget &&
            config.Fees.NetProceeds(template.TargetSalePrice, x.Quantity) >=
                GetPurchaseCost(x) * (1m + RequiredPurchaseRoi(template) / 100m) &&
            (decimal)config.Fees.NetProceeds(template.TargetSalePrice, x.Quantity) - GetPurchaseCost(x) >=
                (decimal)config.ProcurementMinimumProfitPerUnit * x.Quantity)
            .Select(x => new ProcurementMarketListing(x.ItemId, x.ListingId, x.RetainerId,
                WorldName, 0, x.PricePerUnit, x.Quantity, x.IsHighQuality)).ToArray();
        var refreshed = planner.BuildPlan(new(
            [demand with { Listings = live }], [rule], budget, 1,
            Math.Max(0, (int)market.FreeInventorySlots - config.ProcurementInventoryReserve - others.Length),
            config.ProcurementMinimumRoiPercent, config.ProcurementMinimumProfitPerUnit,
            HomeWorld: homeWorld, OwnedRetainerIds: retainerListings.OwnedRetainerIds,
            OwnedStock: CollectOwnedStock(), HighQualityOnly: config.BuyHighQualityOnly,
            ResaleListings: homePrices.GetValueOrDefault(template.ItemId) ?? [],
            Portfolio: config.PortfolioGates, PortfolioCapacitySlots: PortfolioCapacitySlots(),
            MarketTaxPercent: config.Fees.MarketTaxPercent,
            Economics: Economics));
        if (refreshed.Orders.FirstOrDefault() is { } next)
        {
            currentOrder = next with
            {
                MaximumAcceptableUnitPrice = Math.Min(maximumPrice, next.MaximumAcceptableUnitPrice),
                TargetSalePrice = Math.Min(template.TargetSalePrice, next.TargetSalePrice),
                RequiredRoiPercent = Math.Max(template.RequiredRoiPercent, next.RequiredRoiPercent),
            };
            return true;
        }

        finishedBargainSweeps.Add((WorldName, template.ItemId, template.IsHighQuality));
        // A sweep ends for two very different reasons. If nothing worth a sale slot
        // is left at our price the market really is clean and the next trip should
        // not come back. If such lots remain and only the wallet or the bags stopped
        // us, this is exactly the market to open the next circuit on. A single cheap
        // unit is not one: it would not earn what a slot has to earn.
        var remaining = market.ReadLiveListings(template.ItemId).Where(x =>
            x.IsHighQuality == template.IsHighQuality &&
            !goneListingIds.Contains((WorldName, x.ListingId)) &&
            !excludedListingIds.Contains(x.ListingId) &&
            x.PricePerUnit <= maximumPrice &&
            config.Fees.NetProceeds(template.TargetSalePrice, x.Quantity) >=
                (decimal)GetPurchaseCost(x) + config.ProcurementMinimumProfitPerSaleSlot).ToArray();
        // What did not arrive may still be on the board, so it does not count as cleared.
        var partial = market.IsListingBoardPartial(template.ItemId);
        if (remaining.Length == 0)
        {
            if (!partial)
                sweptCleanMarkets.Add((WorldName, template.ItemId, template.IsHighQuality));
        }
        else
            // Stock is still on the board at our price and we stopped anyway. Record
            // which limit bound, so the next trip knows how hard to try to get back.
            MarkBargainStop(template.ItemId, template.IsHighQuality,
                remaining.Min(GetPurchaseCost) > budget
                    ? BargainStopReason.OutOfGil
                    : BargainStopReason.OutOfSpace);
        var units = CollectOwnedStock().Where(x => x.ItemId == template.ItemId &&
            x.IsHighQuality == template.IsHighQuality).Sum(x => (long)x.Quantity);
        var reasons = refreshed.DecisionLog.Where(x => !x.Selected).Select(x => x.Reason).Distinct().ToArray();
        var notAll = remaining.Length == 0 && partial
            ? " Not all offers on the board arrived, so it is not counted as cleared." : string.Empty;
        log.Add(AutomationLogLevel.Information,
            $"BARGAIN SWEEP COMPLETE for {template.ItemName} on {WorldName}: no further live listing at or below " +
            $"{maximumPrice:N0} gil meets the current profit, budget, demand and bag-space checks. " +
            $"Holding {units:N0} resale units; {SpendableGil():N0} spendable gil remains" +
            (others.Length > 0 ? $", {kept:N0} of it for {others.Length} other planned purchase(s). " : ". ") +
            (reasons.Length > 0 ? string.Join("; ", reasons)
                : remaining.Length == 0 ? partial ? string.Empty : "Nothing worth a sale slot is left at that price."
                : live.Length == 0 ? "What is left costs more than the gil it may use or no longer leaves the margin."
                : "What is left does not fit the plan.") + notAll);
        AdvanceOrder();
        return false;
    }
}
