using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>What the dashboard shows about stock, money, seller cities and typed amounts.</summary>
public sealed class StockOverviewTests
{
    private const uint Potion = 49234, Food = 49240;
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ALineShowsItsCostWorthGainAgeAndDaysLeft()
    {
        var line = Assert.Single(StockOverview.Build(
            Held((Potion, 298)),
            [new(Potion, "Potion", true, 298, 298, 298_000, Now.AddDays(-3))],
            [Listing(0, Potion, 99, 2_000), Listing(1, Potion, 99, 2_000)],
            [new(Potion, "Potion", true, 100, 1_900, BagValuationSource.HomeMarket, 5m)],
            [Tracked(0, Potion, hoursUp: 12), Tracked(1, Potion, hoursUp: 48)],
            (_, _) => 149m, Now));

        Assert.Equal((198UL, 2, 100UL, 298UL), (line.ListedUnits, line.Listings, line.BagUnits, line.Units));
        Assert.Equal(298_000UL, line.Cost);
        Assert.Equal(1_000m, line.UnitCost);
        // Two stacks at 2,000 and a hundred units at 1,900, each after the 5% fee.
        Assert.Equal(2UL * (198_000 - 9_900) + 100 * (1_900 - 95), line.WorthNow);
        Assert.Equal((long)line.WorthNow - 298_000, line.Gain);
        Assert.Equal(2m, line.OldestDays);
        Assert.False(line.OldestIsAtLeast);
        Assert.Equal(2m, line.DaysLeft);
    }

    [Fact]
    public void StockWithoutACostOnRecordIsWorthSomethingButShowsNoGain()
    {
        var line = Assert.Single(StockOverview.Build(Held((Food, 99)), [], [Listing(0, Food, 99, 1_000)], [], [], (_, _) => 0m, Now));
        Assert.Equal(94_050UL, line.WorthNow);
        Assert.Null(line.Gain);
        Assert.Null(line.UnitCost);
        Assert.Null(line.DaysLeft);

        // Half of it has a known cost: only that half can show a gain.
        line = Assert.Single(StockOverview.Build(Held((Food, 100)), [new(Food, "Food", true, 100, 50, 30_000, Now)],
            [Listing(0, Food, 100, 1_000)], [], [], (_, _) => 0m, Now));
        Assert.Equal(95_000UL, line.WorthNow);
        Assert.Equal(47_500 - 30_000, line.Gain);
    }

    [Fact]
    public void BagStockNothingPricesIsWorthWhatTheSameItemIsListedAt()
    {
        var line = Assert.Single(StockOverview.Build(Held((Potion, 150)), [], [Listing(0, Potion, 100, 1_000)], [],
            [], (_, _) => 0m, Now));
        Assert.Equal(50UL, line.BagUnits);
        Assert.Equal(95_000UL + 47_500, line.WorthNow);
    }

    [Fact]
    public void StockSoldBeforeTheBooksNoticedDoesNotKeepItsCost()
    {
        // The books still hold 200 units; only half of them are really there.
        var line = Assert.Single(StockOverview.Build(Held((Potion, 100)), [new(Potion, "Potion", true, 200, 200, 200_000, Now)],
            [Listing(0, Potion, 100, 2_000)], [], [], (_, _) => 0m, Now));
        Assert.Equal(100UL, line.CostedUnits);
        Assert.Equal(100_000UL, line.Cost);
    }

    [Fact]
    public void GilStockAndWhatIsNotEarnedYetStayApart()
    {
        var stock = StockOverview.Build(Held((Potion, 200), (Food, 100)),
            [new(Potion, "Potion", true, 200, 200, 200_000, Now)],
            [Listing(0, Potion, 100, 2_000), Listing(1, Food, 100, 1_000)],
            [new(Potion, "Potion", true, 100, 2_000, BagValuationSource.HomeMarket, 5m)], [], (_, _) => 0m, Now);
        var money = StockOverview.Place(500_000, 300_000, stock);

        Assert.Equal(800_000UL, money.Gil);
        Assert.Equal((100_000UL, 100_000UL), (money.ListedCost, money.BagCost));
        Assert.Equal(20m, money.WorkingPercent);
        Assert.Equal(380_000UL + 95_000, money.StockWorth);
        Assert.Equal(180_000, money.Unrealized);
        Assert.Equal(95_000UL, money.WorthOfUnknownCost);
        // Net worth takes the potions at their cost and the food, which nobody knows the cost of, at today's price.
        Assert.Equal(800_000UL + 200_000 + 95_000, money.Worth);
        Assert.Null(StockOverview.Place(0, 0, []).WorkingPercent);
    }

    [Fact]
    public void BuyingALineThePlayerKeepsSomeOfDoesNotMakeThemRicher()
    {
        // 77 potions of the player's own, with a hundred to be kept: nothing prices them.
        MoneyPlacement Money(ulong gil, long units, HeldPosition[] books, PortfolioBagStockEstimate[] prices) =>
            StockOverview.Place(gil, 0, StockOverview.Build(new Dictionary<(uint, bool), HeldStock> { [(Potion, true)] = new("Potion", units, 100) },
                books, [], prices, [], (_, _) => 0m, Now));
        Assert.Equal(4_000_000UL, Money(4_000_000, 77, [new(Potion, "Potion", true, 77, 0, 0, Now)], []).Worth);
        // Ninety-nine more give all of them a price.
        PortfolioBagStockEstimate[] priced = [new(Potion, "Potion", true, 76, 1_950, BagValuationSource.HomeMarket, 0m)];
        Assert.Equal(4_000_000UL, Money(3_833_680, 176, [new(Potion, "Potion", true, 176, 99, 166_320, Now)], priced).Worth);
        // What is held beyond the hundred counts, at today's price.
        Assert.Equal(4_000_000UL + 50 * 1_950, Money(4_000_000, 150, [new(Potion, "Potion", true, 150, 0, 0, Now)], priced).Worth);
        // So does all that is on a retainer, even when the player has used up what was to be kept.
        var listed = StockOverview.Build(new Dictionary<(uint, bool), HeldStock> { [(Potion, true)] = new("Potion", 109, 100) },
            [new(Potion, "Potion", true, 109, 0, 0, Now)], [Listing(0, Potion, 99, 2_000)], [], [], (_, _) => 0m, Now);
        Assert.Equal(1_000_000UL + 99 * 1_900, StockOverview.Place(1_000_000, 0, listed).Worth);
    }

    [Fact]
    public void AStackThatSoldSinceItsRetainerWasReadStillCountsUntilItsGilIsThere()
    {
        // All 298 were bought, a hundred of them stay in the bags, and one of the two listings has just sold. The books
        // know, the retainer was read before, and its gil is not in any count yet.
        MoneyPlacement Money(ulong gil, HeldPosition books, int listings) => StockOverview.Place(gil, 0, StockOverview.Build(
            new Dictionary<(uint, bool), HeldStock> { [(Potion, true)] = new("Potion", 100 + 99 * listings, 100) }, [books],
            Enumerable.Range(0, listings).Select(x => Listing((short)x, Potion, 99, 2_000)).ToArray(),
            [new(Potion, "Potion", true, 100, 2_000, BagValuationSource.HomeMarket, 5m)], [], (_, _) => 0m, Now));
        HeldPosition Books(ulong units) => new(Potion, "Potion", true, units, units, units * 1_000, Now);

        Assert.Equal(1_298_000UL, Money(1_000_000, Books(298), listings: 2).Worth);
        // It cost 99,000 and brings 188,100: the graph rises by the difference, before and after the gil is collected.
        Assert.Equal(1_298_000UL + 89_100, Money(1_000_000, Books(199), listings: 2).Worth);
        Assert.Equal(1_298_000UL + 89_100, Money(1_188_100, Books(199), listings: 1).Worth);
    }

    [Fact]
    public void WhatSellingBelowCostWouldBringLeavesTheRestOut()
    {
        var stock = StockOverview.Build(Held((Potion, 100), (Food, 100), (77, 10)),
            [new(Potion, "Potion", true, 100, 100, 350_000, Now), new(Food, "Food", true, 100, 100, 50_000, Now)],
            [Listing(0, Potion, 100, 2_000), Listing(1, Food, 100, 1_000), Listing(2, 77, 10, 5_000)],
            [], [], (_, _) => 0m, Now);

        // The potions cost 350,000 and bring 190,000. The food earns, and what 77 cost is unknown.
        Assert.Equal((190_000UL, 160_000UL), StockOverview.BelowCost(stock));
        Assert.Equal((0UL, 0UL), StockOverview.BelowCost([]));
        // Of ten units worth 8,000 only five were paid for, 5,000 in all: those bring 4,000.
        Assert.Equal((4_000UL, 1_000UL), StockOverview.BelowCost([new StockLine(1, "Dye", false, 10, 1, 0, 5_000, 5, 8_000, -1_000, null, false, 1m, null)]));
    }

    [Fact]
    public void OneDayCountsProfitLikeAnyLongerPeriod()
    {
        var books = new TradeLedger(null, TimeZoneInfo.Utc);
        books.RecordPurchase(Now, Potion, "Potion", true, 99, 99_000, "Leviathan");
        books.RecordSaleMessage(new(Now.AddHours(1), Potion, true, 99, 300_000, 1, "Potion"));
        books.RecordSaleMessage(new(Now.AddHours(2), Food, true, 10, 50_000, 1, "Food"));
        var today = books.Daily(Now.AddHours(3), 1).Single().Record!;
        Assert.Equal(201_000, today.Profit);
        Assert.Equal(books.Totals(Now.AddHours(3), 1).Profit, today.Profit);
        Assert.DoesNotContain("Profit", JsonSerializer.Serialize(today));
    }

    [Fact]
    public void CityFeesAreReadByNameAndNonsenseIsIgnored()
    {
        using var reply = JsonDocument.Parse("""
            {"Limsa Lominsa":5,"Gridania":5,"Ul'dah":5,"Ishgard":3,"Kugane":0,"Crystarium":0,"Old Sharlayan":"free","Tuliyollal":300}
            """);
        var rates = SellerCities.ParseRates(reply.RootElement);
        Assert.Equal(new Dictionary<uint, decimal> { [1] = 5, [2] = 5, [3] = 5, [4] = 3, [7] = 0, [10] = 0 }, rates);
        Assert.Empty(SellerCities.ParseRates(JsonDocument.Parse("[]").RootElement));
        Assert.Equal("Kugane", SellerCities.Name(7));
    }

    [Fact]
    public void ACheaperCityIsWorthNamingOnlyWhenARetainerPaysMore()
    {
        var rates = new Dictionary<uint, decimal> { [1] = 5, [4] = 3, [7] = 0, [10] = 0 };
        // Two retainers pay 5%, one already sells where nothing is charged.
        var advice = SellerCities.Advise([(1, 1, 20, 5m), (2, 1, 20, null), (3, 7, 20, 0m)], rates, weekRevenue: 9_666_667)!;
        Assert.Equal(["Kugane", "Crystarium"], advice.BestCities);
        Assert.Equal(2, advice.RetainersToMove);
        Assert.Equal(10m / 3m, advice.CurrentPercent, 6);
        // 10,000,000 gil of asking prices less a third of 10% left that revenue.
        Assert.InRange(advice.WeeklySaving, 333_330UL, 333_336UL);

        Assert.Null(SellerCities.Advise([(1, 7, 20, 0m)], rates, 9_000_000));
        Assert.Null(SellerCities.Advise([(1, 1, 20, 5m)], new Dictionary<uint, decimal>(), 9_000_000));
        Assert.Null(SellerCities.Advise([], rates, 9_000_000));
        // A city nobody has a rate for proves nothing either way.
        Assert.Null(SellerCities.Advise([(1, 99, 20, null)], rates, 9_000_000));
    }

    [Theory]
    [InlineData("25000", 25_000)]
    [InlineData("25,000", 25_000)]
    [InlineData("1.500.000", 1_500_000)]
    [InlineData("1 500 000", 1_500_000)]
    [InlineData(" 30k ", 30_000)]
    [InlineData("1.5m", 1_500_000)]
    [InlineData("1,5 M", 1_500_000)]
    [InlineData("0", 0)]
    public void AmountsAreReadTheWayPeopleTypeThem(string typed, long expected)
    {
        Assert.True(AmountText.TryRead(typed, out var amount));
        Assert.Equal(expected, amount);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("-5")]
    [InlineData("25,00")]
    [InlineData("1,500.000")]
    [InlineData("1,125m")]
    [InlineData("12 gil")]
    [InlineData("1.5")]
    [InlineData("k")]
    public void AnAmountThatCouldMeanTwoThingsIsRefused(string? typed) => Assert.False(AmountText.TryRead(typed, out _));

    private static Dictionary<(uint, bool), HeldStock> Held(params (uint Item, long Units)[] stock) =>
        stock.ToDictionary(x => (x.Item, true), x => new HeldStock(x.Item == Potion ? "Potion" : "Food", x.Units));

    private static PortfolioListingEstimate Listing(short slot, uint item, uint quantity, uint price) =>
        new(1, "Retainer", slot, item, item == Potion ? "Potion" : "Food", quantity, price + 500, price, true, 5m, true);

    private static TrackedListing Tracked(short slot, uint item, double hoursUp) => new()
    {
        Slot = slot, ItemId = item, IsHighQuality = true, Quantity = 99, UnitPrice = 2_000, FirstSeenAt = Now.AddHours(-hoursUp), AgeKnown = true,
    };
}
