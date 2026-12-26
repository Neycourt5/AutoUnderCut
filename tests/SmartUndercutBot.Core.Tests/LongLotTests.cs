using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// One lot of an item may take longer than ten days to sell, if ten days of sales bring back at
/// least three times what it cost: the player's answer of 25 December 2026, when 96 materia for
/// 42,840 gil that sell for 480,000 had been refused five times that day.
/// </summary>
public sealed class LongLotTests
{
    private const uint Materia = 41_779;

    // Forty a day are sold at home and six of them by us, so ten days sell sixty of the ninety-six. After the
    // seller fee they bring 4,749 gil each: 284,940.
    [Theory]
    [InlineData(425, true)]
    [InlineData(942, true)] // 94,953 gil with the tax
    [InlineData(943, false)] // 95,055
    [InlineData(2_000, false)]
    public void TenDaysOfSalesHaveToPayForItThreeTimes(uint price, bool bought)
    {
        // Enough waits in the bags, so nothing but a really good deal is bought of such a good.
        var plan = Plan(price);
        Assert.Equal(bought ? 1 : 0, plan.Orders.Count);
        var reason = Assert.Single(plan.DecisionLog).Reason;
        Assert.Contains(bought ? "it takes about 16 days to sell, but 10 days of sales bring back"
            : "would take about 16 days to sell at our pace, and 10 days of sales only bring back 284,940 gil", reason);
        if (price == 425) Assert.EndsWith("bring back 6.7 times what it costs", reason);
        if (price == 943) Assert.EndsWith("has to bring back 285,165 by then", reason);
    }

    [Fact]
    public void ExactlyThreeTimesIsEnough()
    {
        Assert.True(new LongLot(200, 10m, 100_000m, 600_000m, 10m, 25_000m).IsWorthTheWait);
        Assert.False(new LongLot(200, 10m, 100_000m, 599_999m, 10m, 25_000m).IsWorthTheWait);
    }

    [Fact]
    public void AReallyGoodOneIsWorthTheWaitToo()
    {
        // Both bring back 300,000 gil in time and earn far more than 100,000 of it. One only doubles what it cost.
        Assert.True(Policy.IsGoodDeal(new LongLot(200, 10m, 100_000m, 600_000m, 10m, 25_000m)));
        Assert.False(Policy.IsGoodDeal(new LongLot(200, 10m, 150_000m, 600_000m, 10m, 25_000m)));
    }

    [Theory]
    // The player may ask less of a lot, or more. A really good deal earns 25,000 gil at least.
    [InlineData(0, 280_000, 1, true)]
    [InlineData(0, 279_999, 1, false)]
    [InlineData(25_000, 280_000, 1, true)]
    [InlineData(25_000, 279_999, 1, false)]
    [InlineData(30_000, 320_000, 1, true)]
    [InlineData(30_000, 319_999, 1, false)]
    // It costs 40,000 gil, half of it is sold in ten days, and every listing it fills counts once.
    [InlineData(25_000, 280_000, 4, true)]
    [InlineData(25_000, 330_000, 5, true)]
    [InlineData(25_000, 329_999, 5, false)]
    public void AReallyGoodOnePaysForItsSlots(int leastProfit, int proceeds, int listings, bool good) =>
        Assert.Equal(good, new Configuration { ProcurementMinimumProfitPerSaleSlot = (uint)leastProfit }.EconomicPolicy
            .IsGoodDeal(new LongLot(200, 10m, 40_000m, proceeds, 10m, leastProfit, listings)));

    [Theory]
    [InlineData(60, false)]
    [InlineData(61, true)]
    public void OnlyALotThatTakesLongerThanTenDaysIsOne(uint units, bool isOne) => Assert.Equal(isOne, LongLot(units) is not null);

    [Fact]
    public void PreferredLinesAreNotMeasuredByIt()
    {
        Assert.NotNull(LongLot(96));
        Assert.Null(LongLot(96, preferred: true));
    }

    [Theory]
    [InlineData(10)]
    // The setting may allow far more days of stock. This is still one lot, not the start of a pile.
    [InlineData(30)]
    public void OnlyOneOfThemIsBought(int mostDays) =>
        Assert.Single(Plan(425, units: 61, lots: 4, policy: x => x with { MaximumCoverageDays = mostDays }).Orders);

    [Theory]
    [InlineData(10)]
    [InlineData(30)]
    public void NothingOfItMayBeLeft(int mostDays)
    {
        Assert.Single(Plan(425, policy: x => x with { MaximumCoverageDays = mostDays }).Orders);
        var plan = Plan(425, held: 1, policy: x => x with { MaximumCoverageDays = mostDays });
        Assert.Empty(plan.Orders);
        Assert.Equal("would take about 16 days to sell at our pace. Only one lot that takes so long is bought, and only when there is none of it: 1 is in stock or already chosen",
            Assert.Single(plan.DecisionLog).Reason);
    }

    [Fact]
    public void WithoutKnowingWhatIsInStockNoneIsBought()
    {
        var plan = Plan(425, policy: x => x with { AllStockKnown = false });
        Assert.Empty(plan.Orders);
        Assert.Contains("is only bought while every retainer is checked", Assert.Single(plan.DecisionLog).Reason);
    }

    [Theory]
    // However much may be held of a line, and whatever a further day of it costs, ten days are ten.
    [InlineData(4, 10)]
    [InlineData(30, 10)]
    [InlineData(10, 100)]
    [InlineData(10, 0)]
    public void TheTenDaysDoNotDependOnWhatMayBeHeld(int mostDays, int pointsPerDay)
    {
        Assert.Single(Plan(942, policy: Allowing).Orders);
        var plan = Plan(943, policy: Allowing);
        Assert.Empty(plan.Orders);
        Assert.Contains("and 10 days of sales only bring back 284,940 gil", Assert.Single(plan.DecisionLog).Reason);

        ProcurementEconomicPolicy Allowing(ProcurementEconomicPolicy policy) =>
            policy with { MaximumCoverageDays = mostDays, MarginPointsPerDay = pointsPerDay };
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(8, false)]
    public void AllSellersTogetherHaveToBeAbleToSellIt(int perDay, bool bought)
    {
        // Eighty-eight are what eight buyers a day take in eleven days.
        var plan = Plan(40, perDay: perDay, otherListings: 2);
        Assert.Equal(bought ? 1 : 0, plan.Orders.Count);
        Assert.Equal(!bought, Assert.Single(plan.DecisionLog).Reason.EndsWith(". Even all sellers together would need too long for so many"));
    }

    [Theory]
    // They cost 4,032 gil, and ten days bring back 29,070 or 29,013.
    [InlineData(511, true)]
    [InlineData(510, false)]
    public void TheLeastProfitHasToComeInWithinTheTenDaysToo(uint home, bool bought)
    {
        var plan = Plan(40, home: home, otherListings: 2);
        Assert.Equal(bought ? 1 : 0, plan.Orders.Count);
        Assert.Contains(bought ? "10 days of sales bring back 7.2 times what it costs" : "has to bring back 29,032 by then", Assert.Single(plan.DecisionLog).Reason);
    }

    [Theory]
    // They cost 4,032 gil again, and ten days bring back 104,040 or 103,980.
    [InlineData(1_827, 0, true)]
    [InlineData(1_826, 0, false)]
    [InlineData(1_826, 2, true)]
    public void WhileEnoughWaitsInTheBagsItHasToEarnAHundredThousandByThen(uint home, int otherListings, bool bought)
    {
        var plan = Plan(40, home: home, otherListings: otherListings);
        Assert.Equal(bought ? 1 : 0, plan.Orders.Count);
        Assert.Equal(!bought, Assert.Single(plan.DecisionLog).Reason.Contains("only a really good deal is bought"));
    }

    [Theory]
    // Bought for 42,840 gil. In listings of ten it takes all nine slots one item may have, and 225,000 gil have to come in on top.
    [InlineData(10, 4_700, 0, true)]
    [InlineData(10, 4_699, 0, false)]
    [InlineData(50, 4_699, 0, true)]
    // Slots that nothing else fills need no such profit.
    [InlineData(10, 4_699, 12, true)]
    public void WhileEnoughWaitsInTheBagsEverySlotItTakesHasToEarnSomething(int listing, uint home, int otherListings, bool bought) =>
        Assert.Equal(bought ? 1 : 0, Plan(425, home: home, otherListings: otherListings, rule: x => x.MarketListingUnits = listing).Orders.Count);

    [Fact]
    public void TheLogSaysMoreThanTenDaysWhenRoundingWouldSayTen() =>
        Assert.Contains("it takes about 11 days to sell, but 10 days of sales", Assert.Single(Plan(425, units: 61).DecisionLog).Reason);

    [Theory]
    [InlineData(false, true)]
    // Two days before the season of a food ends, nobody will buy it for ten more.
    [InlineData(true, false)]
    public void DaysAfterTheEndOfASeasonDoNotPayForAnything(bool consumable, bool bought)
    {
        var plan = Plan(425, rule: x => x.Consumable = consumable, policy: x => x with { MaximumConsumableCoverageDays = 2m });
        Assert.Equal(bought ? 1 : 0, plan.Orders.Count);
        Assert.Equal(!bought, plan.DecisionLog.Any(x => x.Reason.Contains("and 2 days of sales only bring back 56,988 gil")));
    }

    [Theory]
    [InlineData(7.5, "but 7.5 days of sales bring back 5 times what it costs")]
    [InlineData(1, "and the sales of one day only bring back 28,494 gil. A lot that takes so long has to bring back 128,520 by then")]
    public void TheLogNamesTheDaysThatCount(double days, string words) =>
        Assert.EndsWith(words, Assert.Single(Plan(425, rule: x => x.Consumable = true, policy: x => x with { MaximumConsumableCoverageDays = (decimal)days }).DecisionLog).Reason);

    [Fact]
    public void WithoutReallyGoodDealsItNeedsRoomLikeAnyOtherGood()
    {
        Assert.Empty(Plan(425, policy: x => x with { GoodDealRoiPercent = 0m }).Orders);
        Assert.Single(Plan(425, otherListings: 1, policy: x => x with { GoodDealRoiPercent = 0m }).Orders);
    }

    [Fact]
    public void AVeryLongWaitCountsForAllItsDays()
    {
        // Two a day: ninety-nine take seven weeks. Counted as thirty days, they would seem worth far more a day than they are.
        var order = Assert.Single(Plan(300, units: 99, otherListings: 2, policy: x => x with { CaptureShare = 0.05m }).Orders);
        Assert.Equal(order.ExpectedProfit / 49.5m, order.AllocationScore, 3);
    }

    private static LongLot? LongLot(uint units, bool preferred = false) => PortfolioPolicy.LongLotOf(Policy, Rule(preferred),
        new(Materia, "Materia", 1, 1, "Mateus", 1, 425, units, false, 4_999, 4_000, 1, 1, SalesPerDay: 40m, CaptureShare: 0.15m,
            Tier: preferred ? PortfolioTier.Core : PortfolioTier.Secondary), units, 446 * units, 4_999m * units, 25_000);

    private static ProcurementEconomicPolicy Policy => new Configuration().EconomicPolicy with { CaptureShare = 0.15m };

    private static ProcurementRule Rule(bool preferred = false) => new()
    {
        ItemId = Materia, ItemName = "Materia", PreferredStock = preferred, TargetStackSize = 99, MarketListingUnits = 50, MaximumSaleSlots = 1,
    };

    private static ProcurementPlan Plan(uint price, uint units = 96, int lots = 1, uint home = 5_000, uint held = 0, int otherListings = 0, decimal perDay = 40m,
        Action<ProcurementRule>? rule = null, Func<ProcurementEconomicPolicy, ProcurementEconomicPolicy>? policy = null)
    {
        var line = Rule();
        rule?.Invoke(line);
        ProcurementMarketListing[] listings = [new(Materia, 1, 1, "Siren", 1, home, 400, false),
            .. Enumerable.Range(2, lots).Select(i => new ProcurementMarketListing(Materia, (ulong)i, (ulong)i, "Mateus", 2, price, units, false))];
        var sales = Enumerable.Range(1, 5).Select(i => new ProcurementSale(home, 56, false, DateTimeOffset.UtcNow.AddDays(-i))).ToArray();
        return new ProcurementPlannerService().BuildPlan(new([new(Materia, "Materia", listings, sales, perDay)], [line],
            3_000_000, 12, 30, 25m, 100, HomeWorld: "Siren", OwnedStock: held == 0 ? [] : [new(Materia, false, held, 1)],
            Portfolio: new Configuration().PortfolioGates, PortfolioCapacitySlots: 60,
            Economics: policy?.Invoke(Policy) ?? Policy, NonPreferredSaleSlots: otherListings, GoodDealsNeedNoRoom: true));
    }
}
