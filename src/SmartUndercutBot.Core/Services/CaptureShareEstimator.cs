using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// How much of a market our listings actually win, learned from how long they were up
/// and what that sold. Purchases are sized on it: sizing on the whole market bought a
/// week of every seller's volume of one item at once.
///
/// The configured share counts as three sales' worth of experience. A line starts on
/// that assumption and moves towards its own record as the record grows, so nothing is
/// thrown away for being too little and nothing is believed on one lucky day. Time on
/// sale counts whether or not anything sold and whether or not the game was running: a
/// line that sits is the one most in need of correcting, and it is the calendar that
/// decides how long bought stock has to be held.
/// </summary>
public static class CaptureShareEstimator
{
    /// <summary>Long enough for several sales of a slow line, short enough to follow a changing market.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(14);
    public const decimal PriorSales = 3m;
    public const decimal MinimumShare = 0.05m;
    public const decimal MaximumShare = 0.9m;

    /// <param name="marketUnitsPerDay">What every seller together sells in a day.</param>
    /// <param name="listingSize">Units in one of our listings, for a line that has not sold yet.</param>
    /// <param name="assumedShare">The configured share this line starts from.</param>
    /// <returns>Null while the assumption would not yet have led to one sale.</returns>
    public static decimal? Estimate(ListingExposure exposure, decimal marketUnitsPerDay, uint listingSize, decimal assumedShare)
    {
        ArgumentNullException.ThrowIfNull(exposure);
        if (marketUnitsPerDay <= 0 || exposure.ListedDays <= 0)
            return null;
        var assumed = Math.Clamp(assumedShare, 0.01m, 1m);
        var unitsPerSale = exposure.Sales > 0 ? Math.Max(1m, (decimal)exposure.Units / exposure.Sales) : Math.Max(1u, listingSize);
        // Sales of our size the whole market made while we had something up.
        var marketSales = marketUnitsPerDay * exposure.ListedDays / unitsPerSale;
        if (exposure.Sales == 0 && marketSales * assumed < 1m)
            return null;
        // The mean of a gamma prior on the share, updated with Poisson-distributed sales.
        return Math.Clamp((PriorSales + exposure.Sales) / (PriorSales / assumed + marketSales), MinimumShare, MaximumShare);
    }
}
