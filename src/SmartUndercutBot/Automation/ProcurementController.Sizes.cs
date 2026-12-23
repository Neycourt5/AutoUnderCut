using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

/// <summary>
/// How large our listings are, worked out from the stock we hold and from what home
/// buyers have been seen to take. The planner, the stock count, the purchase record and
/// the bag lister all ask here, so a lot is judged by the listings it really becomes.
/// </summary>
public sealed partial class ProcurementController
{
    private readonly Dictionary<(uint ItemId, bool IsHighQuality), (DateTimeOffset At, int Units)> largestWanted = [];
    private uint listingValueTarget = ResaleStockPolicy.MinimumListingValue;
    private DateTimeOffset listingValueAt = DateTimeOffset.MinValue;

    /// <summary>
    /// What one new listing should be worth: everything on sale and in the bags, spread
    /// over the sale slots. More stock than slots makes for larger listings, not for a
    /// pile that waits in the bags.
    /// </summary>
    public uint ListingValueTarget
    {
        get
        {
            if (configuration.Current.ListingValueGoal is > 0 and var goal)
                return goal;
            var now = timeProvider.GetUtcNow();
            if (now - listingValueAt < TimeSpan.FromMinutes(1))
                return listingValueTarget;
            // Set first: counting the bags asks for listing sizes itself.
            listingValueAt = now;
            var value = repricing.ListedStock.Concat(CollectBagStock())
                .GroupBy(x => (x.ItemId, x.IsHighQuality))
                .Sum(x => (decimal)KnownUnitPrice(x.Key.ItemId, x.Key.IsHighQuality) * x.Sum(y => (long)y.Quantity));
            return listingValueTarget = ListingSizePolicy.TargetValue(value, PortfolioCapacitySlots());
        }
    }

    /// <summary>Units per listing for this item at this price.</summary>
    public int ListingUnits(uint itemId, bool highQuality, string itemName, uint unitPrice) => ListingUnits(
        configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == itemId), itemId, highQuality, itemName, unitPrice);

    private int ListingUnits(ProcurementRule? rule, uint itemId, bool highQuality, string itemName, uint unitPrice) =>
        ListingSizePolicy.Units(rule, itemName, unitPrice, ListingValueTarget, LargestWanted(itemId, highQuality));

    private int LargestWanted(uint itemId, bool highQuality)
    {
        var now = timeProvider.GetUtcNow();
        if (largestWanted.TryGetValue((itemId, highQuality), out var known) && now - known.At < TimeSpan.FromMinutes(10))
            return known.Units;
        var home = priceMemory?.Invoke()?.LatestPurchases(itemId, highQuality, now);
        var units = ListingSizePolicy.LargestWanted(home?.Purchases, home?.CoveredDays ?? 0m);
        largestWanted[(itemId, highQuality)] = (now, units);
        return units;
    }

    /// <summary>
    /// The rules as the planner should see them today: with their listing sizes worked out,
    /// and without food and potions once their season is about to end.
    /// </summary>
    private IReadOnlyList<ProcurementRule> ShoppingRules(IReadOnlyList<ProcurementRule> source)
    {
        var buysConsumables = ConsumableSeasonPolicy.IsBuying(configuration.Current.ConsumableSeasonEnds, timeProvider.GetUtcNow());
        return source.Where(x => (buysConsumables || !(x.PreferredStock || x.Consumable)) &&
            !configuration.Current.IsTakingTheLoss(x.ItemId) && (!x.Steady || MayBuy(x))).Select(Sized).ToArray();
    }

    private ProcurementRule Sized(ProcurementRule rule)
    {
        if (!rule.Enabled || rule.LiquidateOnly || rule.ItemId == 0 || rule.ListingStackSize <= 0 && !rule.ListByValue)
            return rule;
        var quality = ResaleStockPolicy.TradesHighQuality(rule);
        var price = KnownUnitPrice(rule.ItemId, quality);
        if (price == 0)
            return rule;
        var sized = rule.Clone();
        sized.MarketListingUnits = ListingUnits(rule, rule.ItemId, quality, rule.ItemName, price);
        return sized;
    }

    /// <summary>A steady line is one quality of an item. Whatever there is of the other one is the player's.</summary>
    private static bool IsOfTheLine(ProcurementRule? rule, bool highQuality) =>
        rule is not { Steady: true } || ResaleStockPolicy.QualityAllowed(rule, highQuality);

    private DateTimeOffset nextHeldStockCheck = DateTimeOffset.MinValue;
    private DateTimeOffset? slowGoodsSettledAt;

    /// <summary>
    /// A line the plugin added is not a permission to sell what the player already had of
    /// it. Whatever is in the bags when they are first readable becomes the amount kept
    /// back; until then the line is neither bought nor listed.
    /// </summary>
    private void KeepWhatWasAlreadyHeld()
    {
        var now = timeProvider.GetUtcNow();
        if (now < nextHeldStockCheck)
            return;
        nextHeldStockCheck = now.AddSeconds(1);
        if (!configuration.Current.ProcurementRules.Any(x => x.ReserveHeldUnits || x.Steady) || !playerState.IsLoaded ||
            !retainerListings.IsPlayerInventoryReady)
            return;
        var bags = retainerListings.ReadBagListingCandidates().ToLookup(x => x.ItemId);
        long Held(ProcurementRule rule) => bags[rule.ItemId].Where(x => IsOfTheLine(rule, x.IsHighQuality)).Sum(x => (long)x.Quantity);
        var changed = false;
        foreach (var rule in configuration.Current.ProcurementRules.Where(x => x.ReserveHeldUnits))
        {
            rule.ReserveHeldUnits = false;
            changed = true;
            if (Held(rule) is not (> 0 and var units))
                continue;
            if (rule.Steady)
                rule.OwnUnits = (uint)Math.Min(units, uint.MaxValue);
            else
                rule.BagReserveQuantity = Math.Max(rule.BagReserveQuantity ?? 0, (uint)Math.Min(units, uint.MaxValue));
            log.Add(AutomationLogLevel.Information,
                $"KEPT FOR YOU: the {units:N0} {rule.ItemName} already in your bags stay there. " +
                "Lower the amount kept under Stock > In your bags to sell them too.");
        }
        // Slow goods are things a player also comes by while playing: a mount, a hairstyle.
        // One more in the bags than the plugin bought is the player's own. Which ones it bought
        // is only known of the character that did.
        if (!IsActive && (!repricing.IsActive || repricing.IsWaitingForNextCheck) && repricing.LastKnownFreeSaleSlots.HasValue &&
            OwnsPositionCosts)
        {
            // Every retainer was just read. What sold is settled first, or a piece the player
            // finds would pass for the one that is gone.
            if (slowGoodsSettledAt != repricing.LastFullCheckAt)
            {
                slowGoodsSettledAt = repricing.LastFullCheckAt;
                ReconcilePositionCosts(slowGoodsOnly: true);
            }
            foreach (var rule in configuration.Current.ProcurementRules.Where(x => x.Steady))
            {
                var own = (uint)Math.Clamp(Held(rule) - BoughtUnitsNotListed(rule.ItemId), 0L, uint.MaxValue);
                if (own == rule.OwnUnits)
                    continue;
                if (own > rule.OwnUnits)
                    log.Add(AutomationLogLevel.Information,
                        $"KEPT FOR YOU: {own:N0} {rule.ItemName} in your bags were not bought by the plugin and stay there.");
                rule.OwnUnits = own;
                changed = true;
            }
        }
        if (changed)
            configuration.Save();
    }
}
