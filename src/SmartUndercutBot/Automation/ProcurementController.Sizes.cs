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
    private IReadOnlyList<StockExposure>? listingValueOf;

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
            // On the way to another world the bags cannot be read, and without them half of the stock would be
            // missing. What was worked out before holds until they can.
            var readable = retainerListings.IsPlayerInventoryReady;
            if (listingValueOf is not null && (!readable ||
                    now - listingValueAt < TimeSpan.FromMinutes(1) && ReferenceEquals(listingValueOf, repricing.ListedStock)))
                return listingValueTarget;
            // Set first: counting the bags asks for listing sizes itself.
            listingValueAt = readable ? now : DateTimeOffset.MinValue;
            listingValueOf = repricing.ListedStock;
            var before = listingValueTarget;
            var value = repricing.ListedStock.Concat(CollectBagStock())
                .GroupBy(x => (x.ItemId, x.IsHighQuality))
                .Sum(x => (decimal)KnownUnitPrice(x.Key.ItemId, x.Key.IsHighQuality) * x.Sum(y => (long)y.Quantity));
            listingValueTarget = ListingSizePolicy.TargetValue(value, PortfolioCapacitySlots());
            // Our share of a market goes by the size of our listings. After a start it was worked out before the
            // retainers had been read, for listings half as large, and came out up to twice too high.
            if (Math.Abs((long)listingValueTarget - before) > before / 10)
                measuredSharesAt = DateTimeOffset.MinValue;
            return listingValueTarget;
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
    /// and without what is no longer bought because its season or the expansion is about to end.
    /// </summary>
    private IReadOnlyList<ProcurementRule> ShoppingRules(IReadOnlyList<ProcurementRule> source)
    {
        var (config, now) = (configuration.Current, timeProvider.GetUtcNow());
        var buysConsumables = ConsumableSeasonPolicy.IsBuying(config.ConsumableSeasonEnds, now);
        return source.Where(x => (buysConsumables || !(x.PreferredStock || x.Consumable)) &&
            !config.IsTakingTheLoss(x.ItemId) && !config.IsPastItsLastDay(x, now) && (!x.Steady || MayBuy(x))).Select(Sized).ToArray();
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
    private readonly Dictionary<uint, long> slowGoodsSeen = [];
    private Dictionary<(uint ItemId, bool HighQuality), long> boughtMissing = [];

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
        var missingBefore = boughtMissing;
        boughtMissing = [];
        var atWork = IsActive || repricing.IsActive && !repricing.IsWaitingForNextCheck;
        ProcurementLedgerEntry[] purchases = atWork ? [] : ledger.Snapshot().Where(x => x.PendingQuantity > 0).ToArray();
        if (purchases.Length == 0 && !configuration.Current.ProcurementRules.Any(x => x.ReserveHeldUnits || x.Steady) || !playerState.IsLoaded ||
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
            // Food and potions are also listed without a line of their own. That is over for these.
            ledger.ClearBagStockQueue(rule.ItemId);
            if (rule.Steady)
                rule.OwnUnits = (uint)Math.Min(units, uint.MaxValue);
            else
                rule.BagReserveQuantity = Math.Max(rule.BagReserveQuantity ?? 0, (uint)Math.Min(units, uint.MaxValue));
            log.Add(AutomationLogLevel.Information,
                $"KEPT FOR YOU: the {units:N0} {rule.ItemName} already in your bags stay there. " +
                (rule.Steady ? "Of these the plugin only ever sells what it bought itself."
                    : "Lower the amount kept under Stock > In your bags to sell them too."));
        }
        // Slow goods are things a player also comes by while playing: a mount, a hairstyle.
        // One more in the bags than the plugin bought is the player's own.
        if (atWork || !TellsBoughtFromFound)
        {
            slowGoodsSeen.Clear();
        }
        else if (!repricing.LastKnownFreeSaleSlots.HasValue)
        {
            // Until the retainers are read, what sold since the last time is not known, and a find
            // would pass for it. But the plugin moves nothing yet: whatever comes in is the player's.
            foreach (var rule in configuration.Current.ProcurementRules.Where(x => x.Steady))
            {
                var held = Held(rule);
                if (slowGoodsSeen.TryGetValue(rule.ItemId, out var before) && held > before)
                    changed |= KeepForThePlayer(rule, Math.Min(held, rule.OwnUnits + held - before));
                slowGoodsSeen[rule.ItemId] = held;
            }
        }
        else
        {
            slowGoodsSeen.Clear();
            // Every retainer was just read. What sold is settled first, or a piece the player
            // finds would pass for the one that is gone.
            if (slowGoodsSettledAt != repricing.LastFullCheckAt)
            {
                slowGoodsSettledAt = repricing.LastFullCheckAt;
                ReconcilePositionCosts(slowGoodsOnly: true);
            }
            foreach (var rule in configuration.Current.ProcurementRules.Where(x => x.Steady))
                changed |= KeepForThePlayer(rule, Held(rule) - BoughtUnitsNotListed(rule.ItemId));
        }
        // What a trip brought may be used, or put up by hand. It went on counting until the next
        // restart, and trips and open slots waited for stock that was gone.
        foreach (var bought in purchases)
        {
            var there = bags[bought.ItemId].Where(x => x.IsHighQuality == bought.IsHighQuality).Sum(x => (long)x.Quantity) - bought.ReserveQuantity;
            if (IsSteady(bought.ItemId))
                there = Math.Min(there, BoughtUnitsNotListed(bought.ItemId));
            if (there >= bought.PendingQuantity)
                continue;
            // Seen twice, and the larger number counts: a stack may be on its way while the bags are being sorted.
            var line = (bought.ItemId, bought.IsHighQuality);
            if (missingBefore.TryGetValue(line, out var before))
                ledger.KeepAtMost(bought.ItemId, bought.IsHighQuality, (uint)Math.Max(0L, Math.Max(there, before)));
            boughtMissing[line] = there;
        }
        if (changed)
            configuration.Save();
    }

    /// <summary>Set how many of a steady line in the bags are the player's. True when that is another number than before.</summary>
    private bool KeepForThePlayer(ProcurementRule rule, long units)
    {
        var own = (uint)Math.Clamp(units, 0L, uint.MaxValue);
        if (own == rule.OwnUnits)
            return false;
        if (own > rule.OwnUnits)
            log.Add(AutomationLogLevel.Information,
                $"KEPT FOR YOU: {own:N0} {rule.ItemName} in your bags were not bought by the plugin and stay there.");
        rule.OwnUnits = own;
        return true;
    }
}
