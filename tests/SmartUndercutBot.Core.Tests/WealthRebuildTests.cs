using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class WealthRebuildTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = Start.AddHours(10);

    private static WealthSample Point(double hours, ulong gil, ulong? cost = null) => new(Start.AddHours(hours), gil, 0, gil, 0, cost);

    private static LedgerSale Sale(double hours, ulong gil, ulong cost, uint units = 99, uint costed = 99) =>
        new(Start.AddHours(hours), 1, "Potion", true, units, gil, SaleEvidence.Message, costed, cost);

    private static TripRecord Trip(double from, double? to, ulong spent) =>
        new() { StartedAt = Start.AddHours(from), EndedAt = to is { } end ? Start.AddHours(end) : null, Spent = spent };

    private static TradeLedgerData Books(LedgerSale[]? sales = null, TripRecord[]? trips = null) => new()
    {
        StartedAt = Start.AddHours(-1), Opened = true, Sales = [.. sales ?? []], Trips = [.. trips ?? []],
    };

    private static ulong?[] Fill(TradeLedgerData books, params WealthSample[] points) =>
        WealthRebuild.FillStockCost(points, books, Now, TimeZoneInfo.Utc)?.Select(x => x.Worth).ToArray() ?? [];

    [Fact]
    public void NetWorthIsFollowedBackThroughSalesAndTrips()
    {
        // 5 million in gil and 10 in stock. A trip turns 3 of it into stock, then a million's worth sells for 1.4.
        var worth = Fill(Books([Sale(4, 1_400_000, 1_000_000)], [Trip(1, 2, 3_000_000)]),
            Point(0, 5_000_000), Point(3, 2_000_000), Point(5, 3_400_000), Point(6, 3_400_000, 12_000_000));
        Assert.Equal([15_000_000ul, 15_000_000, 15_400_000, 15_400_000], worth);
    }

    [Fact]
    public void ASaleThatWaitsForItsRetainerIsNotCountedTwice()
    {
        // Two listings of twelve cost 360,000. One sells after its retainer was looked at, so the
        // newest point still holds it, at the 243,468 it will bring, beside the 180,000 of the other.
        var books = Books([Sale(8, 243_468, 180_000, units: 12, costed: 12)]);
        books.Retainers[1] = new() { At = Start.AddHours(7.9) };
        books.OpenMessages.Add(new(Start.AddHours(8), 1, true, 12, 243_468, 1, 1));
        Assert.Equal([3_360_000ul, 3_423_468], Fill(books, Point(0, 3_000_000), Point(8.1, 3_000_000, 423_468)));
    }

    [Fact]
    public void StockOfUnknownCostCountsAtWhatItBrought() =>
        Assert.Equal([1_400_000ul, 1_400_000], Fill(Books([Sale(1, 400_000, 0, costed: 0)]), Point(0, 0), Point(2, 400_000, 1_000_000)));

    [Fact]
    public void APointBetweenASaleAndItsGilIsLeftOut()
    {
        // Sold ten minutes before the point, collected after it.
        var worth = Fill(Books([Sale(1, 250_000, 200_000)]), Point(0, 1_000_000), Point(1.15, 1_000_000), Point(2, 1_250_000, 800_000));
        Assert.Equal([2_000_000ul, null, 2_050_000], worth);
    }

    [Fact]
    public void APointInTheMiddleOfATripIsLeftOut() =>
        Assert.Equal([2_000_000ul, null, 2_000_000],
            Fill(Books(trips: [Trip(1, 3, 500_000)]), Point(0, 1_000_000), Point(2, 700_000), Point(4, 500_000, 1_500_000)));

    [Fact]
    public void StockThatSoldUnseenCountsUntilItsGilCameIn()
    {
        // As on 24 December: the plugin was off for some hours, stock sold, and the player took the gil out.
        // The books wrote 848,384 of cost off that day. The gil came in between the second and the third point.
        var books = Books([Sale(1, 100_000, 80_000)]);
        ulong?[] After(ulong gone) => [571_578ul + 14_000_000 + gone + 80_000, 671_578ul + 14_000_000 + gone, 16_387_944, 16_387_944];
        WealthSample[] points = [Point(0, 571_578), Point(2, 671_578), Point(6, 2_387_944), Point(7, 2_387_944, 14_000_000)];
        DayRecord Day(ulong unitsGone, ulong costGone, ulong costedRevenue) => new()
        {
            UnitsGone = unitsGone, CostGone = costGone, UnitsSold = 2_000, Revenue = 7_000_000, CostedRevenue = costedRevenue, CostOfSales = 4_000_000,
        };
        // At the margin of that day's sales the 848,384 brought all of the 1,716,366.
        books.Days["2026-12-23"] = Day(773, 848_384, 8_400_000);
        Assert.Equal(After(848_384), Fill(books, points));
        // At half that margin they brought 1,272,576. The rest was paid for stock nobody knows the cost of.
        books.Days["2026-12-23"] = Day(773, 848_384, 6_000_000);
        Assert.Equal(After(848_384 + 443_790), Fill(books, points));
        // One potion was drunk, and the gil came from somewhere else: a unit brought 3,500 that day, not a million.
        books.Days["2026-12-23"] = Day(1, 1_000, 6_000_000);
        Assert.Equal(After(1_000 + 2_000), Fill(books, points));
        // With no sales to go by, nothing is made up.
        books.Days["2026-12-23"] = new() { UnitsGone = 773, CostGone = 848_384 };
        Assert.Equal(After(848_384), Fill(books, points));
    }

    [Fact]
    public void NothingIsMadeUpFromBeforeTheBooks()
    {
        Assert.Equal([null, 1_500_000ul, 1_500_000], Fill(Books(), Point(-5, 900_000), Point(0, 500_000), Point(2, 500_000, 1_000_000)));
        // Sales this old have left the books.
        var old = Books();
        old.StartedAt = Now.AddDays(-90);
        Assert.Equal([null, 1_500_000ul, 1_500_000],
            Fill(old, Point(-24 * 60, 900_000), Point(0, 500_000), Point(2, 500_000, 1_000_000)));
        // So have trips, once there were very many. What the missing ones had cost nobody can tell.
        var busy = Books(trips: [Trip(0.5, 0.7, 400_000)]);
        WealthSample[] points = [Point(0, 900_000), Point(1, 500_000), Point(2, 500_000, 1_000_000)];
        Assert.Equal([1_500_000ul, 1_500_000, 1_500_000], Fill(busy, points));
        busy.Trips[0].Id = 41;
        Assert.Equal([null, 1_500_000ul, 1_500_000], Fill(busy, points));
        // Books that do not fit the points say nothing.
        Assert.Empty(Fill(Books(trips: [Trip(0.5, 1, 9_000_000)]), Point(0, 500_000), Point(2, 500_000, 1_000_000)));
    }

    [Fact]
    public void WhatIsKnownStaysAndThereMayBeNothingToDo()
    {
        Assert.Empty(Fill(Books(), Point(0, 1, 5), Point(2, 1, 7)));
        Assert.Empty(Fill(Books(), Point(0, 1), Point(2, 1)));
        Assert.Empty(Fill(new(), Point(0, 1), Point(2, 1, 7)));
        // A known point in between is where the reckoning starts again.
        Assert.Equal([9ul, 9, 8], Fill(Books(), Point(0, 1), Point(1, 1, 8), Point(2, 1, 7)));
    }
}
