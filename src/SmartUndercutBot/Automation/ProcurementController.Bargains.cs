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

    private bool RefreshBargainOrder(ProcurementRule sourceRule)
    {
        var template = currentOrder!;
        var config = configuration.Current;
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
            GetPurchaseCost(x) <= SpendableGil() &&
            config.Fees.NetProceeds(template.TargetSalePrice, x.Quantity) >=
                GetPurchaseCost(x) * (1m + RequiredPurchaseRoi(template) / 100m) &&
            (decimal)config.Fees.NetProceeds(template.TargetSalePrice, x.Quantity) - GetPurchaseCost(x) >=
                (decimal)config.ProcurementMinimumProfitPerUnit * x.Quantity)
            .Select(x => new ProcurementMarketListing(x.ItemId, x.ListingId, x.RetainerId,
                WorldName, 0, x.PricePerUnit, x.Quantity, x.IsHighQuality)).ToArray();
        var refreshed = planner.BuildPlan(new(
            [demand with { Listings = live }], [rule], SpendableGil(), 1,
            Math.Max(0, (int)market.FreeInventorySlots - config.ProcurementInventoryReserve),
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
        // A sweep ends for two very different reasons. If nothing at our price is
        // left on the board the market really is clean and the next trip should not
        // come back. If listings remain and only the wallet or the bags stopped us,
        // this is exactly the market to open the next circuit on.
        var remaining = market.ReadLiveListings(template.ItemId).Where(x =>
            x.IsHighQuality == template.IsHighQuality &&
            !goneListingIds.Contains((WorldName, x.ListingId)) &&
            !excludedListingIds.Contains(x.ListingId) &&
            x.PricePerUnit <= maximumPrice).ToArray();
        if (remaining.Length == 0)
            sweptCleanMarkets.Add((WorldName, template.ItemId, template.IsHighQuality));
        else
            // Stock is still on the board at our price and we stopped anyway. Record
            // which limit bound, so the next trip knows how hard to try to get back.
            MarkBargainStop(template.ItemId, template.IsHighQuality,
                remaining.Min(GetPurchaseCost) > SpendableGil()
                    ? BargainStopReason.OutOfGil
                    : BargainStopReason.OutOfSpace);
        var units = CollectOwnedStock().Where(x => x.ItemId == template.ItemId &&
            x.IsHighQuality == template.IsHighQuality).Sum(x => (long)x.Quantity);
        var reasons = refreshed.DecisionLog.Where(x => !x.Selected).Select(x => x.Reason).Distinct().ToArray();
        log.Add(AutomationLogLevel.Information,
            $"BARGAIN SWEEP COMPLETE for {template.ItemName} on {WorldName}: no further live listing at or below " +
            $"{maximumPrice:N0} gil meets the current profit, budget, demand and bag-space checks. " +
            $"Holding {units:N0} resale units; {SpendableGil():N0} spendable gil remains. " +
            (reasons.Length > 0 ? string.Join("; ", reasons)
                : remaining.Length == 0 ? "Nothing is left at that price."
                : live.Length == 0 ? "What is left costs more than the gil at hand or no longer leaves the margin."
                : "What is left does not fit the plan."));
        AdvanceOrder();
        return false;
    }
}
