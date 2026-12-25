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

    /// <summary>Food, potions and what else the player held on 24 December, a few slow goods among it.</summary>
    private static readonly LineSpec[] TradedInDecember =
        [.. December.Lines, .. December.Slow.Where(x => Scenario.WithEurope[0].Stock.Any(y => x.Name.Contains(y.Line, StringComparison.Ordinal))).Take(20)];

    private static Scenario Named(string key, double days) => Scenario.All.First(x => x.Key == key) with { Days = days };

    private static LineSpec[] LinesOf(Scenario scenario) => scenario.Europe > 0 ? TradedInDecember : Traded;

    private static Trader Run(Scenario scenario, ulong seed = 1, Settings? settings = null, LineSpec[]? lines = null)
    {
        var trader = new Trader(scenario, new World(scenario, lines ?? LinesOf(scenario), seed), settings ?? scenario.Settings, seed);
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
    [InlineData("ordinary", 2)]
    [InlineData("crash", 2)]
    [InlineData("failed-trips", 2)]
    [InlineData("full-retainers", 2)]
    [InlineData("books", 1)]
    public void EveryGilAndEveryUnitIsAccountedFor(string key, int days)
    {
        var scenario = Named(key, days);
        var trader = Run(scenario);
        var lines = LinesOf(scenario);
        var figures = trader.Results.Figures;
        var soldFor = trader.OwnSales.SelectMany(x => x).Sum(x => (long)x.Price * x.Units);
        Assert.Equal(soldFor, figures["Revenue"]);

        // The fee is rounded down on every sale.
        var received = trader.OwnSales.SelectMany(x => x).Sum(x => (long)x.Price * x.Units - (long)Math.Floor((long)x.Price * x.Units * scenario.SellerFeePercent / 100));
        Assert.Equal(scenario.Gil + received - (long)figures["Spent on stock"], trader.Gil);

        for (var line = 0; line < lines.Length; line++)
        {
            var opening = scenario.Stock.Where(x => lines[line].Name.Contains(x.Line, StringComparison.Ordinal) &&
                Array.FindIndex(lines, y => y.Name.Contains(x.Line, StringComparison.Ordinal)) == line).Sum(x => x.Listings * x.UnitsEach + x.InBags);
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
    public void EuropesCheapStockStandsManyLotsDeepOnAFewWorlds()
    {
        var popcorn = December.Lines.Where(x => x.Name.Contains("Popcorn", StringComparison.Ordinal)).ToArray();
        var boards = Enumerable.Range(1, 20).Select(seed =>
        {
            var world = new World(Named("snapshot", 1), popcorn, (ulong)seed);
            return Enumerable.Range(0, world.Names.Length).Where(World.IsEuropean)
                .Select(x => world.OffersAt(0, x, World.Start).Count(y => y.Price < popcorn[0].Price * .79)).Where(x => x > 0).ToArray();
        }).ToArray();
        Assert.InRange(boards.Average(x => x.Length), 2, 8);
        Assert.InRange(boards.Average(x => x.DefaultIfEmpty().Max()), 8, 40);

        // One seller's lots come up together, and nearly all of them are of one size.
        var piles = new World(Named("snapshot", 1), popcorn, 1).AllOffers().GroupBy(x => (x.World, x.Offer.Appears)).Where(x => x.Count() >= 5).ToArray();
        Assert.True(piles.Length > 20);
        Assert.InRange(piles.Average(x => x.GroupBy(y => y.Offer.Units).Max(y => y.Count()) / (double)x.Count()), .85, .99);
    }

    [Fact]
    public void AVeryCheapLotIsGoneSoonerThanAnOrdinaryOne()
    {
        // On the real boards stood a fifth as many of the cheapest lots as if every lot stayed alike.
        var popcorn = December.Lines.Where(x => x.Name.Contains("Popcorn", StringComparison.Ordinal)).ToArray();
        var lots = Enumerable.Range(1, 20).Select(seed => new World(Named("snapshot", 1), popcorn, (ulong)seed))
            .SelectMany(world => world.AllOffers().Where(x => World.IsEuropean(x.World)).Select(x => x.Offer)).OrderBy(x => x.Price).ToArray();
        double Stay(IEnumerable<Offer> some) => some.Average(x => x.Vanishes - x.Appears);
        Assert.InRange(Stay(lots.Take(lots.Length / 50)) / Stay(lots.Skip(lots.Length / 4).Take(lots.Length / 4)), .1, .5);
    }

    [Fact]
    public void TheMarketsOfDecemberOpenAtThePricesThePlayerSaw()
    {
        // The home price is not left to chance until the trader starts: popcorn as it was, Mind a sixth under its price of the days before.
        LineSpec[] seen = [.. December.Lines.Where(x => x.Before is not null)];
        Assert.Equal(7, seen.Length);
        for (var seed = 1ul; seed <= 5; seed++)
        {
            var world = new World(Named("snapshot", 1), seen, seed);
            while (world.Now < World.Start)
                world.Step();
            double Front(string line) => world.Board(Array.FindIndex(seen, x => x.Name.Contains(line, StringComparison.Ordinal)))[0].Price /
                seen.First(x => x.Name.Contains(line, StringComparison.Ordinal)).Price;
            Assert.InRange(Front("Popcorn"), .92, 1.08);
            Assert.InRange(Front("Mind"), .74, .94);
        }
    }

    [Fact]
    public void HowMuchEuropeOffersChangesNothingInNorthAmerica()
    {
        IEnumerable<(int, int, long, uint, uint, double, double)> Lots(string key, bool europe) => new World(Named(key, 2), [.. December.Lines.Take(12)], 1).AllOffers()
            .Where(x => World.IsEuropean(x.World) == europe)
            .Select(x => (x.Line, x.World, x.Offer.Id, x.Offer.Price, x.Offer.Units, x.Offer.Appears, x.Offer.Vanishes));
        Assert.Equal(Lots("snapshot", europe: false), Lots("lean-europe", europe: false));
        Assert.True(Lots("snapshot", europe: true).Count() > 3 * Lots("lean-europe", europe: true).Count());
        Assert.Equal(32, new World(Named("ordinary", 1), Traded, 1).Names.Length);
    }

    [Fact]
    public void ThePlayersStateOfChristmasEveIsWhereItStarts()
    {
        var trader = Run(Named("snapshot", 0));
        Assert.Equal(290_607, trader.Gil);
        Assert.Equal((60, 1), (trader.SaleSlots, trader.FreeSaleSlots));
        Assert.Equal((9, 4_359u), (trader.Listings.Count(x => x.Line == 0), trader.Positions[0].InBags));
        // What was sold before the start is known to it, and part of no result.
        Assert.Equal(26, trader.SoldBefore[0]!.Sales);
        Assert.Equal(0, trader.Results.Figures["Revenue"]);
    }

    [Fact]
    public void OneOpenSlotSendsItShoppingOnlyUnderTheOldRules()
    {
        // The one open slot takes a listing out of the bags, so there is enough stock. The old
        // rule looked at the slot alone, and thousands of popcorn were bought on top of the rest.
        var scenario = Named("snapshot", 0);
        Assert.False(Run(scenario).HasAmpleStock);
        Assert.True(Run(scenario, settings: scenario.Settings.With("EnoughFillsOpenSlots=true")).HasAmpleStock);
    }

    [Fact]
    public void GilIsNotSavedUpWithAnEmptyShop()
    {
        // The player asks for ten million before a trip, and starts with little gil and nothing to sell.
        var scenario = Named("little-gil-europe", 0.5);
        var asked = scenario.Settings.With("Rules=new").With("TripMinimumGil=10000000");
        Assert.NotEmpty(Run(scenario, settings: asked).Results.Trips);
        Assert.Empty(Run(scenario, settings: asked.With("GilToFillShelves=0")).Results.Trips);
    }

    [Fact]
    public void MoreOfOneItemThanUsualOnlyGoesWhereASlotWouldStayEmpty()
    {
        var scenario = Named("concentrated", 1);
        var usual = Run(scenario).Results;
        var filled = Run(scenario, settings: scenario.Settings.With("MostListingsToFillSlots=20").With("SlotsKeptForWholeListings=0")).Results;
        Assert.Equal(9, usual.MostOfOneItem);
        Assert.InRange(filled.MostOfOneItem, 10, 20);
        Assert.True(filled.Figures["Open slot hours a day"] < usual.Figures["Open slot hours a day"]);
    }

    [Fact]
    public void OldAndNewRulesMeetTheSameMarkets()
    {
        // The settings this version ships with are the old rules, under their one name.
        Assert.Equal(new Settings(), new Settings().With("Rules=old"));
        var scenario = Named("rich", 0.5);
        var changed = scenario.Settings.With("EnoughFillsOpenSlots=true").With("StockedTripProfit=100000").With("CoverageDays=1.5").With("PinnedStockFillsSlots=true");
        IEnumerable<(int, int, long, uint, uint, double)> Lots(Trader trader) => trader.World.AllOffers()
            .Select(x => (x.Line, x.World, x.Offer.Id, x.Offer.Price, x.Offer.Units, x.Offer.Appears));
        var (before, after) = (Run(scenario), Run(scenario, settings: changed));
        Assert.Equal(Lots(before), Lots(after));
        Assert.NotEqual(before.Results.Figures["Spent on stock"], after.Results.Figures["Spent on stock"]);
    }

    [Fact]
    public void TheFiguresOfTheTradingAddUp()
    {
        var trader = Run(Named("books", 1));
        var (figures, trips) = (trader.Results.Figures, trader.Results.Trips);
        Assert.Equal(figures["Spent on stock"], trips.Sum(x => x.Bought.Sum(y => (double)y.Gil)));
        Assert.NotEmpty(trips);
        Assert.Equal(figures["Spent a day"], figures["Spent on stock"], 3);
        Assert.Equal(figures["Lots a trip"] * trips.Count, figures["Lots bought"], 3);
        Assert.Equal(figures["Popcorn: units sold a day"], trader.OwnSales[0].Sum(x => (double)x.Units), 3);
        Assert.InRange(figures["Lowest gil"], 0, figures["Average gil"]);
        Assert.InRange(figures["Units in the bags that may not be listed"], 0, figures["Units in the bags"]);
        Assert.InRange(figures["Share of time at home with every slot in use"], 0, 1);
        Assert.All(trips, x => Assert.InRange(x.OpenSlots, 0, trader.SaleSlots));
    }

    [Fact]
    public void ASteadyMarketEarnsMoney()
    {
        var results = Run(Named("stable-high-volume", 3)).Results.Figures;
        Assert.True(results["Realized profit"] > 0);
        Assert.InRange(results["Share of sales while listed"], 0.01, 0.95);
    }
}
