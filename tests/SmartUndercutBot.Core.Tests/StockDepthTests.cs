using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// The more of something is held, the better an offer has to be: stock at the back of a pile
/// waits for all of it, while its price can fall and the gil cannot buy anything else.
/// </summary>
public sealed class StockDepthTests
{
    private const uint Home = 10_000;

    private static readonly ProcurementEconomicPolicy Policy = new(
        PreferredCoverageDays: 1.5m, CoreHighVolumeRoiPercent: 20m, HighVolumeRoiPercent: 25m, StandardRoiPercent: 25m,
        LowValueRoiPercent: 35m, AbsoluteMinimumRoiPercent: 20m, EmergencyMaximumSlotsPerItem: 9,
        BulkPreferredPurchases: true, CaptureShare: 0.5m, MarginPointsPerDay: 10m, MaximumCoverageDays: 10m);

    [Theory]
    [InlineData(20, 1.5)] // the usual margin
    [InlineData(25, 2)]
    [InlineData(45, 4)]
    [InlineData(105, 10)]
    [InlineData(500, 10)] // however good
    public void EveryFurtherDayOfStockTakesTenMorePoints(double margin, double days) =>
        Assert.Equal((decimal)days, Policy.CoverageDaysFor(PortfolioTier.Core, (decimal)margin, 20m));

    [Fact]
    public void EveryStyleHoldsMoreThanTheOneBeforeAndTheMiddleOneIsTheUsual()
    {
        var usual = new Configuration();
        Assert.Equal("Balanced", StockUpStyle.All[StockUpStyle.Of(usual.ProcurementPreferredCoverageDays, usual.ProcurementMarginPointsPerDay)].Name);
        Assert.Equal(-1, StockUpStyle.Of(2m, 10m));
        // A third of it while plenty waits. Without a margin for further days nothing more could ever be bought then.
        Assert.Equal((0.5m, 10m), (usual.EconomicPolicy.WhilePlentyWaits().PreferredCoverageDays, usual.EconomicPolicy.WhilePlentyWaits().MarginPointsPerDay));
        var fixedDays = usual.EconomicPolicy with { MarginPointsPerDay = 0m };
        Assert.Equal(fixedDays, fixedDays.WhilePlentyWaits());
        foreach (var margin in new[] { 20m, 25m, 45m, 80m })
        {
            var days = StockUpStyle.All.Select(x => (Policy with { PreferredCoverageDays = x.Days, MarginPointsPerDay = x.PointsPerDay })
                .CoverageDaysFor(PortfolioTier.Core, margin, 20m)).ToArray();
            Assert.True(days[0] < days[1] && days[1] < days[2], $"{margin}%: {string.Join(", ", days)}");
        }
    }

    [Fact]
    public void WithoutTheLadderTheDaysAreTheSameAtEveryMargin()
    {
        var flat = Policy with { MarginPointsPerDay = 0m };
        Assert.Equal(1.5m, flat.CoverageDaysFor(PortfolioTier.Core, 500m, 20m));
        Assert.Null(flat.MarginToHoldMoreThan(2m, PortfolioTier.Core, 20m));
    }

    [Fact]
    public void ABusyHolidayDoesNotOpenTheDoorToThinOffersOfADeepPile()
    {
        // Forty popcorn sales in 2.58 listed days, 3,859 units held, and then twice the buyers. What we sold is
        // measured against today's market, so the share halves and the days of stock stay about the same.
        decimal OwnPerDay(decimal market) => market * CaptureShareEstimator.Estimate(new(40, 3_216, 2.58m, 2.58m), market, 50, 0.3m)!.Value;
        Assert.InRange(OwnPerDay(4_462m) / OwnPerDay(2_231m), 1m, 1.1m);
        foreach (var market in new[] { 2_231m, 4_462m })
            Assert.True(3_859 / OwnPerDay(market) > Policy.CoverageDaysFor(PortfolioTier.Core, 22m, 20m));
    }

    [Fact]
    public void SlowGoodsKeepTheLimitOfTheirOwn() =>
        Assert.Equal(InventoryCoveragePolicy.FirstLotMaximumDays, Policy.CoverageDaysFor(PortfolioTier.Steady, 25m, 25m));

    [Fact]
    public void ALineThatIsAllowedMoreDaysThanTheLadderKeepsThem() =>
        // A player who wants two weeks of a line gets them, and the ladder does not take any away.
        Assert.Equal(14m, (Policy with { PreferredCoverageDays = 14m }).CoverageDaysFor(PortfolioTier.Core, 20m, 20m));

    [Theory]
    [InlineData(0, 20)]
    [InlineData(1.4, 20)]
    [InlineData(4, 45)]
    [InlineData(9.9, 104)]
    public void ThePlayerIsToldTheMarginThatIsReallyAskedFor(double held, double margin)
    {
        var needed = Assert.NotNull(Policy.MarginToHoldMoreThan((decimal)held, PortfolioTier.Core, 20m));
        Assert.Equal((decimal)margin, needed);
        // Just above it the planner takes a lot on top of that much stock. Just below it does not.
        Assert.True(Policy.CoverageDaysFor(PortfolioTier.Core, needed + 0.1m, 20m) > (decimal)held);
        if (margin > 20)
            Assert.False(Policy.CoverageDaysFor(PortfolioTier.Core, needed - 0.1m, 20m) > (decimal)held);
    }

    [Fact]
    public void NoMarginBuysPastTheMostDays() => Assert.Null(Policy.MarginToHoldMoreThan(10m, PortfolioTier.Core, 20m));

    [Fact]
    public void OfADeepPileOnlyTheOffersWorthItsPlaceAreBought()
    {
        // Three days are held, and the best offer adds more than half of one. After that it
        // takes forty-two per cent: the second has forty-six, the third twenty-two.
        var plan = Plan(held: 450, 7_800, 6_500, 5_000);
        Assert.Equal([5_000u, 6_500u], plan.Orders.Select(x => x.PricePerUnit).Order().ToArray());
        Assert.Contains(plan.DecisionLog, x => !x.Selected &&
            x.Reason.Contains("3.0 days of it are held") && x.Reason.Contains("at a 22% margin 1.7 are the most"));
    }

    [Fact]
    public void AnEmptyLineIsStartedAtTheUsualMargin() => Assert.Equal(3, Plan(held: 0, 7_800, 7_801, 7_802, 7_803, 7_804).Orders.Count);

    [Fact]
    public void AGreatOfferIsNotStockedPastTheDayItsMarketEnds()
    {
        // Four days of it are held and the season has five more: at any price, no more.
        var ending = Policy with { MaximumConsumableCoverageDays = 4m };
        Assert.Single(Plan(held: 600, 5_000).Orders);
        Assert.Empty(Plan(held: 600, ending, 5_000).Orders);
    }

    private static ProcurementPlan Plan(uint held, params uint[] prices) => Plan(held, Policy, prices);

    private static ProcurementPlan Plan(uint held, ProcurementEconomicPolicy policy, params uint[] prices)
    {
        var now = DateTimeOffset.UtcNow;
        // Three hundred a day on the whole market, half of them ours.
        var market = new ProcurementMarketItem(1, "Raid Food",
            [new(1, 100, 200, "Siren", 1, Home, 99, true),
             .. prices.Select((price, i) => new ProcurementMarketListing(1, 101 + (ulong)i, 201 + (ulong)i, "Cactuar", 2, price, 99, true))],
            Enumerable.Range(1, 4).Select(i => new ProcurementSale(Home, 525, true, now.AddDays(-i * 0.5))).ToArray(), HqSalesPerDay: 300m);
        var rule = new ProcurementRule
        {
            ItemId = 1, ItemName = "Raid Food", TargetStackSize = 99, MaximumSaleSlots = 8, MinimumWeeklyUnitsSold = 20,
            PreferredStock = true, AllowHighQuality = true, RequireHighQuality = true, Consumable = true,
        };
        return new ProcurementPlannerService().BuildPlan(new([market], [rule], 50_000_000, 20, 60, 25m, 100, HomeWorld: "Siren",
            OwnedStock: held == 0 ? null : [new(1, true, held, 5)], MaximumWeeklySalesSharePercent: 25m, MarketTaxPercent: 0m,
            Portfolio: new(10m, 25_000), PortfolioCapacitySlots: 60, Economics: policy));
    }
}
