using FFXIVClientStructs.FFXIV.Client.Game;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// Lines the plugin adds by itself, and what the player says about them: what is already
/// in the bags stays there, a removed line stays removed, and an end of season holds.
/// </summary>
public sealed class LineProtectionTests
{
    private static ProcurementRule Added(uint id = 42) => new()
    {
        ItemId = id, ItemName = "Discovered Stew", ListFromBags = true, BagReserveQuantity = 0, ReserveHeldUnits = true,
        AllowHighQuality = true, Consumable = true, DiscoveredAutomatically = true,
    };

    [Fact]
    public void WhatWasInTheBagsWhenALineWasAddedIsNotSold()
    {
        using var run = new Route();
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, 42, "Discovered Stew", 40, true, 99));
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 2, 42, "Discovered Stew", 25, false, 99));
        var rule = Added();
        run.Config.Current.ProcurementRules.Add(rule);
        Assert.False(ResaleStockPolicy.CanListFromBags(rule, rule.ItemName, true));

        run.Tick(1);

        // Both qualities are the player's own supply.
        Assert.Equal((65u, false), (rule.BagReserveQuantity, rule.ReserveHeldUnits));
        Assert.Contains(run.Log.Messages, x => x.Contains("KEPT FOR YOU") && x.Contains("65"));
        Assert.True(ResaleStockPolicy.CanListFromBags(rule, rule.ItemName, true));

        // Stock bought later is not mistaken for it.
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 3, 42, "Discovered Stew", 99, true, 99));
        run.Tick(5);
        Assert.Equal(65u, rule.BagReserveQuantity);
    }

    [Fact]
    public void WhatALineKeepsFromNowOnIsNotListedFromAnEarlierSearch()
    {
        // Food goes up without a line of its own too, and a search had left some of it ready for the next slot.
        using var run = new Route();
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, 42, "Discovered Stew", 40, true, 99));
        run.Ledger.QueueExistingStock(42, "Discovered Stew", 20, 1_000, 20, true, 0);
        run.Ledger.QueueExistingStock(43, "Another Stew", 20, 1_000, 20, true, 0);
        run.Config.Current.ProcurementRules.Add(Added());
        run.Tick(1);
        Assert.Equal(43u, Assert.Single(run.Ledger.Snapshot()).ItemId);
    }

    [Fact]
    public void NothingIsAssumedAboutBagsThatCannotBeReadYet()
    {
        using var run = new Route();
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, 42, "Discovered Stew", 40, true, 99));
        run.Game.IsLoaded = false;
        var rule = Added();
        run.Config.Current.ProcurementRules.Add(rule);
        run.Tick(5);
        Assert.True(rule.ReserveHeldUnits);
        run.Game.IsLoaded = true;
        run.Tick(5);
        Assert.Equal((40u, false), (rule.BagReserveQuantity, rule.ReserveHeldUnits));
    }

    [Fact]
    public void ALineThePlayerHoldsNothingOfKeepsNothingBack()
    {
        using var run = new Route();
        var rule = Added();
        run.Config.Current.ProcurementRules.Add(rule);
        run.Tick(1);
        Assert.Equal((0u, false), (rule.BagReserveQuantity, rule.ReserveHeldUnits));
        Assert.DoesNotContain(run.Log.Messages, x => x.Contains("KEPT FOR YOU"));
    }

    [Fact]
    public void NoFoodIsBoughtInTheLastDaysOfItsSeason()
    {
        using var run = Remembering();
        Assert.Equal("Gilgamesh", Assert.Single(run.Controller.TripTargets()).World);
        run.Config.Current.ConsumableSeasonEnds = run.Now.UtcDateTime.AddDays(30);
        run.Tick(61); // the choice of trip is worked out once a minute
        Assert.Single(run.Controller.TripTargets());
        run.Config.Current.ConsumableSeasonEnds = run.Now.UtcDateTime.AddDays(2);
        run.Tick(61);
        Assert.Empty(run.Controller.TripTargets());
    }

    [Fact]
    public void ListingsGrowWithTheStockAndStopAtTheGoalThePlayerSet()
    {
        using var run = Remembering();
        run.Config.Current.ProcurementRules.Add(new()
        {
            ItemId = 5, ItemName = "Reagent", TargetStackSize = 99, ListByValue = true, AllowHighQuality = false,
        });
        run.Memory!.RecordHome(new HomeMarketSnapshot(5, false, PriceSource.Universalis, run.Now, 10_000, 5, 495, 100m, 3m, 10_000, 40));
        // Nothing owned and every slot open: small listings, which most buyers take.
        Assert.Equal(5, run.Controller.ListingUnits(5, false, "Reagent", 10_000));

        // Twelve million on sixty slots, none of them open.
        run.Repricing.LastKnownFreeSaleSlots = 0;
        run.Repricing.ListedStock = [new(5, false, 1_200, 60)];
        run.Tick(61);
        Assert.Equal(200_000u, run.Controller.ListingValueTarget);
        Assert.Equal(20, run.Controller.ListingUnits(5, false, "Reagent", 10_000));

        run.Config.Current.ListingValueGoal = 150_000;
        Assert.Equal(15, run.Controller.ListingUnits(5, false, "Reagent", 10_000));
        // A goal under the usual minimum used to be ignored.
        run.Config.Current.ListingValueGoal = 30_000;
        Assert.Equal(3, run.Controller.ListingUnits(5, false, "Reagent", 10_000));
    }

    [Fact]
    public void ARemovedDiscoveryStaysRemovedUntilThePlayerPicksIt()
    {
        var (discovery, config, _) = Discovery();
        discovery.Offer([Added()]);
        discovery.ApplyPendingDiscoveries();
        discovery.Remove(Assert.Single(config.Current.ProcurementRules));

        discovery.Offer([Added()]);
        discovery.ApplyPendingDiscoveries();
        Assert.Empty(config.Current.ProcurementRules);

        discovery.Trade(Candidate(42, hq: true));
        var rule = Assert.Single(config.Current.ProcurementRules);
        Assert.False(rule.DiscoveredAutomatically);
        Assert.True(rule.ReserveHeldUnits);
        Assert.Empty(config.Current.DismissedDiscoveries);
    }

    [Fact]
    public void ALineThePlayerPickedIsNotRetiredByTheScan()
    {
        var (discovery, config, _) = Discovery();
        discovery.Trade(Candidate(42, hq: true));
        for (var i = 0; i < 5; i++)
        {
            discovery.Offer([]);
            discovery.ApplyPendingDiscoveries();
        }
        Assert.False(Assert.Single(config.Current.ProcurementRules).LiquidateOnly);
    }

    [Fact]
    public void ALineThatWasOnlySoldOffIsBoughtAgainWithItsReserveUntouched()
    {
        var (discovery, config, _) = Discovery();
        config.Current.ProcurementRules.Add(new()
        {
            ItemId = 43, ItemName = "Everkeep Resin", LiquidateOnly = true, TargetStackSize = 20, MaximumSaleSlots = 5,
            ListFromBags = true, BagReserveQuantity = 30,
        });
        Assert.Contains("traded from now on", discovery.Trade(Candidate(43)));
        var rule = Assert.Single(config.Current.ProcurementRules);
        Assert.Equal((false, 99, true, 30u, false), (rule.LiquidateOnly, rule.TargetStackSize, rule.ListByValue,
            rule.BagReserveQuantity, rule.ReserveHeldUnits));
        Assert.Contains("already traded", discovery.Trade(Candidate(43)));
    }

    [Fact]
    public void ASteadyLineCanBecomeALineOfThePlayersOwnOrBeRemovedForGood()
    {
        var (discovery, config, _) = Discovery();
        ProcurementRule Steady() => new()
        {
            ItemId = 43, ItemName = "Everkeep Resin", Steady = true, PlanPrice = 9_000, PlanPriceAt = DateTimeOffset.UtcNow,
            TargetStackSize = 99, ListingStackSize = 5, ListByValue = true, MaximumSaleSlots = 1, BagReserveQuantity = 2,
        };
        config.Current.ProcurementRules.Add(Steady());
        Assert.Contains("traded from now on", discovery.Trade(Candidate(43)));
        // No plan price is left that would cap what it is thought to bring, and its reserve stays.
        var rule = Assert.Single(config.Current.ProcurementRules);
        Assert.Equal((false, 0u, null, 2u), (rule.Steady, rule.PlanPrice, rule.PlanPriceAt, rule.BagReserveQuantity));
        Assert.True(config.Current.MayBuy(rule, DateTimeOffset.UtcNow));

        config.Current.ProcurementRules[0] = Steady();
        discovery.Remove(config.Current.ProcurementRules[0]);
        Assert.Empty(config.Current.ProcurementRules);
        Assert.Contains(43u, config.Current.DismissedDiscoveries);
    }

    [Fact]
    public void SomethingThatCannotBeStockedIsRefusedWithAReason()
    {
        var (discovery, config, _) = Discovery();
        Assert.Contains("cannot be stocked", discovery.Trade(Candidate(44))); // unique
        Assert.Contains("cannot be stocked", discovery.Trade(Candidate(99))); // unknown
        Assert.Contains("cannot be stocked", discovery.Trade(Candidate(42))); // normal quality of a food
        Assert.Empty(config.Current.ProcurementRules);
    }

    private static MarketCandidate Candidate(uint id, bool hq = false) => new(id, $"Item {id}", hq, "Reagents", 300m, 12m,
        2_000, 1_000, "Cactuar", "", PriceSource.Saddlebag, DateTimeOffset.UtcNow);

    private static (MarketDiscoveryService Discovery, ConfigurationService Config, AutomationLog Log) Discovery()
    {
        var config = new ConfigurationService();
        config.Current.ProcurementRules.Clear();
        var log = new AutomationLog();
        return (new MarketDiscoveryService(new NoStatistics(), id => id switch
        {
            42 => new(id, "Discovered Stew", true, true, true, 999, "Meals"),
            43 => new(id, "Everkeep Resin", true, false, false, 999, "Reagents"),
            44 => new(id, "Timeworn Map", true, false, false, 1, "Miscellany", true),
            _ => null,
        }, config, log), config, log);
    }

    private sealed class NoStatistics : IMarketStatisticsProvider
    {
        public string Name => "None";
        public bool IsEnabled => false;
        public Task<IReadOnlyList<MarketStatistic>> GetStatisticsAsync(
            IReadOnlyList<uint> itemIds, string scope, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MarketStatistic>>([]);
    }

    private static Route Remembering()
    {
        var memory = new PriceMemory();
        var run = new Route(priority: true, memory: memory);
        run.Config.Current.TargetedTripsEnabled = true;
        run.Config.Current.ProcurementRules.Single(x => x.ItemId == 1).PreferredStock = true;
        run.Config.Current.LastFullCircuitAt = run.Now.AddHours(-1);
        memory.RecordWorld(new WorldPriceSnapshot("Gilgamesh", 1, true, PriceSource.Universalis, run.Now, 1, 99,
            [new RememberedListing(0, 0, 1_000, 99)]));
        memory.RecordHome(new HomeMarketSnapshot(1, true, PriceSource.Universalis, run.Now, 2_000, 5, 495, 100m, 3m, 2_000, 99));
        return run;
    }
}
