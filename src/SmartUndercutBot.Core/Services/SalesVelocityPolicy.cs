using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

public static class SalesVelocityPolicy
{
    /// <summary>
    /// Recent sales asked for per item. Enough to reach back a week for a line that
    /// sells forty times a day.
    /// </summary>
    public const int HistoryEntries = 300;

    /// <summary>The part of what was asked for from which on a list of sales counts as full.</summary>
    public const decimal FullListShare = 0.9m;

    /// <summary>
    /// Units a day, corrected for a list of sales that was cut off.
    ///
    /// Universalis works its daily rate out from the sales it was asked to return and
    /// divides them by the whole week. Asked for a hundred, it reported popcorn at 946
    /// units a day while it was selling 2,018: a line that sells its hundred in under
    /// a week looks slower the faster it really is. When the list came back full, the
    /// rate is measured over the days it does cover.
    ///
    /// A full list is a little short of what was asked for: Universalis takes that many sales
    /// first and leaves out the other quality afterwards. Asked for 300 it answered with 294
    /// to 298 (December 2026), so a list that is nearly full counts as cut off too.
    /// </summary>
    /// <param name="returned">Every sale in the answer, of both qualities.</param>
    /// <param name="requested">How many were asked for at most.</param>
    public static decimal? Measured(decimal? reported, IReadOnlyCollection<ProcurementSale> returned, bool highQuality,
        int requested, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(returned);
        if (returned.Count == 0 || returned.Count < requested * FullListShare)
            return reported;
        var oldest = returned.Min(x => x.SoldAt);
        var days = (decimal)(now - oldest).TotalDays;
        if (days >= 7m)
            return reported;
        // The oldest sale only marks where the list starts. A list covering less than a
        // day is one busy evening, not a daily rate.
        var units = returned.Where(x => x.IsHighQuality == highQuality && x.SoldAt > oldest).Sum(x => (decimal)x.Quantity);
        return Math.Max(reported ?? 0m, units / Math.Max(1m, days));
    }

    // Universalis velocity counts units sold per day, separately for HQ and NQ.
    // It ranks opportunities; it never replaces actual sales/price/budget guards.
    public static decimal DailyUnits(ProcurementMarketItem? market, bool highQuality, DateTimeOffset? now = null)
    {
        if (market is null) return 0;
        var reported = highQuality ? market.HqSalesPerDay : market.NqSalesPerDay;
        // A reported zero is "the source has nothing to say", not "this market is
        // dead": Universalis returns 0 for a quality it has no window for. Taking it
        // literally used to suppress the seven-day fallback, so an item with real
        // observed sales scored as if it never moved - which then denied it the
        // volume-based margin bar and made coverage refuse to size a position.
        if (reported is > 0 and <= 1_000_000_000m) return reported.Value;
        var at = now ?? DateTimeOffset.UtcNow;
        // Missing statistics stay conservative; a burst of sales in a tiny sample
        // must not manufacture a huge daily rate.
        return market.RecentSales.Where(s => s.IsHighQuality == highQuality && s.PricePerUnit > 0 &&
            s.SoldAt >= at.AddDays(-7) && s.SoldAt <= at).Sum(s => (decimal)s.Quantity) / 7m;
    }
}
