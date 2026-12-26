using FFXIVClientStructs.FFXIV.Client.Game;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>Slow but steady goods on a real trip, and stock the player chose to be rid of.</summary>
public sealed class SteadyGoodsTripTests
{
    private const uint Mount = 7;

    [Fact]
    public void ASteadyLineIsLookedForOnlyWhereItIsCheapAndOnePieceIsBought()
    {
        using var run = Trading();
        Complete(run);

        Assert.Equal(("Gilgamesh", Mount, 1u), Assert.Single(run.Game.Bought, x => x.Item == Mount));
        // Home first, for the price it is judged on. Behemoth is visited for the popcorn alone.
        Assert.Equal(["Gilgamesh", "Siren"], run.Game.Searches.Where(x => x.Item == Mount).Select(x => x.World).Distinct().Order());
        Assert.Contains(("Behemoth", 1u), run.Game.Searches);
        Assert.Equal(1u, run.Config.Current.PerItemRules[Mount].CostBasisUnits);
        Assert.True(run.Controller.Holds(Mount));
    }

    [Fact]
    public void BagsFullOfOtherStockDoNotKeepASteadyLineOut()
    {
        using var run = Trading();
        run.Config.Current.ContinueShoppingWhenStocked = true;
        run.Repricing.LastKnownFreeSaleSlots = 0;
        run.Repricing.ListedStock = [new(1, true, 20 * 99, 20)];
        run.Game.Inventory = 30 * 99;
        Complete(run);

        Assert.Single(run.Game.Bought, x => x.Item == Mount);
    }

    [Theory]
    [InlineData(1_000_000u, 1)]
    // 5,000,000 gil and this piece: a quarter of it all is less than the piece cost.
    [InlineData(1_700_000u, 0)]
    public void OneTripAfterAnotherLeavesThreeQuartersToTheOtherGoods(uint paid, int bought)
    {
        const uint held = 98;
        using var run = Trading();
        run.Config.Current.ProcurementRules.Add(new() { ItemId = held, ItemName = "Held Mount", Steady = true, LiquidateOnly = true, TargetStackSize = 1 });
        run.Config.Current.PerItemRules[held] = new() { CostBasis = paid, CostBasisUnits = 1 };
        run.Repricing.ListedStock = [new(held, false, 1, 1)];
        var gates = run.Config.Current.PortfolioGates;
        Assert.Equal(((ulong)paid, (ulong)paid), (gates.StockCost, gates.SteadyCost));

        Complete(run);
        Assert.Equal(bought, run.Game.Bought.Count(x => x.Item == Mount));
        Assert.Contains(run.Game.Bought, x => x.Item == 1);
    }

    [Theory]
    [InlineData(14, 0, 0, 1)]
    [InlineData(15, 0, 0, 0)]
    // Bought and not listed yet, of lines that have stopped passing meanwhile.
    [InlineData(10, 4, 0, 1)]
    [InlineData(10, 5, 0, 0)]
    // More stock than sale slots, waiting in the bags, makes no room for more of them.
    [InlineData(14, 0, 60, 1)]
    [InlineData(15, 0, 60, 0)]
    public void WhatIsHeldCountsTowardsTheListingsOfSteadyGoods(int alreadyListed, int waiting, int otherListings, int bought)
    {
        using var run = Trading();
        run.Config.Current.ContinueShoppingWhenStocked = true;
        run.Config.Current.MatchSaleSlotsToRetainers = false;
        run.Config.Current.ProcurementTargetSaleSlots = 60;
        var held = Enumerable.Range(200, alreadyListed + waiting).Select(x => (uint)x).ToArray();
        foreach (var item in held)
        {
            run.Config.Current.ProcurementRules.Add(new() { ItemId = item, ItemName = $"Held {item}", Steady = true, LiquidateOnly = true, TargetStackSize = 1 });
            run.Config.Current.PerItemRules[item] = new() { CostBasis = 1, CostBasisUnits = 1 };
        }
        run.Repricing.ListedStock = held.Take(alreadyListed).Select(x => new StockExposure(x, false, 1, 1)).ToArray();
        foreach (var item in held.Skip(alreadyListed))
            run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, (ushort)(item - 100), item, $"Held {item}", 1, false, 1));
        for (var i = 0; i < otherListings; i++)
        {
            var item = (uint)(300 + i);
            run.Config.Current.ProcurementRules.Add(new() { ItemId = item, ItemName = $"Waiting {item}", TargetStackSize = 1, AllowHighQuality = false });
            run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, (ushort)i, item, $"Waiting {item}", 1, false, 1));
        }

        var summary = run.Controller.PortfolioSummary;
        Assert.Equal((alreadyListed + waiting, 15), (summary.SteadySlots, summary.SteadyCap));
        Assert.Equal(otherListings, summary.CoreSlots + summary.SecondarySlots + summary.OpportunisticSlots);
        Complete(run);
        Assert.Equal(bought, run.Game.Bought.Count(x => x.Item == Mount));
        if (otherListings == 0)
            Assert.Contains(run.Game.Bought, x => x.Item == 1);
    }

    [Fact]
    public void SlowStockWaitingInTheBagsLeavesTheOtherGoodsTheirRoom()
    {
        const uint stone = 8;
        using var run = Trading();
        run.Config.Current.ContinueShoppingWhenStocked = true;
        run.Config.Current.ProcurementRules.Add(new()
        {
            ItemId = stone, ItemName = "Steady Stone", Steady = true, PlanPrice = 70_000, PlanPriceAt = run.Now, TargetStackSize = 99,
            ListingStackSize = 20, MaximumSaleSlots = 1, MinimumWeeklyUnitsSold = 0, ListByValue = true, ListFromBags = true,
        });
        run.Config.Current.PerItemRules[stone] = new() { CostBasis = 50_000, CostBasisUnits = 60 };
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, stone, "Steady Stone", 40, false, 99));
        // One listing of it is up and two more wait: two million gil in the bags, and full retainers.
        run.Repricing.LastKnownFreeSaleSlots = 0;
        run.Repricing.ListedStock = [new(stone, false, 20, 1), new(99, false, 19, 19)];
        Assert.Equal((0, 0), (run.Controller.ResaleBagSlots, run.Controller.ListableBagSlots));

        Complete(run);
        Assert.Contains(run.Game.Bought, x => x.Item == 1);
        // Once the listed one is sold it takes one of the open slots, not two.
        run.Repricing.ListedStock = [];
        Assert.Equal(1, run.Controller.ListableBagSlots - run.Controller.ResaleBagSlots);
    }

    [Fact]
    public void ADearerBoardAtHomeDoesNotRaiseWhatIsPaid()
    {
        // Siren asks 900,000 today, but the plan counts on 500,000: 420,000 is too much.
        using var run = Trading(mountPrice: 420_000, homePrice: 900_000);
        Complete(run);
        Assert.DoesNotContain(run.Game.Bought, x => x.Item == Mount);
        Assert.Contains(run.Game.Bought, x => x.Item == 1);
    }

    [Fact]
    public void ABoardThatTurnsOutDearerThanRememberedIsLeftAlone()
    {
        using var run = Trading();
        run.Game.LiveProvider = Boards(mountPrice: 450_000, homePrice: 500_000);
        Complete(run);
        Assert.Contains(("Gilgamesh", Mount), run.Game.Searches);
        Assert.DoesNotContain(run.Game.Bought, x => x.Item == Mount);
    }

    [Fact]
    public void ASecondPieceIsNotBoughtWhileOneIsListed()
    {
        using var run = Trading();
        run.Repricing.ListedStock = [new(Mount, false, 1, 1, PortfolioTier.Steady)];
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        Complete(run);
        Assert.DoesNotContain(run.Game.Bought, x => x.Item == Mount);
    }

    [Fact]
    public void AfterTheLastDayNothingSlowIsBought()
    {
        using var run = Trading();
        run.Config.Current.SteadyGoodsBuyUntil = run.Now.LocalDateTime.Date;
        Complete(run);
        Assert.DoesNotContain(run.Game.Searches, x => x.Item == Mount);
        Assert.Contains(run.Game.Bought, x => x.Item == 1);
    }

    [Fact]
    public void TheTopGradesOfMateriaStopOnTheSameDayThoughSlowGoodsAreOff()
    {
        var config = new Configuration { SteadyGoodsEnabled = false, SteadyGoodsBuyUntil = new DateTime(2027, 2, 2) };
        ProcurementRule Line(string name) => new() { ItemId = 1, ItemName = name };
        DateTimeOffset At(int month, int day) => new(new DateTime(2027, month, day, 12, 0, 0, DateTimeKind.Local));

        Assert.True(config.MayBuy(Line("Savage Might Materia XII"), At(2, 1)));
        Assert.False(config.MayBuy(Line("Savage Might Materia XII"), At(2, 2)));
        Assert.False(config.MayBuy(Line("Savage Might Materia XI"), At(3, 1)));
        // Nothing else has such a day.
        Assert.True(config.MayBuy(Line("Savage Might Materia X"), At(3, 1)));
        Assert.True(config.MayBuy(Line("Caramel Popcorn"), At(3, 1)));
        config.SteadyGoodsBuyUntil = null;
        Assert.True(config.MayBuy(Line("Savage Might Materia XII"), At(3, 1)));
    }

    [Theory]
    // Two, because midnight may pass during the trip.
    [InlineData(2, true)]
    [InlineData(0, false)]
    public void AfterTheLastDayATripBuysNoMateriaOfTheTopGrades(int daysLeft, bool buys)
    {
        using var run = Trading();
        run.Config.Current.SteadyGoodsBuyUntil = run.Now.LocalDateTime.Date.AddDays(daysLeft);
        // The harness trades item 1 in high quality; only its name makes it materia here.
        run.Config.Current.ProcurementRules.Single(x => x.ItemId == 1).ItemName = "Savage Might Materia XII";
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(buys, run.Game.Bought.Any(x => x.Item == 1));
    }

    [Fact]
    public void OnlyWhatThePluginBoughtIsEverForSale()
    {
        using var run = Trading();
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        run.Repricing.ListedStock = [new(Mount, false, 1, 1, PortfolioTier.Steady)];
        Assert.Equal(0u, run.Controller.BoughtUnitsNotListed(Mount));
        // The player comes by one while playing. It is not the one that is listed.
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 1, false, 1));
        run.Tick(2);
        var rule = run.Config.Current.ProcurementRules.Single(x => x.ItemId == Mount);
        Assert.Equal(1u, Kept(rule));
        Assert.Contains(run.Log.Messages, x => x.Contains("KEPT FOR YOU") && x.Contains("Steady Mount"));

        // The listed one sells. The next full check settles it, and nothing is left to sell.
        run.Repricing.ListedStock = [];
        run.Repricing.LastFullCheckAt = run.Now;
        run.Tick(2);
        Assert.Equal(0u, run.Config.Current.PerItemRules[Mount].CostBasisUnits);
        Assert.Equal(0u, run.Controller.BoughtUnitsNotListed(Mount));
        Assert.Equal(1u, Kept(rule));
    }

    [Fact]
    public void WhatIsKeptForThePlayerFollowsWhatThePlayerHas()
    {
        using var run = Trading();
        var rule = run.Config.Current.ProcurementRules.Single(x => x.ItemId == Mount);
        // Two of the player's own and one that was bought, all in the bags.
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 3, false, 1));
        run.Tick(2);
        Assert.Equal(2u, Kept(rule));
        // Two are used up. What is left was bought, and is not held back for pieces that are gone.
        run.Game.OtherBagItems[^1] = new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 1, false, 1);
        run.Tick(2);
        Assert.Equal((0u, 1u), (Kept(rule), run.Controller.BoughtUnitsNotListed(Mount)));
        // An amount the player sets by hand stands, whoever the pieces came from.
        rule.BagReserveQuantity = 1;
        run.Tick(2);
        Assert.Equal(1u, Kept(rule));
    }

    [Fact]
    public void PiecesOfTheOtherQualityAreNoneOfTheLine()
    {
        using var run = Trading();
        var rule = run.Config.Current.ProcurementRules.Single(x => x.ItemId == Mount);
        rule.AllowHighQuality = rule.RequireHighQuality = true;
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 1, true, 1));
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 2, Mount, "Steady Mount", 2, false, 1));
        run.Repricing.ListedStock = [new(Mount, false, 1, 1)];
        run.Repricing.LastFullCheckAt = run.Now;
        run.Tick(2);
        // Three plain ones, one of them on sale, neither hold the bought one back nor pass for it.
        Assert.Equal((0u, 1u), (Kept(rule), run.Controller.BoughtUnitsNotListed(Mount)));

        run.Game.OtherBagItems.RemoveAll(x => x.IsHighQuality);
        run.Repricing.LastFullCheckAt = run.Now.AddMinutes(1);
        run.Tick(2);
        Assert.Equal(0u, run.Config.Current.PerItemRules[Mount].CostBasisUnits);
    }

    [Fact]
    public void APieceFoundRightAfterASaleIsNotTakenForTheOneThatSold()
    {
        using var run = Trading();
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        run.Repricing.ListedStock = [new(Mount, false, 1, 1, PortfolioTier.Steady)];
        run.Tick(2);
        // Sold, seen by a full check, and only then does the player find one.
        run.Repricing.ListedStock = [];
        run.Repricing.LastFullCheckAt = run.Now;
        run.Tick(2);
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 1, false, 1));
        run.Tick(2);
        Assert.Equal(1u, Kept(run.Config.Current.ProcurementRules.Single(x => x.ItemId == Mount)));
        Assert.Equal(0u, run.Controller.BoughtUnitsNotListed(Mount));
    }

    [Fact]
    public void AFindBetweenALoginAndTheFirstCheckIsNotTakenForAPieceThatSold()
    {
        using var run = Trading();
        var rule = run.Config.Current.ProcurementRules.Single(x => x.ItemId == Mount);
        // One was bought and listed the last time. It sold overnight, which nobody knows yet.
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        run.Repricing.LastKnownFreeSaleSlots = null;
        run.Tick(2);
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 1, false, 1));
        run.Tick(2);
        Assert.Equal(1u, Kept(rule));

        run.Repricing.LastKnownFreeSaleSlots = 5;
        run.Repricing.LastFullCheckAt = run.Now;
        run.Tick(2);
        Assert.Equal((1u, 0u, 0u), (Kept(rule), run.Controller.BoughtUnitsNotListed(Mount), run.Config.Current.PerItemRules[Mount].CostBasisUnits));
    }

    [Fact]
    public void ABoughtPieceThatWaitedOvernightIsStillForSale()
    {
        using var run = Trading();
        var rule = run.Config.Current.ProcurementRules.Single(x => x.ItemId == Mount);
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 1, false, 1));
        run.Repricing.LastKnownFreeSaleSlots = null;
        run.Tick(2);
        run.Tick(2);
        run.Repricing.LastKnownFreeSaleSlots = 5;
        run.Repricing.LastFullCheckAt = run.Now;
        run.Tick(2);
        Assert.Equal((0u, 1u, 1u), (Kept(rule), run.Controller.BoughtUnitsNotListed(Mount), run.Config.Current.PerItemRules[Mount].CostBasisUnits));
    }

    [Fact]
    public void WithoutLookingAtEveryRetainerNothingSteadyIsBoughtOrSold()
    {
        using var run = Trading();
        var rule = run.Config.Current.ProcurementRules.Single(x => x.ItemId == Mount);
        // One of the player's own, and one that was bought and is on a retainer nobody looks at.
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 1, false, 1));
        run.Tick(2);
        Assert.Equal(1u, Kept(rule));
        run.Config.Current.ProcessAllRetainers = false;
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        run.Repricing.LastFullCheckAt = run.Now;
        run.Tick(2);
        Assert.Equal((1u, 0u), (Kept(rule), run.Controller.BoughtUnitsNotListed(Mount)));

        run.Config.Current.PerItemRules.Remove(Mount);
        run.Controller.RunNow();
        for (var i = 0; i < 3_000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.DoesNotContain(run.Game.Bought, x => x.Item == Mount);
        Assert.Contains(run.Game.Bought, x => x.Item == 1);
    }

    [Fact]
    public void AnotherCharactersPieceIsNeverForSale()
    {
        using var run = Trading();
        run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        run.Config.Current.PositionCostCharacter = 7;
        Assert.Equal(1u, run.Controller.BoughtUnitsNotListed(Mount));
        run.Character = 8;
        Assert.Equal(0u, run.Controller.BoughtUnitsNotListed(Mount));
        // What this one carries says nothing about the other one's bags.
        run.Game.OtherBagItems.Add(new(InventoryType.Inventory1, 1, Mount, "Steady Mount", 2, false, 1));
        run.Tick(2);
        Assert.Equal(0u, Kept(run.Config.Current.ProcurementRules.Single(x => x.ItemId == Mount)));
        // And nothing is bought that could then not be told from the player's own.
        Complete(run);
        Assert.DoesNotContain(run.Game.Bought, x => x.Item == Mount);
        Assert.Contains(run.Game.Bought, x => x.Item == 1);
    }

    [Theory]
    [InlineData(130_000u, 90_000u)]
    [InlineData(140_000u, 98_000u)]
    [InlineData(160_000u, 110_000u)]
    public void WhatATripIsMadeForIsNotTurnedDownAtTheBoard(uint plan, uint price)
    {
        // About 30% each. Under 150,000 gil ordinary goods would need 35%.
        using var run = Trading(price, plan, plan);
        (run.Config.Current.ProcurementMinimumRoiPercent, run.Config.Current.ProcurementLowValueRoiPercent) = (25m, 35m);
        (run.Config.Current.ProcurementAbsoluteMinimumRoiPercent, run.Config.Current.ProcurementFillRoiPercent) = (20m, 25m);
        run.Config.Current.ProcurementMinimumProfitPerSaleSlot = 25_000;
        Complete(run);
        Assert.Contains(("Gilgamesh", Mount), run.Game.Searches);
        Assert.Single(run.Game.Bought, x => x.Item == Mount);
    }

    [Theory]
    [InlineData(1, 0u)]
    [InlineData(0, 1u)]
    public void OnlyOnePieceIsPutUpAndTheNextOneWaitsInTheBags(int listed, uint queued)
    {
        // Three a day sell, so a second one may be held.
        using var run = Trading(perDay: 3m);
        run.Repricing.ListedStock = listed == 0 ? [] : [new(Mount, false, 1, 1)];
        if (listed > 0)
            run.Config.Current.PerItemRules[Mount] = new() { CostBasis = 200_000, CostBasisUnits = 1 };
        Complete(run);
        Assert.Equal(2 - listed, run.Game.Bought.Count(x => x.Item == Mount));
        var entry = run.Ledger.Snapshot().Single(x => x.ItemId == Mount);
        Assert.Equal((int)queued, entry.MaximumListingSlots);
        run.Ledger.MarkListed(Mount, false, 1);
        Assert.Equal(0u, run.Ledger.Snapshot().Single(x => x.ItemId == Mount).PendingQuantity);
    }

    [Fact]
    public void StockThePlayerGaveUpOnIsNotBoughtUntilNoneOfItIsLeft()
    {
        using var run = Trading();
        run.Config.Current.PerItemRules[1] = new() { CostBasis = 2_500, CostBasisUnits = 99 };
        run.Config.Current.TakeTheLoss(1, true, run.Now);
        run.Repricing.ListedStock = [new(1, true, 99, 1)];
        Complete(run);
        Assert.DoesNotContain(run.Game.Bought, x => x.Item == 1);
        Assert.Contains(run.Game.Bought, x => x.Item == Mount);
        Assert.True(run.Config.Current.IsTakingTheLoss(1));

        // The last of it sold. It is an ordinary line again from the next trip on.
        run.Repricing.ListedStock = [];
        run.Tick(3_600);
        Complete(run);
        Assert.False(run.Config.Current.IsTakingTheLoss(1));
        Assert.Contains(run.Log.Messages, x => x.Contains("LOSS TAKEN"));
        Assert.Contains(run.Game.Bought, x => x.Item == 1);
    }

    [Fact]
    public void TakingTheLossCanBeUndoneAndCountsForOneQuality()
    {
        var config = new Configuration();
        var line = new ProcurementRule { ItemId = 1, ItemName = "Potion" };
        config.TakeTheLoss(1, true, DateTimeOffset.UtcNow);
        config.TakeTheLoss(1, false, DateTimeOffset.UtcNow);
        config.TakeTheLoss(1, false, null);
        Assert.Equal((true, false), (config.IsTakingTheLoss(1, true), config.IsTakingTheLoss(1, false)));
        Assert.False(config.MayBuy(line, DateTimeOffset.UtcNow));

        config.TakeTheLoss(1, true, null);
        config.TakeTheLoss(1, true, null);
        Assert.False(config.IsTakingTheLoss(1));
        Assert.True(config.MayBuy(line, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void SlowGoodsGetThreeDaysBeforeALossAndTheRestTheUsualTime()
    {
        var config = new Configuration { StuckStockRelaxAfterHours = 1, StuckStockMaximumLossPercent = 50m };
        config.ProcurementRules.Add(new() { ItemId = Mount, Steady = true });
        Assert.Equal(TimeSpan.FromHours(72), config.StuckStockPolicyFor(Mount)!.RelaxAfter);
        Assert.Equal(TimeSpan.FromHours(1), config.StuckStockPolicyFor(1)!.RelaxAfter);
        Assert.Equal(50m, config.StuckStockPolicyFor(Mount)!.MaximumLossPercent);
        config.StuckStockRelaxAfterHours = 100;
        Assert.Equal(TimeSpan.FromHours(100), config.StuckStockPolicyFor(Mount)!.RelaxAfter);
        config.ListStuckStockAtBreakEven = false;
        Assert.Null(config.StuckStockPolicyFor(Mount));
    }

    private static uint Kept(ProcurementRule rule) => ResaleStockPolicy.BagReserve(rule, rule.ItemName, 0);

    private static Func<string, uint, IReadOnlyList<LivePurchaseListing>> Boards(uint mountPrice, uint homePrice) => (world, item) =>
        (world, item) switch
        {
            ("Siren", Mount) => [new(0, item, 71, 81, homePrice, 1, false, 0)],
            ("Gilgamesh", Mount) => [new(0, item, 70, 80, mountPrice, 1, false, mountPrice / 20), new(1, item, 72, 82, mountPrice, 1, false, mountPrice / 20)],
            ("Siren", 1) => [new(0, item, 11, 21, 2_000, 99, true, 0)],
            ("Gilgamesh" or "Behemoth", 1) => [new(0, item, 10, 20, 1_000, 99, true, 4_950)],
            _ => [],
        };

    private static Route Trading(uint mountPrice = 200_000, uint homePrice = 500_000, uint plan = 500_000, decimal perDay = 1m)
    {
        var memory = new PriceMemory();
        var run = new Route(priority: true, memory: memory);
        var config = run.Config.Current;
        config.TargetedTripsEnabled = true;
        config.LastFullCircuitAt = run.Now.AddHours(-1);
        config.SteadyGoodsBuyUntil = null;
        config.ProcurementRules.Add(new()
        {
            ItemId = Mount, ItemName = "Steady Mount", Steady = true, PlanPrice = plan, PlanPriceAt = run.Now, TargetStackSize = 1,
            MaximumSaleSlots = 1, MinimumWeeklyUnitsSold = 0, ListByValue = true, ListFromBags = true, TourPriority = 5,
        });
        run.Game.AutomaticWorldArrival = run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.Gil = 5_000_000;
        run.Game.LiveProvider = Boards(mountPrice, homePrice);
        run.Game.DemandMarkets =
        [
            new(1, "Popcorn", [new(1, 11, 21, "Siren", 2, 2_000, 99, true)],
                Enumerable.Range(1, 3).Select(i => new ProcurementSale(2_000, 233, true, run.Now.AddDays(-i))).ToArray()),
            new(Mount, "Steady Mount", [new(Mount, 71, 81, "Siren", 2, homePrice, 1, false)],
                Enumerable.Range(1, (int)(6 * perDay)).Select(i => new ProcurementSale(plan, 1, false, run.Now.AddDays(-(double)(i / perDay)))).ToArray()),
        ];
        foreach (var world in new[] { "Gilgamesh", "Behemoth" })
            memory.RecordWorld(new WorldPriceSnapshot(world, 1, true, PriceSource.Universalis, run.Now, 1, 99, [new RememberedListing(1, 1, 1_000, 99)]));
        memory.RecordHome(new HomeMarketSnapshot(1, true, PriceSource.Universalis, run.Now, 2_000, 5, 495, 100m, 3m, 2_000, 99));
        memory.RecordWorld(new WorldPriceSnapshot("Gilgamesh", Mount, false, PriceSource.Universalis, run.Now, 1, 2,
            [new RememberedListing(70, 80, mountPrice, 1), new RememberedListing(72, 82, mountPrice, 1)]));
        memory.RecordHome(new HomeMarketSnapshot(Mount, false, PriceSource.Universalis, run.Now, homePrice, 1, 1, perDay, perDay, plan, 1));
        return run;
    }

    private static void Complete(Route run)
    {
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
    }
}
