using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// Goods that sell a few times a week: which markets count as steady, and the gil and
/// listings such goods may take.
/// </summary>
public sealed class SteadyGoodsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
    private static readonly PortfolioGates Gates = new(MinimumProfitPerSaleSlot: 25_000, SteadyMaximumPercent: 25m);

    private static readonly ProcurementEconomicPolicy Policy = new(
        PreferredCoverageDays: 7m, CoreHighVolumeRoiPercent: 20m, HighVolumeRoiPercent: 25m, StandardRoiPercent: 25m,
        LowValueRoiPercent: 35m, AbsoluteMinimumRoiPercent: 20m, CaptureShare: 0.3m, EmergencyMaximumSlotsPerItem: 9);

    // Six sales a week for eight weeks, each to somebody else.
    private static List<HomeSale> Sales(uint price = 500_000, Func<int, uint>? inWeek = null, int perWeek = 6) =>
        Enumerable.Range(0, 8 * perWeek).Select(i => new HomeSale(inWeek?.Invoke(i / perWeek) ?? price, 1,
            Now.AddDays(-7d / perWeek * (i + 0.5)), $"Buyer {i}")).ToList();

    [Fact]
    public void AMarketThatHeldItsPriceForSeveralBuyersIsSteady()
    {
        var verdict = SteadyGoodsPolicy.Judge(Sales(), 1, Now);

        Assert.True(verdict.IsSteady, verdict.Reason);
        Assert.Equal((500_000u, 12, 12, 4), (verdict.Market!.PlanPrice, verdict.Market.Sales, verdict.Market.Buyers, verdict.Market.WeeksHeld));
        Assert.Equal(12m / 14m, verdict.Market.UnitsPerDay, 6);
    }

    [Fact]
    public void ThePlanCountsOnAPriceFromTheWorseWeeks()
    {
        // Six good weeks and two poor ones long ago: the second poorest of eight is planned with.
        var verdict = SteadyGoodsPolicy.Judge(Sales(inWeek: week => week >= 6 ? 430_000u : 500_000u), 1, Now);

        Assert.True(verdict.IsSteady, verdict.Reason);
        Assert.Equal(430_000u, verdict.Market!.PlanPrice);
    }

    [Fact]
    public void TheCheaperSalesOfTheLastTwoWeeksCountAndNotTheirAverage()
    {
        var sales = Sales();
        for (var i = 0; i < 12; i += 3)
            sales[i] = sales[i] with { PricePerUnit = 480_000 };

        Assert.Equal(480_000u, SteadyGoodsPolicy.Judge(sales, 1, Now).Market!.PlanPrice);
    }

    [Theory]
    [InlineData("too few sales", "sale(s) in two weeks")]
    [InlineData("one buyer", "one buyer took")]
    [InlineData("two buyers", "only 2 buyer(s)")]
    [InlineData("nobody named", "only 1 buyer(s)")]
    [InlineData("a new high", "held its price in only 2")]
    [InlineData("falling", "cheaper than the weeks before")]
    [InlineData("cheap", "worth under 100,000 gil")]
    [InlineData("nothing", "0 sale(s) in two weeks")]
    public void AMarketThatProvesTooLittleIsLeftAlone(string market, string reason)
    {
        var sales = market switch
        {
            "too few sales" => Sales(perWeek: 4),
            "one buyer" => Sales().Select((x, i) => i < 5 ? x with { Buyer = "Hoarder" } : x).ToList(),
            "two buyers" => Sales().Select((x, i) => x with { Buyer = i % 2 == 0 ? "A" : "B" }).ToList(),
            "nobody named" => Sales().Select(x => x with { Buyer = "" }).ToList(),
            // Only the last two weeks paid well. Weeks without sales do not count as held.
            "a new high" => Sales().Where(x => x.SoldAt > Now.AddDays(-14)).ToList(),
            "falling" => Sales().Select((x, i) => i < 3 ? x with { PricePerUnit = 300_000 } : x).ToList(),
            "cheap" => Sales(90_000),
            _ => [],
        };

        var verdict = SteadyGoodsPolicy.Judge(sales, 1, Now);

        Assert.False(verdict.IsSteady);
        Assert.Contains(reason, verdict.Reason);
    }

    [Theory]
    // Median of the last five sales, against 500,000 planned with.
    [InlineData(480_000u, false, 500_000u)]
    [InlineData(480_000u, true, 500_000u)]
    // A dip: nothing to start a line on, and no reason to give one up. It is counted on for less.
    [InlineData(460_000u, false, 0u)]
    [InlineData(460_000u, true, 460_000u)]
    [InlineData(400_000u, true, 400_000u)]
    // A fall ends it for everybody.
    [InlineData(390_000u, true, 0u)]
    public void ALineSurvivesADipAndIsCountedOnForLess(uint lately, bool traded, uint planned)
    {
        var sales = Sales().Select((x, i) => i < 3 ? x with { PricePerUnit = lately } : x).ToArray();

        var verdict = SteadyGoodsPolicy.Judge(sales, 1, Now, traded);

        Assert.Equal(planned > 0, verdict.IsSteady);
        if (verdict.IsSteady)
            Assert.Equal(planned, verdict.Market!.PlanPrice);
    }

    [Fact]
    public void CheapUnitsCountByTheListingTheyMake()
    {
        Assert.True(SteadyGoodsPolicy.Judge(Sales(1_100), 99, Now).IsSteady);
        Assert.False(SteadyGoodsPolicy.Judge(Sales(1_000), 99, Now).IsSteady);
        // The board sells at most 99 at a time, however many fit into a bag slot.
        Assert.False(SteadyGoodsPolicy.Judge(Sales(1_000), 999, Now).IsSteady);
    }

    [Fact]
    public void SalesFromTheFutureOrLongAgoAreNotCounted()
    {
        var sales = Sales().Concat([
            new HomeSale(1, 99, Now.AddHours(1), "Clock"),
            new HomeSale(1, 99, Now.AddDays(-57), "Ancient"),
        ]).ToArray();

        Assert.Equal(500_000u, SteadyGoodsPolicy.Judge(sales, 1, Now).Market!.PlanPrice);
    }

    private static PurchaseSize[] Bought(params (uint Units, int Sales)[] sizes) =>
        sizes.Select(x => new PurchaseSize(x.Units, x.Sales)).ToArray();

    // Real purchases of two weeks on Siren in December 2026.
    public static TheoryData<string, (uint, int)[], int, int> RealPurchases => new()
    {
        { "a hairstyle, always one at a time", [(1, 25)], 1, 25 },
        // Two would only serve the few who took more than one.
        { "leather, nearly always one", [(1, 22), (2, 1), (3, 2), (5, 1)], 1, 26 },
        // Four and eighteen fives. Whoever took two would not take five.
        { "fish, in fives", [(1, 1), (2, 1), (4, 1), (5, 18)], 5, 94 },
        { "craftsman's tea, in full stacks", [(1, 14), (3, 1), (5, 1), (10, 7), (23, 2), (29, 1), (30, 13), (33, 1), (45, 2), (65, 1), (98, 1), (99, 20)], 99, 2_143 },
        // Three full stacks in two weeks are too few to list full stacks for.
        { "feathers, a few at a time", [(1, 9), (2, 4), (3, 6), (5, 8), (10, 12), (20, 5), (99, 3)], 20, 280 },
        { "nothing sold", [], 1, 0 },
    };

    [Theory]
    [MemberData(nameof(RealPurchases))]
    public void AListingHoldsWhatMostUnitsAreBoughtIn(string goods, (uint, int)[] sizes, int units, int served)
    {
        var best = ListingSizePolicy.BestSize(Bought(sizes), 14m);

        Assert.True((units, served / 14m) == best, $"{goods}: {best}");
    }

    [Fact]
    public void WhatStacksButIsBoughtOneAtATimeIsJudgedLikeASinglePiece()
    {
        var singly = SteadyGoodsPolicy.Judge(Sales(), 999, Now).Market!;
        var inTens = SteadyGoodsPolicy.Judge(Sales(50_000).Select(x => x with { Quantity = 10 }).ToArray(), 999, Now).Market!;
        var fees = new FeeModel(5m, 5m);

        Assert.Equal((1, 10), (singly.ListingUnits, inTens.ListingUnits));
        // 475,000 comes in and 315,000 goes out: a fifth of the sales for singles, 30% for the others.
        Assert.Equal(160_000m * 12 / 14 * 0.2m, SteadyGoodsPolicy.GilPerDay(Good(singly), 300_000, fees, 25m, 0.3m), 3);
        Assert.Equal(16_000m * 120 / 14 * 0.3m, SteadyGoodsPolicy.GilPerDay(Good(inTens), 30_000, fees, 25m, 0.3m), 3);
        // No lot of a market this small earns 25,000 within ten days.
        Assert.Equal(2_500m, SteadyGoodsPolicy.MinimumGilPerDay(25_000));

        static SteadyGood Good(SteadyMarket market) => new(1, "Hairstyle", false, 999, false, "Other", market, Now);
    }

    [Fact]
    public void BuyersWhoWouldNotTakeAListingOfOursAreNotCountedOn()
    {
        // Two take fifty at a time every day; the ones and twos in between are not served by that.
        var sales = Sales(4_000, perWeek: 28).Select((x, i) => x with { Quantity = i % 2 == 0 ? 50u : 1u }).ToArray();
        var market = SteadyGoodsPolicy.Judge(sales, 999, Now).Market!;

        Assert.Equal(50, market.ListingUnits);
        Assert.Equal(100m, market.ServedPerDay);
        Assert.Equal(102m, market.UnitsPerDay);
    }

    [Fact]
    public void ASteadyLineKeepsTheSizeItsBuyersShowed()
    {
        var rule = Rule(1, 15_000, 99);
        rule.ListingStackSize = 1;
        // Neither a goal of 200,000 a listing nor one odd week makes it a listing of several.
        Assert.Equal(1, ListingSizePolicy.Units(rule, rule.ItemName, 15_000, 200_000, 12));
        Assert.Equal(1, ListingSizePolicy.Units(rule, rule.ItemName, 0, 200_000, 0));
        rule.ListingStackSize = 16;
        Assert.Equal(16, ListingSizePolicy.Units(rule, rule.ItemName, 1_700, 400_000, 1));
        // As a line of the player's own it is sized like every other one.
        rule.Steady = false;
        Assert.Equal(59, ListingSizePolicy.Units(rule, rule.ItemName, 1_700, 100_000, 99));
    }

    private static ProcurementRule Rule(uint id, uint plan = 500_000, int stack = 1) => new()
    {
        ItemId = id, ItemName = $"Mount {id}", TargetStackSize = stack, MaximumSaleSlots = 1, MinimumWeeklyUnitsSold = 1,
        ListByValue = true, Steady = true, PlanPrice = plan,
    };

    private static RememberedMarket Market(uint id, uint cost, uint resale = 600_000, decimal perDay = 1m, int offers = 1, uint quantity = 1) =>
        new(id, $"Mount {id}", false, resale, perDay, true, Enumerable.Range(0, offers).Select(i =>
            new ProcurementMarketListing(id, id * 100 + (ulong)i, id * 10 + (ulong)i, "Cactuar", 1, cost, quantity, false)).ToArray());

    private static ProcurementPlan Plan(IReadOnlyList<RememberedMarket> markets, IReadOnlyList<ProcurementRule> rules,
        uint gil = 20_000_000, IReadOnlyList<StockExposure>? owned = null, PortfolioGates? gates = null, uint? otherGil = 0, int? otherSlots = 0) =>
        new ProcurementPlannerService().BuildRememberedPlan(new([], rules, gil, 40, 80, 25m, 1, 0m, 5m, OwnedStock: owned,
            Portfolio: gates ?? Gates, PortfolioCapacitySlots: 60, Economics: Policy,
            NonPreferredGilBudget: otherGil, NonPreferredSaleSlots: otherSlots), markets);

    [Fact]
    public void ASteadyLineIsBoughtOnThePlanPriceHoweverDearTheBoardIs()
    {
        // 25% on 500,000 after the 5% buyer fee allows 380,952. The board asks 600,000.
        Assert.Single(Plan([Market(1, 380_000)], [Rule(1)]).Orders);
        var refused = Plan([Market(1, 385_000)], [Rule(1)]);

        Assert.Empty(refused.Orders);
        Assert.Equal(500_000u, Plan([Market(1, 380_000)], [Rule(1)]).Orders[0].TargetSalePrice);
        Assert.Equal(PortfolioTier.Steady, Plan([Market(1, 380_000)], [Rule(1)]).Orders[0].Tier);
    }

    [Fact]
    public void ALineThatWasNeverJudgedIsNeverBought() =>
        Assert.Empty(Plan([Market(1, 100_000)], [Rule(1, plan: 0)]).Orders);

    [Fact]
    public void SteadyLinesNeedTheirSwitchOn() =>
        Assert.Empty(Plan([Market(1, 300_000)], [Rule(1)], gates: Gates with { SteadyMaximumPercent = 0m }).Orders);

    [Fact]
    public void OnlyOnePieceOfASlowLineIsHeld()
    {
        Assert.Single(Plan([Market(1, 300_000, offers: 5)], [Rule(1)]).Orders);
        Assert.Empty(Plan([Market(1, 300_000)], [Rule(1)], owned: [new(1, false, 1, 1, PortfolioTier.Steady)]).Orders);
        // More than two a day: a second one waits in the bags.
        Assert.Equal(2, Plan([Market(1, 300_000, perDay: 3m, offers: 5)], [Rule(1)]).Orders.Count);
        // The same for a hairstyle: it stacks, but nobody buys two.
        var hairstyle = Rule(1, stack: 99);
        hairstyle.ListingStackSize = 1;
        Assert.Single(Plan([Market(1, 300_000, offers: 5)], [hairstyle]).Orders);
        Assert.Empty(Plan([Market(1, 300_000)], [hairstyle], owned: [new(1, false, 1, 1, PortfolioTier.Steady)]).Orders);
    }

    [Fact]
    public void ALineCountsAsOneListingHoweverMuchOfItWaitsInTheBags()
    {
        // Forty units sold eight at a time: one listing now, the rest follows from the bags.
        var markets = Enumerable.Range(1, 30).Select(i => Market((uint)i, 5_000, 12_000, 40m, quantity: 40)).ToArray();
        var rules = markets.Select(x => Rule(x.ItemId, 12_000, 99)).ToArray();
        foreach (var rule in rules)
            rule.ListingStackSize = 8;

        var plan = Plan(markets, rules, gil: 100_000_000);

        Assert.Equal(15, plan.Orders.Count);
        Assert.Equal(15, plan.SaleSlots);
        Assert.Contains("Steady 15/15", plan.Summary.ToString());
        // Two of them are held already, listed and in the bags: they take two of the fifteen, not ten.
        StockExposure[] owned = [new(41, false, 8, 1, PortfolioTier.Steady), new(41, false, 32, 4, PortfolioTier.Steady),
            new(42, false, 40, 5, PortfolioTier.Steady)];
        Assert.Equal(13, Plan(markets, rules, gil: 100_000_000, owned: owned).Orders.Count);
        // More of a line that is held needs no listing of its own.
        StockExposure[] nearlyGone = [new(1, false, 8, 1, PortfolioTier.Steady)];
        var more = Plan([markets[0]], rules, gil: 100_000_000, owned: nearlyGone);
        Assert.Equal((1, 0), (more.Orders.Count, more.SaleSlots));
    }

    [Fact]
    public void ALotThatWouldTakeLongerThanTenDaysIsLeftAlone()
    {
        // Our share is 30% of one a day here, so ten days sell three units.
        Assert.Single(Plan([Market(1, 30_000, 60_000, quantity: 3)], [Rule(1, 60_000, 99)]).Orders);
        Assert.Empty(Plan([Market(1, 30_000, 60_000, quantity: 4)], [Rule(1, 60_000, 99)]).Orders);
    }

    [Fact]
    public void SteadyGoodsTakeAQuarterOfTheGilAndFifteenListings()
    {
        var markets = Enumerable.Range(1, 30).Select(i => Market((uint)i, 300_000)).ToArray();
        var rules = markets.Select(x => Rule(x.ItemId)).ToArray();

        // 315,000 landed each: 5 million is a quarter of 20, and pays for fifteen.
        var byGil = Plan(markets, rules, gil: 20_000_000);
        Assert.Equal(15, byGil.Orders.Count);
        Assert.Equal(3, Plan(markets, rules, gil: 4_000_000).Orders.Count);
        // Four of the fifteen listings are taken by what is already held.
        var held = Enumerable.Range(41, 4).Select(i => new StockExposure((uint)i, false, 1, 1, PortfolioTier.Steady)).ToArray();
        Assert.Equal(11, Plan(markets, rules, gil: 100_000_000, owned: held).Orders.Count);
        Assert.Contains("Steady 15/15", Plan(markets, rules, gil: 100_000_000).Summary.ToString());
    }

    [Fact]
    public void WhatSteadyGoodsHoldCountsTowardsTheirQuarter()
    {
        var markets = Enumerable.Range(1, 30).Select(i => Market((uint)i, 300_000)).ToArray();
        var rules = markets.Select(x => Rule(x.ItemId)).ToArray();
        int Bought(uint gil, ulong stock, ulong steady) =>
            Plan(markets, rules, gil, gates: Gates with { StockCost = stock, SteadyCost = steady }).Orders.Count;

        Assert.Equal(3, Bought(4_000_000, 0, 0));
        // The same money a trip later: those three are the quarter, and nothing more goes in.
        Assert.Equal(0, Bought(4_000_000 - 945_000, 945_000, 945_000));
        // Other stock is part of the whole as well, but one trip never puts in more than a quarter of its gil.
        Assert.Equal(2, Bought(4_000_000 - 945_000, 8_945_000, 945_000));
        Assert.Equal(0, Bought(4_000_000, 8_000_000, 3_000_000));
        Assert.Equal(0m, SteadyGoodsPolicy.GilLeft(1_000_000, Gates with { StockCost = 5_000_000, SteadyCost = 5_000_000 }));
        Assert.Equal(250_000m, SteadyGoodsPolicy.GilLeft(1_000_000, Gates));
        Assert.Equal(0m, SteadyGoodsPolicy.GilLeft(1_000_000, Gates with { SteadyMaximumPercent = 0m }));
    }

    [Fact]
    public void SteadyGoodsNeitherNeedNorUseTheAllowanceOfOtherStock()
    {
        var dye = new ProcurementRule { ItemId = 9, ItemName = "Dye", TargetStackSize = 99, MaximumSaleSlots = 3, MinimumWeeklyUnitsSold = 1 };
        var dyes = Market(9, 2_000, 4_000, 400m, 1, 99);

        // The bags are full of other goods, so nothing ordinary may be bought.
        var full = Plan([Market(1, 300_000), dyes], [Rule(1), dye]);
        Assert.Equal([1u], full.Orders.Select(x => x.ItemId));
        // And what the steady line costs does not come out of the others' allowance.
        var room = Plan([Market(1, 300_000), dyes], [Rule(1), dye], otherGil: 220_000, otherSlots: 1);
        Assert.Equal([1u, 9u], room.Orders.Select(x => x.ItemId).Order());
    }

    [Fact]
    public void ASteadyLineIsHeldToTheStandardMarginAndNotTheOneForLowValueStock()
    {
        // 110,000 a piece is low-value stock at 35%; a price that held for weeks needs 25%.
        Assert.Single(Plan([Market(1, 80_000, 110_000)], [Rule(1, 110_000)]).Orders);
        Assert.Empty(Plan([Market(1, 84_000, 110_000)], [Rule(1, 110_000)]).Orders);
    }

    [Theory]
    // Worth little: ordinary goods need 35%, a price that held for weeks the standard 25%.
    [InlineData(false, 1, 110_000u, false, 35)]
    [InlineData(true, 1, 110_000u, false, 25)]
    // Food earns its thinner margin by selling fast and being worth something, steady or not.
    [InlineData(true, 40, 5_000u, true, 20)]
    [InlineData(true, 4, 5_000u, true, 25)]
    [InlineData(true, 40, 1_200u, true, 25)]
    [InlineData(false, 40, 1_200u, true, 35)]
    public void OneMarginIsAskedWhenPlanningAndAtTheBoard(bool steady, int perDay, uint price, bool food, int expected)
    {
        var rule = Rule(1, price, food ? 99 : 1);
        (rule.Steady, rule.Consumable) = (steady, food);
        Assert.Equal(expected, PortfolioPolicy.UsualRoiPercent(Policy, rule, perDay, price, food ? 30u : 1u));
    }

    [Fact]
    public void SingleGoodsAreCountedOnForASmallerShareOfTheSales()
    {
        Assert.Equal(0.2m, ListingSizePolicy.ExpectedShare(Rule(1), null, 1, 0.3m));
        Assert.Equal(0.3m, ListingSizePolicy.ExpectedShare(Rule(1, stack: 99), null, 5, 0.3m));
        Assert.Equal(0.1m, ListingSizePolicy.ExpectedShare(Rule(1), null, 1, 0.1m));
    }
}
