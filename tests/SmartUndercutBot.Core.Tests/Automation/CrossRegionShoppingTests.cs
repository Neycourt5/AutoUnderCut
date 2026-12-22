using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// North America &lt;-&gt; Europe data center travel opened on 1 December 2026. The
/// circuit, the hints and the travel calls all assumed the 32 North American worlds.
/// </summary>
public sealed class CrossRegionShoppingTests
{
    private static Route Europe()
    {
        var run = new Route(priority: true);
        run.Config.Current.CrossRegionShoppingEnabled = true;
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

    [Fact]
    public void TheCircuitPricesEuropeAfterEveryNorthAmericanWorld()
    {
        using var run = Europe();
        Run(run);

        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        var visited = run.Game.Searches.Select(x => x.World).Distinct().ToList();
        // 31 away worlds at home, 16 in Europe, and the home board.
        Assert.Equal(48, visited.Count);
        var firstEuropean = visited.FindIndex(w => WorldDirectory.Default.RegionOf(w) == WorldDirectory.Europe);
        Assert.All(visited.Skip(firstEuropean).Where(w => w != "Siren"),
            w => Assert.Equal(WorldDirectory.Europe, WorldDirectory.Default.RegionOf(w)));
        Assert.Equal(31, visited.Take(firstEuropean).Count(w => w != "Siren"));
        Assert.Equal("Siren", run.Game.World);
        // Both regions' cached hints were asked for.
        Assert.Contains(WorldDirectory.NorthAmerica, run.Game.HintScopes);
        Assert.Contains(WorldDirectory.Europe, run.Game.HintScopes);
    }

    [Fact]
    public void EuropeanTravelGoesThroughTheGatewayCallAsADataCenterTransfer()
    {
        // Lifestream's chat command only knows the home region's worlds. The
        // gateway call takes any world, and has to be told when the hop leaves the
        // region so it goes out through character selection.
        using var run = Europe();
        Run(run);

        var european = run.Game.GatewayRequests
            .Where(x => WorldDirectory.Default.RegionOf(x.World) == WorldDirectory.Europe).ToList();
        Assert.Equal(16, european.Select(x => x.World).Distinct().Count());
        // Into Europe: a transfer that logs the character out.
        Assert.True(european[0].CrossDataCenter);
        // Between Chaos and Light, as inside either: an ordinary world visit. Patch 7.58
        // ended transfers within a region, so asking for one would only strand the character.
        Assert.Equal(15, european.Skip(1).Count(x => !x.CrossDataCenter));
        Assert.Equal(16, european.Count);
        // Coming home from Europe is a data center transfer too.
        var home = run.Game.GatewayRequests.Last();
        Assert.Equal(("Siren", true), (home.World, home.CrossDataCenter));
        Assert.Equal(WorldDirectory.Europe, WorldDirectory.Default.RegionOf(home.From));
        Assert.DoesNotContain(run.Game.Commands, c => c.StartsWith("/li ") && c != "/li mb" &&
            WorldDirectory.Default.RegionOf(c[4..]) == WorldDirectory.Europe);
    }

    [Fact]
    public void WhenEuropeWillNotLoadItIsDroppedAfterTwoTriesAndHomeShoppingCarriesOn()
    {
        using var run = Europe();
        foreach (var world in WorldDirectory.Default.DataCenters
                     .Where(dc => dc.Region == WorldDirectory.Europe).SelectMany(dc => dc.Worlds))
            run.Game.CongestedWorlds.Add(world);
        Run(run);

        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        // Every North American world was still priced.
        Assert.Equal(32, run.Game.Searches.Select(x => x.World).Distinct().Count());
        // Two attempts, not sixteen ten-minute timeouts and not the six-in-a-row
        // limit that would have ended the trip.
        var attempts = run.Game.GatewayRequests
            .Where(x => WorldDirectory.Default.RegionOf(x.World) == WorldDirectory.Europe).ToList();
        Assert.Equal(2, attempts.Count);
        Assert.Contains(run.Log.Messages, m => m.StartsWith("CROSS-REGION TRAVEL UNAVAILABLE"));
        Assert.DoesNotContain(run.Log.Messages, m => m.Contains("worlds in a row could not be travelled to"));
        Assert.False(run.Controller.CrossRegionShoppingActive);
        Assert.NotNull(run.Controller.CrossRegionRetryAt);
        Assert.Equal("Siren", run.Game.World);
    }

    [Fact]
    public void ADroppedRegionIsLeftOutOfTheNextTripAndTriedAgainAfterTheRetryHours()
    {
        using var run = Europe();
        run.Config.Current.CrossRegionRetryHours = 6;
        foreach (var world in WorldDirectory.Default.DataCenters
                     .Where(dc => dc.Region == WorldDirectory.Europe).SelectMany(dc => dc.Worlds))
            run.Game.CongestedWorlds.Add(world);
        Run(run);
        Assert.False(run.Controller.CrossRegionShoppingActive);

        // The next trip does not go near Europe, or ask for its hints.
        run.Game.GatewayRequests.Clear();
        run.Game.HintScopes.Clear();
        run.Repricing.IsActive = false;
        run.Tick(60 * 60);
        Run(run);
        Assert.DoesNotContain(run.Game.GatewayRequests,
            x => WorldDirectory.Default.RegionOf(x.World) == WorldDirectory.Europe);
        Assert.DoesNotContain(WorldDirectory.Europe, run.Game.HintScopes);

        // Six hours on, travel works again and Europe is back in the circuit.
        run.Game.CongestedWorlds.Clear();
        run.Game.GatewayRequests.Clear();
        run.Repricing.IsActive = false;
        run.Tick(6 * 60 * 60);
        Assert.True(run.Controller.CrossRegionShoppingActive);
        Assert.Null(run.Controller.CrossRegionRetryAt);
        Run(run);
        Assert.Contains(run.Game.GatewayRequests,
            x => WorldDirectory.Default.RegionOf(x.World) == WorldDirectory.Europe);
    }

    [Fact]
    public void WithTheSettingOffNothingEuropeanIsPricedOrVisited()
    {
        using var run = Europe();
        run.Config.Current.CrossRegionShoppingEnabled = false;
        Run(run);

        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(32, run.Game.Searches.Select(x => x.World).Distinct().Count());
        Assert.DoesNotContain(WorldDirectory.Europe, run.Game.HintScopes);
        Assert.DoesNotContain(run.Game.GatewayRequests,
            x => WorldDirectory.Default.RegionOf(x.World) == WorldDirectory.Europe);
    }

    private static bool European(string world) => WorldDirectory.Default.RegionOf(world) == WorldDirectory.Europe;

    [Fact]
    public void PricesRememberedInEuropeAreNotBoughtOnceTheSettingIsTurnedOff()
    {
        // Trip one prices two European worlds but cannot afford them. The readings
        // stay in memory for a day; the setting is then switched off.
        using var run = Europe();
        run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.Gil = 30_000;
        run.Game.LiveProvider = (world, item) => world switch
        {
            "Siren" => [new(0, item, 11, 21, 2_000, 99, true, 0)],
            "Cerberus" => [new(0, item, 10, 20, 1_000, 20, true, 50)],
            "Lich" => [new(0, item, 12, 22, 1_000, 20, true, 50)],
            _ => [],
        };
        Run(run, 20_000);
        Assert.Contains(run.Game.Searches, x => European(x.World));

        run.Config.Current.CrossRegionShoppingEnabled = false;
        run.Game.Gil = 1_000_000;
        var boughtBefore = run.Game.Bought.Count;
        run.Game.GatewayRequests.Clear();
        run.Repricing.IsActive = false;
        run.Tick(60 * 60);
        Run(run, 20_000);

        Assert.DoesNotContain(run.Game.GatewayRequests, x => European(x.World));
        Assert.DoesNotContain(run.Game.Bought.Skip(boughtBefore), x => European(x.World));
        Assert.Equal("Siren", run.Game.World);
    }

    [Fact]
    public void BusyHomeRegionWorldsRetriedFromEuropeDoNotCloseEurope()
    {
        // Two congested North American worlds are put back at the end of the
        // circuit, which is after Europe. Failing again from there is about them.
        using var run = Europe();
        run.Game.CongestedWorlds.Add("Balmung");
        run.Game.CongestedWorlds.Add("Mateus");
        Run(run, 20_000);

        Assert.True(run.Controller.CrossRegionShoppingActive);
        Assert.DoesNotContain(run.Log.Messages, x => x.Contains("CROSS-REGION TRAVEL UNAVAILABLE"));
        Assert.Equal(16, run.Game.Searches.Select(x => x.World).Distinct().Count(European));
        Assert.Equal("Siren", run.Game.World);
    }

    [Fact]
    public void TwoFailedEuropeanVisitsCloseEuropeAndNothingEuropeanIsTriedAfterwards()
    {
        using var run = Europe();
        foreach (var world in WorldDirectory.Default.ShoppingWorlds("Siren", true).Where(European))
            run.Game.CongestedWorlds.Add(world);
        Run(run, 20_000);

        Assert.False(run.Controller.CrossRegionShoppingActive);
        Assert.Equal(2, run.Game.GatewayRequests.Count(x => European(x.World)));
        Assert.Equal("Siren", run.Game.World);
    }

    [Fact]
    public void AHomeRegionStopBetweenTwoFailedEuropeanStopsDoesNotResetTheCount()
    {
        // Europe stops loading once the circuit has been priced. Cerberus fails, is put
        // off until after Cactuar, and fails again.
        using var run = Europe();
        run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.Gil = 1_000_000;
        run.Game.LiveProvider = (world, item) => world switch
        {
            "Siren" => [new(0, item, 11, 21, 2_000, 99, true, 0)],
            "Cerberus" => [new(0, item, 10, 20, 900, 20, true, 45)],
            "Cactuar" => [new(0, item, 13, 23, 1_000, 20, true, 50)],
            _ => [],
        };
        run.Controller.RunNow();
        var europeClosed = false;
        for (var i = 0; i < 40_000 && run.Controller.IsActive; i++)
        {
            if (!europeClosed && run.Controller.State == ProcurementState.WaitingBeforeWorldTravel &&
                run.Log.Messages.Any(x => x.Contains("SCOUT COMPARISON")))
            {
                europeClosed = true;
                foreach (var world in WorldDirectory.Default.ShoppingWorlds("Siren", true).Where(European))
                    run.Game.CongestedWorlds.Add(world);
            }
            run.Tick(2);
        }

        Assert.True(europeClosed);
        var stops = run.Log.Messages.Where(x => x.StartsWith("SKIPPED WORLD") || x.StartsWith("PURCHASED") ||
            x.Contains("tried once more after the other worlds")).ToArray();
        Assert.True(stops.Length == 3 && stops[0].Contains("Cerberus") && stops[1].Contains("Cactuar") &&
            stops[2].Contains("Cerberus"), string.Join(" | ", stops));
        Assert.False(run.Controller.CrossRegionShoppingActive);
        Assert.Equal("Siren", run.Game.World);
    }

    [Fact]
    public void BuyingFinishesTheOtherRegionBeforeItComesBack()
    {
        // By profit alone the character would cross the ocean three times.
        using var run = Europe();
        run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.Gil = 1_000_000;
        run.Game.LiveProvider = (world, item) => world switch
        {
            "Siren" => [new(0, item, 11, 21, 2_000, 99, true, 0)],
            "Cerberus" => [new(0, item, 10, 20, 900, 20, true, 45)],
            "Cactuar" => [new(0, item, 13, 23, 1_000, 20, true, 50)],
            "Lich" => [new(0, item, 12, 22, 1_100, 20, true, 55)],
            _ => [],
        };
        run.Controller.RunNow();
        for (var i = 0; i < 40_000 && run.Controller.IsActive; i++) run.Tick(2);

        var bought = run.Log.Messages.Where(x => x.StartsWith("PURCHASED")).ToArray();
        Assert.Equal(3, bought.Length);
        Assert.Contains("Cactuar", bought[2]);
        Assert.Equal("Siren", run.Game.World);
        Assert.True(run.Controller.CrossRegionShoppingActive);
    }
}
