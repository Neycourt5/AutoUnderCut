using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// Works out which listings were sold, and at what seller fee, from the exact amount
/// of gil a retainer received.
///
/// The game takes a whole percentage of the gross, rounded down. A candidate set of
/// listings therefore predicts the retainer's gil to the last digit for each possible
/// rate, and a set that hits the real figure exactly is proof rather than an estimate.
/// Anything less than an exact, single match is reported as unexplained.
/// </summary>
public static class SaleReconciler
{
    /// <summary>Seller fees seen in the game are whole percentages from 0 to 5.</summary>
    public const int MaximumFeePercent = 5;
    // Every extra listing doubles the combinations and with them the odds that a wrong
    // set matches by chance. Eight keeps that well under one in a hundred.
    private const int MaximumSubsetSize = 8;

    public static ulong Proceeds(uint unitPrice, uint quantity, decimal feePercent)
    {
        var gross = (ulong)unitPrice * quantity;
        return gross - (ulong)decimal.Floor(gross * feePercent / 100m);
    }

    /// <summary>The one whole-percent fee that turns this listing into this much gil, if there is exactly one.</summary>
    public static decimal? FeeFor(uint unitPrice, uint quantity, ulong gilAfterFees)
    {
        if (unitPrice == 0 || quantity == 0)
            return null;
        decimal? found = null;
        for (var fee = 0; fee <= MaximumFeePercent; fee++)
        {
            if (Proceeds(unitPrice, quantity, fee) != gilAfterFees)
                continue;
            if (found is not null)
                return null;
            found = fee;
        }
        return found;
    }

    /// <summary>
    /// The listings among <paramref name="gone"/> whose sale explains exactly
    /// <paramref name="gil"/>, or null when nothing or more than one thing does.
    /// Everything having sold is tried first and preferred: a listing that vanished
    /// was nearly always bought.
    /// </summary>
    public static (IReadOnlyList<TrackedListing> Sold, decimal FeePercent)? Explain(
        IReadOnlyList<TrackedListing> gone, ulong gil)
    {
        ArgumentNullException.ThrowIfNull(gone);
        var priced = gone.Where(x => x.UnitPrice > 0 && x.Quantity > 0).ToArray();
        if (gil == 0 || priced.Length == 0)
            return null;
        if (priced.Length == gone.Count && SingleRate(priced, gil) is { } all)
            return (priced, all);
        if (priced.Length > MaximumSubsetSize)
            return null;

        (TrackedListing[] Sold, decimal Fee)? found = null;
        for (var mask = 1; mask < 1 << priced.Length; mask++)
        {
            var subset = priced.Where((_, i) => (mask & 1 << i) != 0).ToArray();
            for (var fee = 0; fee <= MaximumFeePercent; fee++)
            {
                if (Total(subset, fee) != gil)
                    continue;
                // Two identical stacks are the same answer whichever of them sold.
                if (found is { } other && (other.Fee != fee || !SameStacks(other.Sold, subset)))
                    return null;
                found ??= (subset, fee);
            }
        }
        return found;
    }

    private static decimal? SingleRate(IReadOnlyList<TrackedListing> listings, ulong gil)
    {
        decimal? found = null;
        for (var fee = 0; fee <= MaximumFeePercent; fee++)
        {
            if (Total(listings, fee) != gil)
                continue;
            if (found is not null)
                return null;
            found = fee;
        }
        return found;
    }

    private static ulong Total(IEnumerable<TrackedListing> listings, int fee) =>
        listings.Aggregate(0UL, (sum, x) => sum + Proceeds(x.UnitPrice, x.Quantity, fee));

    private static bool SameStacks(IEnumerable<TrackedListing> a, IEnumerable<TrackedListing> b) =>
        a.Select(Key).Order().SequenceEqual(b.Select(Key).Order());

    private static (uint, bool, uint, uint) Key(TrackedListing x) => (x.ItemId, x.IsHighQuality, x.Quantity, x.UnitPrice);
}
