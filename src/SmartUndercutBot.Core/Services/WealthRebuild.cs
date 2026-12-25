using System.Globalization;
using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// Works out what the stock had cost at points saved before that was recorded, so that the net
/// worth line does not begin on the day of the update. The trade books say what was bought, sold
/// and written off, so the cost can be followed back from a point where it is known.
/// </summary>
public static class WealthRebuild
{
    // A sale is in the books at once, its gil only at the retainer's next check. A point taken in
    // between would show a fall that never happened.
    private static readonly TimeSpan GilIsCounted = TimeSpan.FromMinutes(20);

    /// <returns>The points with every cost the books can tell, or null when they can tell nothing new.</returns>
    public static IReadOnlyList<WealthSample>? FillStockCost(IReadOnlyList<WealthSample> samples, TradeLedgerData books,
        DateTimeOffset now, TimeZoneInfo? localTime = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(books);
        if (samples.Count < 2 || samples[^1].StockCost is not { } cost || books.StartedAt is not { } reach)
            return null;
        // Older sales have left the books, and so have the first of many trips.
        if (reach < now - TradeLedger.SaleLife)
            reach = now - TradeLedger.SaleLife;
        if (books.Trips.FirstOrDefault() is { Id: > 1 } oldest && oldest.StartedAt > reach)
            reach = oldest.StartedAt;
        var points = samples.ToArray();
        var first = Array.FindIndex(points, x => x.At >= reach);
        if (first < 0 || points.Skip(first).All(x => x.StockCost is not null))
            return null;

        var writtenOff = WrittenOff(points, first, books, localTime ?? TimeZoneInfo.Local);
        // A sale announced after its retainer was looked at is in the books, but the listing still
        // counts, at what it will bring. Going back, its cost is added, so that much is taken off.
        var unseen = books.Retainers.Values.Select(x => x.At).DefaultIfEmpty().Min();
        var carried = cost - books.OpenMessages
            .Where(x => x.At <= samples[^1].At && x.At > (books.Retainers.TryGetValue(x.RetainerId, out var seen) ? seen.At : unseen))
            .Sum(x => (decimal)x.GilAfterFees);
        var filled = false;
        for (var i = points.Length - 2; i >= first; i--)
        {
            var (from, to) = (points[i].At, points[i + 1].At);
            if (points[i].StockCost is { } known)
            {
                carried = known;
                continue;
            }
            // What was sold or written off since was still there, at its cost. What nobody knows
            // the cost of counts at what it brought.
            carried += books.Sales.Where(x => x.At > from && x.At <= to).Sum(x => (decimal)x.Cost + x.GilAfterFees - x.CostedRevenue) +
                writtenOff[i + 1] - Spent(books, from, to);
            if (carried < 0)
                break;
            if (books.Sales.Any(x => x.At <= from && x.At > from - GilIsCounted) ||
                books.Trips.Any(x => x.StartedAt <= from && !(x.EndedAt <= from)))
                continue;
            points[i] = points[i] with { StockCost = (ulong)carried };
            filled = true;
        }
        return filled ? points : null;
    }

    /// <summary>
    /// What stock that left without a recorded sale had counted for, by the point it had gone at.
    /// The books know only the day. It was most likely paid for, unseen, when that day's gil rose
    /// more than its sales explain.
    /// </summary>
    private static decimal[] WrittenOff(WealthSample[] points, int first, TradeLedgerData books, TimeZoneInfo zone)
    {
        var result = new decimal[points.Length];
        foreach (var (key, day) in books.Days.Where(x => x.Value.CostGone > 0))
        {
            var best = Enumerable.Range(first + 1, points.Length - first - 1)
                .Where(i => TimeZoneInfo.ConvertTime(points[i].At, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == key)
                .Select(i => (Index: i, Unexplained: (decimal)points[i].Gil - points[i - 1].Gil + Spent(books, points[i - 1].At, points[i].At) -
                    books.Sales.Where(x => x.At > points[i - 1].At && x.At <= points[i].At).Sum(x => (decimal)x.GilAfterFees)))
                .OrderByDescending(x => x.Unexplained).ThenByDescending(x => x.Index).FirstOrDefault();
            if (best.Index == 0)
                continue;
            result[best.Index] += day.CostGone;
            // Units of unknown cost were written off at nothing. What came in beyond the margin of
            // that day's sales was paid for them, and like in a sale they count at what they brought.
            // Never more than so many units brought that day: other income of the player is not theirs.
            if (day is { UnitsSold: > 0, CostOfSales: > 0 })
                result[best.Index] += Math.Max(0m, Math.Min(best.Unexplained, (decimal)day.Revenue * day.UnitsGone / day.UnitsSold) -
                    (decimal)day.CostGone * day.CostedRevenue / day.CostOfSales);
        }
        return result;
    }

    // Trips are the only time stock is bought, and no point is saved during one.
    private static decimal Spent(TradeLedgerData books, DateTimeOffset from, DateTimeOffset to) =>
        books.Trips.Where(x => x.EndedAt > from && x.EndedAt <= to).Sum(x => (decimal)x.Spent);
}
