using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// A trip is only worth making for stock that would then be bought, and it should cost
/// as little time as it can. Each case here is a way trips used to leave for nothing,
/// or to stand still while the retainers went unattended.
/// </summary>
public sealed class TripEconomicsTests
{
    private const uint Popcorn = 1;

    [Fact]
    public void AWorldWithStockTheRulesAllowIsATarget()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99));
        Assert.Equal("Gilgamesh", Assert.Single(run.Controller.TripTargets()).World);
    }

    [Fact]
    public void StockAboveTheRulesOwnPriceLimitSendsNoTrip()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99));
        run.Config.Current.ProcurementRules.Single(x => x.ItemId == Popcorn).MaximumUnitPrice = 900;
        Assert.Empty(run.Controller.TripTargets());
    }

    [Fact]
    public void LotsTooLargeToBuySendNoTrip()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 500));
        Assert.Empty(run.Controller.TripTargets());
    }

    [Fact]
    public void CrumbsThatNeverPassTheLotFloorSendNoTrip()
    {
        // Twenty lots of five units look like 90,000 gil of profit together, but each
        // one alone earns 4,000 and the buying rules refuse every single one.
        using var run = Remembering([.. Enumerable.Repeat(("Gilgamesh", 1_000u, 5u), 20)]);
        run.Config.Current.ProcurementMinimumProfitPerSaleSlot = 25_000;
        Assert.Empty(run.Controller.TripTargets());
    }

    [Fact]
    public void StockThatDemandAlreadyCoversSendsNoTrip()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99));
        // Nine days of the whole market's sales are already on the retainers.
        run.Repricing.ListedStock = [new(Popcorn, true, 900, 9)];
        Assert.Empty(run.Controller.TripTargets());
    }

    [Fact]
    public void AMarketBoughtOutOnTheLastTripIsNotVisitedAgain()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        var board = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => run.Game.Bought.Any(x => x.World == world && x.Item == item) ? [] : board(world, item);
        Complete(run);
        Assert.Equal(3, run.Game.Bought.Count);

        // The stock has sold, so there is room for more. There is simply nothing left out there.
        run.Game.Inventory = 0;
        Assert.Empty(run.Controller.TripTargets());
    }

    [Fact]
    public void TheHomeLegReadsOnlyWhatTheTripIsFor()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        AddOtherLines(run, 12);
        Complete(run);

        Assert.Equal(3, run.Game.Bought.Count);
        // The other twelve lines are never bought on this trip, so pricing them at home
        // only kept the character away from the retainers for longer.
        var home = run.Game.Searches.Where(x => x.World == "Siren").Select(x => x.Item).ToArray();
        Assert.Contains(Popcorn, home);
        Assert.True(home.Length <= 3, $"{home.Length} home searches: {string.Join(", ", home)}");
    }

    [Fact]
    public void AWorldThatRefusesTheVisitWhileBuyingIsSkippedWithinTwoMinutes()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        run.Controller.RunNow();
        for (var i = 0; i < 2000 && run.Controller.State != ProcurementState.Completed; i++)
        {
            // Every board has been read; now one of the worlds fills up.
            if (run.Log.Messages.Any(x => x.Contains("SCOUT COMPARISON"))) run.Game.CongestedWorlds.Add("Gilgamesh");
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(new[] { "Behemoth", "Faerie" }, run.Game.Bought.Select(x => x.World).Order().ToArray());
        var trip = Assert.Single(run.Log.Messages, x => x.Contains("SKIPPED WORLD Gilgamesh"));
        Assert.DoesNotContain("Timed out", trip);
    }

    [Fact]
    public void ABoardThatClosesWhileBuyingCostsOnlyThatWorld()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        run.Controller.RunNow();
        for (var i = 0; i < 2000 && run.Controller.State != ProcurementState.Completed; i++)
        {
            if (run.Log.Messages.Any(x => x.Contains("SCOUT COMPARISON"))) run.Game.BrokenBoardWorlds.Add("Gilgamesh");
            if (run.Game.BrokenBoardWorlds.Contains(run.Game.World)) run.Game.BoardOpen = false;
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(new[] { "Behemoth", "Faerie" }, run.Game.Bought.Select(x => x.World).Order().ToArray());
    }

    [Fact]
    public void AStopAwayFromHomeStartsTheWayBackWithinTwoMinutes()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        run.Config.Current.EnableStockAutomation();
        run.Controller.RunNow();
        for (var i = 0; i < 500 && run.Game.World == "Siren"; i++) run.Tick(2);
        Assert.NotEqual("Siren", run.Game.World);

        // The way home is refused once; the character must not stand there for ten minutes.
        run.Config.Current.AllowAutomaticPurchases = true;
        run.Game.ThrowOnCurrentWorld = true;
        run.Tick(2);
        run.Game.ThrowOnCurrentWorld = false;
        Assert.Equal(ProcurementState.Faulted, run.Controller.State);
        var stopped = run.Now;
        for (var i = 0; i < 1000 && run.Game.World != "Siren"; i++) run.Tick(2);
        Assert.Equal("Siren", run.Game.World);
        Assert.True(run.Now - stopped < TimeSpan.FromMinutes(2.5), $"took {run.Now - stopped}");
    }

    [Fact]
    public void ABoardThatAnswersNothingIsLeftAfterTwoItems()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        AddOtherLines(run, 8);
        foreach (var rule in run.Config.Current.ProcurementRules) rule.PreferredStock = true;
        run.Controller.RunNow();
        for (var i = 0; i < 4000 && run.Controller.State != ProcurementState.Completed; i++)
        {
            run.Game.ListingsReady = run.Game.World != "Gilgamesh";
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(new[] { "Behemoth", "Faerie" }, run.Game.Bought.Select(x => x.World).Distinct().Order().ToArray());
        Assert.True(run.Game.Searches.Where(x => x.World == "Gilgamesh").Select(x => x.Item).Distinct().Count() <= 2);
    }

    private static Route Remembering(params (string World, uint Price, uint Quantity)[] cheap)
    {
        var memory = new PriceMemory();
        var run = new Route(priority: true, memory: memory);
        run.Config.Current.TargetedTripsEnabled = true;
        // Food and potions are held for a week of sales, so demand has room for all of it.
        run.Config.Current.ProcurementRules.Single(x => x.ItemId == Popcorn).PreferredStock = true;
        // Only the trips these cases are about; a full circuit has just run.
        run.Config.Current.LastFullCircuitAt = run.Now.AddHours(-1);
        run.Game.AutomaticWorldArrival = run.Game.AutomaticPurchaseConfirmation = true;
        foreach (var board in cheap.GroupBy(x => x.World))
            memory.RecordWorld(new WorldPriceSnapshot(board.Key, Popcorn, true, PriceSource.Universalis, run.Now,
                board.Count(), board.Aggregate(0UL, (sum, x) => sum + x.Quantity),
                board.Select((x, i) => new RememberedListing(0, 0, x.Price, x.Quantity)).ToArray()));
        memory.RecordHome(new HomeMarketSnapshot(Popcorn, true, PriceSource.Universalis, run.Now, 2_000, 5, 495,
            100m, 3m, 2_000, 99));
        run.Game.LiveProvider = (world, item) => world == "Siren"
            ? [new(0, item, 11, 21, 2_000, 99, true, 0)]
            : item != Popcorn ? []
            : cheap.Where(x => x.World == world).Select((x, i) => new LivePurchaseListing(i, item,
                (ulong)(world.Length * 1_000 + i), 20, x.Price, x.Quantity, true, x.Price * x.Quantity / 20)).ToArray();
        return run;
    }

    private static void AddOtherLines(Route run, int count)
    {
        var sales = Enumerable.Range(1, 3)
            .Select(i => new ProcurementSale(2_000, 100, true, DateTimeOffset.UtcNow.AddDays(-i))).ToArray();
        for (var i = 0; i < count; i++)
            run.Config.Current.ProcurementRules.Add(new()
            {
                ItemId = (uint)(100 + i), ItemName = $"Line {i}", AllowHighQuality = true, RequireHighQuality = true,
            });
        run.Game.DemandMarkets = run.Config.Current.ProcurementRules
            .Select(x => new ProcurementMarketItem(x.ItemId, x.ItemName,
                [new(x.ItemId, 11, 21, "Siren", 2, 2_000, 99, true)], sales)).ToArray();
    }

    private static void Complete(Route run)
    {
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
    }
}
