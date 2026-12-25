using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>One sale on the home world.</summary>
/// <param name="Buyer">Only tells one buyer from another while a market is judged. It is never kept.</param>
public sealed record HomeSale(uint PricePerUnit, uint Quantity, DateTimeOffset SoldAt, string Buyer = "");

/// <summary>What a slow market has shown over eight weeks.</summary>
/// <param name="PlanPrice">What one unit may be counted on to bring, however high the market stands today.</param>
/// <param name="UnitsPerDay">Units everybody together sells a day, over the last two weeks.</param>
/// <param name="Sales">Sales in the last two weeks.</param>
/// <param name="WeeksHeld">How many of the last four weeks sold at about the plan price or better.</param>
/// <param name="ListingUnits">Units one listing should hold, from what its buyers took at a time.</param>
/// <param name="ServedPerDay">Units a day bought by somebody who would take a listing of that size.</param>
public sealed record SteadyMarket(
    uint PlanPrice, decimal UnitsPerDay, int Sales, int Buyers, decimal LargestBuyerPercent, int WeeksHeld,
    DateTimeOffset LastSaleAt, int ListingUnits = 1, decimal ServedPerDay = 0m);

/// <summary>A steady market as it was judged, with what is needed to trade it.</summary>
public sealed record SteadyGood(
    uint ItemId, string ItemName, bool IsHighQuality, int StackSize, bool IsFoodOrMedicine, string Category,
    SteadyMarket Market, DateTimeOffset JudgedAt);

/// <summary>A steady market and the cheapest offer elsewhere. It pays when a day of it is worth anything.</summary>
public sealed record SteadyOffer(SteadyGood Good, uint CheapestPrice, string World, decimal GilPerDay)
{
    /// <summary>What filling one listing at that price takes.</summary>
    public decimal CostOfOne(FeeModel fees) => fees.LandedCost(CheapestPrice, (uint)Math.Max(1, Good.Market.ListingUnits));

    /// <summary>What one full listing earns at the plan price. No lot of it can earn more a sale slot.</summary>
    public decimal ProfitOfOne(FeeModel fees) =>
        (decimal)fees.NetProceeds(Good.Market.PlanPrice, (uint)Math.Max(1, Good.Market.ListingUnits)) - CostOfOne(fees);
}

/// <param name="Reason">Why it is not steady enough. Null when it is.</param>
public sealed record SteadyVerdict(SteadyMarket? Market, string? Reason)
{
    public bool IsSteady => Market is not null && Reason is null;
}

/// <summary>
/// Goods that sell a few times a week: hairstyles, mounts, furniture, crafting materials.
///
/// A week of such sales says little about the price. One buyer can take most of them, and a
/// single good week looks like a trend. So a market has to have held its price for weeks, for
/// several buyers, before any gil goes into it, and the plan counts on a price from its worse
/// weeks. Replayed on 40 days of real sales in December 2026, goods chosen this way added about
/// a third to what the busy lines earn; without these checks most of that was lost again.
/// </summary>
public static class SteadyGoodsPolicy
{
    /// <summary>Five sales a week, counted over two weeks.</summary>
    public const int MinimumSales = 10;
    public const int MinimumBuyers = 3;
    public const decimal LargestBuyerMaximumPercent = 35m;
    /// <summary>What a full stack, or one piece of what does not stack, must be worth.</summary>
    public const ulong MinimumStackValue = 100_000;

    private const int WeeksRemembered = 8;
    private const int WeeksThatMustHold = 3;
    private const decimal WeekHeldAt = 0.85m;
    private const decimal LastSalesAt = 0.95m;
    // A line we already trade may slip this far. A line that sold at 49,999 instead of the
    // 51,288 asked for was given up in December 2026 with a margin of 140% left, and went on selling.
    private const decimal LastSalesOfALineAt = 0.80m;

    public static readonly TimeSpan Recent = TimeSpan.FromDays(14);
    public static readonly TimeSpan History = TimeSpan.FromDays(7 * WeeksRemembered);

    /// <summary>
    /// The part of the sales one listing of ours is expected to win when goods are bought one
    /// at a time. Other sellers' single listings won 15 to 30% of them.
    /// </summary>
    public const decimal SingleGoodsShare = 0.20m;

    /// <summary>Above this many units a day a second piece may wait in the bags.</summary>
    public const decimal SpareAboveUnitsPerDay = 2m;

    /// <summary>How long what was judged steady may be bought on.</summary>
    public static readonly TimeSpan GoodFor = TimeSpan.FromDays(3);

    /// <summary>
    /// How long the market must stay under what a piece cost before it is sold at a loss. One
    /// cheap listing in a slow market is usually bought within a day or two, and the price is back.
    /// </summary>
    public const int HoursBeforeALoss = 72;

    /// <summary>Whether a market is steady, from the home sales of one item in one quality.</summary>
    /// <param name="traded">
    /// Already a line of ours. A small dip then lowers what it is counted on to bring, and the
    /// margin asked of every lot decides; only a real fall ends it.
    /// </param>
    public static SteadyVerdict Judge(IReadOnlyCollection<HomeSale> history, int stackSize, DateTimeOffset now, bool traded = false)
    {
        ArgumentNullException.ThrowIfNull(history);
        var sales = history.Where(x => x.PricePerUnit > 0 && x.Quantity > 0 && x.SoldAt <= now && x.SoldAt >= now - History)
            .OrderBy(x => x.SoldAt).ToArray();
        var recent = sales.Where(x => x.SoldAt >= now - Recent).ToArray();
        if (recent.Length < MinimumSales)
            return new(null, $"{recent.Length} sale(s) in two weeks, {MinimumSales} needed");

        var weeks = Enumerable.Range(0, WeeksRemembered).Select(week => UnitPriceAt(sales.Where(x =>
            x.SoldAt >= now.AddDays(-7 * (week + 1)) && x.SoldAt < now.AddDays(-7 * week)), 0.5m)).ToArray();
        // What the cheaper sales of late went for, or a poor week if that was lower still.
        var ordered = weeks.Where(x => x > 0).Order().ToArray();
        var plan = Math.Min(UnitPriceAt(recent, 0.3m), ordered[(ordered.Length - 1) / 4]);

        var days = (decimal)Recent.TotalDays;
        var units = recent.Sum(x => (decimal)x.Quantity);
        var buyers = recent.GroupBy(x => x.Buyer, StringComparer.Ordinal).Select(x => x.Sum(y => (decimal)y.Quantity)).ToArray();
        var (listing, served) = ListingSizePolicy.BestSize(ListingSizePolicy.CountSizes(recent.Select(x => x.Quantity)), days);
        var market = new SteadyMarket(plan, units / days, recent.Length, buyers.Length, buyers.Max() * 100m / units,
            weeks.Take(4).Count(x => x >= plan * WeekHeldAt), sales[^1].SoldAt, listing, served);

        if ((ulong)plan * (ulong)Math.Clamp(stackSize, 1, ListingSizePolicy.GameMaximum) < MinimumStackValue)
            return new(market, $"worth under {MinimumStackValue:N0} gil a listing");
        if (market.Buyers < MinimumBuyers)
            return new(market, $"only {market.Buyers} buyer(s) in two weeks");
        if (market.LargestBuyerPercent > LargestBuyerMaximumPercent)
            return new(market, $"one buyer took {market.LargestBuyerPercent:N0}% of it");
        if (market.WeeksHeld < WeeksThatMustHold)
            return new(market, $"held its price in only {market.WeeksHeld} of the last four weeks");
        var last = sales.TakeLast(5).Select(x => x.PricePerUnit).Order().ToArray();
        var lately = last[last.Length / 2];
        if (lately >= plan * LastSalesAt)
            return new(market, null);
        return traded && lately >= plan * LastSalesOfALineAt
            ? new(market with { PlanPrice = lately }, null)
            : new(market, "its last sales were cheaper than the weeks before");
    }

    /// <summary>The share of the sales to count on before our own listings have shown one.</summary>
    public static decimal ExpectedShare(bool soldSingly, decimal assumed) =>
        soldSingly ? Math.Min(assumed, SingleGoodsShare) : assumed;

    /// <summary>
    /// Whether the sales are worth reading, from the world's average price and pace alone. Those
    /// cover a few days only, so this is generous: the sales themselves decide.
    /// </summary>
    public static bool MayBeSteady(WorldQualityFigures figures, int stackSize) =>
        figures.UnitsPerDay * 7m >= MinimumSales / 4m &&
        (decimal)figures.AverageSalePrice * Math.Clamp(stackSize, 1, ListingSizePolicy.GameMaximum) >= MinimumStackValue * 0.6m;

    /// <summary>
    /// Profit a day when bought at this price elsewhere, or zero when that is not cheap enough.
    /// Only buyers who would take a listing of ours count. It puts one market before another;
    /// every purchase is judged again on its own.
    /// </summary>
    public static decimal GilPerDay(SteadyGood good, uint cheapestElsewhere, FeeModel fees, decimal requiredRoiPercent, decimal assumedShare)
    {
        ArgumentNullException.ThrowIfNull(good);
        ArgumentNullException.ThrowIfNull(fees);
        if (cheapestElsewhere == 0)
            return 0m;
        var cost = (decimal)fees.LandedUnitCost(cheapestElsewhere);
        var profit = fees.NetUnitProceeds(good.Market.PlanPrice) - cost;
        return profit <= 0 || profit * 100m < cost * requiredRoiPercent
            ? 0m : profit * good.Market.ServedPerDay * ExpectedShare(good.Market.ListingUnits <= 1, assumedShare);
    }

    /// <summary>
    /// The least a line must bring a day to be worth looking for: no lot of anything less earns
    /// the profit asked of one within the days a first lot may take.
    /// </summary>
    public static decimal MinimumGilPerDay(uint minimumProfitPerLot) =>
        minimumProfitPerLot / InventoryCoveragePolicy.FirstLotMaximumDays;

    /// <summary>
    /// The gil steady goods may still take: their part of what is at hand, and with what they hold
    /// already no more than that part of everything in the trade. The first alone would let one
    /// trip after another move most of the gil into goods that take days to sell.
    /// </summary>
    public static decimal GilLeft(ulong gil, PortfolioGates gates)
    {
        ArgumentNullException.ThrowIfNull(gates);
        var part = Math.Clamp(gates.SteadyMaximumPercent, 0m, 100m) / 100m;
        return Math.Max(0m, Math.Min(gil * part, ((decimal)gil + gates.StockCost) * part - gates.SteadyCost));
    }

    /// <summary>
    /// How many listings' worth to hold at once, on sale and in the bags: one, and one to follow
    /// it where buyers take several at a time or come often enough.
    /// </summary>
    public static int MaximumListingsHeld(bool soldSingly, decimal unitsPerDay) =>
        !soldSingly || unitsPerDay > SpareAboveUnitsPerDay ? 2 : 1;

    /// <summary>The price below which this part of the units was sold; zero without any.</summary>
    private static uint UnitPriceAt(IEnumerable<HomeSale> sales, decimal part)
    {
        var ordered = sales.OrderBy(x => x.PricePerUnit).ToArray();
        var wanted = ordered.Sum(x => (decimal)x.Quantity) * part;
        decimal counted = 0;
        foreach (var sale in ordered)
            if ((counted += sale.Quantity) >= wanted)
                return sale.PricePerUnit;
        return 0;
    }
}
