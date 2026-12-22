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
    // Of more than that, how many may turn out not to have been sold.
    private const int MaximumLeftOut = 3;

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
    /// The seller fee at which all of these sales together brought exactly this much, or null.
    /// To be tried first: a listing that vanished was nearly always bought.
    /// </summary>
    public static decimal? FeeForAll(IReadOnlyList<TrackedListing> gone, ulong gil)
    {
        ArgumentNullException.ThrowIfNull(gone);
        return gil > 0 && gone.Count > 0 && gone.All(HasPrice) ? SingleRate(gone, gil) : null;
    }

    /// <summary>
    /// The listings among <paramref name="gone"/> whose sale explains exactly
    /// <paramref name="gil"/>, or null when nothing or more than one thing does.
    /// </summary>
    /// <param name="knownFee">
    /// The rate the retainer is known to pay. With a dozen stacks of a few lines at nearly the
    /// same price, some of them come to almost any amount at some other rate.
    /// </param>
    public static (IReadOnlyList<TrackedListing> Sold, decimal FeePercent)? Explain(
        IReadOnlyList<TrackedListing> gone, ulong gil, decimal? knownFee = null)
    {
        if (FeeForAll(gone, gil) is { } all)
            return (gone.ToArray(), all);
        var priced = gone.Where(HasPrice).ToArray();
        if (gil == 0 || priced.Length == 0)
            return null;

        (TrackedListing[] Sold, decimal Fee)? found = null;
        for (var fee = 0; fee <= MaximumFeePercent; fee++)
        {
            if (knownFee is { } known && known != fee)
                continue;
            var proceeds = priced.Select(x => (long)Proceeds(x.UnitPrice, x.Quantity, fee)).ToArray();
            // Of a few stacks any may be unsold, of many only some: after a night away a few may
            // have been taken down, or their gil may be late.
            var most = priced.Length <= MaximumSubsetSize ? priced.Length : MaximumLeftOut;
            var missing = proceeds.Sum() - (long)gil;
            // The usual end of the search when nothing fits: not even the dearest make up for it.
            if (missing > proceeds.OrderDescending().Take(most).Sum())
                continue;
            foreach (var unsold in Unsold(proceeds, missing, most))
            {
                var sold = priced.Where((_, i) => !unsold.Contains(i)).ToArray();
                // Two alike stacks are the same answer whichever of them sold: the same goods
                // for the same gil, even if the prices on them were a gil apart.
                if (found is { } other && (other.Fee != fee || !SameGoods(other.Sold, sold)))
                    return null;
                found ??= (sold, fee);
            }
        }
        return found;
    }

    /// <summary>Every choice of up to <paramref name="most"/> stacks, by position, that would have brought exactly the missing gil.</summary>
    private static IEnumerable<int[]> Unsold(long[] proceeds, long missing, int most, int from = 0)
    {
        if (missing == 0)
            yield return [];
        if (missing <= 0 || most == 0)
            yield break;
        for (var i = from; i < proceeds.Length; i++)
            if (proceeds[i] <= missing)
                foreach (var others in Unsold(proceeds, missing - proceeds[i], most - 1, i + 1))
                    yield return [i, .. others];
    }

    private static bool HasPrice(TrackedListing x) => x.UnitPrice > 0 && x.Quantity > 0;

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

    private static bool SameGoods(IEnumerable<TrackedListing> a, IEnumerable<TrackedListing> b) =>
        a.Select(Goods).Order().SequenceEqual(b.Select(Goods).Order());

    private static (uint, bool, uint) Goods(TrackedListing x) => (x.ItemId, x.IsHighQuality, x.Quantity);
}
