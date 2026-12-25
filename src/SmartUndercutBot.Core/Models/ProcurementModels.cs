using System.Runtime.Serialization;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Core.Models;

/// <summary>
/// Where a holding or a prospective purchase sits in the trading portfolio.
/// Core is the stock the player actually wants to trade; Opportunistic is the
/// arbitrage that must never be allowed to crowd out the rest.
/// </summary>
public enum PortfolioTier
{
    Core,
    Secondary,
    Opportunistic,
    /// <summary>Sells a few times a week at a price that has held for weeks. Has gil and listings of its own.</summary>
    Steady,
}

/// <summary>
/// Portfolio shape and the value gate. The secondary liquidity floors live in
/// <see cref="PortfolioPolicy"/> as constants; only these three are configurable.
/// </summary>
public sealed record PortfolioGates(
    decimal PreferredTargetPercent = 75m,
    decimal OpportunisticMaximumPercent = 10m,
    uint MinimumProfitPerSaleSlot = 0,
    // The part that slow but steady goods may take: of the gil of a trip, of everything put into
    // the trade, and of all listings.
    decimal SteadyMaximumPercent = 0m,
    // What the stock held now cost, all of it and the steady goods among it.
    ulong StockCost = 0,
    ulong SteadyCost = 0)
{
    /// <summary>The shipped portfolio shape. Configuration supplies the live values.</summary>
    public static PortfolioGates Default { get; } = new();

    /// <summary>
    /// No portfolio shaping at all, used when a caller supplies no gates. Tier
    /// ordering still applies, but nothing is capped or rejected on value, so a
    /// caller that has not opted in keeps plain profitability behaviour.
    /// </summary>
    public static PortfolioGates Unrestricted { get; } = new(0m, 100m, 0);
}

public sealed record PortfolioAllocationSummary(
    int CoreSlots,
    int CoreTarget,
    int SecondarySlots,
    int OpportunisticSlots,
    int OpportunisticCap,
    int CapacitySlots,
    int SteadySlots = 0,
    int SteadyCap = 0)
{
    public static PortfolioAllocationSummary Empty { get; } = new(0, 0, 0, 0, 0, 0);
    public int CoreDeficit => Math.Max(0, CoreTarget - CoreSlots);
    public int OpportunisticHeadroom => Math.Max(0, OpportunisticCap - OpportunisticSlots);
    public override string ToString() =>
        $"Preferred {CoreSlots}/{CoreTarget} target | Secondary {SecondarySlots} | " +
        $"Opportunistic {OpportunisticSlots}/{OpportunisticCap} cap" +
        (SteadyCap > 0 || SteadySlots > 0 ? $" | Steady {SteadySlots}/{SteadyCap} cap" : string.Empty);
}

/// <summary>One line of "why was this bought or skipped", for the log and the UI.</summary>
public sealed record PortfolioDecision(
    uint ItemId,
    string ItemName,
    bool IsHighQuality,
    PortfolioTier Tier,
    bool Selected,
    string Reason,
    decimal SalesPerDay,
    uint ExpectedProfit,
    decimal RoiPercent,
    decimal DaysToSell,
    ulong ResaleValue,
    ulong LandedCost = 0,
    ulong ExpectedNetProceeds = 0,
    decimal ExpectedGilPerDay = 0m,
    decimal CoverageDaysBefore = 0m,
    decimal CoverageDaysAfter = 0m,
    uint Quantity = 0,
    // What the allocator actually ranked on: gil per day of committed capital given
    // the inventory queued ahead of this stack, weighted by the market's class.
    decimal MarginalGilPerDay = 0m,
    decimal MarginalDaysToClear = 0m,
    decimal AllocationScore = 0m,
    // Set when one row stands for several lots: how many, and what they come to together.
    int Lots = 1,
    ulong LotsCost = 0,
    ulong LotsProfit = 0)
{
    /// <summary>
    /// One row per item, quality and outcome, so a hundred refused listings of one dye do
    /// not bury the reasoning. The row is the best lot's and says how many it stands for.
    /// </summary>
    public static PortfolioDecision[] PerItem(IEnumerable<PortfolioDecision> decisions) => decisions
        .GroupBy(x => (x.ItemId, x.IsHighQuality, x.Selected))
        .Select(lots => lots.OrderByDescending(x => x.ExpectedProfit).First() with
        {
            Lots = lots.Count(),
            LotsCost = lots.Aggregate(0ul, (sum, x) => sum + x.LandedCost),
            LotsProfit = lots.Aggregate(0ul, (sum, x) => sum + x.ExpectedProfit),
        })
        .OrderByDescending(x => x.Selected)
        .ThenBy(x => PortfolioPolicy.Rank(x.Tier))
        .ThenByDescending(x => x.ExpectedProfit)
        .ToArray();

    /// <summary>
    /// The decision line as it appears in the log. It has to answer "why did this
    /// win?" on its own, so it carries the money, the margin, the demand and how
    /// much inventory the purchase creates.
    /// </summary>
    public override string ToString()
    {
        var head = $"{(Selected ? "BUY" : "SKIP")} {ItemName}{(IsHighQuality ? " HQ" : string.Empty)}" +
                   $"{(Quantity > 0 ? $" x{Quantity}" : string.Empty)} [{Tier.ToString().ToUpperInvariant()}]" +
                   (Lots <= 1 ? string.Empty
                       : $", the best of {Lots} lots costing {LotsCost:N0} together for {LotsProfit:N0} profit");
        var money = LandedCost > 0
            ? $"cost {LandedCost:N0}, sale {ExpectedNetProceeds:N0} net, profit {ExpectedProfit:N0} " +
              $"({RoiPercent:N1}% ROI)"
            : $"profit {ExpectedProfit:N0} ({RoiPercent:N1}% ROI), resale value {ResaleValue:N0}";
        var market = $"{SalesPerDay:N0}/day, turnover {DaysToSell:N2}d, {ExpectedGilPerDay:N0} gil/day";
        var coverage = CoverageDaysAfter > 0
            ? $", coverage {CoverageDaysBefore:N1}d -> {CoverageDaysAfter:N1}d"
            : string.Empty;
        // Only worth printing once inventory is queued ahead of the stack, where the
        // marginal figure and the standalone one stop agreeing.
        var marginal = MarginalDaysToClear > 0 && MarginalGilPerDay != ExpectedGilPerDay
            ? $"; marginal {MarginalGilPerDay:N0} gil/day over {MarginalDaysToClear:N2}d" +
              (AllocationScore > 0 ? $", score {AllocationScore:N0}" : string.Empty)
            : AllocationScore > 0 ? $"; score {AllocationScore:N0}" : string.Empty;
        return $"{head}: {money}; {market}{coverage}{marginal}; {Reason}";
    }
}

/// <summary>
/// How much a market has proved about itself. Discovery proposes at the bottom of
/// this ladder; only sustained, agreeing evidence reaches the top, where an item is
/// pinned as core stock.
/// </summary>
public enum MarketConfidence
{
    /// <summary>Worth a side profit at most.</summary>
    Opportunistic,
    /// <summary>Looks like real trading stock, but has not been observed long enough.</summary>
    Candidate,
    /// <summary>Repeatedly demonstrated core-stock volume, value, stability and margin.</summary>
    Proven,
}

public sealed class ProcurementRule
{
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public bool AllowHighQuality { get; set; }
    public uint MaximumUnitPrice { get; set; }
    // The largest market listing bought in one go, and the planner's unit of stock.
    public int TargetStackSize { get; set; } = 99;
    // Units per retainer listing when it differs from the purchase lot. Buyers take
    // whole listings, so this matches what they usually buy. Zero means the lot size.
    public int ListingStackSize { get; set; }
    // Size listings by what one should be worth, from the size above upwards. For goods
    // that are resold in whatever quantity makes a sale slot pay; food and potions are
    // listed the way their buyers take them.
    public bool ListByValue { get; set; }
    // Units per listing worked out from today's market. Only set on the copies handed to
    // the planner; the saved rule keeps the size that was chosen for it.
    [IgnoreDataMember]
    public int MarketListingUnits { get; set; }
    // Food or medicine. Held to the consumable margin bar whether or not it is
    // pinned as preferred stock.
    public bool Consumable { get; set; }
    public int MaximumSaleSlots { get; set; } = 8;
    public int MinimumWeeklyUnitsSold { get; set; } = 20;
    public bool RequireHighQuality { get; set; }
    public bool? ListFromBags { get; set; }
    public uint? BagReserveQuantity { get; set; }
    // A line the plugin added: whatever is in the bags when it is first seen becomes the
    // reserve. Until then it is neither bought nor listed, so the player's own food can
    // never go on sale because a scan found that food worth trading.
    public bool ReserveHeldUnits { get; set; }
    // Sell what is already held, never buy more. Used for stock the player wants
    // cleared out rather than traded.
    public bool LiquidateOnly { get; set; }
    // Pinned core portfolio stock: the high-value, high-volume consumables that
    // should occupy most of the retainer slots. Never demoted by metrics.
    public bool PreferredStock { get; set; }
    // Set when automatic market discovery proposed this rule, so a later discovery
    // pass may refresh or retire it without touching anything edited by hand.
    public bool DiscoveredAutomatically { get; set; }
    // How much a discovered market has proved about itself, and the evidence behind
    // it. A single flattering statistics call reaches Candidate and no further;
    // PreferredStock is only set once the line has agreed with itself repeatedly.
    public MarketConfidence Confidence { get; set; } = MarketConfidence.Candidate;
    public int DiscoveryConfirmations { get; set; }
    // Consecutive discovery scans this line failed to qualify in. One bad day is
    // not a verdict: it is only retired to sell-off after several in a row.
    public int DiscoveryMisses { get; set; }
    public uint LastObservedUnitPrice { get; set; }
    public decimal LastObservedSalesPerDay { get; set; }
    // The all-world tour is slow - every extra item is multiplied by the number of
    // worlds visited - so only stock explicitly marked for it is walked, in order.
    public bool HuntOnTour { get; set; }
    public int TourPriority { get; set; } = 5;
    // Priced on every world of the circuit rather than waiting for the rotation to
    // reach it. For the lines worth sniping: the curated consumables, and the rare
    // dyes whose away-world listings are occasionally far below the home price.
    // Unlike PreferredStock this says nothing about portfolio tiering or budget.
    public bool AlwaysScout { get; set; }
    // Found by the daily look at everything that sells: slow, but at a price that has held
    // for weeks. One listing at a time, from an allowance of its own, and only units the
    // plugin bought itself are ever sold.
    public bool Steady { get; set; }
    // Pieces of a steady line in the bags that the player came by. They stay there, and are
    // counted again whenever the retainers were read.
    public uint OwnUnits { get; set; }
    // The most a unit of a steady line is counted on to bring, however dear the board is.
    public uint PlanPrice { get; set; }
    // When that was judged. A plan price a few days old is not bought on any more.
    public DateTimeOffset? PlanPriceAt { get; set; }
    // Methods: a property would end up in the saved file.
    public bool IsHighQualityOnly() => RequireHighQuality;
    // One piece a listing: it does not stack, or buyers of a steady line take one at a time.
    public bool IsSoldSingly() => TargetStackSize <= 1 || Steady && ListingStackSize == 1;
    public ProcurementRule Clone() => (ProcurementRule)MemberwiseClone();
}

public sealed record StockExposure(
    uint ItemId,
    bool IsHighQuality,
    uint Quantity,
    int SaleSlots,
    PortfolioTier Tier = PortfolioTier.Opportunistic)
{
    /// <summary>Listings it could fill a sale slot with now. Of food and potions only whole ones go up, so a few units left over are none.</summary>
    public int WholeListings { get; init; } = SaleSlots;
}

public sealed record ProcurementMarketListing(
    uint ItemId,
    ulong ListingId,
    ulong RetainerId,
    string WorldName,
    uint WorldId,
    uint PricePerUnit,
    uint Quantity,
    bool IsHighQuality,
    string SourceListingId = "");

/// <summary>
/// A cached or aggregated price observation. Deliberately not a
/// <see cref="ProcurementMarketListing"/>: hints choose where to look, and cannot
/// be mistaken for a listing the planner is allowed to buy.
/// </summary>
public sealed record MarketPriceHint(
    uint ItemId,
    string WorldName,
    uint WorldId,
    uint PricePerUnit,
    bool IsHighQuality,
    decimal SalesPerDay = 0m);

public sealed record ProcurementSale(uint PricePerUnit, uint Quantity, bool IsHighQuality, DateTimeOffset SoldAt);

public sealed record ProcurementMarketItem(
    uint ItemId,
    string ItemName,
    IReadOnlyList<ProcurementMarketListing> Listings,
    IReadOnlyList<ProcurementSale> RecentSales,
    decimal? NqSalesPerDay = null,
    decimal? HqSalesPerDay = null);

/// <summary>
/// One line as remembered: what it resells for at home, how fast it sells there, and
/// the rows seen on other worlds. The resale price is given rather than derived,
/// because memory keeps a summary of the home market and not its whole board.
/// </summary>
/// <param name="WeekUnits">Units sold at home in the last seven days; zero when only the daily rate is known.</param>
public sealed record RememberedMarket(
    uint ItemId,
    string ItemName,
    bool IsHighQuality,
    uint ResalePrice,
    decimal UnitsPerDay,
    bool ReliableHistory,
    IReadOnlyList<ProcurementMarketListing> Listings,
    ulong WeekUnits = 0);

public sealed record ProcurementPlanRequest(
    IReadOnlyList<ProcurementMarketItem> Markets,
    IReadOnlyList<ProcurementRule> Rules,
    uint GilBudget,
    int FreeSaleSlots,
    int FreeInventorySlots,
    decimal MinimumRoiPercent,
    uint MinimumProfitPerUnit,
    decimal MarketTaxPercent = 5m,
    decimal BuyerFeePercent = 5m,
    string HomeWorld = "",
    IReadOnlySet<ulong>? OwnedRetainerIds = null,
    IReadOnlyList<StockExposure>? OwnedStock = null,
    decimal MaximumWeeklySalesSharePercent = 100m,
    bool HighQualityOnly = false,
    IReadOnlyList<ProcurementMarketListing>? ResaleListings = null,
    PortfolioGates? Portfolio = null,
    int PortfolioCapacitySlots = 0,
    // Coverage targets, margin bars by class of stock, and scoring weights. Null
    // keeps the flat MinimumRoiPercent bar and no coverage shaping, so a caller
    // that has not opted in gets plain profitability behaviour.
    ProcurementEconomicPolicy? Economics = null,
    // Sub-limits within GilBudget/FreeSaleSlots. PreferredStock rules alone can
    // use the remainder; all purchases still consume the total budget and slots.
    uint? NonPreferredGilBudget = null,
    int? NonPreferredSaleSlots = null,
    // The moment the sales are counted back from; the clock's own time when null.
    DateTimeOffset? Now = null);

public sealed record LiveMarketPlanRequest(
    IReadOnlyList<ProcurementMarketItem> Markets,
    IReadOnlyList<ProcurementRule> Rules,
    string HomeWorld,
    IReadOnlySet<ulong> OwnedRetainerIds,
    uint GilBudget,
    int FreeSaleSlots,
    int FreeInventorySlots,
    decimal MinimumRoiPercent,
    uint MinimumProfitPerUnit,
    decimal MarketTaxPercent = 5m,
    decimal BuyerFeePercent = 5m,
    IReadOnlyList<StockExposure>? OwnedStock = null,
    bool HighQualityOnly = false,
    PortfolioGates? Portfolio = null,
    int PortfolioCapacitySlots = 0,
    ProcurementEconomicPolicy? Economics = null,
    uint? NonPreferredGilBudget = null,
    int? NonPreferredSaleSlots = null);

public sealed record ProcurementOrder(
    uint ItemId,
    string ItemName,
    ulong ListingId,
    ulong RetainerId,
    string WorldName,
    uint WorldId,
    uint PricePerUnit,
    uint Quantity,
    bool IsHighQuality,
    uint TargetSalePrice,
    uint MaximumAcceptableUnitPrice,
    uint ExpectedProfit,
    int SaleSlots,
    decimal SalesPerDay = 0m,
    bool IsFillOrder = false,
    PortfolioTier Tier = PortfolioTier.Opportunistic,
    // Purchase price plus the buyer fee: the gil actually put at risk. Supplied by
    // the planner from the canonical fee model so every consumer reports and
    // enforces the same ROI. Zero means "not costed", and the raw price stands in.
    ulong LandedCost = 0,
    // Units of this item already held or listed when the plan was built, and the
    // sizing target it was measured against. Carried for logging and for the live
    // re-check, so a decision can be explained without recomputing the market.
    ulong OwnedUnitsBefore = 0,
    ulong TargetUnits = 0,
    decimal AllocationScore = 0m,
    decimal RequiredRoiPercent = 0m,
    // The share of the market's sales our listings are expected to win. Sizing and
    // time-to-sell use it; whether a market is liquid is a property of the whole
    // market and does not.
    decimal CaptureShare = 1m,
    // Retainer listings this lot fills once it is home, which is not the number of
    // lots: SaleSlots stays the unit the per-lot value rules are measured in.
    int Listings = 1)
{
    private int Slots => Math.Max(1, SaleSlots);

    /// <summary>Units a day our own listings are expected to sell.</summary>
    public decimal OwnSalesPerDay => SalesPerDay * Math.Clamp(CaptureShare, 0.01m, 1m);

    /// <summary>Gil actually at risk in this purchase, fee included.</summary>
    public ulong CapitalAtRisk => LandedCost > 0 ? LandedCost : FeeModel.Default.LandedCost(PricePerUnit, Quantity);

    /// <summary>Gil the stack is expected to return at the resale anchor, before fees.</summary>
    public ulong ExpectedResaleValue => (ulong)TargetSalePrice * Quantity;

    /// <summary>Proceeds after the sale tax. Profit is defined as this minus the landed cost.</summary>
    public ulong ExpectedNetProceeds => CapitalAtRisk + ExpectedProfit;

    public ulong ResaleValuePerSaleSlot => ExpectedResaleValue / (ulong)Slots;
    public ulong ExpectedProfitPerSaleSlot => ExpectedProfit / (ulong)Slots;
    public decimal EstimatedDaysToSell => PortfolioPolicy.DaysToSell(Quantity, OwnSalesPerDay);

    /// <summary>
    /// Expected gil generated per day of sale-slot occupancy. The primary measure of
    /// how hard this purchase makes the capital and the slot work.
    /// </summary>
    public decimal ExpectedGilPerDay => GilPerDayOver(EstimatedDaysToSell);

    /// <summary>
    /// Days until this stack has finished selling, counting the units already held
    /// or planned that sit in front of it in our own queue. Equal to
    /// <see cref="EstimatedDaysToSell"/> when the position is empty.
    /// </summary>
    public decimal MarginalDaysToClear =>
        PortfolioPolicy.MarginalDaysToClear(OwnedUnitsBefore, Quantity, OwnSalesPerDay);

    /// <summary>
    /// Gil per day of committed capital for this stack given the inventory in front
    /// of it - the figure the allocator ranks on. The standalone
    /// <see cref="ExpectedGilPerDay"/> is what the stack would earn on an empty
    /// position; this is what it earns where it will actually sit.
    /// </summary>
    public decimal MarginalGilPerDay =>
        PortfolioPolicy.MarginalGilPerDay(ExpectedProfit, OwnedUnitsBefore, Quantity, OwnSalesPerDay) / Slots;

    /// <summary>Gil per day of sale-slot occupancy if the stack is sold after this many days.</summary>
    public decimal GilPerDayOver(decimal days) => PortfolioPolicy.ExpectedGilPerDay(ExpectedProfit, days) / Slots;

    /// <summary>Days of our own expected sales already held before the purchase.</summary>
    public decimal InventoryCoverageDays =>
        InventoryCoveragePolicy.CoverageDays(OwnedUnitsBefore, OwnSalesPerDay);

    /// <summary>Days of our own expected sales held once this stack lands.</summary>
    public decimal CoverageDaysAfterPurchase =>
        InventoryCoveragePolicy.CoverageDays(OwnedUnitsBefore + Quantity, OwnSalesPerDay);

    /// <summary>
    /// The one ROI definition in the codebase: profit over the gil actually put at
    /// risk, buyer fee included. Displayed, enforced and re-checked identically.
    /// </summary>
    public decimal RoiPercent => NetRoiPercent;
    public decimal NetRoiPercent => FeeModel.NetRoiPercent(ExpectedNetProceeds, CapitalAtRisk);
}

public sealed record ProcurementPlan(
    DateTimeOffset CreatedAt,
    IReadOnlyList<ProcurementOrder> Orders,
    uint TotalCost,
    uint ExpectedProfit,
    int SaleSlots,
    PortfolioAllocationSummary? Portfolio = null,
    IReadOnlyList<PortfolioDecision>? Decisions = null)
{
    public static ProcurementPlan Empty { get; } = new(DateTimeOffset.UtcNow, [], 0, 0, 0);
    public PortfolioAllocationSummary Summary => Portfolio ?? PortfolioAllocationSummary.Empty;
    public IReadOnlyList<PortfolioDecision> DecisionLog => Decisions ?? [];
}
