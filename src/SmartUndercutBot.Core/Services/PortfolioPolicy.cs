using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// The economic objective: hold a high-quality trading portfolio first and only
/// then spend what is left on secondary opportunities. Filling a sale slot is the
/// last consideration, not the first - an empty slot beats a slot of junk.
/// </summary>
public static class PortfolioPolicy
{
    /// <summary>
    /// A tiny listing must not produce an absurd profit-per-day score, and an item
    /// nothing is buying must not look like it clears instantly.
    /// </summary>
    public const decimal MinimumDaysToSell = 0.25m;
    public const decimal MaximumDaysToSell = 30m;

    /// <summary>
    /// Liquidity floors that promote an unpinned item to <see cref="PortfolioTier.Secondary"/>.
    /// These describe "real trading stock" rather than a lucky margin, and are
    /// deliberately constants: exposing them as settings would add knobs without
    /// changing behaviour that the value and cap percentages do not already cover.
    /// A curated stack carries hundreds of thousands of gil in one sale slot, so a
    /// twenty-unit dye stack worth forty thousand is not the same class of stock
    /// however fast it moves - that is what the value floor is for.
    /// </summary>
    public const decimal SecondaryMinimumSalesPerDay = 10m;
    public const uint SecondaryMinimumValuePerSlot = 150_000;

    /// <summary>
    /// Days used to normalise profit into a rate. A stack that would clear in two
    /// hours does not thereby produce twelve times the gil: the bot would have to
    /// travel, find another underpriced listing and buy it again, and none of that
    /// is free or guaranteed. Normalising to a full day stops tiny stacks from
    /// manufacturing a spectacular profit rate out of replenishment that will not
    /// actually happen.
    /// </summary>
    public const decimal ProfitNormalizationDays = 1m;

    /// <summary>
    /// The margin a purchase has to clear, by what kind of market it is.
    ///
    /// Velocity alone does not earn the thin bar. A market qualifies as high volume
    /// only if it both moves quickly and carries real value per sale slot, because
    /// the point of accepting a thinner margin is that the gil comes back fast and
    /// in quantity - which a cheap fast item does not do. Low-value stock is held to
    /// a deliberately stricter bar; it is welcome as a side profit, not as a
    /// destination for capital. Nothing ever goes below the absolute floor.
    /// </summary>
    public static decimal RequiredRoiPercent(
        ProcurementEconomicPolicy policy, bool preferred, decimal salesPerDay, ulong resaleValuePerSlot)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var liquid = salesPerDay >= policy.HighVolumeMinimumSalesPerDay;
        var valuable = resaleValuePerSlot >= policy.HighVolumeMinimumValuePerSlot;
        var required = (liquid, valuable) switch
        {
            (true, true) => preferred ? policy.CoreHighVolumeRoiPercent : policy.HighVolumeRoiPercent,
            (_, false) => policy.LowValueRoiPercent,
            _ => policy.StandardRoiPercent,
        };
        return Math.Max(required, policy.AbsoluteMinimumRoiPercent);
    }

    /// <summary>
    /// The bar for a lot of one line. Planning a trip and the last check at the board both ask
    /// here, or a trip would be made for goods that are then turned down.
    /// </summary>
    public static decimal UsualRoiPercent(
        ProcurementEconomicPolicy policy, ProcurementRule rule, decimal salesPerDay, uint salePrice, uint quantity)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(rule);
        var bar = RequiredRoiPercent(policy, rule.PreferredStock || rule.Consumable, salesPerDay,
            (ulong)salePrice * UnitsJudgedByBar(rule, quantity));
        // The stricter bar for low-value stock is there because such prices prove little. A
        // steady line has proved its price, so it is held to the standard one.
        return rule.Steady ? Math.Min(bar, Math.Max(policy.StandardRoiPercent, policy.AbsoluteMinimumRoiPercent)) : bar;
    }

    /// <summary>Days of stock of its line this lot may be bought on top of, at the margin it has.</summary>
    public static decimal CoverageDaysFor(ProcurementEconomicPolicy policy, ProcurementRule rule, ProcurementOrder order) =>
        CoverageDaysFor(policy, rule, order, order.NetRoiPercent);

    /// <param name="marginPercent">The margin at the price that is really asked, where that is known better.</param>
    public static decimal CoverageDaysFor(ProcurementEconomicPolicy policy, ProcurementRule rule, ProcurementOrder order, decimal marginPercent)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(order);
        var days = policy.CoverageDaysFor(order.Tier, marginPercent,
            UsualRoiPercent(policy, rule, order.SalesPerDay, order.TargetSalePrice, order.Quantity));
        return rule.Consumable || rule.PreferredStock ? Math.Min(days, policy.MaximumConsumableCoverageDays) : days;
    }

    /// <summary>
    /// The lot as one that takes longer to sell than a first lot usually may, or null. Preferred
    /// lines are stocked as deep as their margin allows, and are not measured by this.
    /// </summary>
    /// <param name="quantity">Units of the lot that is really on offer, which may be another than the one planned.</param>
    /// <param name="cost">What it costs, the buyer tax included.</param>
    /// <param name="proceeds">What all of it brings in at home, after the seller fee.</param>
    public static LongLot? LongLotOf(ProcurementEconomicPolicy policy, ProcurementRule rule, ProcurementOrder order,
        uint quantity, ulong cost, decimal proceeds, uint leastProfit)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(order);
        if (rule.PreferredStock || order.OwnSalesPerDay <= 0 ||
            quantity <= order.OwnSalesPerDay * InventoryCoveragePolicy.FirstLotMaximumDays)
            return null;
        // A class of stock without days of its own is limited by its part of the week's sales instead.
        if (CoverageDaysFor(policy, rule, order, FeeModel.NetRoiPercent((ulong)Math.Max(0m, proceeds), cost)) <= 0)
            return null;
        // Goods that sell in small listings take several slots at once, each for all that time.
        var listings = Math.Clamp(ListingSizePolicy.Count(quantity, ResaleStockPolicy.ListingQuantity(rule, rule.ItemName, order.TargetSalePrice)),
            1, Math.Max(1, policy.EmergencyMaximumSlotsPerItem));
        return new(quantity, order.OwnSalesPerDay, cost, proceeds, rule.Consumable
            ? Math.Min(InventoryCoveragePolicy.FirstLotMaximumDays, policy.MaximumConsumableCoverageDays)
            : InventoryCoveragePolicy.FirstLotMaximumDays, leastProfit, listings);
    }

    /// <summary>
    /// The bar for one lot: <paramref name="usual"/>, or the lower one the player allowed
    /// for stock that is expected to be sold again within a day.
    /// </summary>
    /// <param name="daysToClear">Days our own sales need for this lot and everything held in front of it.</param>
    public static decimal RoiPercentFor(ProcurementEconomicPolicy policy, decimal usual, decimal daysToClear)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return policy.QuickSaleRoiPercent > 0 && daysToClear > 0 && daysToClear <= policy.QuickSaleDays
            ? Math.Min(usual, policy.QuickSaleRoiPercent)
            : usual;
    }

    /// <summary>
    /// The units whose worth decides which margin bar a lot has to clear. Food and
    /// potions are judged by the full stack they are traded in. Anything else has to be
    /// worth it as it is: a full lot of materia earns the ordinary bar, and twenty units
    /// of the same line still have to clear the stricter one for low-value stock.
    /// </summary>
    public static uint UnitsJudgedByBar(ProcurementRule rule, uint lotUnits)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var stack = (uint)Math.Max(1, rule.TargetStackSize);
        return rule.PreferredStock || rule.Consumable ? stack : Math.Clamp(lotUnits, Math.Min(stack, SmallestLotJudged), stack);
    }

    /// <summary>Smaller lots are judged as if they were this large; the profit floor per lot deals with those.</summary>
    public const uint SmallestLotJudged = 20;

    /// <summary>Ranking order. Core stock is considered before anything else.</summary>
    public static decimal ProfitVelocity(uint profit, decimal days) => ExpectedGilPerDay(profit, days);

    public static int Rank(PortfolioTier tier) => tier switch
    {
        PortfolioTier.Core => 0,
        PortfolioTier.Secondary => 1,
        PortfolioTier.Steady => 2,
        _ => 3,
    };

    /// <summary>
    /// How long a listing of this size takes to clear at the observed home-world
    /// rate. The rate is the whole market's, not our share of it, so this is an
    /// optimistic ranking signal rather than a promise; the clamps bound both ends.
    /// </summary>
    public static decimal DaysToSell(uint quantity, decimal salesPerDay) =>
        salesPerDay <= 0 || quantity == 0
            ? MaximumDaysToSell
            : Math.Clamp(quantity / salesPerDay, MinimumDaysToSell, MaximumDaysToSell);

    /// <summary>
    /// Expected gil generated per day of sale-slot occupancy - the primary measure of
    /// how productive a purchase is. Normalised to at least a full day so a small
    /// stack cannot out-score a large one purely by being small.
    /// </summary>
    public static decimal ExpectedGilPerDay(uint expectedProfit, decimal daysToSell) =>
        expectedProfit / Math.Max(ProfitNormalizationDays, daysToSell);

    /// <summary>
    /// Days until a newly bought stack has finished selling, counting the units
    /// already held or already planned that sit in front of it.
    ///
    /// Our own stacks compete with each other. Holding 200 units of a market that
    /// moves 100 a day means the next stack bought does not begin returning gil for
    /// two days and is not fully liquidated for three - the capital is committed for
    /// the whole of that window, not for the 0.99 days a stack of 99 would take on
    /// an empty position. Measuring from the back of our own queue is what makes the
    /// second and third stack of the same item honestly worth less than the first.
    ///
    /// With nothing held this is exactly <see cref="DaysToSell"/>, so a fresh market
    /// is scored the same way it always was.
    /// </summary>
    public static decimal MarginalDaysToClear(ulong ownedUnits, uint quantity, decimal salesPerDay)
    {
        if (quantity == 0 || salesPerDay <= 0)
            return MaximumDaysToSell;
        return Math.Clamp((ownedUnits + quantity) / salesPerDay, MinimumDaysToSell, MaximumDaysToSell);
    }

    /// <summary>
    /// Expected gil per day of committed capital for one more stack, given what is
    /// already queued in front of it. This is what the allocator ranks on.
    ///
    /// The one-day normalisation still applies, and applies to the marginal figure:
    /// a stack that would clear in two hours on an empty position still cannot claim
    /// twelve times the rate, and a stack landing behind three days of inventory is
    /// measured over those three days rather than over its own size alone.
    /// </summary>
    public static decimal MarginalGilPerDay(
        uint expectedProfit, ulong ownedUnits, uint quantity, decimal salesPerDay) =>
        expectedProfit / Math.Max(ProfitNormalizationDays, MarginalDaysToClear(ownedUnits, quantity, salesPerDay));

    /// <summary>
    /// Tier for something we are considering buying. Pinned stock is always core.
    /// Everything else must earn Secondary with actual market characteristics:
    /// meaningful value per occupied slot, meaningful profit per occupied slot and
    /// real sales velocity. ROI is not part of this - a huge percentage on a
    /// worthless item is exactly what this tiering exists to demote.
    /// </summary>
    public static PortfolioTier ClassifyCandidate(
        bool preferred, decimal salesPerDay, ulong valuePerSlot, ulong profitPerSlot, PortfolioGates gates,
        ProcurementEconomicPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(gates);
        if (preferred)
            return PortfolioTier.Core;
        var liquidityFloor = policy?.HighVolumeMinimumSalesPerDay ?? SecondaryMinimumSalesPerDay;
        var valueFloor = policy?.HighVolumeMinimumValuePerSlot ?? SecondaryMinimumValuePerSlot;
        return salesPerDay >= liquidityFloor &&
               valuePerSlot >= valueFloor &&
               profitPerSlot >= gates.MinimumProfitPerSaleSlot
            ? PortfolioTier.Secondary
            : PortfolioTier.Opportunistic;
    }

    /// <summary>
    /// Tier for stock already held or listed. Profit is sunk on stock we own, so
    /// only value and liquidity decide; an item with no known market data counts as
    /// opportunistic, which is what makes a listed pile of dye consume the cap.
    /// </summary>
    public static PortfolioTier ClassifyHolding(bool preferred, decimal salesPerDay, ulong valuePerSlot) =>
        preferred ? PortfolioTier.Core
            : salesPerDay >= SecondaryMinimumSalesPerDay && valuePerSlot >= SecondaryMinimumValuePerSlot
                ? PortfolioTier.Secondary
                : PortfolioTier.Opportunistic;

    /// <summary>
    /// The listings held stock takes, by tier. A steady line has one, however much of it
    /// waits in the bags to follow.
    /// </summary>
    public static Dictionary<PortfolioTier, int> ListingsByTier(IEnumerable<StockExposure> stock)
    {
        ArgumentNullException.ThrowIfNull(stock);
        return stock.GroupBy(x => x.Tier).ToDictionary(x => x.Key, x => x.Key == PortfolioTier.Steady
            ? x.DistinctBy(y => y.ItemId).Count() : x.Sum(y => y.SaleSlots));
    }

    /// <summary>
    /// Turn the tier percentages into slot counts. The denominator is the whole
    /// trading portfolio, not one shopping run, so already-listed stock counts and
    /// the next purchases rebalance toward what is short.
    /// </summary>
    public static PortfolioAllocationSummary Summarize(
        IReadOnlyDictionary<PortfolioTier, int> ownedSlots, int addedSlots, int capacitySlots, PortfolioGates gates)
    {
        ArgumentNullException.ThrowIfNull(ownedSlots);
        ArgumentNullException.ThrowIfNull(gates);
        var core = ownedSlots.GetValueOrDefault(PortfolioTier.Core);
        var secondary = ownedSlots.GetValueOrDefault(PortfolioTier.Secondary);
        var opportunistic = ownedSlots.GetValueOrDefault(PortfolioTier.Opportunistic);
        var steady = ownedSlots.GetValueOrDefault(PortfolioTier.Steady);
        var capacity = Math.Max(capacitySlots, core + secondary + opportunistic + steady + Math.Max(0, addedSlots));
        return new(
            core,
            secondary,
            opportunistic,
            (int)decimal.Floor(capacity * Math.Clamp(gates.OpportunisticMaximumPercent, 0m, 100m) / 100m),
            capacity,
            steady,
            // Of the sale slots alone: a steady line takes one, and full bags do not make more of them.
            (int)decimal.Floor((capacitySlots > 0 ? capacitySlots : capacity) * Math.Clamp(gates.SteadyMaximumPercent, 0m, 100m) / 100m));
    }
}
