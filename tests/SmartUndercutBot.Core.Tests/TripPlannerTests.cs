using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// A trip is chosen by putting the remembered prices through the planner that later
/// decides the purchases, so it never leaves for stock the buying rules would refuse.
/// </summary>
public sealed class TripPlannerTests
{
    private const uint Potion = 1;
    private const uint Dye = 2;
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 18, 0, 0, TimeSpan.Zero);
    private static readonly TripLimits Trip = new(MaximumWorlds: 6, MinimumWorldProfit: 25_000, MinimumTripProfit: 75_000);

    // Four data centers of the home region and two of the other one.
    private static readonly WorldDirectory Worlds = new(Enumerable.Range(0, 6)
        .Select(dc => new ShoppingDataCenter($"{(char)('A' + dc)}", dc < 4 ? WorldDirectory.NorthAmerica : WorldDirectory.Europe,
            Enumerable.Range(1, 8).Select(i => $"{(char)('A' + dc)}{i}").ToArray())));

    [Fact]
    public void EveryWorldThatWouldReallySellUsSomethingIsAStopBestFirst()
    {
        var forecast = Forecast(offers: [Seen("A2", 1_100), Seen("B1", 1_000), Seen("C1", 1_900)]);

        // C1 is above the most the margin rule allows.
        Assert.Equal(new[] { "B1", "A2" }, forecast.Stops.Select(x => x.World).ToArray());
        Assert.Equal(99u * (1_900 - 1_050), forecast.Stops[0].ExpectedProfit, 0);
        Assert.Equal(1_050u * 99, forecast.Stops[0].Cost);
        Assert.Equal([Potion], forecast.Stops[0].Items);
        Assert.True(forecast.IsWorthwhile);
    }

    [Fact]
    public void DepthTheTripCannotUseAddsNothing()
    {
        // Demand supports two lots. Twenty more of them do not make the world richer.
        var few = Forecast([Seen("B1", Now, [.. Enumerable.Repeat(1_000u, 2)])], unitsPerDay: 25m);
        var many = Forecast([Seen("B1", Now, [.. Enumerable.Repeat(1_000u, 20)])], unitsPerDay: 25m);
        Assert.Equal(2, Assert.Single(few.Stops).Lots);
        Assert.Equal(few.ExpectedProfit, many.ExpectedProfit);
    }

    [Fact]
    public void TheGilAndTheOpenSlotsAreSharedByTheWholeTrip()
    {
        // Each world alone would pay for a visit; there is only gil for one lot.
        var forecast = Forecast([Seen("B1", 1_000), Seen("B2", 1_010), Seen("B3", 1_020)], gil: 110_000);
        Assert.Equal("B1", Assert.Single(forecast.Stops).World);
        Assert.True(forecast.IsFull);
        Assert.False(Forecast([Seen("B1", 1_000)], gil: 5_000_000).IsFull);
        Assert.True(Forecast([Seen("B1", 1_000)], gil: 5_000_000, slots: 1).IsFull);
    }

    [Fact]
    public void ATripShorterThanWantedTakesASpareThatIsNotCountedAsProfit()
    {
        var offers = new[] { Seen("B1", 1_000), Seen("B2", 1_010), Seen("B3", 1_020) };
        var forecast = Forecast(offers, gil: 110_000, trip: Trip with { WorldsWithSpares = 2 });
        Assert.Equal("B1", Assert.Single(forecast.Stops).World);
        Assert.Equal("B2", Assert.Single(forecast.Spares).World);
        Assert.Equal(forecast.Stops[0].ExpectedProfit, forecast.ExpectedProfit);

        // Enough real stops: no spare is needed.
        Assert.Empty(Forecast(offers, trip: Trip with { WorldsWithSpares = 2 }).Spares);
        // Nothing to go for: no spare either.
        Assert.Empty(Forecast([Seen("B1", 1_900)], trip: Trip with { WorldsWithSpares = 2 }).Worlds);
    }

    [Fact]
    public void AWorldThatEarnsLessThanTheStopIsLeftOutAndItsGilGoesToTheOthers()
    {
        // The small lot has the better margin, so it is planned first and takes gil a
        // whole lot elsewhere then lacks. It is not worth a stop of its own.
        var small = Seen("C1", Now, [new RememberedListing(0, 0, 900, 20)]);
        var forecast = Forecast([small, Seen("B1", 1_000), Seen("B2", 1_000)], gil: 215_000);
        Assert.Equal(new[] { "B1", "B2" }, forecast.Stops.Select(x => x.World).Order().ToArray());
    }

    [Fact]
    public void ATripIsHeldToAMostWorldsAndALeastProfit()
    {
        var offers = Enumerable.Range(1, 5).Select(i => Seen($"B{i}", (uint)(1_000 + i))).ToArray();
        var forecast = Forecast(offers, trip: Trip with { MaximumWorlds = 3 });
        Assert.Equal(new[] { "B1", "B2", "B3" }, forecast.Stops.Select(x => x.World).ToArray());
        // The rest was known, and says what a longer trip would have been worth.
        Assert.True(forecast.BestKnownProfit > forecast.ExpectedProfit);

        Assert.False(Forecast([Seen("B1", 1_000)], trip: Trip with { MinimumTripProfit = 100_000 }).IsWorthwhile);
        Assert.True(Forecast([Seen("B1", 1_000)], trip: Trip with { MinimumTripProfit = 80_000 }).IsWorthwhile);
    }

    [Fact]
    public void OldReadingsCountForLess()
    {
        var fresh = Forecast([Seen("B1", 1_000)]).ExpectedProfit;
        var old = Forecast([Seen("B1", 1_000, Now - TripPlanner.BargainHalfLife)]).ExpectedProfit;
        Assert.Equal(fresh / 2, old, 0);
        Assert.Equal(1m, TripPlanner.StillThere(TimeSpan.FromMinutes(-5)));
        Assert.True(TripPlanner.StillThere(TimeSpan.FromHours(1)) > TripPlanner.StillThere(TimeSpan.FromHours(2)));
    }

    [Fact]
    public void TwoLinesOnOneWorldAreOneStopNamedByWhatEarnsMost()
    {
        var forecast = Forecast([Seen("B1", 1_000), Seen("B1", 500, item: Dye)]);
        var stop = Assert.Single(forecast.Stops);
        Assert.Equal(2, stop.Lots);
        Assert.Equal([Dye, Potion], stop.Items);
    }

    [Fact]
    public void NothingRememberedIsNoTrip()
    {
        var forecast = Forecast([]);
        Assert.Empty(forecast.Stops);
        Assert.False(forecast.IsWorthwhile);
        Assert.Equal(0m, forecast.BestKnownProfit);
    }

    [Fact]
    public void BuyingFinishesTheDataCenterItStandsInAndEndsNearHome()
    {
        var profits = new Dictionary<string, decimal>
        {
            ["A3"] = 900_000, // home data center: on the way back whatever it is worth
            ["B2"] = 100_000, ["B5"] = 150_000,
            ["C1"] = 300_000, ["C2"] = 50_000,
            ["D4"] = 60_000, ["D5"] = 40_000,
        };
        Assert.Equal(new[] { "D5", "D4", "C1", "C2", "B5", "B2", "A3" },
            TripPlanner.BuyingOrder(profits, current: "D5", home: "A1", Worlds));
        // Standing at home, its own data center costs no transfer and goes first.
        Assert.Equal(new[] { "A3", "C1", "C2", "B5", "B2", "D4", "D5" },
            TripPlanner.BuyingOrder(profits, current: "A1", home: "A1", Worlds));
    }

    [Fact]
    public void BuyingFinishesARegionBeforeItCrossesToTheOther()
    {
        var profits = new Dictionary<string, decimal>
        {
            ["A3"] = 900_000, ["B2"] = 100_000, ["D4"] = 60_000, ["E1"] = 50_000, ["F7"] = 800_000,
        };
        // The scouting ended in the other region: everything there, then home by way of the rest.
        Assert.Equal(new[] { "E1", "F7", "B2", "D4", "A3" }, TripPlanner.BuyingOrder(profits, current: "E5", home: "A1", Worlds));
        Assert.Equal(new[] { "D4", "B2", "F7", "E1", "A3" }, TripPlanner.BuyingOrder(profits, current: "D1", home: "A1", Worlds));
    }

    [Fact]
    public void ATripIsTimedByItsHopsAndReads()
    {
        // Out inside the data center, back again: two 45-second hops and three reads.
        Assert.Equal(TimeSpan.FromSeconds(2 * 45 + 3 * 6),
            TripPlanner.EstimateDuration(["A2"], "A1", Worlds, homeReads: 1, readsPerWorld: 2, buyStops: 0));
        // Crossing takes three times as long, there and back.
        Assert.Equal(TimeSpan.FromSeconds(2 * 136 + 45),
            TripPlanner.EstimateDuration(["B1", "B2"], "A1", Worlds, homeReads: 0, readsPerWorld: 0, buyStops: 0));
    }

    private static TripForecast Forecast(IReadOnlyList<RememberedOffers> offers, decimal unitsPerDay = 1_000m,
        uint gil = 5_000_000, int slots = 20, TripLimits? trip = null)
    {
        var limits = new ProcurementPlanRequest([],
            [
                new() { ItemId = Potion, ItemName = "Potion", RequireHighQuality = true, PreferredStock = true, MaximumSaleSlots = 60 },
                new() { ItemId = Dye, ItemName = "Dye", RequireHighQuality = true, PreferredStock = true, MaximumSaleSlots = 60 },
            ],
            gil, slots, 100, MinimumRoiPercent: 20m, MinimumProfitPerUnit: 0, HomeWorld: "A1",
            Economics: new ProcurementEconomicPolicy(PreferredCoverageDays: 7m, CoverageOvershootDays: 1m));
        return TripPlanner.Forecast(new ProcurementPlannerService(), limits,
            [
                new(Potion, "Potion", true, 2_000, unitsPerDay, true, []),
                new(Dye, "Dye", true, 2_000, unitsPerDay, true, []),
            ],
            offers, trip ?? Trip, Now);
    }

    private static RememberedOffers Seen(string world, uint price, DateTimeOffset? at = null, uint item = Potion) =>
        new(item, true, world, at ?? Now, [new(0, 0, price, 99)]);

    private static RememberedOffers Seen(string world, DateTimeOffset at, params uint[] prices) =>
        new(Potion, true, world, at, prices.Select(x => new RememberedListing(0, 0, x, 99)).ToArray());

    private static RememberedOffers Seen(string world, DateTimeOffset at, RememberedListing[] rows) =>
        new(Potion, true, world, at, rows);
}
