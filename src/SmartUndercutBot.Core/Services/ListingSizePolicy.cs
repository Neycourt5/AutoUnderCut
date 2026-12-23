using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// How many units one retainer listing should hold.
///
/// Measured on 657 boards of the 32 North American worlds in December 2026, by how many
/// listings of each size sold per listing on offer:
/// <list type="bullet">
/// <item>a listing twice as large does not take twice as long to sell, so it earns more
/// per slot, and less on the gil tied up in it. Listings worth 200,000 brought in 30%
/// more a slot than listings worth 100,000;</item>
/// <item>that stops at the size buyers take. Hardly anyone buys twenty of a dye.</item>
/// </list>
/// So the stock at hand is spread evenly over the slots there are, and no listing is made
/// larger than home buyers have been seen to take. While slots stand empty that makes for
/// small listings, which more buyers take. Food and potions keep the sizes chosen
/// for them: fifties for popcorn and potage and full stacks of the raid potions also came
/// out best in that measurement.
/// </summary>
public static class ListingSizePolicy
{
    /// <summary>The market board sells no more than this in one listing.</summary>
    public const int GameMaximum = 99;

    /// <summary>
    /// The least a listing sized by value is worth while there are slots to spare. Going
    /// lower added nothing in the simulation and only makes more listings to look after.
    /// </summary>
    public const uint MinimumTargetValue = 50_000;

    /// <summary>Beyond this a listing ties up gil faster than it adds sales.</summary>
    public const uint MaximumTargetValue = 400_000;

    /// <summary>A size counts as wanted when somebody takes at least half of it every other day.</summary>
    public const decimal MinimumPurchasesPerDay = 0.5m;

    /// <summary>Units in a listing sized by value while no price is known to size it by.</summary>
    public const int SizeWithoutAPrice = 20;

    /// <summary>What one listing should be worth: everything owned, spread over the slots.</summary>
    public static uint TargetValue(decimal stockValue, int saleSlots) => saleSlots <= 0
        ? ResaleStockPolicy.MinimumListingValue
        : (uint)Math.Clamp(stockValue / saleSlots, MinimumTargetValue, MaximumTargetValue);

    /// <summary>
    /// Units in one listing of this line at this price.
    /// </summary>
    /// <param name="targetValue">From <see cref="TargetValue"/>. Lines not sized by value only follow the fixed minimum.</param>
    /// <param name="largestWanted">From <see cref="LargestWanted"/>; zero when nothing is known about its buyers.</param>
    public static int Units(ProcurementRule? rule, string name, uint unitPrice, uint targetValue, int largestWanted)
    {
        var chosen = Math.Clamp(ResaleStockPolicy.ListingSize(rule, name), 1, GameMaximum);
        // A line nobody decided a size for keeps the one it always had.
        if (rule is null || rule.ListingStackSize <= 0 && !rule.ListByValue)
            return chosen;
        // Gear and the like do not stack: they are bought and sold one at a time.
        if (rule.TargetStackSize == 1)
            return 1;
        // A steady line has its size from two weeks of its own sales. The last few days of a
        // slow market show too few buyers to go by, and one of them can be the odd one.
        if (rule is { Steady: true, ListingStackSize: > 0 })
            return chosen;
        var least = rule.ListingStackSize > 0 ? chosen : 1;
        if (unitPrice == 0)
            return rule.ListingStackSize > 0 ? chosen : Math.Min(chosen, SizeWithoutAPrice);
        var value = rule.ListByValue ? targetValue : ResaleStockPolicy.MinimumListingValue;
        var units = Math.Max(least, (int)Math.Min(GameMaximum, ((ulong)value + unitPrice - 1) / unitPrice));
        return largestWanted > 0 ? Math.Min(units, Math.Max(least, largestWanted)) : units;
    }

    /// <summary>
    /// Units for the next listing out of this many. A scrap too small to deserve a slot of
    /// its own goes up with the last full listing instead of taking one.
    /// </summary>
    public static uint Next(uint available, int size)
    {
        var units = (uint)Math.Clamp(size, 1, GameMaximum);
        if (available <= units)
            return available;
        return available <= GameMaximum && (available - units) * 2 < units ? available : units;
    }

    /// <summary>Listings that many units make when each is cut by <see cref="Next"/>.</summary>
    public static int Count(ulong units, int size)
    {
        var each = (ulong)Math.Clamp(size, 1, GameMaximum);
        var full = units / each;
        var rest = units % each;
        if (rest == 0 || full > 0 && rest * 2 < each && each + rest <= GameMaximum)
            return (int)Math.Min(int.MaxValue, full);
        return (int)Math.Min(int.MaxValue, full + 1);
    }

    /// <summary>
    /// The largest listing home buyers have shown they would take: purchases at least half
    /// that size happen every other day or more. Zero without any sales to go by.
    /// </summary>
    public static int LargestWanted(IReadOnlyCollection<PurchaseSize>? purchases, decimal days)
    {
        if (purchases is not { Count: > 0 } || days <= 0)
            return 0;
        var needed = Math.Max(1m, MinimumPurchasesPerDay * days);
        for (var size = GameMaximum; size > 1; size--)
            if (purchases.Where(x => x.Units * 2 >= size).Sum(x => x.Sales) >= needed)
                return size;
        return 1;
    }

    /// <summary>
    /// The size in which one listing at a time sells the most units, and how many units a day
    /// its buyers take. Somebody who took half of it or more counts, with what they took.
    /// Somebody who takes one piece does not take two: that is twice the gil.
    /// </summary>
    public static (int Units, decimal PerDay) BestSize(IReadOnlyCollection<PurchaseSize> purchases, decimal days)
    {
        ArgumentNullException.ThrowIfNull(purchases);
        if (purchases.Count == 0 || days <= 0)
            return (1, 0m);
        var best = 1;
        var most = purchases.Sum(x => (decimal)x.Sales);
        var largest = LargestWanted(purchases, days);
        for (var size = 2; size <= largest; size++)
        {
            var units = purchases.Where(x => x.Units > 1 && x.Units * 2 >= size).Sum(x => (decimal)Math.Min(x.Units, size) * x.Sales);
            if (units > most)
                (best, most) = (size, units);
        }
        return (best, most / days);
    }

    /// <summary>
    /// The part of a market's units bought by somebody who would take a listing this
    /// large. The rest is demand we do not serve: thirteen dyes a day sold in ones and
    /// twos are no market for a listing of twenty. One when nothing is known.
    /// </summary>
    public static decimal DemandShare(IReadOnlyCollection<PurchaseSize>? purchases, int listingUnits)
    {
        if (purchases is not { Count: > 0 })
            return 1m;
        var all = purchases.Sum(x => (decimal)x.Units * x.Sales);
        return all <= 0 ? 1m : purchases.Where(x => x.Units * 2 >= listingUnits).Sum(x => (decimal)x.Units * x.Sales) / all;
    }

    /// <summary>
    /// The share of a line's sales to expect before it has a record of its own: the
    /// configured one, of the demand a listing of our size can serve. Food and potions
    /// are listed in the sizes their buyers take and keep the configured share.
    /// </summary>
    public static decimal ExpectedShare(
        ProcurementRule rule, IReadOnlyCollection<PurchaseSize>? purchases, int listingUnits, decimal assumed)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.Steady)
            assumed = SteadyGoodsPolicy.ExpectedShare(rule.IsSoldSingly(), assumed);
        return rule.PreferredStock || rule.Consumable ? assumed : Math.Clamp(
            assumed * DemandShare(purchases, listingUnits), Math.Min(assumed, CaptureShareEstimator.MinimumShare), assumed);
    }

    /// <summary>The sales of the last seven days counted by size, smallest first.</summary>
    public static PurchaseSize[] CountSizes(IEnumerable<uint> quantities) => quantities
        .Where(x => x > 0).GroupBy(x => x).Select(x => new PurchaseSize(x.Key, x.Count())).OrderBy(x => x.Units).ToArray();
}
