using SmartUndercutBot.Simulation;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// The trading simulation decides nothing in the game, but settings are chosen by it, so
/// it has to keep honest books and must not know the future.
/// </summary>
public sealed class SimulationTests
{
    private static readonly LineSpec[] Traded = Lines.All.Where(x =>
        new[] { "Popcorn", "Strength", "Dexterity", "Mind", "Intelligence", "Potage", "Spectrum", "Command Materia", "Jet Black", "Eye Materia XII", "Guile Materia XI" }
            .Any(x.Name.Contains)).ToArray();

    private static Scenario Named(string key, double days) => Scenario.All.First(x => x.Key == key) with { Days = days };

    private static Trader Run(Scenario scenario, ulong seed = 1, Settings? settings = null, LineSpec[]? lines = null)
    {
        var trader = new Trader(scenario, new World(scenario, lines ?? Traded, seed), settings ?? new(), seed);
        trader.Run();
        return trader;
    }

    [Fact]
    public void TheSameSeedGivesTheSameFortnight()
    {
        var first = Run(Named("ordinary", 1)).Results.Figures;
        Assert.Equal(first, Run(Named("ordinary", 1)).Results.Figures);
        Assert.NotEqual(first, Run(Named("ordinary", 1), seed: 2).Results.Figures);
    }

    [Theory]
    [InlineData("ordinary")]
    [InlineData("crash")]
    [InlineData("failed-trips")]
    [InlineData("full-retainers")]
    public void EveryGilAndEveryUnitIsAccountedFor(string key)
    {
        var scenario = Named(key, 2);
        var trader = Run(scenario);
        var figures = trader.Results.Figures;
        var soldFor = trader.OwnSales.SelectMany(x => x).Sum(x => (long)x.Price * x.Units);
        Assert.Equal(soldFor, figures["Revenue"]);

        // The fee is rounded down on every sale.
        var received = trader.OwnSales.SelectMany(x => x).Sum(x => (long)x.Price * x.Units - (long)Math.Floor((long)x.Price * x.Units * 0.03m));
        Assert.Equal(scenario.Gil + received - (long)figures["Spent on stock"], trader.Gil);

        for (var line = 0; line < Traded.Length; line++)
        {
            var opening = scenario.Stock.Where(x => Traded[line].Name.Contains(x.Line, StringComparison.Ordinal) &&
                Array.FindIndex(Traded, y => y.Name.Contains(x.Line, StringComparison.Ordinal)) == line).Sum(x => x.Listings * x.UnitsEach + x.InBags);
            var bought = trader.World.AllOffers().Where(x => x.Line == line && !double.IsPositiveInfinity(x.Offer.BoughtAt)).Sum(x => x.Offer.Units);
            var sold = trader.OwnSales[line].Sum(x => x.Units);
            Assert.Equal(opening + bought - sold, trader.Positions[line].Units);
            Assert.Equal(trader.Positions[line].Units,
                trader.Positions[line].InBags + trader.Listings.Where(x => x.Line == line).Sum(x => x.Units));
        }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(40)]
    public void TheRetainersNeverHoldMoreThanTheyCan(int saleSlots)
    {
        var results = Run(Named("full-retainers", 2), settings: new() { SaleSlots = saleSlots }).Results;
        Assert.Equal(saleSlots, results.MostListings);
        Assert.InRange(results.MostOfOneItem, 1, new Settings().MostListingsPerItem);
    }

    [Fact]
    public void WhatHappensTomorrowChangesNothingToday()
    {
        // Prices halve and buyers vanish on day two: the first day must not show it.
        var calm = Named("ordinary", 2);
        var crash = calm with { Shocks = [new("", 1, 99, .5, .2)] };
        var dayOne = World.Start + 24 * 60;
        List<HomeSale>[] First(Trader trader) => trader.OwnSales.Select(x => x.Where(y => y.At < dayOne).ToList()).ToArray();
        IEnumerable<(long, double)> Bought(Trader trader) => trader.World.AllOffers().Where(x => x.Offer.BoughtAt < dayOne).Select(x => (x.Offer.Id, x.Offer.BoughtAt));

        var (a, b) = (Run(calm), Run(crash));
        Assert.Equal(First(a), First(b));
        Assert.Equal(Bought(a), Bought(b));
        Assert.True(b.Results.Figures["Realized profit"] < a.Results.Figures["Realized profit"]);
    }

    [Fact]
    public void BothSidesOfAComparisonMeetTheSameMarkets()
    {
        var scenario = Named("ordinary", 1);
        IEnumerable<(int, int, long, uint, uint, double, double)> Lots(Settings settings) => Run(scenario, settings: settings).World.AllOffers()
            .Select(x => (x.Line, x.World, x.Offer.Id, x.Offer.Price, x.Offer.Units, x.Offer.Appears, x.Offer.Vanishes));
        Assert.Equal(Lots(new()), Lots(new() { FoodRoiPercent = 60, RoiPercent = 60 }));
    }

    [Fact]
    public void AnOlderListingAtTheSamePriceStaysInFrontOfOurs()
    {
        var scenario = Named("ordinary", 1);
        var world = new World(scenario, Traded, 1);
        var price = world.Board(0)[0].Price;
        var ours = new OwnListing(0, price, 99, 0);
        world.Put(ours);
        Assert.Null(world.Board(0)[0].Own);
        Assert.Same(ours, world.Board(0)[1].Own);
        world.Reprice(ours, price - 1);
        Assert.Same(ours, world.Board(0)[0].Own);
    }

    [Fact]
    public void SlowGoodsStayWithinTheirPartAndLeaveTheOtherMarketsAlone()
    {
        var scenario = Named("ordinary", 4);
        var slow = SlowLines.All.Take(45).ToArray();
        var world = new World(scenario, [.. Traded, .. slow], 1);
        var trader = new Trader(scenario, world, new(), 1);
        trader.Run();

        var figures = trader.Results.Figures;
        Assert.True(figures["Profit a day from slow goods"] > 0);
        Assert.InRange(figures["Listings of slow goods"], 0.5, 15);
        Assert.InRange(figures["Most listings of slow goods"], 1, 15);
        // One listing of each, and what they hold is a quarter of everything in the trade.
        Assert.All(trader.Listings.Where(x => world.Lines[x.Line].Slow).GroupBy(x => x.Line), x => Assert.Single(x));
        var held = trader.Positions.Where((_, i) => world.Lines[i].Slow).Sum(x => x.Cost);
        Assert.InRange(held, 0, (trader.Gil + trader.Positions.Sum(x => x.Cost)) * 0.3);

        // The other markets see the same buyers, competitors and cheap lots as without them.
        IEnumerable<(int, int, uint, uint, double)> Lots(World of) => of.AllOffers().Where(x => x.Line < Traded.Length)
            .Select(x => (x.Line, x.World, x.Offer.Price, x.Offer.Units, x.Offer.Appears));
        Assert.Equal(Lots(Run(scenario, settings: new() { SteadyPercent = 0 }).World), Lots(world));
    }

    [Fact]
    public void ASteadyMarketEarnsMoney()
    {
        var results = Run(Named("stable-high-volume", 3)).Results.Figures;
        Assert.True(results["Realized profit"] > 0);
        Assert.InRange(results["Share of sales while listed"], 0.01, 0.95);
    }
}
