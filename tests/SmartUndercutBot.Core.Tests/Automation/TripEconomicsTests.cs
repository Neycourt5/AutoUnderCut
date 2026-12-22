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

    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 2)]
    public void ATripIsPlannedForTheSlotsOfEveryRetainerCounted(bool everyRetainer, int lots)
    {
        using var run = Remembering([.. Enumerable.Repeat(("Gilgamesh", 1_000u, 99u), 6)]);
        run.Config.Current.ProcurementTargetSaleSlots = 2;
        run.Config.Current.MatchSaleSlotsToRetainers = everyRetainer;
        run.Repricing.LastKnownSaleSlotCapacity = 40;
        run.Repricing.LastKnownFreeSaleSlots = 4;
        Assert.Equal(lots, run.Controller.TripTargets().Sum(x => x.Lots));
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

    [Fact]
    public void OnlyTheWorldsNobodyHasPricedAreSurveyed()
    {
        // Every world but two was reported within the hour, and none has a deal.
        using var run = Remembering([.. AwayWorlds.Except(["Kraken", "Golem"]).Select(x => (x, 1_990u, 99u))]);
        run.Config.Current.LastFullCircuitAt = null;
        var next = run.Controller.NextTrip;
        Assert.Equal(TripChoice.Survey, next.Choice);
        Assert.Equal(new[] { "Golem", "Kraken" }, next.UnknownWorlds.Order());

        Complete(run);
        Assert.Equal(new[] { "Golem", "Kraken" }, run.Game.Searches.Select(x => x.World).Where(x => x != "Siren").Distinct().Order());
    }

    [Fact]
    public void TheOldFullCircuitCanBeHadBack()
    {
        using var run = Remembering([.. AwayWorlds.Except(["Kraken", "Golem"]).Select(x => (x, 1_990u, 99u))]);
        run.Config.Current.LastFullCircuitAt = null;
        run.Config.Current.FullCircuitReadsEveryWorld = true;
        Assert.Equal(TripChoice.FullCircuit, run.Controller.NextTrip.Choice);
        Assert.Equal(AwayWorlds.Length, run.Controller.NextTrip.UnknownWorlds.Count);
    }

    [Fact]
    public void NothingIsSurveyedWhileKnownStockFillsEveryOpenSlot()
    {
        using var run = Remembering([.. Enumerable.Repeat(("Gilgamesh", 1_000u, 99u), 8)]);
        run.Config.Current.LastFullCircuitAt = null;
        run.Repricing.LastKnownFreeSaleSlots = 3;
        Assert.Equal(TripChoice.Targeted, run.Controller.NextTrip.Choice);
    }

    [Fact]
    public void StockThatMayNotBeListedAgainDoesNotCountAsWaitingForASlot()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99));
        run.Config.Current.ProcurementEmergencyMaximumSlotsPerItem = 9;
        run.Config.Current.ProcurementRules.Add(new()
        {
            ItemId = 2, ItemName = "Dye", AllowHighQuality = true, RequireHighQuality = true, TargetStackSize = 20, ListFromBags = true,
        });
        // Nine listings of the dye are up, the most one item may have, and five more
        // stacks wait in the bags. The five open slots are still open for popcorn.
        run.Repricing.ListedStock = [new(2, true, 180, 9)];
        for (var i = 0; i < 5; i++)
            run.Game.OtherBagItems.Add(new(FFXIVClientStructs.FFXIV.Client.Game.InventoryType.Inventory1, (ushort)i, 2, "Dye", 20, true, 99));
        Assert.Equal(5, run.Controller.ResaleBagSlots);
        Assert.Equal(0, run.Controller.ListableBagSlots);
        Assert.Equal("Gilgamesh", Assert.Single(run.Controller.TripTargets()).World);
    }

    [Fact]
    public void EveryLotTheComparisonChoseOnAWorldIsBought()
    {
        // Three sellers at three prices, all well inside the margin. Buying used to stop
        // at the price of the first and leave the other two behind.
        using var run = Remembering([.. Enumerable.Range(0, 3).Select(i => ("Gilgamesh", 1_000u + (uint)i * 50, 99u))]);
        run.Config.Current.ContinueShoppingWhenStocked = true;
        run.Game.UseLiveListings = true;
        var board = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => board(world, item).Where(x => !run.Game.BoughtListingIds.Contains(x.ListingId)).ToArray();
        Complete(run);
        Assert.Contains(run.Log.Messages, x => x.Contains("selected 3 buy(s)"));
        Assert.Equal(3, run.Game.Bought.Count);
    }

    [Fact]
    public void ASweepStopsAtTheDearestLotTheComparisonChose()
    {
        using var run = Remembering([.. Enumerable.Range(0, 3).Select(i => ("Gilgamesh", 1_000u + (uint)i * 50, 99u))]);
        run.Config.Current.ContinueShoppingWhenStocked = true;
        var board = run.Game.LiveProvider!;
        // Another lot goes up after the comparison. It would still pay, but it is dearer
        // than anything the comparison weighed against the other worlds.
        run.Game.LiveProvider = (world, item) => (world == "Gilgamesh" && item == Popcorn && run.Game.Bought.Count > 0
                ? board(world, item).Concat([new LivePurchaseListing(8, item, 77, 20, 1_300, 99, true, 6_435)]) : board(world, item))
            .Where(x => !run.Game.BoughtListingIds.Contains(x.ListingId)).ToArray();
        Complete(run);
        Assert.Equal(3, run.Game.Bought.Count);
        Assert.DoesNotContain(77ul, run.Game.BoughtListingIds);
    }

    [Fact]
    public void AListingSomeoneElseBoughtDoesNotEndTheSweep()
    {
        using var run = Remembering([.. Enumerable.Range(0, 4).Select(i => ("Gilgamesh", 1_000u + (uint)i * 10, 99u))]);
        run.Config.Current.ContinueShoppingWhenStocked = true;
        run.Game.AutomaticPurchaseConfirmation = false;
        var board = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => board(world, item).Where(x => !run.Game.BoughtListingIds.Contains(x.ListingId)).ToArray();
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.State != ProcurementState.Completed; i++)
        {
            // The server turns the first purchase down; the rest go through.
            var lost = run.Log.Messages.Any(x => x.StartsWith("LISTING LOST", StringComparison.Ordinal));
            run.Game.PurchaseError = run.Game.Purchases == 1 && !lost ? 5u : 0u;
            run.Game.AutomaticPurchaseConfirmation = lost;
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("LISTING LOST", StringComparison.Ordinal));
        Assert.Equal(4, run.Game.BoughtListingIds.Distinct().Count());
        Assert.Equal(3 * 99, run.Game.Inventory);
    }

    [Fact]
    public void ATripUnderWayShowsItsRouteAndWhatItHasBought()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        Assert.Null(run.Controller.CurrentTrip);
        run.Controller.RunNow();
        var seen = new List<TripProgress>();
        for (var i = 0; i < 3000 && run.Controller.State != ProcurementState.Completed; i++)
        {
            run.Tick(2);
            if (run.Controller.CurrentTrip is { } trip) seen.Add(trip);
        }
        Assert.Null(run.Controller.CurrentTrip);
        // First the comparison, then the buying. Never back again.
        Assert.False(seen[0].Buying);
        Assert.True(seen[^1].Buying);
        Assert.Single(seen.Zip(seen.Skip(1)), x => x.First.Buying != x.Second.Buying);
        Assert.All(seen, x => Assert.InRange(x.WorldIndex, 0, x.Worlds.Count));
        Assert.Equal(["Behemoth", "Faerie", "Gilgamesh"], seen[^1].Worlds.Order());
        Assert.Equal(3, seen[^1].LotsBought);
        Assert.True(seen[^1].Spent >= 3 * 99 * 1_000);
        Assert.Equal(run.Game.Bought.Count, seen[^1].LotsBought);
    }

    [Fact]
    public void ARefusedWayHomeIsAskedForAgain()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        run.Controller.RunNow();
        DateTimeOffset? bought = null;
        for (var i = 0; i < 3000 && run.Controller.State != ProcurementState.Completed; i++)
        {
            if (run.Game.Bought.Count == 3) bought ??= run.Now;
            // Home is full for the four minutes after the last purchase.
            if (bought is { } at && run.Now - at < TimeSpan.FromMinutes(4)) run.Game.CongestedWorlds.Add("Siren");
            else run.Game.CongestedWorlds.Clear();
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal("Siren", run.Game.World);
        Assert.InRange(run.Game.Commands.Count(x => x == "/li Siren"), 2, 8);
        Assert.Equal(3, run.Game.Bought.Count);
    }

    [Fact]
    public void ACircuitThatReachedNoWorldIsTriedAgainAfterAnHour()
    {
        using var run = Remembering();
        run.Config.Current.LastFullCircuitAt = null;
        run.Config.Current.PriorityWorldsPerTrip = 3;
        foreach (var world in AwayWorlds) run.Game.CongestedWorlds.Add(world);
        Complete(run);
        Assert.NotNull(run.Controller.NextFullCircuitAllowedAt);
        Assert.InRange((run.Controller.NextFullCircuitAllowedAt!.Value - run.Now).TotalMinutes, 55, 60);
    }

    [Fact]
    public void TripsThatBuyNothingAreMadeLessAndLessOften()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99), ("Faerie", 1_050, 99), ("Behemoth", 1_100, 99));
        run.Config.Current.EnableStockAutomation();
        run.Config.Current.TargetedTripsEnabled = true;
        // What memory promises is no longer there.
        var home = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => world == "Siren" ? home(world, item) : [];
        Complete(run);
        Assert.Empty(run.Game.Bought);
        var wait = run.Controller.Status.NextAutomaticScan!.Value - run.Now;
        Assert.InRange(wait.TotalMinutes / run.Config.Current.ProcurementIntervalMinutes, 2.9, 3.1);
        // An empty board is an answer too: those worlds are not worth another visit.
        Assert.Empty(run.Controller.TripTargets());
    }

    [Fact]
    public void ACharacterLeftOnAnotherWorldGoesHomeWhenAskedAndOnlyThen()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99));
        run.Game.World = "Faerie";
        run.Game.BellOpen = false;
        for (var i = 0; i < 100; i++) run.Tick(30);
        Assert.Equal("Faerie", run.Game.World);
        Assert.Equal("Faerie", run.Controller.StrandedOn);

        Assert.True(run.Controller.ReturnHomeNow());
        Assert.Null(run.Controller.StrandedOn);
        for (var i = 0; i < 500 && run.Controller.State != ProcurementState.Completed; i++) run.Tick(2);
        Assert.Equal("Siren", run.Game.World);
        Assert.True(run.Game.BellOpen);
        Assert.Empty(run.Game.Bought);
        Assert.Null(run.Controller.StrandedOn);
        Assert.False(run.Controller.ReturnHomeNow());
        // Automation is off, so being home starts nothing.
        Assert.Equal(0, run.Repricing.Starts);
    }

    [Fact]
    public void AStopOnTheWayHomeIsFinal()
    {
        using var run = Remembering(("Gilgamesh", 1_000, 99));
        run.Game.World = "Faerie";
        run.Game.BellOpen = run.Game.AutomaticWorldArrival = false;
        Assert.True(run.Controller.ReturnHomeNow());
        run.Tick(2);
        run.Controller.Halt("Stopped by user.");
        run.Game.AutomaticWorldArrival = true;
        var sent = run.Game.Commands.Count;
        for (var i = 0; i < 500; i++) run.Tick(10);
        Assert.Equal(sent, run.Game.Commands.Count);
        Assert.Equal("Faerie", run.Controller.StrandedOn);
    }

    [Fact]
    public void WhatAStoppedTripLearnedAboutItsMarketsIsKept()
    {
        using var run = Remembering([.. Enumerable.Repeat(("Gilgamesh", 1_000u, 99u), 6)]);
        run.Config.Current.ContinueShoppingWhenStocked = true;
        run.Controller.RunNow();
        for (var i = 0; i < 2000 && run.Game.Bought.Count < 2; i++) run.Tick(2);
        Assert.Equal(2, run.Game.Bought.Count);
        run.Tick(2);
        run.Controller.Halt("Stopped by user.");
        Assert.Contains(run.Config.Current.RememberedBargains, x => x.WorldName == "Gilgamesh" && x.ItemId == Popcorn);
    }

    private static readonly string[] AwayWorlds =
    [
        "Adamantoise", "Cactuar", "Faerie", "Gilgamesh", "Jenova", "Midgardsormr", "Sargatanas",
        "Behemoth", "Excalibur", "Exodus", "Famfrit", "Hyperion", "Lamia", "Leviathan", "Ultros",
        "Balmung", "Brynhildr", "Coeurl", "Diabolos", "Goblin", "Malboro", "Mateus", "Zalera",
        "Cuchulainn", "Golem", "Halicarnassus", "Kraken", "Maduin", "Marilith", "Rafflesia", "Seraph",
    ];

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
