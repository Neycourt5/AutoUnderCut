using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// 24 December 2026: four thousand popcorn in the bags with its nine listings up, one sale slot open, and every
/// million of gil spent on more popcorn at a fifth of margin, while much better offers were turned down.
/// </summary>
public sealed partial class StockBalanceTests
{
    private const uint Popcorn = 49240;
    private const uint Potion = 49237;
    private const uint PopcornPrice = 2_017;
    private const uint PotionPrice = 2_407;
    private const decimal PopcornPerDay = 2_287m;
    private const decimal PotionPerDay = 376m;

    /// <summary>What one unit costs before the buyer tax at a margin, with no seller fee.</summary>
    private static uint At(uint home, decimal margin) => (uint)((home - 1) / (1m + margin / 100m) / 1.05m);

    [Theory]
    // As the planner had it that afternoon, and with the largest share of the market it may believe in.
    [InlineData(3.7, 50)]
    [InlineData(2.4, 90)]
    public void MoreOfADeepPileAtAThinMarginIsLeftOnTheBoard(double days, int share)
    {
        using var run = December24((decimal)days, share: share, offers:
        [
            new("Gilgamesh", Popcorn, At(PopcornPrice, 21), 99, 12),
            new("Gilgamesh", Potion, At(PotionPrice, 134), 89, 1),
        ]);
        Complete(run);

        Assert.Equal(("Gilgamesh", Potion, 89u), Assert.Single(run.Game.Bought));
        Assert.True(run.Game.Gil > 1_100_000, $"{run.Game.Gil:N0} gil left");
    }

    [Fact]
    public void AGreatOfferOfADeepPileIsStillTaken()
    {
        using var run = December24(3.7m, offers: [new("Gilgamesh", Popcorn, At(PopcornPrice, 80), 99, 3)]);
        Complete(run);
        Assert.Equal(3, run.Game.Bought.Count(x => x.Item == Popcorn));
    }

    [Fact]
    public void AnOfferIsJudgedAtThePriceOnItsBoardNotAtTheOneItWasSeenAt()
    {
        // Remembered at eighty per cent, and found at twenty-one: not worth a place behind four days of stock.
        using var run = December24(3.7m, offers: [new("Gilgamesh", Popcorn, At(PopcornPrice, 80), 99, 3)]);
        run.Game.LiveProvider = (world, item) => world == "Siren"
            ? [new LivePurchaseListing(0, item, 500, 600, item == Popcorn ? PopcornPrice : PotionPrice, 99, true, 0)]
            : world == "Gilgamesh" && item == Popcorn
                ? [new LivePurchaseListing(0, item, 700, 40, At(PopcornPrice, 21), 99, true, At(PopcornPrice, 21) * 99 / 20)] : [];
        Complete(run);
        Assert.Contains(run.Game.Commands, x => x == "/li Gilgamesh");
        Assert.Empty(run.Game.Bought);
    }

    [Theory]
    [InlineData(99, true)]
    [InlineData(6, false)]
    public void ASmallerLotThanPlannedHasToEarnTheLeastProfitToo(int units, bool bought)
    {
        // Ninety-nine were seen when the worlds were compared, and somebody was faster.
        using var run = December24(0m, potionDays: 0m, open: 12, offers: [new("Gilgamesh", Potion, At(PotionPrice, 60), 99, 1)]);
        run.Config.Current.ProcurementRules[1].PreferredStock = false;
        var home = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => world != "Gilgamesh" ? home(world, item)
            : item != Potion || run.Game.BoughtListingIds.Contains(800) ? []
            : [new LivePurchaseListing(0, item, 800, 40, At(PotionPrice, 60),
                run.Controller.CurrentTrip?.Buying == true ? (uint)units : 99, true, 0)];
        Complete(run);
        Assert.Contains(run.Game.Commands, x => x == "/li Gilgamesh");
        Assert.Equal(bought ? 1 : 0, run.Game.Bought.Count);
        Assert.Equal(!bought, run.Log.Messages.Any(x => x.Contains("PASSED OVER") && x.Contains("x6 on Gilgamesh")));
    }

    [Fact]
    public void ATinyCheapLotDoesNotHideTheGoodOneBehindIt()
    {
        // The planned lot is gone. Six units and another full lot are there instead, for the same price each.
        using var run = December24(0m, potionDays: 0m, open: 12, offers: [new("Gilgamesh", Potion, At(PotionPrice, 60), 99, 1)]);
        run.Config.Current.ProcurementRules[1].PreferredStock = false;
        var home = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => world != "Gilgamesh" ? home(world, item)
            : item != Potion ? []
            : run.Controller.CurrentTrip?.Buying != true ? [new LivePurchaseListing(0, item, 800, 40, At(PotionPrice, 60), 99, true, 0)]
            : new[] { new LivePurchaseListing(0, item, 801, 41, At(PotionPrice, 60), 6, true, 0),
                      new LivePurchaseListing(1, item, 802, 42, At(PotionPrice, 60), 99, true, 0) }
                .Where(x => !run.Game.BoughtListingIds.Contains(x.ListingId)).ToArray();
        Complete(run);
        Assert.Equal(("Gilgamesh", Potion, 99u), Assert.Single(run.Game.Bought));
    }

    [Theory]
    // One lot of potions promises about 89,000 gil, two about 178,000.
    [InlineData(1, 9, false)]
    [InlineData(2, 9, true)]
    // One slot is open that popcorn with its twenty listings may not have. That is no reason to leave for less.
    [InlineData(1, 20, false)]
    [InlineData(2, 20, true)]
    public void WhileStockedATripHasToPromiseAHundredThousand(int lots, int popcornUp, bool leaves)
    {
        using var run = December24(3.7m, potionDays: 0m, offers: [new("Gilgamesh", Potion, At(PotionPrice, 60), 99, lots)]);
        PopcornUp(run, popcornUp, open: 1);
        Schedule(run);
        Assert.Equal((true, popcornUp == 9), (run.Controller.PlentyWaits, run.Controller.HasAmpleResaleStock));
        for (var i = 0; i < 2 * 60 * 6 && run.Game.Bought.Count == 0; i++) run.Tick(10);
        Assert.Equal(leaves, run.Game.Bought.Count > 0);
    }

    [Theory]
    // Popcorn enough for the shelves: nobody tours the worlds for prices alone, not even after a day and more.
    [InlineData(3.7, 0, 9, false)]
    // Nor for one slot, or three, that nothing in the bags may fill. Four are worth finding out more.
    [InlineData(3.7, 1, 20, false)]
    [InlineData(3.7, 3, 20, false)]
    [InlineData(3.7, 4, 20, true)]
    // Empty bags: somebody has to find out what there is.
    [InlineData(0, 12, 0, true)]
    public void ATourThatOnlyReadsPricesHasToWaitWhileStocked(double popcornDays, int open, int popcornUp, bool leaves)
    {
        using var run = December24((decimal)popcornDays, potionDays: 0m, gil: 5_500_000, open: open);
        PopcornUp(run, popcornUp, open);
        Schedule(run);
        run.Config.Current.LastFullCircuitAt = run.Now.AddHours(-30);
        for (var i = 0; i < 2 * 60 * 6 && !run.Game.Commands.Any(IsTravel); i++) run.Tick(10);
        Assert.Equal(leaves, run.Game.Commands.Any(IsTravel));
    }

    [Theory]
    // Popcorn has its twenty listings, and nothing else may go into the open slot.
    [InlineData(5, false)]
    [InlineData(6, true)]
    public void PlentyIsSixListingsInTheBags(int listings, bool plenty)
    {
        using var run = December24(3.7m, potionDays: 0m);
        PopcornUp(run, 20, open: 1);
        run.Game.OtherGoods[(Popcorn, true)] = 100 + 50 * listings;
        Assert.Equal((listings, plenty), (run.Controller.ResaleBagSlots, run.Controller.PlentyWaits));
    }

    [Fact]
    public void ATripForOneGoodDealIsNotCalledOffBecauseTheBoardAtHomeAsksMore()
    {
        // 25 December: a lot of 99 of a dye was worth the way. The board at home asked a sixth more than the dye
        // sells for, listings came out smaller at that price, and the lot counted as two instead of one.
        const uint dye = 52255, sells = 2_700, asked = 3_200;
        var cost = At(sells, 110);
        using var run = December24(3.7m, open: 0, gil: 1_498_546);
        run.Config.Current.ProcurementRules.Add(new()
        {
            ItemId = dye, ItemName = "Wide Spectrum #1 Dye", TargetStackSize = 99, ListByValue = true, HuntOnTour = true, AlwaysScout = true,
            MaximumSaleSlots = 8, MinimumWeeklyUnitsSold = 20, AllowHighQuality = false, BagReserveQuantity = 0,
        });
        // Most buyers take five, and one a day takes fifty.
        var sales = Enumerable.Range(1, 488).Select(i => new ProcurementSale(sells, i % 61 == 0 ? 50u : 5u, false, run.Now.AddMinutes(-20 * i))).ToArray();
        run.Memory!.RecordHome(new HomeMarketSnapshot(dye, false, PriceSource.Universalis, run.Now, sells, 40, 3_960, 400m, 70m, sells, 5, sells,
            488, 2_800, [new(5, 480), new(50, 8)]));
        run.Memory.RecordWorld(new WorldPriceSnapshot("Gilgamesh", dye, false, PriceSource.Universalis, run.Now, 1, 99,
            [new RememberedListing(52_255_000, 40, cost, 99)]));
        run.Game.DemandMarkets = [.. run.Game.DemandMarkets!,
            new(dye, "Wide Spectrum #1 Dye", [new(dye, 500, 600, "Siren", 2, asked, 500, false)], sales, NqSalesPerDay: 400m)];
        var others = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => item != dye ? others(world, item)
            : world == "Siren" ? [new(0, dye, 500, 600, asked, 99, false, 0)]
            : world == "Gilgamesh" && !run.Game.BoughtListingIds.Contains(52_255_000) ? [new(0, dye, 52_255_000, 40, cost, 99, false, cost * 99 / 20)] : [];
        Schedule(run);
        run.Repricing.LastKnownFreeSaleSlots = 0;
        Assert.InRange(run.Controller.ListingUnits(dye, false, "Wide Spectrum #1 Dye", run.Controller.KnownUnitPrice(dye, false)), 67, 98);

        for (var i = 0; i < 3000 && run.Controller.TripStartedAt is null; i++) run.Tick(2);
        for (var i = 0; i < 3000 && run.Controller.TripStartedAt is not null; i++) run.Tick(2);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("TARGETED TRIP"));
        Assert.Equal(("Gilgamesh", dye, 99u), Assert.Single(run.Game.Bought));
        Assert.Equal(sells, run.Controller.KnownUnitPrice(dye, false));
    }

    [Fact]
    public void OurShareOfAMarketIsWorkedOutAgainOnceTheRetainersWereRead()
    {
        // The game was just started: the bags are known, and what is on the retainers is not. Listings come out smaller
        // for that, more buyers seem to take them, and the first trip bought twice as much of a dye as it should.
        const uint dye = 52255, sells = 17_000;
        using var run = December24(3.7m);
        run.Config.Current.ProcurementRules.Add(new()
        {
            ItemId = dye, ItemName = "Wide Spectrum #1 Dye", TargetStackSize = 99, ListByValue = true, MaximumSaleSlots = 8, MinimumWeeklyUnitsSold = 20,
        });
        run.Memory!.RecordHome(new HomeMarketSnapshot(dye, false, PriceSource.Universalis, run.Now, sells, 40, 3_960, 400m, 70m, sells, 5, sells,
            488, 2_800, [new(5, 480), new(50, 8)]));
        var onRetainers = run.Repricing.ListedStock;
        run.Repricing.ListedStock = [];
        // Five units are half of a listing now, and too few for a larger one.
        for (var i = 0; i < 3; i++)
            Assert.Equal(0.5m, run.Controller.CaptureShareFor(dye, false));
        run.Repricing.ListedStock = onRetainers;
        var share = run.Controller.CaptureShareFor(dye, false);
        Assert.InRange(share, 0.01m, 0.2m);

        // On the way to another world the bags cannot be read. That makes nothing smaller, there or on arrival.
        var size = run.Controller.ListingValueTarget;
        run.Game.BagsReadable = false;
        run.Tick(400);
        Assert.Equal((share, size), (run.Controller.CaptureShareFor(dye, false), run.Controller.ListingValueTarget));
        run.Game.BagsReadable = true;
        Assert.Equal((share, size), (run.Controller.CaptureShareFor(dye, false), run.Controller.ListingValueTarget));
    }

    [Fact]
    public void ListingSizesAreRightAsSoonAsTheBagsCanBeRead()
    {
        using var run = December24(3.7m);
        run.Game.BagsReadable = false;
        var without = run.Controller.ListingValueTarget;
        run.Game.BagsReadable = true;
        Assert.InRange(run.Controller.ListingValueTarget, without + without / 2, uint.MaxValue);
    }

    [Fact]
    public void AfterATripNothingPreferredHoldsTheGilBackAgain()
    {
        // Only a trip that is under way may spend it all, on what it has chosen.
        using var run = December24(3.7m, gil: 7_500_000, offers: [new("Gilgamesh", Potion, At(PotionPrice, 60), 99, 2)]);
        run.Config.Current.ProcurementRules[0].PreferredStock = run.Config.Current.ProcurementRules[1].PreferredStock = false;
        Assert.InRange(run.Controller.ShoppingBudget, 0u, 1_500_000u);
        Complete(run);
        run.Tick(3);
        Assert.True(run.Game.Gil > 6_000_000, $"{run.Game.Gil:N0} gil left");
        Assert.InRange(run.Controller.ShoppingBudget, 0u, 1_500_000u);
    }

    [Fact]
    public void UnitsBoughtEarlierOnTheTripAreNotTakenForThePlayersOwn()
    {
        using var run = December24(3.7m, potionDays: 0m, offers: [new("Gilgamesh", Potion, At(PotionPrice, 60), 99, 3)]);
        Complete(run);
        Assert.Equal(3, run.Game.Bought.Count);
        Assert.True(run.Ledger.TryGetPending(Potion, true, out var waiting));
        Assert.Equal((297u, 0u), (waiting!.PendingQuantity, waiting.ReserveQuantity));
    }

    [Theory]
    // Used up, or put on a retainer by hand.
    [InlineData(0, 0)]
    [InlineData(250, 2)]
    public void WhatThePlayerTookOutOfTheBagsNoLongerWaitsToBeListed(int left, int listings)
    {
        using var run = December24(0m, potionDays: 0m, offers: [new("Gilgamesh", Potion, At(PotionPrice, 60), 99, 8)]);
        // No slow goods: whether there are any has nothing to do with it.
        run.Config.Current.ProcurementRules.RemoveAll(x => x.Steady);
        Complete(run);
        run.Tick(3);
        Assert.Equal(8, run.Game.Bought.Count);
        Assert.True(run.Controller.PlentyWaits);
        Assert.Equal(8, run.Controller.ResaleBagSlots);

        // Not while a retainer is being dealt with: what is on its way there is still counted by the listing itself.
        run.Repricing.IsActive = true;
        run.Game.OtherGoods[(Potion, true)] = left;
        run.Tick(3);
        Assert.Equal(8, run.Controller.ResaleBagSlots);
        run.Repricing.IsActive = false;
        // Once may be a stack on its way while the bags are being sorted.
        run.Tick(3);
        Assert.Equal(8, run.Controller.ResaleBagSlots);
        run.Tick(3);
        Assert.Equal(listings, run.Controller.ResaleBagSlots);
        Assert.False(run.Controller.PlentyWaits);
        Assert.Equal(left, run.Ledger.TryGetPending(Potion, true, out var waiting) ? (int)waiting!.PendingQuantity : 0);
    }

    [Fact]
    public void AStackOnItsWayDoesNotTakeTheRestOffTheBooks()
    {
        // The player used eighty-four. At the second look what is left was just being moved.
        using var run = December24(0m, potionDays: 0m);
        run.Ledger.RecordPurchase(new(Potion, "Grade 4 Gemdraught of Intelligence", 1, 1, "Gilgamesh", 1, 1_500, 343, true, 2_406, 1_600, 88_000, 1), 99);
        foreach (var there in new[] { 259, 0, 259 })
        {
            run.Game.OtherGoods[(Potion, true)] = there;
            run.Tick(3);
        }
        Assert.Equal(259u, run.Ledger.TryGetPending(Potion, true, out var waiting) ? waiting!.PendingQuantity : 0);
        // Gone for longer than that, it is gone.
        run.Game.OtherGoods[(Potion, true)] = 0;
        run.Tick(3);
        run.Tick(3);
        Assert.False(run.Ledger.TryGetPending(Potion, true, out _));
    }

    [Fact]
    public void OfABoughtStackWaitsWhatIsLeftBesideThePlayersOwn()
    {
        // Two hundred were bought beside a hundred of the player's own, and fifty of them are up. Then the player used sixty.
        using var run = December24(0m, potionDays: 0m);
        run.Ledger.RecordPurchase(new(Potion, "Grade 4 Gemdraught of Intelligence", 1, 1, "Gilgamesh", 1, 1_500, 200, true, 2_406, 1_600, 88_000, 1), 50, null, 100);
        run.Ledger.MarkListed(Potion, true, 50);
        run.Game.OtherGoods[(Potion, true)] = 190;
        // The same potion in normal quality was never bought.
        run.Game.OtherGoods[(Potion, false)] = 500;
        run.Tick(3);
        run.Tick(3);
        Assert.Equal(90u, run.Ledger.TryGetPending(Potion, true, out var waiting) ? waiting!.PendingQuantity : 0);
    }

    [Fact]
    public void WhatIsGoneFromOneBoardLeavesItsGilToTheOtherLine()
    {
        // Five potions and eight lots of popcorn were chosen on one board, two of the potions after the popcorn.
        // When the trip gets there, all but one of the potions are sold.
        using var run = December24(0m, potionDays: 0m, gil: 1_600_000, open: 12, offers:
        [
            new("Gilgamesh", Potion, At(PotionPrice, 100), 99, 8), new("Gilgamesh", Popcorn, At(PopcornPrice, 60), 99, 20),
        ]);
        var boards = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => boards(world, item).Where(x => world != "Gilgamesh" || item != Potion ||
            run.Controller.CurrentTrip?.Buying != true || x.ListingId == Potion * 1_000UL).ToArray();
        Complete(run);
        Assert.Equal((Potion, Popcorn), (run.Controller.Plan.Orders[^1].ItemId, run.Controller.Plan.Orders[^3].ItemId));
        Assert.Single(run.Game.Bought, x => x.Item == Potion);
        // Their gil buys more popcorn, down to less than another lot costs. Five thousand always stay.
        Assert.InRange(run.Game.Gil, 5_000u, 5_000u + At(PopcornPrice, 60) * 99 * 21 / 20);
    }

    [Theory]
    // Seventy-six listings wait in the bags. Nothing is added to them for an ordinary margin.
    [InlineData(32, 0)]
    // Gil is there for exactly this, until the next lot would wait three days behind more of the same.
    [InlineData(60, 6)]
    public void OnlyAReallyGoodDealOfAnotherGoodMayTakeAllTheGil(int margin, int lots)
    {
        using var run = December24(3.7m, potionDays: 0m, offers: [new("Gilgamesh", Potion, At(PotionPrice, margin), 99, 8)]);
        run.Config.Current.ProcurementRules[1].PreferredStock = false;
        Complete(run);
        Assert.Equal(lots, run.Game.Bought.Count(x => x.Item == Potion));
    }

    [Theory]
    [InlineData(60, 1)]
    // Still a good margin, but not one to pay for with the gil that is kept for better.
    [InlineData(40, 0)]
    public void AReallyGoodDealThatGotDearerIsNoneAnyMore(int margin, int lots)
    {
        // Bought off a list of prices, without comparing the worlds first.
        using var run = December24(3.7m, potionDays: 0m, offers: [new("Gilgamesh", Potion, At(PotionPrice, margin), 99, 1)]);
        run.Config.Current.PriorityShoppingEnabled = false;
        run.Config.Current.ProcurementRules[1].PreferredStock = false;
        run.Game.DemandMarkets = run.Game.DemandMarkets!.Select(x => x.ItemId != Potion ? x : x with
        {
            Listings = [.. x.Listings, new(Potion, Potion * 1_000UL, 40, "Gilgamesh", 3, At(PotionPrice, 60), 99, true)],
        }).ToArray();
        Complete(run);
        Assert.Contains(run.Game.Commands, x => x == "/li Gilgamesh");
        Assert.Equal(lots, run.Game.Bought.Count);
        Assert.Equal(lots == 0, run.Log.Messages.Any(x => x.Contains("SKIPPED BUY") && x.Contains("only a really good deal is bought")));
    }

    [Fact]
    public void ThinOffersOfADeepPileSendNobodyOut()
    {
        using var run = December24(3.7m, offers: [new("Gilgamesh", Popcorn, At(PopcornPrice, 21), 99, 12)]);
        Schedule(run);
        for (var i = 0; i < 2 * 60 * 6; i++) run.Tick(10);
        Assert.DoesNotContain(run.Game.Commands, IsTravel);
        Assert.Empty(run.Game.Bought);
    }

    [Fact]
    public void EmptyShelvesAreFilledWithAllTheGilThereIs()
    {
        // A small wallet, twelve open slots and nothing in the bags: a fifth of margin is what fills them.
        using var run = December24(0m, potionDays: 0m, gil: 1_200_000, open: 12,
            offers: [new("Gilgamesh", Popcorn, At(PopcornPrice, 21), 99, 20)]);
        Complete(run);
        Assert.Equal(7, run.Game.Bought.Count(x => x.Item == Popcorn));
    }

    [Theory]
    // Half a day of a line that is sold out, and not a day and a half, while the shelves are looked after.
    [InlineData(3.7, 1, 9, 23, 2)]
    // The first trip of 25 December: one slot that popcorn with its twenty listings may not have.
    [InlineData(3.7, 1, 20, 23, 2)]
    // A better offer is worth more of it.
    [InlineData(3.7, 1, 9, 45, 6)]
    // Nothing waits: that trip is there to stock up.
    [InlineData(0, 12, 0, 23, 4)]
    public void WhilePlentyWaitsAnOrdinaryMarginBuysLittle(double popcornDays, int open, int popcornUp, int margin, int lots)
    {
        using var run = December24((decimal)popcornDays, potionDays: 0m, gil: 7_500_000, open: open,
            offers: [new("Gilgamesh", Potion, At(PotionPrice, margin), 99, 14)]);
        PopcornUp(run, popcornUp, open);
        Assert.Equal((popcornUp > 0, popcornUp == 9), (run.Controller.PlentyWaits, run.Controller.HasAmpleResaleStock));
        Complete(run);
        Assert.Equal(lots, run.Game.Bought.Count(x => x.Item == Potion));
    }

    [Fact]
    public void FullShelvesOfSlowGoodsDoNotKeepFourMillionAtHome()
    {
        // The state of September: sixty of sixty, all of it slow, and no food or potions left.
        using var run = December24(0m, potionDays: 0m, gil: 4_000_000, open: 0,
            offers: [new("Gilgamesh", Popcorn, At(PopcornPrice, 21), 99, 40)]);
        Schedule(run);
        for (var i = 0; i < 60 * 6 && run.Game.Bought.Count < 10; i++) run.Tick(10);
        Assert.True(run.Game.Bought.Count >= 10, $"{run.Game.Bought.Count} lots bought");
    }

    [Theory]
    // The player saves up for ten million, with popcorn in the bags for whatever sells.
    [InlineData(3.7, 1, 3_600_000, 10_000_000, true)]
    // Empty bags and twelve open slots, and sixty of sixty with nothing to follow: nobody saves up with an empty shop.
    [InlineData(0, 12, 1_200_000, 300_000, false)]
    [InlineData(0, 0, 4_000_000, 300_000, false)]
    // Five thousand always stay in the wallet.
    [InlineData(0, 12, 305_000, 300_000, false)]
    [InlineData(0, 12, 304_999, 300_000, true)]
    public void GilIsOnlySavedUpWhileThereIsStockToSell(double popcornDays, int open, int gil, int needed, bool waits)
    {
        using var run = December24((decimal)popcornDays, potionDays: 0m, gil: (uint)gil, open: open,
            offers: [new("Gilgamesh", Potion, At(PotionPrice, 60), 99, 20)]);
        Schedule(run);
        run.Config.Current.ShoppingTripMinimumGil = 10_000_000;
        Assert.Equal(((uint)needed, waits), (run.Controller.TripMinimumGil, run.Controller.HoldingForGil));
        Assert.Equal(waits, run.Controller.ShoppingWaitReason?.Contains($"of the {needed:N0} gil") == true);
        for (var i = 0; i < 2 * 60 * 6 && run.Game.Bought.Count == 0; i++) run.Tick(10);
        Assert.Equal(waits, run.Game.Bought.Count == 0);
        Assert.Equal(!waits, run.Log.Messages.Any(x => x.Contains("LEAVING") && x.Contains("less than the 10,000,000 gil set for a trip")));
        // The number itself is the player's.
        Assert.Equal(10_000_000u, run.Config.Current.ShoppingTripMinimumGil);

        run.Config.Current.ShoppingTripMinimumGil = 200_000;
        Assert.Equal(200_000u, run.Controller.TripMinimumGil);
    }

    [Theory]
    [InlineData(3.7, 10_000_000)]
    [InlineData(0, 300_000)]
    public void GilIsSavedUpTheSameWayWithAFixedNumberOfSpareListings(double popcornDays, int needed)
    {
        using var run = December24((decimal)popcornDays, potionDays: 0m);
        run.Config.Current.ShoppingTripMinimumGil = 10_000_000;
        run.Config.Current.ContinueShoppingWhenStocked = false;
        Assert.Equal((uint)needed, run.Controller.TripMinimumGil);
        Assert.False(run.Controller.PlentyWaits);
    }

    [Theory]
    // The least profit of a lot, but never so little that goods which sit for weeks pass for good deals.
    [InlineData(5_000, 25_000)]
    [InlineData(40_000, 40_000)]
    public void AReallyGoodDealEarnsAtLeastTwentyFiveThousandADay(int perLot, int perDay)
    {
        var config = new Configuration { ProcurementMinimumProfitPerSaleSlot = (uint)perLot };
        Assert.Equal(perDay, config.EconomicPolicy.GoodDealGilPerDay);
    }

    [Fact]
    public void AReallyGoodDealComesAlongPastTheListingsOfATrip()
    {
        // Twelve listings are a trip's worth. The potions, preferred, would fill all of them.
        using var run = December24(0m, potionDays: 0m, gil: 7_500_000, open: 0, offers:
        [
            new("Gilgamesh", Potion, At(PotionPrice, 150), 99, 8), new("Gilgamesh", Popcorn, At(PopcornPrice, 60), 99, 8),
        ]);
        run.Config.Current.ProcurementRules[0].PreferredStock = false;
        Complete(run);
        Assert.Equal(8, run.Game.Bought.Count(x => x.Item == Potion));
        // Each lot fills two listings of fifty.
        Assert.True(run.Game.Bought.Count(x => x.Item == Popcorn) * 2 + 8 > 12, $"{run.Game.Bought.Count} lots bought");
        Assert.Contains(run.Log.Messages, x => x.StartsWith("LEAVING with") && x.Contains("really good deals and slow goods do not count toward that"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryReallyGoodDealThatWasChosenIsBought(bool everyRetainer)
    {
        // Two slots are open and no line is preferred, so there is no room past those two but for really good deals.
        using var run = December24(0m, potionDays: 0m, gil: 7_500_000, open: 2, offers:
        [
            new("Gilgamesh", Potion, At(PotionPrice, 60), 99, 8), new("Cactuar", Popcorn, At(PopcornPrice, 60), 99, 8),
        ]);
        run.Config.Current.ProcessAllRetainers = everyRetainer;
        run.Config.Current.ProcurementRules[0].PreferredStock = run.Config.Current.ProcurementRules[1].PreferredStock = false;
        Complete(run);
        Assert.InRange(run.Controller.Plan.Orders.Count, 8, 16);
        Assert.Equal(run.Controller.Plan.Orders.Count, run.Game.Bought.Count);
    }

    [Fact]
    public void SlowGoodsAreChosenForTheTripThatWillReallyLeave()
    {
        using var saving = December24(3.7m, potionDays: 0m, gil: 1_205_000);
        saving.Config.Current.ShoppingTripMinimumGil = 10_000_000;
        Assert.Equal(2_500_000m, saving.Controller.SteadyGilForATrip);
        using var empty = December24(0m, potionDays: 0m, gil: 1_205_000, open: 12);
        empty.Config.Current.ShoppingTripMinimumGil = 10_000_000;
        Assert.Equal(300_000m, empty.Controller.SteadyGilForATrip);
    }

    [Fact]
    public void ATripThePlayerStartsDoesNotWaitForGil()
    {
        using var run = December24(3.7m, potionDays: 0m, gil: 3_600_000, offers: [new("Gilgamesh", Potion, At(PotionPrice, 60), 99, 4)]);
        run.Config.Current.ShoppingTripMinimumGil = 10_000_000;
        Assert.True(run.Controller.HoldingForGil);
        Complete(run);
        Assert.Equal(4, run.Game.Bought.Count(x => x.Item == Potion));
        Assert.DoesNotContain(run.Log.Messages, x => x.Contains("gil set for a trip"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(13)]
    public void StockThatWaitsInTheBagsCoversTheOpenSlots(int open)
    {
        using var run = December24(3.7m, open: open);
        Assert.True(run.Controller.ListableBagSlots >= open, $"{run.Controller.ListableBagSlots} listings ready");
        Assert.True(run.Controller.HasAmpleResaleStock);
    }

    [Theory]
    // Food goes up in whole listings only, here of fifty. A few units left over fill no slot.
    [InlineData(30, 0)]
    [InlineData(80, 1)]
    [InlineData(100, 2)]
    public void AFewUnitsOfAFoodThatAreLeftOverCoverNoOpenSlot(int spare, int listings)
    {
        using var run = December24(0m, potionDays: 0m);
        run.Game.OtherGoods[(Popcorn, true)] = 100 + spare;
        Assert.Equal((listings, listings), (run.Controller.ListableBagSlots, run.Controller.ResaleBagSlots));
    }

    [Fact]
    public void NoMarginIsPromisedForFoodPastTheSeasonCap()
    {
        using var run = December24(8m, potionDays: 0m);
        run.Config.Current.ConsumableSeasonEnds = run.Now.UtcDateTime.AddDays(6);
        var line = run.Controller.DeepLines().Single();
        // Food is never bought past five days now, and eight are held.
        Assert.True(line.MarginNeeded is null, $"{line.Days:N1} days held, asks for {line.MarginNeeded:N0}%");
    }

    [Fact]
    public void ThePlayerIsToldHowMuchThereIsAndWhatMoreOfItTakes()
    {
        using var run = December24(3.7m, potionDays: 7.3m);
        var deep = run.Controller.DeepLines();
        Assert.Equal([Potion, Popcorn], deep.Select(x => x.ItemId).ToArray());
        Assert.InRange(deep[0].Days, 7.2m, 7.4m);
        Assert.InRange(deep[1].Days, 3.6m, 3.8m);
        // Twenty is the usual margin, and every day past the first half takes ten more while so much waits.
        Assert.InRange(deep[1].MarginNeeded!.Value, 51m, 53m);
        Assert.Null(deep[1].BestOffer);

        // The best of what is on offer elsewhere, but not a few units that would never pay for a slot.
        using var offered = December24(3.7m, potionDays: 0m, offers:
        [
            new("Gilgamesh", Popcorn, At(PopcornPrice, 22m), 99, 3), new("Behemoth", Popcorn, At(PopcornPrice, 31m), 99, 1),
            new("Cactuar", Popcorn, At(PopcornPrice, 90m), 9, 1),
        ]);
        Assert.InRange(offered.Controller.DeepLines().Single().BestOffer!.Value, 30m, 32m);

        // One day is little by itself, but more than comes at the usual margin while so much waits.
        using var plenty = December24(1m, potionDays: 0m);
        Assert.InRange(plenty.Controller.DeepLines().Single().MarginNeeded!.Value, 24m, 26m);
        using var little = December24(0.4m, potionDays: 0m);
        Assert.Empty(little.Controller.DeepLines());
    }

    [Fact]
    public void TheUpdateChangesHowMuchIsHeldAndNothingThePlayerDecided()
    {
        var config = new Configuration();
        AsSavedByVersion49(config);
        config.Normalize();

        var policy = config.EconomicPolicy;
        Assert.Equal((1.5m, 10m, 10m), (policy.PreferredCoverageDays, policy.MarginPointsPerDay, policy.MaximumCoverageDays));
        Assert.Single(config.UpgradeNotes);
        Assert.Equal((20m, 25m, 25m, 35m, 20m), (policy.CoreHighVolumeRoiPercent, policy.HighVolumeRoiPercent, policy.StandardRoiPercent,
            policy.LowValueRoiPercent, policy.AbsoluteMinimumRoiPercent));
        Assert.Equal((1.5m, 0.5m, 1m, 9, 0.3m), (policy.SecondaryCoverageDays, policy.OpportunisticCoverageDays, policy.CoverageOvershootDays,
            policy.EmergencyMaximumSlotsPerItem, policy.CaptureShare));
        Assert.Equal((0m, 25_000u, 1_000_000u, 5_000u), (config.ProcurementQuickSaleRoiPercent, config.ProcurementMinimumProfitPerSaleSlot,
            config.ShoppingTripMinimumGil, config.ProcurementTravelReserve));
        Assert.Equal((1, 10m, 5, 100), (config.StuckStockRelaxAfterHours, config.StuckStockMaximumLossPercent, config.ProcurementInventoryReserve,
            config.BagListingReservePerItem));
        Assert.Equal((true, 25m, new DateTime(2027, 2, 2)), (config.SteadyGoodsEnabled, config.SteadyGoodsMaximumPercent, config.SteadyGoodsBuyUntil!.Value));
        Assert.Equal((true, true, true, true, true), (config.AutomationEnabled, config.AllowAutomaticWrites, config.AutomaticProcurementEnabled,
            config.AllowAutomaticPurchases, config.AllowAutomaticListing));

        // What the player asks for before a trip is theirs, however much it is.
        AsSavedByVersion49(config);
        config.ShoppingTripMinimumGil = 10_000_000;
        config.Normalize();
        Assert.Equal((50, 10_000_000u), (config.Version, config.ShoppingTripMinimumGil));

        // Once: what the player sets afterwards stays, the old number included.
        config.ProcurementPreferredCoverageDays = 7m;
        config.Normalize();
        Assert.Equal(7m, config.ProcurementPreferredCoverageDays);
    }

    /// <summary>The player's settings file of that day, as far as it differs from the usual values or matters here.</summary>
    private static void AsSavedByVersion49(Configuration config)
    {
        config.Version = 49;
        config.AutomationEnabled = config.AllowAutomaticWrites = config.AutomaticProcurementEnabled = true;
        config.AllowAutomaticPurchases = config.AllowAutomaticListing = config.AutomaticCuratedBagListingEnabled = true;
        config.ReinvestAvailableGil = config.ContinueShoppingWhenStocked = config.TargetedTripsEnabled = config.PriorityShoppingEnabled = true;
        config.ProcurementPreferredCoverageDays = 7m;
        config.ProcurementSecondaryCoverageDays = 1.5m;
        config.ProcurementOpportunisticCoverageDays = 0.5m;
        config.ProcurementCoverageOvershootDays = 1m;
        config.ProcurementFastMoverRoiPercent = config.ProcurementAbsoluteMinimumRoiPercent = 20m;
        config.ProcurementMinimumRoiPercent = config.ProcurementHighVolumeRoiPercent = config.ProcurementFillRoiPercent = 25m;
        config.ProcurementLowValueRoiPercent = 35m;
        config.ProcurementQuickSaleRoiPercent = 0m;
        config.ProcurementMinimumProfitPerSaleSlot = 25_000;
        config.ProcurementEmergencyMaximumSlotsPerItem = 9;
        config.ProcurementCaptureSharePercent = 30m;
        config.ObservedMarketTaxPercent = 0m;
        config.OpportunisticPortfolioMaximumPercent = 10m;
        config.ProcurementBufferGilPercent = 20m;
        config.ProcurementBufferValueTarget = 3_000_000;
        config.ProcurementInventoryReserve = 5;
        config.ProcurementTravelReserve = 5_000;
        config.BagListingReservePerItem = 100;
        config.ShoppingTripMinimumGil = 1_000_000;
        config.ShoppingTripMinimumFreeSaleSlots = 10;
        config.ProcurementIntervalMinutes = 10;
        config.TargetedTripMinimumProfit = 25_000;
        config.TargetedTripMaximumWorlds = 6;
        config.SteadyGoodsEnabled = true;
        config.SteadyGoodsMaximumPercent = 25m;
        config.SteadyGoodsBuyUntil = new DateTime(2027, 2, 2);
        config.StuckStockRelaxAfterHours = 1;
        config.StuckStockMaximumLossPercent = 10m;
    }

    private sealed record Offer(string World, uint Item, uint Price, uint Units, int Lots);

    private static Route December24(decimal popcornDays, decimal potionDays = 7.3m, uint gil = 1_268_617, int open = 1,
        int share = 50, Offer[]? offers = null)
    {
        var memory = new PriceMemory();
        var run = new Route(priority: true, memory: memory);
        var config = run.Config.Current;
        AsSavedByVersion49(config);
        config.Normalize();
        config.ProcurementCaptureSharePercent = share;
        config.LastFullCircuitAt = run.Now;
        config.FullCircuitIntervalHours = 24;
        config.ProcurementRules.Clear();
        config.ProcurementRules.Add(Line(Popcorn, "Caramel Popcorn", 50));
        config.ProcurementRules.Add(Line(Potion, "Grade 4 Gemdraught of Intelligence", 99));

        var held = new Dictionary<uint, long>
        {
            [Popcorn] = (long)(popcornDays * PopcornPerDay * share / 100m), [Potion] = (long)(potionDays * PotionPerDay * share / 100m),
        };
        var listed = new List<StockExposure>();
        foreach (var (item, units) in held.Where(x => x.Value > 0))
        {
            var size = item == Popcorn ? 50u : 99u;
            listed.Add(new(item, true, 9 * size, 9));
            run.Game.OtherGoods[(item, true)] = (int)(units - 9 * size) + 100;
        }
        listed.Add(new(900, false, 1, 60 - open - listed.Sum(x => x.SaleSlots)));
        run.Repricing.ListedStock = listed;
        run.Repricing.LastKnownFreeSaleSlots = open;
        run.Repricing.LastKnownSaleSlotCapacity = 60;

        run.Game.AutomaticWorldArrival = run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.Gil = gil;
        offers ??= [];
        run.Game.LiveProvider = (world, item) => world == "Siren"
            ? Enumerable.Range(0, 40).Select(i => new LivePurchaseListing(i, item, 500 + (ulong)i, 600 + (ulong)i,
                item == Popcorn ? PopcornPrice : PotionPrice, 99, true, 0)).ToArray()
            : offers.Where(x => x.World == world && x.Item == item).SelectMany(x => Enumerable.Range(0, x.Lots)
                .Where(i => !run.Game.BoughtListingIds.Contains(Id(x, i)))
                .Select(i => new LivePurchaseListing(i, item, Id(x, i), 40, x.Price, x.Units, true, x.Price * x.Units / 20))).ToArray();
        run.Game.DemandMarkets = [Market(Popcorn, PopcornPrice, PopcornPerDay), Market(Potion, PotionPrice, PotionPerDay)];
        foreach (var (item, price, perDay) in new[] { (Popcorn, PopcornPrice, PopcornPerDay), (Potion, PotionPrice, PotionPerDay) })
            memory.RecordHome(new HomeMarketSnapshot(item, true, PriceSource.Universalis, run.Now, price, 40, 3_960, perDay, perDay / 60m,
                price, 99, price, 200, (ulong)(perDay * 7m)));
        foreach (var offer in offers)
            memory.RecordWorld(new WorldPriceSnapshot(offer.World, offer.Item, true, PriceSource.Universalis, run.Now, offer.Lots,
                (ulong)(offer.Lots * offer.Units), Enumerable.Range(0, offer.Lots)
                    .Select(i => new RememberedListing(Id(offer, i), 40, offer.Price, offer.Units)).ToArray()));
        return run;

        static ulong Id(Offer offer, int i) => offer.Item * 1_000UL + (ulong)i;
        ProcurementMarketItem Market(uint item, uint price, decimal perDay) => new(item, item == Popcorn ? "Caramel Popcorn"
                : "Grade 4 Gemdraught of Intelligence", [new(item, 500, 600, "Siren", 2, price, 3_960, true)],
            Enumerable.Range(1, 160).Select(i => new ProcurementSale(price, (uint)(perDay / 24m), true, run.Now.AddHours(-i))).ToArray(), HqSalesPerDay: perDay);
    }

    /// <summary>Other listings of popcorn than its usual nine, and something slow on the rest of the slots.</summary>
    private static void PopcornUp(Route run, int listings, int open)
    {
        if (listings > 0)
            run.Repricing.ListedStock = [new(Popcorn, true, 50u * (uint)listings, listings), new(900, false, 1, 60 - open - listings)];
    }

    private static ProcurementRule Line(uint item, string name, int listing) => new()
    {
        ItemId = item, ItemName = name, TargetStackSize = 99, ListingStackSize = listing, MaximumSaleSlots = 8, MinimumWeeklyUnitsSold = 20,
        AllowHighQuality = true, RequireHighQuality = true, PreferredStock = true, HuntOnTour = true, AlwaysScout = true, Consumable = true,
    };

    private static void Schedule(Route run)
    {
        run.Config.Current.EnableStockAutomation();
        run.Config.Current.ShoppingTripMinimumGil = 1_000_000;
        run.Config.Current.LastFullCircuitAt = run.Now;
    }

    private static void Complete(Route run)
    {
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
    }

    private static bool IsTravel(string command) =>
        command.StartsWith("/li ") && !command.StartsWith("/li tp ") && command != "/li mb";
}
