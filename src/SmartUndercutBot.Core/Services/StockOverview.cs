using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// Puts the pieces the plugin knows about its stock side by side: the units counted in
/// the bags and on the retainers, what they cost according to the books, and what the
/// market pays today. For showing only; no decision is made from it.
/// </summary>
public static class StockOverview
{
    /// <param name="held">Every unit held for trade, listed or in the bags, personal reserve included.</param>
    /// <param name="positions">The same stock in the books, with its cost.</param>
    /// <param name="listings">What is on the retainers, with the price it should really sell at.</param>
    /// <param name="bags">Price estimates for bag stock.</param>
    /// <param name="tracked">The listings with the time each was first seen.</param>
    /// <param name="unitsPerDay">What our own listings of a line should sell in a day.</param>
    public static IReadOnlyList<StockLine> Build(
        IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), HeldStock> held,
        IReadOnlyCollection<HeldPosition> positions,
        IReadOnlyCollection<PortfolioListingEstimate> listings,
        IReadOnlyCollection<PortfolioBagStockEstimate> bags,
        IReadOnlyCollection<TrackedListing> tracked,
        Func<uint, bool, decimal> unitsPerDay,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(positions);
        ArgumentNullException.ThrowIfNull(listings);
        ArgumentNullException.ThrowIfNull(bags);
        ArgumentNullException.ThrowIfNull(tracked);
        ArgumentNullException.ThrowIfNull(unitsPerDay);

        var costs = positions.ToDictionary(x => (x.ItemId, x.IsHighQuality));
        var onSale = listings.ToLookup(x => (x.ItemId, x.IsHighQuality));
        var inBags = bags.Where(x => x.EstimatedUnitPrice > 0).ToLookup(x => (x.ItemId, x.IsHighQuality));
        var seen = tracked.ToLookup(x => (x.ItemId, x.IsHighQuality));
        var lines = new List<StockLine>();
        foreach (var key in held.Keys.Union(onSale.Select(x => x.Key)))
        {
            var rows = onSale[key].ToArray();
            var listed = rows.Aggregate(0UL, (sum, x) => sum + x.Quantity);
            var units = Math.Max(listed, (ulong)Math.Max(0L, held.GetValueOrDefault(key)?.Units ?? 0));
            if (units == 0)
                continue;
            var inBag = units - listed;
            var listedWorth = rows.Sum(x => Net(x.EstimatedUnitPrice, x.Quantity, x.SellerFeePercent));
            // Bag stock is worth what the same item is expected to fetch on the retainers
            // when nothing prices it on its own.
            var bagUnitWorth = inBags[key].Select(x => (decimal?)Net(x.EstimatedUnitPrice, 1, x.SellerFeePercent)).Min()
                ?? (listed > 0 ? listedWorth / listed : 0m);
            var worth = listedWorth + bagUnitWorth * inBag;

            var cost = costs.GetValueOrDefault(key);
            var costedUnits = Math.Min(units, cost?.CostedUnits ?? 0);
            // Stock used up or sold unseen leaves the books a check or two late.
            var paid = cost is { CostedUnits: > 0 } ? (ulong)((decimal)cost.Cost * costedUnits / cost.CostedUnits) : 0;
            var oldest = seen[key].OrderBy(x => x.FirstSeenAt).FirstOrDefault();
            var pace = Math.Max(0m, unitsPerDay(key.ItemId, key.IsHighQuality));
            lines.Add(new(key.ItemId, held.GetValueOrDefault(key)?.ItemName ?? rows.FirstOrDefault()?.ItemName ?? $"Item #{key.ItemId}",
                key.IsHighQuality, listed, rows.Length, inBag, paid, costedUnits, (ulong)Math.Max(0m, worth),
                costedUnits == 0 || worth <= 0 ? null : (long)(worth * costedUnits / units) - (long)paid,
                oldest is null ? null : (decimal)Math.Max(0, (now - oldest.FirstSeenAt).TotalDays),
                oldest is { AgeKnown: false }, pace, pace > 0 ? units / pace : null,
                // Nothing on a retainer is kept, however little of it is left in the bags. Nor is anything beyond what
                // the books hold without a cost: a stack that sold since its retainer was read counted for nothing
                // then, until its gil was there.
                Math.Min(Math.Min(inBag, (ulong)Math.Max(0, held.GetValueOrDefault(key)?.Kept ?? 0)),
                    cost is null ? ulong.MaxValue : cost.Units - Math.Min(cost.Units, cost.CostedUnits))));
        }
        return lines.OrderByDescending(x => x.Cost).ThenByDescending(x => x.WorthNow)
            .ThenBy(x => x.ItemName, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static MoneyPlacement Place(ulong wallet, ulong retainerGil, IReadOnlyCollection<StockLine> stock)
    {
        ArgumentNullException.ThrowIfNull(stock);
        var listed = stock.Aggregate(0UL, (sum, x) => sum + x.ListedCost);
        var cost = stock.Aggregate(0UL, (sum, x) => sum + x.Cost);
        var worth = stock.Aggregate(0UL, (sum, x) => sum + x.WorthNow);
        return new(wallet, retainerGil, listed, cost - listed, worth, stock.Sum(x => x.Gain ?? 0),
            stock.Aggregate(0UL, (sum, x) => sum + x.WorthOfUnknownCost));
    }

    /// <summary>
    /// The lines that would sell below what they cost at today's prices: what the units of known
    /// cost should bring after fees, and how much less that is than was paid.
    /// </summary>
    public static (ulong Brings, ulong Loss) BelowCost(IEnumerable<StockLine> stock)
    {
        ArgumentNullException.ThrowIfNull(stock);
        return stock.Where(x => x.Gain < 0).Aggregate((Brings: 0UL, Loss: 0UL),
            (sum, x) => (sum.Brings + x.CostedWorth, sum.Loss + (ulong)-x.Gain!.Value));
    }

    private static decimal Net(uint unitPrice, uint quantity, decimal sellerFeePercent)
    {
        var gross = (decimal)unitPrice * quantity;
        return gross - decimal.Floor(gross * Math.Clamp(sellerFeePercent, 0m, 100m) / 100m);
    }
}
