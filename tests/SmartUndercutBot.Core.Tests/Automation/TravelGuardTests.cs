using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// Patch 7.58 (10 November 2026) made every world of a region an ordinary world visit, and
/// left the character screen to the journeys between regions. Trips need a Lifestream that
/// knows both, and a character must never be left behind at that screen.
/// </summary>
public sealed class TravelGuardTests
{
    private static readonly Version BeforeThePatch = new(2, 5, 4, 23);
    private static readonly Version BeforeEurope = new(2, 6, 1, 0);
    private static readonly Version Current = new(2, 6, 1, 10);

    // The world table as the game's own sheet has it since patch 7.58.
    private static readonly WorldDirectory Patched = WorldDirectory.FromGameData(
        WorldDirectory.Default.DataCenters.SelectMany(dc => dc.Worlds.Select(world =>
            (world, dc.Region == WorldDirectory.Europe ? "Chaos" : "Aether", (string?)dc.Region))));

    private static Route Trip(bool europe = false, WorldDirectory? worlds = null)
    {
        var run = new Route(priority: true, worlds: worlds);
        run.Config.Current.CrossRegionShoppingEnabled = europe;
        run.Config.Current.PriorityWorldsPerTrip = 64;
        run.Config.Current.PriorityMinutesPerTrip = 480;
        run.Game.AutomaticWorldArrival = true;
        run.Game.GatewayTravel = true;
        run.Game.LiveProvider = (_, item) => [new(0, item, 10, 20, 2000, 99, true, 0)];
        return run;
    }

    private static void Run(Route run, int ticks = 9000)
    {
        run.Controller.RunNow();
        for (var i = 0; i < ticks && run.Controller.IsActive; i++) run.Tick(2);
    }

    private static int Downloads(Route run) => run.Game.Scans + run.Game.HintRequests;

    private static bool IsEuropean(string world) => WorldDirectory.Default.RegionOf(world) == WorldDirectory.Europe;

    // ---- The version ------------------------------------------------------------

    [Fact]
    public void AnOutdatedLifestreamHoldsTripsUntilItIsUpdatedAndTheLogSaysSoOnce()
    {
        using var run = Trip();
        run.Config.Current.EnableStockAutomation();
        run.Game.InstalledVersion = BeforeThePatch;
        for (var i = 0; i < 600; i++) run.Tick(10);

        Assert.Equal(ProcurementState.Idle, run.Controller.State);
        Assert.Equal(0, Downloads(run));
        Assert.Empty(run.Game.GatewayRequests);
        Assert.Equal(BeforeThePatch, run.Controller.OutdatedLifestream);
        Assert.Contains("Lifestream update", run.Controller.ShoppingWaitReason);
        Assert.Contains("2.5.4.23", run.Controller.TravelReadinessIssue);
        // The retainers are left to their checks.
        Assert.False(run.Repricing.RequiresManualRestart);
        Assert.Single(run.Log.Messages, m => m.StartsWith("NO TRIP YET"));

        // Updated while the game runs: no restart and no button.
        run.Game.InstalledVersion = Current;
        Assert.Null(run.Controller.TravelReadinessIssue);
        for (var i = 0; i < 60 && run.Game.GatewayRequests.Count == 0; i++) run.Tick(2);
        Assert.NotEmpty(run.Game.GatewayRequests);
    }

    [Fact]
    public void NoButtonSetsOutWithAnOutdatedLifestreamEither()
    {
        foreach (var press in new Action<Route>[]
                 { r => r.Controller.RunNow(), r => r.Controller.RunLiveStockHuntNow(), r => r.Controller.RunGuidedNow() })
        {
            using var run = Trip();
            run.Game.InstalledVersion = BeforeThePatch;
            press(run);
            for (var i = 0; i < 200 && run.Controller.IsActive; i++) run.Tick(2);

            Assert.False(run.Controller.IsActive);
            Assert.False(run.Controller.RequiresManualRestart);
            Assert.Empty(run.Game.GatewayRequests);
            Assert.Empty(run.Game.Commands);
            Assert.Contains("Lifestream", run.Controller.Status.Detail);
        }
    }

    [Theory]
    [InlineData("Lifestream")]
    [InlineData("vnavmesh")]
    public void ATripThatCouldNotGetThereAndBackDoesNotLeave(string missing)
    {
        // Without vnavmesh the character would reach the world but not its board, and at
        // home not the bell, so nothing would be repriced until somebody came by.
        using var run = Trip();
        run.Config.Current.EnableStockAutomation();
        void Loaded(bool loaded)
        {
            if (missing == "vnavmesh") run.Game.IsReady = loaded;
            else run.Game.IsAvailable = loaded;
        }
        Loaded(false);
        for (var i = 0; i < 300; i++) run.Tick(10);
        Assert.Equal(0, Downloads(run));
        Assert.Contains(missing, run.Controller.ShoppingWaitReason);
        Assert.Equal(ProcurementState.Idle, run.Controller.State);
        run.Controller.RunLiveStockHuntNow();
        Assert.Equal(ProcurementState.Halted, run.Controller.State);
        Assert.Contains(missing, run.Controller.Status.Detail);
        Assert.Empty(run.Game.GatewayRequests);

        // Loaded again, the trip leaves without a button.
        Loaded(true);
        for (var i = 0; i < 400 && run.Game.GatewayRequests.Count == 0; i++) run.Tick(5);
        Assert.True(Downloads(run) > 0);
        Assert.NotEmpty(run.Game.GatewayRequests);
    }

    [Fact]
    public void ALifestreamFromBeforeTheEuropeFixesShopsTheHomeRegionOnly()
    {
        using var run = Trip(europe: true);
        run.Game.InstalledVersion = BeforeEurope;
        Assert.Null(run.Controller.OutdatedLifestream);
        Assert.Equal(BeforeEurope, run.Controller.CrossRegionOutdatedLifestream);
        Assert.Equal("Europe", run.Controller.OtherRegionName);
        Assert.False(run.Controller.CrossRegionShoppingActive);
        Assert.Null(run.Controller.CrossRegionRetryAt);
        Run(run);

        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(32, run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.DoesNotContain(run.Game.GatewayRequests, x => IsEuropean(x.World));
        Assert.DoesNotContain(WorldDirectory.Europe, run.Game.HintScopes);

        run.Game.InstalledVersion = Current;
        Assert.True(run.Controller.CrossRegionShoppingActive);
        Assert.Null(run.Controller.CrossRegionOutdatedLifestream);
    }

    // ---- The patched game's world table -------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAChangeOfRegionLogsTheCharacterOut(bool patchedTable)
    {
        using var run = Trip(europe: true, patchedTable ? Patched : null);
        Run(run);

        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(48, run.Game.Searches.Select(x => x.World).Distinct().Count());
        // Once into Europe and once home again, however many worlds were visited.
        var transfers = run.Game.GatewayRequests.Where(x => x.CrossDataCenter).ToList();
        Assert.Equal(2, transfers.Count);
        Assert.True(IsEuropean(transfers[0].World) && !IsEuropean(transfers[0].From));
        Assert.Equal(("Siren", true), (transfers[1].World, IsEuropean(transfers[1].From)));
        Assert.Equal("Siren", run.Game.World);
    }

    // ---- The character screen -------------------------------------------------------

    [Fact]
    public void AJourneyThatIsStillBeingTriedAtTheCharacterScreenIsNotCancelled()
    {
        using var run = Trip(europe: true);
        run.Game.CharacterScreen = _ => { run.Game.IsLoaded = false; run.Game.IsBusy = true; };
        run.Controller.RunNow();
        for (var i = 0; i < 9000 && run.Game.IsLoaded; i++) run.Tick(2);
        var destination = run.Controller.CurrentTrip!.Worlds[run.Controller.CurrentTrip.WorldIndex];
        Assert.True(IsEuropean(destination));
        var aborts = run.Game.Aborts;
        // Twenty-five minutes, two and a half times what any other visit gets.
        for (var i = 0; i < 750; i++) run.Tick(2);

        Assert.Equal(ProcurementState.WaitingForWorld, run.Controller.State);
        Assert.Equal(aborts, run.Game.Aborts);
        Assert.Empty(run.Game.BroughtHome);
        Assert.Single(run.Log.Messages, m => m.Contains("takes unusually long"));

        // The region had room after all: the trip goes on there as if nothing had happened.
        run.Game.CharacterScreen = null;
        run.Game.World = destination;
        (run.Game.IsLoaded, run.Game.IsBusy) = (true, false);
        for (var i = 0; i < 9000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Contains(run.Game.Searches, x => x.World == destination);
        Assert.True(run.Controller.CrossRegionShoppingActive);
        Assert.Equal("Siren", run.Game.World);
    }

    [Theory]
    [InlineData(false)] // Lifestream stopped by itself, one of its steps timed out.
    [InlineData(true)] // It never stops: waiting for a window that will not come.
    public void ACharacterLeftAtTheCharacterScreenIsBroughtHomeAndTheTripGoesOnWithoutEurope(bool staysBusy)
    {
        using var run = Trip(europe: true);
        run.Game.CharacterScreen = _ => { run.Game.IsLoaded = false; run.Game.IsBusy = staysBusy; };
        run.Game.BringHome = home =>
        {
            (run.Game.World, run.Game.IsLoaded, run.Game.IsBusy) = (home, true, false);
            return true;
        };
        Run(run);

        Assert.Equal(["Siren"], run.Game.BroughtHome);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal("Siren", run.Game.World);
        // Every North American world was priced, and one stuck visit was enough for Europe.
        Assert.Equal(32, run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.Single(run.Game.GatewayRequests, x => IsEuropean(x.World));
        Assert.Contains(run.Log.Messages, m => m.StartsWith("STUCK AT THE CHARACTER SCREEN"));
        Assert.Contains(run.Log.Messages, m => m.StartsWith("CROSS-REGION TRAVEL UNAVAILABLE: a visit to Europe got stuck"));
        Assert.False(run.Controller.CrossRegionShoppingActive);
        Assert.NotNull(run.Controller.CrossRegionRetryAt);
    }

    [Fact]
    public void TheWayHomeFromEuropeIsFinishedTheSameWay()
    {
        using var run = Trip(europe: true);
        run.Game.CharacterScreen = world =>
        {
            if (IsEuropean(world)) run.Game.World = world;
            else (run.Game.IsLoaded, run.Game.IsBusy) = (false, false);
        };
        run.Game.BringHome = home =>
        {
            // The first call finds a dialog in the way.
            if (run.Game.BroughtHome.Count == 1) return false;
            (run.Game.World, run.Game.IsLoaded) = (home, true);
            return true;
        };
        Run(run);

        Assert.Equal(["Siren", "Siren"], run.Game.BroughtHome);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal("Siren", run.Game.World);
        Assert.Equal(48, run.Game.Searches.Select(x => x.World).Distinct().Count());
        // Europe itself could be reached, so nothing speaks against going again.
        Assert.True(run.Controller.CrossRegionShoppingActive);
    }

    [Fact]
    public void AStuckWayBackLosesNoPurchase()
    {
        // Europe is bought out first, and the last stop is a North American world. Getting
        // stuck on the way there ends at home, from where that world is visited after all.
        using var run = Trip(europe: true);
        run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.Gil = 1_000_000;
        run.Game.LiveProvider = (world, item) => world switch
        {
            "Siren" => [new(0, item, 11, 21, 2_000, 99, true, 0)],
            "Cerberus" => [new(0, item, 10, 20, 900, 20, true, 45)],
            "Cactuar" => [new(0, item, 13, 23, 1_000, 20, true, 50)],
            _ => [],
        };
        run.Game.CharacterScreen = world =>
        {
            if (IsEuropean(world)) run.Game.World = world;
            else (run.Game.IsLoaded, run.Game.IsBusy) = (false, false);
        };
        run.Game.BringHome = home =>
        {
            (run.Game.World, run.Game.IsLoaded) = (home, true);
            return true;
        };
        run.Controller.RunNow();
        for (var i = 0; i < 40_000 && run.Controller.IsActive; i++) run.Tick(2);

        var bought = run.Log.Messages.Where(x => x.StartsWith("PURCHASED")).ToArray();
        Assert.Equal(2, bought.Length);
        Assert.Contains("Cerberus", bought[0]);
        Assert.Contains("Cactuar", bought[1]);
        Assert.NotEmpty(run.Game.BroughtHome);
        Assert.Equal("Siren", run.Game.World);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
    }

    [Fact]
    public void WhenTheCharacterCannotBeBroughtBackTheTripWaitsForThePlayerAndThenGoesHome()
    {
        using var run = Trip(europe: true);
        run.Config.Current.EnableStockAutomation();
        run.Game.CharacterScreen = _ => { run.Game.IsLoaded = false; run.Game.IsBusy = false; };
        Run(run);

        Assert.Equal(5, run.Game.BroughtHome.Count);
        Assert.Equal(ProcurementState.Halted, run.Controller.State);
        Assert.Contains("Log in to go on", run.Controller.Status.Detail);
        Assert.False(run.Controller.RequiresManualRestart);
        Assert.True(run.Controller.IsWaitingToReturnHome);
        // Nothing more is tried on its own, however long nobody comes by.
        for (var i = 0; i < 2000; i++) run.Tick(10);
        Assert.Equal(5, run.Game.BroughtHome.Count);
        Assert.False(run.Game.IsLoaded);

        // The player logs in, still in Europe. The way home needs no button.
        run.Game.CharacterScreen = null;
        (run.Game.World, run.Game.IsLoaded) = ("Cerberus", true);
        for (var i = 0; i < 400 && run.Game.World != "Siren"; i++) run.Tick(2);
        Assert.Equal("Siren", run.Game.World);
        for (var i = 0; i < 400 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
    }

    [Fact]
    public void ALoginQueueIsGivenTimeAndTheTripGoesOnWhenItEnds()
    {
        // Brought home, Lifestream is done once the game shows the queue. It then cannot
        // begin anything until the queue is through, and must not use up its attempts.
        using var run = Trip(europe: true);
        run.Game.CharacterScreen = _ => { run.Game.IsLoaded = false; run.Game.IsBusy = false; };
        var queueing = false;
        run.Game.BringHome = _ => !queueing && (queueing = true);
        run.Controller.RunNow();
        for (var i = 0; i < 9000 && !queueing; i++) run.Tick(2);
        Assert.True(queueing);
        for (var i = 0; i < 360; i++) run.Tick(2); // Twelve minutes in the queue.

        Assert.InRange(run.Game.BroughtHome.Count, 2, 4);
        Assert.Equal(ProcurementState.WaitingForWorld, run.Controller.State);
        (run.Game.World, run.Game.IsLoaded) = ("Siren", true);
        for (var i = 0; i < 9000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(32, run.Game.Searches.Select(x => x.World).Distinct().Count());
    }

    [Fact]
    public void ALifestreamThatWillNotStopDoesNotKeepTheTripWaitingForever()
    {
        using var run = Trip(europe: true);
        run.Game.CharacterScreen = _ => { run.Game.IsLoaded = false; run.Game.IsBusy = true; };
        run.Game.AbortEndsTravel = false;
        run.Controller.RunNow();
        for (var i = 0; i < 9000 && run.Game.IsLoaded; i++) run.Tick(2);
        var aborts = run.Game.Aborts;
        for (var i = 0; i < 3000 && run.Controller.State != ProcurementState.Halted; i++) run.Tick(2);

        Assert.Equal(ProcurementState.Halted, run.Controller.State);
        Assert.True(run.Controller.IsWaitingToReturnHome);
        // Cancelled when its time was up and once more when the trip stopped, not on every frame.
        Assert.InRange(run.Game.Aborts - aborts, 1, 2);
    }

    [Fact]
    public void AskingForTheSameWayHomeAgainDoesNotStartTheAttemptsOver()
    {
        using var run = Trip(europe: true);
        run.Game.CharacterScreen = world =>
        {
            if (IsEuropean(world)) run.Game.World = world;
            else (run.Game.IsLoaded, run.Game.IsBusy) = (false, false);
        };
        // Every login ends where the character already was.
        run.Game.BringHome = _ => run.Game.IsLoaded = true;
        run.Controller.RunNow();
        for (var i = 0; i < 9000 && run.Controller.IsActive; i++) run.Tick(2);

        Assert.Equal(5, run.Game.BroughtHome.Count);
        Assert.Equal(ProcurementState.Halted, run.Controller.State);
        Assert.True(run.Controller.IsWaitingToReturnHome);
    }

    [Fact]
    public void AStopAtTheCharacterScreenLogsNobodyIn()
    {
        using var run = Trip(europe: true);
        run.Config.Current.EnableStockAutomation();
        run.Game.CharacterScreen = _ => { run.Game.IsLoaded = false; run.Game.IsBusy = true; };
        run.Controller.RunNow();
        for (var i = 0; i < 9000 && run.Game.IsLoaded; i++) run.Tick(2);
        run.Controller.Halt();
        for (var i = 0; i < 2000; i++) run.Tick(10);

        Assert.Empty(run.Game.BroughtHome);
        Assert.Equal(ProcurementState.Halted, run.Controller.State);
        Assert.True(run.Controller.RequiresManualRestart);
    }

    [Fact]
    public void AConnectionLostOnAnOrdinaryVisitIsNotAnsweredWithALogin()
    {
        // Who logs in again after a lost connection is the player's business. Only a journey
        // that logged the character out itself is finished.
        using var run = Trip();
        run.Controller.RunNow();
        for (var i = 0; i < 400 && run.Controller.State != ProcurementState.WaitingForWorld; i++)
        {
            run.Game.AutomaticWorldArrival = false;
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.WaitingForWorld, run.Controller.State);
        run.Game.IsLoaded = false;
        for (var i = 0; i < 2000; i++) run.Tick(10);
        Assert.Empty(run.Game.BroughtHome);
    }
}
