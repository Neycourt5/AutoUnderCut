using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// A congested world turns visitors away, and the game says so at once. Lifestream keeps
/// asking for five minutes, and on 22 December 2026 a trip stood in front of Balmung for
/// fourteen: four while comparing prices, and ten more after coming back from Europe.
/// </summary>
public sealed class FullWorldTests
{
    private const uint Popcorn = 1;
    private const string Home = "Siren";

    // ---- While comparing prices ----------------------------------------------------

    [Fact]
    public void AFullWorldIsLeftWithinSecondsAndTheOthersAreStillVisited()
    {
        using var trip = new Trip(Circuit());
        trip.Full.Add("Balmung");
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        // Refused eight seconds after it was asked for, and gone a few seconds later.
        Assert.InRange(trip.TimeSpentOn("Balmung").TotalSeconds, 8, 16);
        Assert.Equal(1, trip.Refusals);
        // Not a second time at the end of the trip either.
        Assert.Single(trip.Asked, x => x.World == "Balmung");
        Assert.Equal(31, trip.Run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.Contains(trip.Run.Log.Messages, x => x.StartsWith(
            "WORLD FULL: Balmung takes no visitors right now (game message 9427). Skipping it; trips leave it out until "));
        Assert.DoesNotContain(trip.Run.Log.Messages, x => x.Contains("second attempt"));
        Assert.Equal(Home, trip.Run.Game.World);
    }

    [Fact]
    public void AVisitThatHangsWithoutAWordFromTheGameStillGetsItsFourMinutesAndASecondTry()
    {
        using var trip = new Trip(Circuit()) { GameSaysSo = false };
        trip.Full.Add("Balmung");
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.InRange(trip.TimeSpentOn("Balmung").TotalMinutes, 3.9, 4.3);
        Assert.Equal(2, trip.Asked.Count(x => x.World == "Balmung"));
        Assert.Contains(trip.Run.Log.Messages, x => x.StartsWith("Balmung moves to the end of the circuit"));
        // Left out after the second try, but nobody has said that it is full.
        Assert.False(Assert.Single(trip.Run.Controller.WorldsLeftOut).Full);
    }

    [Fact]
    public void AFullWorldComesLastWhenTheCircuitTakesSeveralTrips()
    {
        using var trip = new Trip(Circuit(worldsPerTrip: 8));
        trip.Full.Add("Cactuar");
        trip.Go();

        Assert.Single(trip.Asked, x => x.World == "Cactuar");
        Assert.Equal("Cactuar", trip.Run.Config.Current.PriorityScoutRoute[^1]);
    }

    [Fact]
    public void AnEveningWithManyFullWorldsDoesNotEndTheTrip()
    {
        // Six visits in a row that fail without a word mean that travel itself is broken.
        // Worlds that say they are full mean nothing of the kind.
        using var trip = new Trip(Circuit());
        foreach (var world in WorldDirectory.Default.DataCenters.Where(x => x.Region == WorldDirectory.NorthAmerica)
                     .Take(2).SelectMany(x => x.Worlds).Where(x => x != Home))
            trip.Full.Add(world);
        Assert.True(trip.Full.Count >= 15);
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.DoesNotContain(trip.Run.Log.Messages, x => x.Contains("consecutive worlds"));
        Assert.Equal(32 - trip.Full.Count, trip.Run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.Equal(trip.Full.Count, trip.Run.Controller.WorldsLeftOut.Count);
        Assert.All(trip.Full, world => Assert.InRange(trip.TimeSpentOn(world).TotalSeconds, 8, 16));
    }

    [Fact]
    public void EveryRefusalOfTheGameCounts()
    {
        foreach (var message in WorldVisitRefusal.MessageIds)
        {
            using var trip = new Trip(Circuit(worldsPerTrip: 8)) { Message = message };
            trip.Full.Add("Cactuar");
            trip.Go();
            Assert.InRange(trip.TimeSpentOn("Cactuar").TotalSeconds, 8, 16);
            Assert.Contains(trip.Run.Log.Messages, x => x.Contains($"(game message {message})"));
        }
    }

    [Fact]
    public void TheListOfWorldsIsPutAwayBeforeTheNextJourney()
    {
        // After some of the refusals Lifestream forgets about it, and the character can
        // neither walk nor log out behind it.
        using var trip = new Trip(Circuit(worldsPerTrip: 8)) { LeavesListOpen = true };
        trip.Full.Add("Cactuar");
        trip.Go();

        Assert.Equal(1, trip.Refusals);
        Assert.False(trip.Run.Game.WorldListOpen);
        Assert.False(trip.AskedBehindTheList);
        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
    }

    // ---- What does not count as one --------------------------------------------------

    [Fact]
    public void WhatTheGameSaidBeforeTheJourneyIsNotAboutIt()
    {
        using var trip = new Trip(Circuit(worldsPerTrip: 8)) { TravelTime = 30 };
        trip.Run.Game.RefuseVisit();
        // Said at every board as well, by a message that comes in late.
        trip.EachStep = () => { if (trip.Run.Game.BoardOpen) trip.Run.Game.RefuseVisit(); };
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal(9, trip.Run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.Empty(trip.Run.Controller.WorldsLeftOut);
    }

    [Fact]
    public void ACharacterWhoGetsThereAfterAllStays()
    {
        using var trip = new Trip(Circuit(worldsPerTrip: 8)) { TravelTime = 30 };
        // The game says it a second before the character arrives.
        trip.EachStep = () =>
        {
            if (trip.Run.Game.IsBusy && trip.ArrivesIn <= TimeSpan.FromSeconds(2)) trip.Run.Game.RefuseVisit();
        };
        trip.Go();

        Assert.Equal(9, trip.Run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.Empty(trip.Run.Controller.WorldsLeftOut);
    }

    [Fact]
    public void ACharacterWhoIsAlreadyLoadingIsNotCalledBack()
    {
        // It was let in after all, and the answer from before is still on the screen.
        using var trip = new Trip(Circuit(worldsPerTrip: 8)) { TravelTime = 30 };
        trip.EachStep = () =>
        {
            if (!trip.Run.Game.IsBusy || !trip.Run.Game.IsLoaded || trip.ArrivesIn > TimeSpan.FromSeconds(12)) return;
            trip.Run.Game.RefuseVisit();
            trip.Run.Game.IsLoaded = false;
        };
        trip.Go();

        Assert.Equal(9, trip.Run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.Empty(trip.Run.Controller.WorldsLeftOut);
    }

    [Fact]
    public void TheWayHomeIsNeverGivenUp()
    {
        using var trip = new Trip(Buying(("Gilgamesh", 1_000))) { TravelTime = 40 };
        // Whatever is said on the way home, it is home that the character goes to.
        trip.EachStep = () => { if (trip.Asked.Count > 0 && trip.Asked[^1].World == Home) trip.Run.Game.RefuseVisit(); };
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal(Home, trip.Run.Game.World);
        Assert.Equal(99, trip.Run.Game.Inventory);
        Assert.Empty(trip.Run.Controller.WorldsLeftOut);
        // Once for fresh prices before anything is bought, and once at the end.
        Assert.Equal(2, trip.Asked.Count(x => x.World == Home));
    }

    // ---- When it comes to buying ------------------------------------------------------

    [Fact]
    public void AWorldThatFilledUpIsTriedOnceMoreBehindTheOthers()
    {
        using var trip = new Trip(Buying(("Gilgamesh", 1_000), ("Faerie", 1_050), ("Behemoth", 1_100)));
        trip.EachStep = () =>
        {
            if (!trip.IsBuying) return;
            // Full when the trip comes back to it, and with room again once it was refused.
            if (trip.Refusals == 0) trip.Full.Add("Gilgamesh");
            else trip.Full.Clear();
        };
        trip.Go();

        Assert.Equal(["Behemoth", "Faerie", "Gilgamesh"], trip.Run.Game.Bought.Select(x => x.World));
        Assert.InRange(trip.TimeSpentOn("Gilgamesh", visit: 1).TotalSeconds, 8, 16);
        // It has room again, so nothing leaves it out any more.
        Assert.Empty(trip.Run.Controller.WorldsLeftOut);
    }

    [Fact]
    public void AWorldThatStaysFullCostsTwoShortTriesAndNothingElse()
    {
        using var trip = new Trip(Buying(("Gilgamesh", 1_000), ("Faerie", 1_050), ("Behemoth", 1_100)));
        trip.EachStep = () => { if (trip.IsBuying) trip.Full.Add("Gilgamesh"); };
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal(["Behemoth", "Faerie"], trip.Run.Game.Bought.Select(x => x.World));
        Assert.Equal(3, trip.Asked.Count(x => x.World == "Gilgamesh"));
        Assert.Contains(trip.Run.Log.Messages, x => x.StartsWith("SKIPPED WORLD Gilgamesh: Gilgamesh takes no visitors right now"));
        Assert.True(Assert.Single(trip.Run.Controller.WorldsLeftOut).Full);
        Assert.Equal(Home, trip.Run.Game.World);
    }

    [Fact]
    public void TheOnlyWorldLeftIsNotAskedAgainOnTheSpot()
    {
        using var trip = new Trip(Buying(("Gilgamesh", 1_000)));
        trip.EachStep = () => { if (trip.IsBuying) trip.Full.Add("Gilgamesh"); };
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal(2, trip.Asked.Count(x => x.World == "Gilgamesh"));
        Assert.Empty(trip.Run.Game.Bought);
    }

    [Fact]
    public void DealsRememberedOnAFullWorldDoNotKeepTheGilFromTheOthers()
    {
        // The first trip sees both offers and has no gil for either. The next one has gil for
        // one. It goes round the worlds for another line, and the one with the better offer is
        // full by now.
        using var trip = new Trip(Buying(("Gilgamesh", 1_000), ("Faerie", 1_100)));
        trip.Run.Game.Gil = trip.Run.Config.Current.ProcurementTravelReserve + 1;
        trip.Go();
        Assert.Empty(trip.Run.Game.Bought);

        trip.Run.Game.Gil = trip.Run.Config.Current.ProcurementTravelReserve + 120_000;
        trip.Full.Add("Gilgamesh");
        trip.Asked.Clear();
        trip.Run.Config.Current.ProcurementRules.Add(new()
        {
            ItemId = 300, ItemName = "Test Dye", AlwaysScout = true, AllowHighQuality = true, RequireHighQuality = true,
        });
        trip.Run.Tick(1_860);
        trip.Go();
        Assert.Equal("Faerie", Assert.Single(trip.Run.Game.Bought).World);
        Assert.Single(trip.Asked, x => x.World == "Gilgamesh");
    }

    [Fact]
    public void ATripThatEndsBeforeTheSecondTryStillTellsTheNextOne()
    {
        using var trip = new Trip(Buying(("Gilgamesh", 1_000), ("Faerie", 1_050)));
        string? full = null;
        trip.EachStep = () =>
        {
            if (trip.Run.Controller.CurrentTrip is { Buying: true } now && full is null) trip.Full.Add(full = now.Worlds[0]);
            // The gil goes into something else at the other world.
            if (trip.Run.Game.Bought.Count > 0) trip.Run.Game.Gil = trip.Run.Config.Current.ProcurementTravelReserve;
        };
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.NotEqual(full, Assert.Single(trip.Run.Game.Bought).World);
        Assert.Equal(1, trip.Refusals);
        var left = Assert.Single(trip.Run.Controller.WorldsLeftOut);
        Assert.Equal((full, true), (left.World, left.Full));
    }

    // ---- What the next trips make of it ----------------------------------------------

    [Fact]
    public void TripsLeaveAFullWorldOutForAnHour()
    {
        var memory = new PriceMemory();
        using var trip = new Trip(Buying(memory, ("Gilgamesh", 1_000), ("Faerie", 1_050), ("Behemoth", 1_100)));
        trip.Run.Config.Current.TargetedTripsEnabled = true;
        trip.Full.Add("Gilgamesh");
        trip.Go();

        Assert.Contains(trip.Run.Log.Messages, x => x.Contains("TARGETED TRIP"));
        Assert.Equal(["Behemoth", "Faerie"], trip.Run.Game.Bought.Select(x => x.World));
        var left = Assert.Single(trip.Run.Controller.WorldsLeftOut);
        Assert.Equal(("Gilgamesh", true), (left.World, left.Full));
        Assert.InRange((left.Until - trip.Asked.First(x => x.World == "Gilgamesh").At).TotalMinutes, 60, 61);
        // Everything is listed and sold and both are quoted again, but only one lets visitors in.
        trip.Run.Game.Inventory = 0;
        foreach (var lot in trip.Run.Ledger.Snapshot()) trip.Run.Ledger.MarkListed(lot.ItemId, lot.IsHighQuality, lot.PendingQuantity);
        trip.Run.Tick((int)(left.Until - trip.Run.Now).TotalSeconds - 60);
        Remember(memory, trip.Run, ("Gilgamesh", 1_000), ("Faerie", 1_050));
        Assert.Equal(["Faerie"], trip.Run.Controller.TripTargets().Select(x => x.World));
        trip.Run.Tick(120);
        Assert.Contains("Gilgamesh", trip.Run.Controller.TripTargets().Select(x => x.World));
        Assert.Empty(trip.Run.Controller.WorldsLeftOut);
    }

    // ---- Europe -----------------------------------------------------------------------

    [Fact]
    public void AFullWorldInEuropeSaysNothingAboutEurope()
    {
        using var trip = new Trip(Circuit(europe: true));
        foreach (var world in new[] { "Lich", "Odin", "Shiva" }) trip.Full.Add(world);
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal(48 - 3, trip.Run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.True(trip.Run.Controller.CrossRegionShoppingActive);
        Assert.Null(trip.Run.Controller.CrossRegionRetryAt);
        Assert.All(trip.Full, world => Assert.InRange(trip.TimeSpentOn(world).TotalSeconds, 8, 16));
    }

    [Fact]
    public void AfterTheWayBackFromEuropeAFullWorldIsLeftAsQuickly()
    {
        // Cerberus is bought out first. Then the character comes home through the character
        // screen, sets out for Cactuar from there, and finds it full.
        using var trip = new Trip(Buying(("Cerberus", 900), ("Cactuar", 1_000)));
        trip.Run.Config.Current.CrossRegionShoppingEnabled = true;
        trip.Run.Config.Current.PriorityWorldsPerTrip = 64;
        trip.EachStep = () => { if (trip.IsBuying) trip.Full.Add("Cactuar"); };
        trip.Go(ticks: 20_000);

        Assert.Equal("Cerberus", Assert.Single(trip.Run.Game.Bought).World);
        Assert.True(trip.Asked[^1] is { World: "Cactuar", ThroughTheCharacterScreen: true });
        // From the login at home to the end of the trip there.
        Assert.InRange((trip.LastRefusal - trip.LastLogin).TotalSeconds, 6, 12);
        Assert.Equal(1, trip.Refusals);
        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal(Home, trip.Run.Game.World);
        Assert.True(trip.Run.Controller.CrossRegionShoppingActive);
    }

    [Fact]
    public void AWorldOverThereThatFillsUpBeforeTheBuyingIsNotHeldAgainstEurope()
    {
        using var trip = new Trip(Buying(("Cerberus", 900), ("Lich", 950)));
        trip.Run.Config.Current.CrossRegionShoppingEnabled = true;
        trip.Run.Config.Current.PriorityWorldsPerTrip = 64;
        trip.EachStep = () => { if (trip.IsBuying) trip.Full.Add("Lich"); };
        trip.Go(ticks: 20_000);
        // Refused before the other world and again after it.
        Assert.Equal("Cerberus", Assert.Single(trip.Run.Game.Bought).World);
        Assert.Equal(2, trip.Refusals);

        // Two journeys that do not start would close Europe for hours. This is only the first.
        trip.EachStep = () => { };
        trip.Full.Clear();
        trip.Run.Game.Inventory = 0;
        trip.Run.Tick(7 * 3_600);
        trip.DoesNotStart = 1;
        trip.Run.Game.Searches.Clear();
        trip.Go(ticks: 20_000);
        Assert.Equal(0, trip.DoesNotStart);
        Assert.True(trip.Run.Controller.CrossRegionShoppingActive);
        // Every world but the one whose journey did not start.
        Assert.Equal(48 - 1, trip.Run.Game.Searches.Select(x => x.World).Distinct().Count());
    }

    [Fact]
    public void AfterTheWayBackFromEuropeAVisitGetsTheTimeOfAnOrdinaryOne()
    {
        // The same without a word from the game: what is left of the time for the whole
        // journey does not count any more once the character is back.
        using var trip = new Trip(Buying(("Cerberus", 900), ("Cactuar", 1_000))) { GameSaysSo = false };
        trip.Run.Config.Current.CrossRegionShoppingEnabled = true;
        trip.Run.Config.Current.PriorityWorldsPerTrip = 64;
        trip.EachStep = () => { if (trip.IsBuying) trip.Full.Add("Cactuar"); };
        DateTimeOffset? gaveUp = null;
        var aborts = 0;
        trip.EachStep += () =>
        {
            if (trip.LastLogin == default) aborts = trip.Run.Game.Aborts;
            else if (gaveUp is null && trip.Asked[^1].World == "Cactuar" && trip.Run.Game.Aborts > aborts) gaveUp = trip.Run.Now;
        };
        trip.Go(ticks: 20_000);

        Assert.InRange((gaveUp!.Value - trip.LastLogin).TotalMinutes, 3.9, 4.3);
        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal(Home, trip.Run.Game.World);
    }

    // ---- The simulated journey ----------------------------------------------------------

    private static Route Circuit(int worldsPerTrip = 31, bool europe = false)
    {
        var run = new Route(priority: true);
        run.Config.Current.CrossRegionShoppingEnabled = europe;
        run.Config.Current.PriorityWorldsPerTrip = europe ? 64 : worldsPerTrip;
        run.Config.Current.PriorityMinutesPerTrip = 480;
        run.Game.LiveProvider = (_, item) => [new(0, item, 10, 20, 2_000, 99, true, 0)];
        return run;
    }

    private static Route Buying(params (string World, uint Price)[] cheap) => Buying(null, cheap);

    private static Route Buying(PriceMemory? memory, params (string World, uint Price)[] cheap)
    {
        var run = new Route(priority: true, memory: memory);
        run.Config.Current.PriorityWorldsPerTrip = 31;
        run.Config.Current.PriorityMinutesPerTrip = 480;
        run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.WeeklySalesQuantity = 2_100;
        if (memory is not null) Remember(memory, run, cheap);
        run.Game.LiveProvider = (world, item) => world == Home
            ? [new(0, item, 11, 21, 2_000, 99, true, 0)] : item != Popcorn ? []
            : [.. cheap.Select((x, i) => (x.World, Lot: new LivePurchaseListing(0, item, 100 + (ulong)i, 200 + (ulong)i,
                    x.Price, 99, true, x.Price * 99 / 20)))
                .Where(x => x.World == world && !run.Game.BoughtListingIds.Contains(x.Lot.ListingId)).Select(x => x.Lot)];
        return run;
    }

    private static void Remember(PriceMemory memory, Route run, params (string World, uint Price)[] cheap)
    {
        foreach (var (world, price) in cheap)
            memory.RecordWorld(new WorldPriceSnapshot(world, Popcorn, true, PriceSource.Universalis, run.Now, 1, 99,
                [new RememberedListing(1, 1, price, 99)]));
        memory.RecordHome(new HomeMarketSnapshot(Popcorn, true, PriceSource.Universalis, run.Now, 2_000, 5, 495,
            100m, 3m, 2_000, 99));
    }

    /// <summary>
    /// Lifestream as the log showed it at a full world: the game refuses a few seconds after
    /// the world was picked, and Lifestream stays busy and asks again every half minute.
    /// </summary>
    private sealed class Trip : IDisposable
    {
        public Route Run { get; }
        public HashSet<string> Full { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(string World, DateTimeOffset At, bool ThroughTheCharacterScreen)> Asked { get; } = [];
        public uint Message { get; init; } = 9427;
        public bool GameSaysSo { get; init; } = true;
        public bool LeavesListOpen { get; init; }
        public int TravelTime { get; init; }
        /// <summary>So many journeys through the character screen that Lifestream does not begin.</summary>
        public int DoesNotStart { get; set; }
        public Action EachStep { get; set; } = () => { };
        public int Refusals { get; private set; }
        public DateTimeOffset LastRefusal { get; private set; }
        public DateTimeOffset LastLogin { get; private set; }
        public bool AskedBehindTheList { get; private set; }
        public bool IsBuying => Run.Log.Messages.Any(x => x.StartsWith("SCOUT COMPARISON"));
        public TimeSpan ArrivesIn => arrival is { } next ? next.At - Run.Now : TimeSpan.MaxValue;
        private (string World, DateTimeOffset At)? arrival;
        private (string World, DateTimeOffset At)? refusal;

        public Trip(Route run)
        {
            Run = run;
            run.Game.AutomaticWorldArrival = run.Game.GatewayTravel = true;
            run.Game.OrdinaryVisit = world => Ask(world, false);
            run.Game.CharacterScreen = world => Ask(world, true);
        }

        public void Go(int ticks = 9_000)
        {
            Run.Repricing.IsActive = false;
            Run.Controller.RunNow();
            for (var i = 0; i < ticks && Run.Controller.IsActive; i++) Step();
        }

        public TimeSpan TimeSpentOn(string world, int visit = 0)
        {
            var at = Asked.Select((x, i) => (x.World, i)).Where(x => x.World == world).ElementAt(visit).i;
            return Asked[at + 1].At - Asked[at].At;
        }

        private void Step()
        {
            // Cancelled with everything that was still to come.
            if (!Run.Game.IsBusy) (arrival, refusal) = (null, null);
            if (arrival is { } there && Run.Now >= there.At)
            {
                if (!Run.Game.IsLoaded) LastLogin = Run.Now;
                (Run.Game.World, Run.Game.IsLoaded, Run.Game.IsBusy, arrival) = (there.World, true, refusal is not null, null);
            }
            if (refusal is { } no && Run.Now >= no.At && Run.Game.IsLoaded)
            {
                if (GameSaysSo)
                {
                    (Refusals, LastRefusal, Run.Game.WorldListOpen) = (Refusals + 1, Run.Now, LeavesListOpen);
                    Run.Game.RefuseVisit(Message);
                }
                refusal = (no.World, Run.Now.AddSeconds(35));
            }
            EachStep();
            Run.Tick(2);
        }

        private void Ask(string world, bool throughTheCharacterScreen)
        {
            Asked.Add((world, Run.Now, throughTheCharacterScreen));
            AskedBehindTheList |= Run.Game.WorldListOpen;
            if (throughTheCharacterScreen && DoesNotStart > 0)
            {
                DoesNotStart--;
                return;
            }
            Run.Game.IsBusy = true;
            Run.Game.IsLoaded = !throughTheCharacterScreen;
            // Back from another region the character logs in at home, and goes on from there.
            var loggedInAt = throughTheCharacterScreen && !world.Equals(Home) &&
                !WorldDirectory.Default.IsCrossRegion(Home, world) ? Home : world;
            var arrives = Run.Now.AddSeconds(throughTheCharacterScreen ? 60 : TravelTime);
            if (!Full.Contains(world)) arrival = (world, arrives);
            else
            {
                arrival = throughTheCharacterScreen ? (loggedInAt, arrives) : null;
                refusal = (world, arrives.AddSeconds(8));
            }
        }

        public void Dispose() => Run.Dispose();
    }
}
