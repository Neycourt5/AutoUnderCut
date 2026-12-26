using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Core.Models;

/// <summary>
/// How much inventory of a market to hold, expressed in days of that market's own
/// observed demand, and what margin each class of stock has to clear.
///
/// The design intent: capital is scarce and productive. Inventory is sized against
/// what the market actually absorbs rather than against a fixed slot count, so an
/// exceptional high-volume line can take real money while a slow line cannot
/// accumulate dead stock however good its percentage return looks.
/// </summary>
public sealed record ProcurementEconomicPolicy(
    // Target days of demand to hold, by class of stock.
    decimal PreferredCoverageDays = 3m,
    decimal SecondaryCoverageDays = 1.5m,
    decimal OpportunisticCoverageDays = 0.5m,
    // A stack rarely lands exactly on the target. Buying is only permitted while
    // holdings are below target, and may overshoot by at most this much - so one
    // stack may complete a position, but a second cannot pile on top of it.
    decimal CoverageOvershootDays = 1m,
    // What counts as a high-volume market worth a thinner margin. Velocity alone is
    // not enough: a 5,000 gil item that sells quickly is not the same capital
    // proposition as a two-million-gil stack of raid food.
    decimal HighVolumeMinimumSalesPerDay = 10m,
    ulong HighVolumeMinimumValuePerSlot = 150_000,
    // Margin bars, thinnest first. Nothing goes below AbsoluteMinimumRoiPercent.
    decimal CoreHighVolumeRoiPercent = 10m,
    decimal HighVolumeRoiPercent = 14m,
    decimal StandardRoiPercent = 20m,
    decimal LowValueRoiPercent = 35m,
    decimal AbsoluteMinimumRoiPercent = 8m,
    // Scoring preference, not permission. Pinned stock gets a thumb on the scale;
    // it does not get to beat a materially better opportunity.
    decimal PreferredScoreWeight = 1.25m,
    decimal SecondaryScoreWeight = 1m,
    decimal OpportunisticScoreWeight = 0.6m,
    // Safety ceiling on how many sale slots one item may ever occupy, whatever the
    // demand maths says.
    int EmergencyMaximumSlotsPerItem = 20,
    // How much cheap competing inventory the market swallows before it should move
    // our resale anchor, expressed in days of demand.
    decimal AnchorAbsorptionDays = 0.5m,
    // Bulk preferred fast movers are held for repeated resale, so their unit
    // coverage replaces the ordinary per-item listing-count limit.
    bool BulkPreferredPurchases = false,
    // The share of each market's sales our listings are assumed to win, as a
    // fraction. Coverage counts days of our own sales, not the whole market's:
    // sized at 100%, one line bought a week of every seller's volume at once.
    decimal CaptureShare = 1m,
    // Shares the sale tracker has measured, per item and quality. They replace the
    // assumption above for those lines.
    IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), decimal>? MeasuredCaptureShares = null,
    // Optional and off at zero: the margin accepted on a lot that our own sales are
    // expected to clear, stock in front of it included, within QuickSaleDays. The usual
    // margins pay for the time a price can fall in; a lot gone by tonight needs less.
    decimal QuickSaleRoiPercent = 0m,
    decimal QuickSaleDays = 1m,
    // Points of margin on top of the usual one that buy a line one more day of stock. The
    // coverage days above are then what is held at the usual margin. Zero makes them the
    // most that is ever held, whatever the offer.
    decimal MarginPointsPerDay = 0m,
    // However good the offer, no more days of stock than this. Food and potions have a limit
    // of their own, because a new season can end their market on a known day.
    decimal MaximumCoverageDays = InventoryCoveragePolicy.FirstLotMaximumDays,
    decimal MaximumConsumableCoverageDays = decimal.MaxValue,
    // From this margin on, a lot of any good may take all the gil there is and a listing of its
    // own, not only the part of both that other spare stock may use. Zero holds every one of
    // them to that part.
    decimal GoodDealRoiPercent = 0m,
    // What such a lot also has to earn a day in every listing it fills, with the stock in front
    // of it counted. A high margin on something that sits for a week is not a good deal.
    decimal GoodDealGilPerDay = 0m,
    // What is on sale is only known in full while every retainer is checked. What may be bought
    // only once, and only when none of it is left, cannot be told apart otherwise.
    bool AllStockKnown = true)
{
    public static ProcurementEconomicPolicy Default { get; } = new();

    /// <param name="gilPerDay">What the lot earns a day in each listing it fills.</param>
    public bool IsGoodDeal(decimal marginPercent, decimal gilPerDay) =>
        GoodDealRoiPercent > 0 && marginPercent >= GoodDealRoiPercent && gilPerDay >= GoodDealGilPerDay;

    /// <summary>The listings a lot that takes weeks to sell has to pay for at least, however few it fills.</summary>
    public const int LongLotLeastListings = 4;

    /// <summary>
    /// A lot that takes weeks to sell rarely earns that much a day. What the first days bring in over its
    /// cost has to be as much for every listing it fills, and for four at least: its slots would earn
    /// something with what waits in the bags too. Small lots of slow goods lost 0.7% in the simulator.
    /// </summary>
    public bool IsGoodDeal(LongLot lot) => lot.IsWorthTheWait &&
        IsGoodDeal(FeeModel.NetRoiPercent((ulong)lot.Proceeds, (ulong)lot.Cost), decimal.MaxValue) &&
        lot.BackInTime - lot.Cost >= GoodDealGilPerDay * Math.Max(LongLotLeastListings, lot.Listings);

    public decimal CaptureShareFor(uint itemId, bool highQuality) =>
        Math.Clamp(MeasuredCaptureShares is not null && MeasuredCaptureShares.TryGetValue((itemId, highQuality), out var measured)
            ? measured
            : CaptureShare, 0.01m, 1m);

    public bool UsesBulkStockTarget(bool preferred, decimal salesPerDay, ulong valuePerStack) =>
        BulkPreferredPurchases && preferred && PreferredCoverageDays > 0 &&
        salesPerDay >= HighVolumeMinimumSalesPerDay && valuePerStack >= HighVolumeMinimumValuePerSlot;

    /// <summary>
    /// Behaviour for callers that have not opted in: no coverage shaping, no tier
    /// weighting, and a single flat margin bar. Keeps unconfigured callers on plain
    /// profitability rather than silently applying portfolio policy they never set.
    /// </summary>
    public static ProcurementEconomicPolicy Unrestricted { get; } = new(
        // Zero coverage days means "do not shape inventory by demand at all".
        PreferredCoverageDays: 0m,
        SecondaryCoverageDays: 0m,
        OpportunisticCoverageDays: 0m,
        CoverageOvershootDays: 0m,
        CoreHighVolumeRoiPercent: 0m,
        HighVolumeRoiPercent: 0m,
        StandardRoiPercent: 0m,
        LowValueRoiPercent: 0m,
        AbsoluteMinimumRoiPercent: 0m,
        PreferredScoreWeight: 1m,
        SecondaryScoreWeight: 1m,
        OpportunisticScoreWeight: 1m,
        EmergencyMaximumSlotsPerItem: int.MaxValue,
        AnchorAbsorptionDays: 0m);

    /// <summary>
    /// A single flat margin bar with no coverage shaping and no tier weighting - the
    /// behaviour a caller gets when it supplies only a minimum ROI and no policy.
    /// </summary>
    public static ProcurementEconomicPolicy Flat(decimal roiPercent) => Unrestricted with
    {
        CoreHighVolumeRoiPercent = roiPercent,
        HighVolumeRoiPercent = roiPercent,
        StandardRoiPercent = roiPercent,
        LowValueRoiPercent = roiPercent,
    };

    /// <summary>
    /// The same policy with every margin bar relaxed to at most
    /// <paramref name="roiPercent"/>, used by the top-up pass when sale slots would
    /// otherwise sit empty.
    ///
    /// Three things are deliberately left alone. The low-value bar does not move,
    /// because the point of the pass is to keep good stock flowing rather than to
    /// make a trinket acceptable. The absolute floor does not move, so nothing is
    /// ever bought below it. And the coverage targets do not move, so a relaxed
    /// margin still cannot build inventory the market's demand will not carry.
    /// </summary>
    public ProcurementEconomicPolicy RelaxedTo(decimal roiPercent) => this with
    {
        CoreHighVolumeRoiPercent = Math.Min(CoreHighVolumeRoiPercent, roiPercent),
        HighVolumeRoiPercent = Math.Min(HighVolumeRoiPercent, roiPercent),
        StandardRoiPercent = Math.Min(StandardRoiPercent, roiPercent),
    };

    /// <summary>
    /// The same policy while plenty waits in the bags: only a third of the usual days of a
    /// preferred line is bought at the usual margin, and every day past that takes a better one as
    /// always. Asking more margin of every lot instead lost up to 11% in the simulator,
    /// because a line that was sold out then stayed away.
    /// </summary>
    public ProcurementEconomicPolicy WhilePlentyWaits() =>
        // Without a margin for further days there would be no way to take a really good offer.
        MarginPointsPerDay <= 0 ? this : this with { PreferredCoverageDays = PreferredCoverageDays / 3m };

    public decimal CoverageDaysFor(PortfolioTier tier) => tier switch
    {
        PortfolioTier.Core => PreferredCoverageDays,
        PortfolioTier.Secondary => SecondaryCoverageDays,
        PortfolioTier.Steady => InventoryCoveragePolicy.FirstLotMaximumDays,
        _ => OpportunisticCoverageDays,
    };

    /// <summary>
    /// Days of stock a lot with this margin may be bought on top of. Stock past the usual days
    /// waits behind all of that, while its price can fall and the gil cannot buy anything
    /// better, so every further day has to be paid for with a better margin.
    /// </summary>
    /// <param name="usualPercent">The margin the line has to clear in any case.</param>
    public decimal CoverageDaysFor(PortfolioTier tier, decimal marginPercent, decimal usualPercent)
    {
        var usual = CoverageDaysFor(tier);
        // No days at all means that stock is not measured in days. And slow goods have a limit
        // of their own, which is about how long a price can be trusted to hold.
        if (MarginPointsPerDay <= 0 || usual <= 0 || tier == PortfolioTier.Steady)
            return usual;
        return Math.Clamp(usual + (marginPercent - usualPercent) / MarginPointsPerDay,
            Math.Min(usual, 0.1m), Math.Max(usual, MaximumCoverageDays));
    }

    /// <summary>The margin that more of a line has to have once this many days of it are held. Null: no margin would do.</summary>
    public decimal? MarginToHoldMoreThan(decimal daysHeld, PortfolioTier tier, decimal usualPercent)
    {
        var usual = CoverageDaysFor(tier);
        if (usual <= 0 || daysHeld < usual)
            return usualPercent;
        return MarginPointsPerDay <= 0 || tier == PortfolioTier.Steady || daysHeld >= Math.Max(usual, MaximumCoverageDays)
            ? null : usualPercent + (daysHeld - usual) * MarginPointsPerDay;
    }

    /// <summary>Slow goods are never bought past their days: a lot too many takes weeks to clear.</summary>
    public decimal OvershootDaysFor(PortfolioTier tier) => tier == PortfolioTier.Steady ? 0m : CoverageOvershootDays;

    public decimal ScoreWeightFor(PortfolioTier tier) => tier switch
    {
        PortfolioTier.Core => PreferredScoreWeight,
        PortfolioTier.Secondary => SecondaryScoreWeight,
        PortfolioTier.Steady => 1m,
        _ => OpportunisticScoreWeight,
    };
}
