using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

public sealed class BargainSweepTests
{
    [Theory]
    [InlineData(97, 25u)]
    [InlineData(40, 99u)]
    public void SweepsThousandsOfPreferredUnitsBeyondTheOriginalPlanAndSaleSlotCap(int listings, uint quantity)
    {
        using var run = BulkRoute(listings, quantity);
        Complete(run);
        Assert.True(run.Controller.Plan.Orders.Count < listings);
        Assert.Equal(listings, run.Game.Purchases);
        Assert.Equal(listings * quantity, (uint)run.Game.Inventory);
        Assert.Equal((listings * quantity + 98) / 99, (uint)run.Controller.ResaleBagSlots);
        Assert.True(run.Controller.HoldingForResaleStock);
        Assert.Contains(run.Log.Messages, x => x.Contains("BARGAIN SWEEP COMPLETE"));
        Assert.Equal("Siren", run.Game.World);
        // Confirmed rows intentionally remain visible in this fake. They must not
        // be bought twice even when the loaded results still expose them, and the
        // sweep must reuse those results rather than researching between stacks.
        var searches = run.Game.Searches.Count(x => x.World == "Cactuar");
        Assert.True(searches < listings / 2,
            $"expected batching to cut searches well below {listings}; saw {searches}");
    }

    [Fact]
    public void SmallWalletBuysEveryAffordablePartStackAndPreservesTravelGil()
    {
        using var run = BulkRoute(97, 25);
        run.Game.Gil = 1_235_846;
        Complete(run);
        Assert.Equal(26, run.Game.Purchases);
        Assert.Equal(8048u, run.Game.Gil);
        Assert.True(run.Game.Gil >= run.Config.Current.ProcurementTravelReserve);
    }

    [Fact]
    public void ExistingStockCountsAgainstTheBulkDemandTarget()
    {
        using var run = BulkRoute(97, 25);
        // Already held stock is listed so the trip can start, while demand must
        // still include it. A 700/day market targets 4,900 total units.
        run.Repricing.ListedStock = [new(1, true, 4800, 49), new(999, false, 11, 11)];
        // A real batch of vacancies permits departure despite the healthy mix.
        run.Repricing.LastKnownFreeSaleSlots = 10;
        Complete(run);
        Assert.Equal(4, run.Game.Purchases);
        Assert.Equal(100, run.Game.Inventory);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(0)]
    public void ASweepLeavesRoomForWhatElseTheTripWasMadeFor(int openSlots)
    {
        using var run = PotionsAndMateria(potions: 40, openSlots);
        Complete(run);
        // The sweep fills every open slot and every spare one, and then some.
        Assert.True(run.Game.Bought.Count(x => x.Item == Popcorn) > openSlots + 12, Bought(run));
        // The one lot of materia that was chosen along with the potions is still bought after it.
        Assert.Equal(("Gilgamesh", Materia, 13u), run.Game.Bought[^1]);
        Assert.Single(run.Game.Bought, x => x.Item == Materia);
        Assert.DoesNotContain(run.Log.Messages, x => x.Contains("allowance is full"));
    }

    [Fact]
    public void ASweepLeavesTheGilForWhatElseTheTripWasMadeFor()
    {
        using var run = PotionsAndMateria(potions: 40, openSlots: 4, materiaPrice: 9_000);
        // Enough for thirteen stacks of potions, or for twelve and the materia.
        run.Game.Gil = 2_500_000;
        Complete(run);
        Assert.Equal(12, run.Game.Bought.Count(x => x.Item == Popcorn));
        Assert.Equal(("Gilgamesh", Materia, 13u), run.Game.Bought[^1]);
        Assert.Contains(run.Log.Messages, x => x.Contains("BARGAIN SWEEP COMPLETE") &&
            x.Contains("122,850 of it for 1 other planned purchase(s). What is left costs more than the gil it may use"));
        Assert.True(run.Game.Gil >= run.Config.Current.ProcurementTravelReserve);
    }

    [Fact]
    public void StockThatIsNoLongerWantedHoldsNoGilBack()
    {
        using var run = PotionsAndMateria(potions: 40, openSlots: 4, materiaPrice: 9_000);
        run.Game.Gil = 2_500_000;
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++)
        {
            // Its line is switched off while the trip is buying.
            if (run.Game.Bought.Count == 3)
                run.Config.Current.ProcurementRules.Single(x => x.ItemId == Materia).Enabled = false;
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(13, run.Game.Bought.Count(x => x.Item == Popcorn));
        Assert.Equal(13, run.Game.Bought.Count);
        // Nor is it worth the way there.
        Assert.Single(run.Game.Commands, x => x == "/li Gilgamesh");
    }

    [Fact]
    public void ASweepLeavesTheBagSpaceForWhatElseTheTripWasMadeFor()
    {
        using var run = PotionsAndMateria(potions: 40, openSlots: 4);
        var reserve = (uint)run.Config.Current.ProcurementInventoryReserve;
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++)
        {
            run.Game.FreeInventorySlots = (uint)Math.Max(0, reserve + 12 - run.Game.Bought.Count);
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        // Twelve places above the reserve: eleven for potions, and one kept for the materia.
        Assert.Equal(11, run.Game.Bought.Count(x => x.Item == Popcorn));
        Assert.Equal(("Gilgamesh", Materia, 13u), run.Game.Bought[^1]);
        Assert.Equal(reserve, run.Game.FreeInventorySlots);
    }

    [Theory]
    [InlineData(true, "inventory reserve was reached")]
    [InlineData(false, "Out of spendable gil")]
    public void TheTripTurnsForHomeOnceNothingElseFits(bool fullBags, string reason)
    {
        using var run = PotionsAndMateria(potions: 1, openSlots: 8);
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++)
        {
            if (run.Game.Bought.Count > 0 && fullBags)
                run.Game.FreeInventorySlots = (uint)run.Config.Current.ProcurementInventoryReserve;
            else if (run.Game.Bought.Count > 0)
                run.Game.Gil = run.Config.Current.ProcurementTravelReserve;
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal("Gilgamesh", Assert.Single(run.Game.Bought).World);
        Assert.Contains(run.Log.Messages, x => x.Contains(reason));
        // The other world was only seen while comparing.
        Assert.Single(run.Game.Commands, x => x == "/li Cactuar");
        Assert.Equal("Siren", run.Game.World);
    }

    [Fact]
    public void AWorldIsNotVisitedForStockASweepHasAlreadyCovered()
    {
        // The potions are cheapest on Cactuar, but the comparison only counts on what it saw
        // there. By the time the trip comes back to buy, enough has been put up for a week.
        using var run = PotionsAndMateria(potions: 3, openSlots: 8, materia: false);
        var board = run.Game.LiveProvider!;
        var scouted = false;
        run.Game.LiveProvider = (world, item) =>
        {
            if (item != Popcorn) return board(world, item);
            if (world == "Gilgamesh") return [.. Lots(item, 3, 1_810, 99, firstId: 500)];
            if (world != "Cactuar") return board(world, item);
            scouted |= run.Game.Bought.Count > 0;
            return [.. Lots(item, scouted ? 60 : 3, 1_799, 99)];
        };
        Complete(run);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("SKIPPED WORLD Gilgamesh: none of its 3 planned purchase(s) can still be made. " +
            "Popcorn: ") && x.Contains("days of stock are held already"));
        Assert.DoesNotContain(run.Game.Bought, x => x.World == "Gilgamesh");
        // Seen once while comparing, and not again.
        Assert.Single(run.Game.Commands, x => x == "/li Gilgamesh");
    }

    [Fact]
    public void NewlyAppearingCheapListingsAreSweptButTheHigherPriceTierIsLeftAlone()
    {
        using var run = BulkRoute(1, 25);
        run.Game.LiveProvider = (world, item) => world switch
        {
            "Siren" => [new(0, item, 9999, 9999, 2700, 99, true, 0)],
            "Cactuar" => [new(0, item, 1, 1, 1799, 25, true, 2248),
                .. (run.Game.Purchases > 0
                    ? new[] { new LivePurchaseListing(1, item, 2, 2, 1799, 99, true, 8905),
                        new LivePurchaseListing(2, item, 3, 3, 1900, 99, true, 9405) }
                    : [])],
            _ => [],
        };
        Complete(run);
        Assert.Equal(2, run.Game.Purchases);
        Assert.Equal(124, run.Game.Inventory);
    }

    [Fact]
    public void ActualBagReserveStopsTheSweep()
    {
        using var run = BulkRoute(97, 25);
        run.Controller.RunNow();
        for (var i = 0; i < 2000 && run.Controller.IsActive; i++)
        {
            if (run.Game.Purchases == 7)
                run.Game.FreeInventorySlots = (uint)run.Config.Current.ProcurementInventoryReserve;
            run.Tick(2);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Equal(7, run.Game.Purchases);
        Assert.Equal("Siren", run.Game.World);
    }

    [Theory]
    [InlineData("tax")]
    [InlineData("quality")]
    [InlineData("price")]
    public void RefreshedListingsMustStillPassTheLivePurchaseGuards(string change)
    {
        using var run = BulkRoute(97, 25);
        run.Game.LiveProvider = (world, item) => world switch
        {
            "Siren" => [new(0, item, 9999, 9999, 2700, 99, true, 0)],
            "Cactuar" => [new(0, item, 1, 1, 1799, 25, true, 2248),
                .. (run.Game.Purchases > 0 ? new[] { new LivePurchaseListing(1, item, 2, 2,
                    change == "price" ? 1900u : 1799u, 25, change != "quality",
                    change == "tax" ? 20_000u : 2248u) } : [])],
            _ => [],
        };
        Complete(run);
        Assert.Equal(1, run.Game.Purchases);
        Assert.Equal(25, run.Game.Inventory);
    }

    [Fact]
    public void BulkPurchasesRespectAnExplicitTripBudget()
    {
        using var run = BulkRoute(97, 25);
        run.Config.Current.ReinvestAvailableGil = false;
        run.Config.Current.ProcurementBudget = 200_000;
        Complete(run);
        Assert.Equal(4, run.Game.Purchases);
        Assert.InRange(run.Controller.Status.GilSpent, 1u, 200_000u);
    }

    [Fact]
    public void AnUncertainBulkPurchaseStopsWithoutSubmittingTheNextOne()
    {
        using var run = BulkRoute(97, 25);
        run.Game.AutomaticPurchaseConfirmation = false;
        run.Config.Current.UnattendedRecoveryEnabled = false;
        run.Controller.RunNow();
        for (var i = 0; i < 2000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.True(run.Controller.RequiresManualRestart);
        Assert.Equal(1, run.Game.Purchases);
        run.Tick(3600);
        Assert.Equal(1, run.Game.Purchases);
        Assert.False(run.Controller.HoldingForResaleStock);
    }

    [Fact]
    public void HomePriceExpiryCannotAuthorizeMoreBulkPurchases()
    {
        using var run = BulkRoute(97, 25);
        run.Controller.RunNow();
        var expired = false;
        for (var i = 0; i < 2000 && run.Controller.IsActive; i++)
        {
            if (!expired && run.Controller.Status.GilSpent > 0)
            {
                expired = true;
                run.Config.Current.HomePriceMaxAgeMinutes = 5;
                run.Tick(301); // expire the quote without tripping the 20-minute watchdog
            }
            else run.Tick(2);
        }
        Assert.True(expired);
        Assert.Equal(1, run.Game.Purchases);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
        Assert.Contains(run.Log.Messages, x => x.Contains("home reference expired"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void ExistingRelistingStockDoesNotBlockShoppingWithOpenShelves(bool preferred, bool liveTour)
    {
        using var run = BulkRoute(97, 25);
        run.Config.Current.EnableStockAutomation();
        run.Config.Current.ProcurementRules[0].PreferredStock = preferred;
        run.Config.Current.LiveWorldStockHuntEnabled = liveTour;
        run.Config.Current.ShoppingTripMinimumGil = 1_000_000;
        run.Config.Current.ShoppingTripMinimumFreeSaleSlots = 10;
        // Eleven stacks for thirteen slots: however much is waiting, some of them would stay empty.
        run.Repricing.LastKnownFreeSaleSlots = 13;
        run.Game.Inventory = 11 * 99;
        Assert.False(run.Controller.HoldingForResaleStock);
        Assert.False(run.Controller.HoldingForSaleSlots);
        Assert.Null(run.Controller.ShoppingWaitReason);
        run.Tick();
        Assert.True(run.Controller.IsActive);
        Assert.Equal(liveTour ? 0 : 1, run.Game.Scans);
    }

    [Theory]
    [InlineData(3, 1.5)]
    [InlineData(2, 2)]
    [InlineData(5, 5)]
    public void BulkCoverageMigrationPreservesCustomTargets(int oldDays, double expectedDays)
    {
        var config = new Configuration { Version = 43, ProcurementPreferredCoverageDays = oldDays,
            RepeatMinimumMinutes = 5, RepeatMaximumMinutes = 10 };
        config.Normalize();
        // The three days of old became seven, and those became one and a half in v50.
        Assert.Equal((decimal)expectedDays, config.ProcurementPreferredCoverageDays);
        // Later migrations may follow; this one only has to have run. The v46 one
        // that follows moves retainer passes to two minutes apart.
        Assert.True(config.Version >= 44);
        Assert.Equal(2, config.RepeatMinimumMinutes);
        Assert.Equal(2, config.RepeatMaximumMinutes);
    }

    [Fact]
    public void StartingStockAutomationUsesTwoMinuteUndercutChecks()
    {
        var config = new Configuration { RepeatMinimumMinutes = 10, RepeatMaximumMinutes = 20 };
        config.EnableStockAutomation();
        Assert.Equal(2, config.RepeatMinimumMinutes);
        Assert.Equal(2, config.RepeatMaximumMinutes);
    }

    private const uint Popcorn = 1, Materia = 300;

    /// <summary>
    /// A trip that found far more potions than it has slots for on Cactuar, and on Gilgamesh
    /// a single lot of materia at a fraction of its price at home.
    /// </summary>
    private static Route PotionsAndMateria(int potions, int openSlots, bool materia = true, uint materiaPrice = 700)
    {
        var run = BulkRoute(potions, 99);
        run.Config.Current.ProcurementRules.Add(new()
        {
            ItemId = Materia, ItemName = "Test Materia", AllowHighQuality = true, RequireHighQuality = true,
        });
        run.Repricing.LastKnownFreeSaleSlots = openSlots;
        run.Repricing.ListedStock = [new(999, false, (uint)(60 - openSlots), 60 - openSlots)];
        run.Game.FreeInventorySlots = 90;
        run.Game.DemandMarkets = [.. run.Game.DemandMarkets!, new(Materia, "Test Materia", [], Enumerable.Range(1, 3)
            .Select(i => new ProcurementSale(15_000, 100, true, DateTimeOffset.UtcNow.AddDays(-i))).ToArray(),
            HqSalesPerDay: 100m)];
        var board = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => (world, item) switch
        {
            ("Siren", Materia) => [new(0, item, 9998, 9998, 15_000, 13, true, 0)],
            ("Gilgamesh", Materia) when materia => [.. Lots(item, 1, materiaPrice, 13, firstId: 900)],
            (_, Materia) => [],
            _ => board(world, item),
        };
        return run;
    }

    private static IEnumerable<LivePurchaseListing> Lots(uint item, int count, uint price, uint quantity, ulong firstId = 1) =>
        Enumerable.Range(0, count).Select(i => new LivePurchaseListing(i, item, firstId + (ulong)i, firstId + (ulong)i,
            price, quantity, true, (uint)decimal.Floor(price * quantity * 0.05m)));

    private static string Bought(Route run) => string.Join(", ", run.Game.Bought.GroupBy(x => (x.World, x.Item))
        .Select(x => $"{x.Count()} x {x.Key.Item} on {x.Key.World}"));

    private static Route BulkRoute(int listings, uint quantity)
    {
        var run = new Route(priority: true);
        var config = run.Config.Current;
        config.ContinueShoppingWhenStocked = true;
        // A week of stock whatever the margin, so that nothing but the sweep is looked at.
        (config.ProcurementPreferredCoverageDays, config.ProcurementMarginPointsPerDay) = (7m, 0m);
        config.ProcurementRules[0].PreferredStock = true;
        config.ProcurementRules[0].BagReserveQuantity = 0;
        run.Repricing.LastKnownFreeSaleSlots = 0;
        run.Repricing.ListedStock = [new(999, false, 60, 60)];
        run.Game.Gil = 10_000_000;
        run.Game.AutomaticWorldArrival = run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.DemandMarkets = [new(1, "Popcorn", [], Enumerable.Range(1, 3)
            .Select(i => new ProcurementSale(2700, 700, true, DateTimeOffset.UtcNow.AddDays(-i))).ToArray(),
            HqSalesPerDay: 700m)];
        run.Game.LiveProvider = (world, item) => world switch
        {
            "Siren" => [new(0, item, 9999, 9999, 2700, 99, true, 0)],
            "Cactuar" => Enumerable.Range(1, listings).Select(i => new LivePurchaseListing(i - 1, item,
                (ulong)i, (ulong)i, 1799, quantity, true, (uint)decimal.Floor(1799 * quantity * 0.05m))).ToArray(),
            _ => [],
        };
        return run;
    }

    private static void Complete(Route run)
    {
        run.Controller.RunNow();
        for (var i = 0; i < 2000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
    }
}
