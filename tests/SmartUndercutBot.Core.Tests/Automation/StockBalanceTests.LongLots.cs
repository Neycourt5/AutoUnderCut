using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// Lots that take longer than ten days to sell, at the boards of the other worlds: what stands there
/// is rarely exactly what was planned.
/// </summary>
public sealed partial class StockBalanceTests
{
    [Theory]
    // Ten days sell sixty of the ninety-nine for 144,360 gil, 100,077 or 99,972 more than they cost.
    [InlineData(426, 1)]
    [InlineData(427, 0)]
    public void WhilePlentyWaitsALotThatSellsForWeeksIsBoughtWhenTenDaysMakeItAReallyGoodDeal(int price, int lots)
    {
        using var run = SellsSixADay([new("Gilgamesh", Potion, (uint)price, 99, 2)]);
        Complete(run);
        Assert.Equal(lots, run.Game.Bought.Count);
    }

    [Theory]
    [InlineData(3.7, 425, 99)]
    // Three times what it costs, but too little for a really good deal. That only matters while enough waits.
    [InlineData(0, 460, 99)]
    // It got dearer on the way. Fifty for the same price each are sold within ten days, and little waits in the bags.
    [InlineData(0, 700, 50)]
    public void OffAListOfPricesALotThatSellsForWeeksIsJudgedAtItsBoard(double popcornDays, int onTheBoard, int units)
    {
        using var run = SellsSixADay([], (decimal)popcornDays);
        var home = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => world != "Gilgamesh" || item != Potion ? home(world, item)
            : new[] { new LivePurchaseListing(0, item, 801, 40, (uint)onTheBoard, 99, true, 0), new LivePurchaseListing(1, item, 802, 41, 700, 50, true, 0) }
                .Where(x => !run.Game.BoughtListingIds.Contains(x.ListingId)).ToArray();
        run.Config.Current.PriorityShoppingEnabled = false;
        run.Game.DemandMarkets = run.Game.DemandMarkets!.Select(x => x.ItemId != Potion ? x : x with
        {
            Listings = [.. x.Listings, new(Potion, 801, 40, "Gilgamesh", 3, 425, 99, true)],
        }).ToArray();
        Complete(run);
        Assert.Equal(("Gilgamesh", Potion, (uint)units), Assert.Single(run.Game.Bought));
        Assert.Equal(units != 99, run.Log.Messages.Any(x => x.Contains("PASSED OVER") && x.Contains("x99 on Gilgamesh: it would take about 17 days to sell")));
    }

    [Theory]
    // Planned at 400 and found at 460. Ten days of sales bring back 96,543 gil more than that, and all of it 190,377.
    [InlineData(96_000, 1)]
    [InlineData(97_000, 0)]
    public void ALotThatSellsForWeeksEarnsTheLeastProfitWithinTenDaysAtItsBoardToo(int leastProfit, int lots)
    {
        using var run = SellsSixADay([new("Gilgamesh", Potion, 460, 99, 1)], popcornDays: 0m);
        run.Config.Current.PriorityShoppingEnabled = false;
        run.Config.Current.ProcurementMinimumProfitPerSaleSlot = (uint)leastProfit;
        run.Game.DemandMarkets = run.Game.DemandMarkets!.Select(x => x.ItemId != Potion ? x : x with
        {
            Listings = [.. x.Listings, new(Potion, Potion * 1_000UL, 40, "Gilgamesh", 3, 400, 99, true)],
        }).ToArray();
        Complete(run);
        Assert.Contains(run.Game.Commands, x => x == "/li Gilgamesh");
        Assert.Equal(lots, run.Game.Bought.Count);
    }

    [Theory]
    // The tax makes the difference: three times 45,837 are less than the 144,360 that ten days bring back, with 2,291 more they are not.
    [InlineData(463, 0, 1)]
    [InlineData(463, 2_291, 0)]
    // Without the seller fee it would have been enough here.
    [InlineData(490, 0, 0)]
    public void TaxAndFeeCountAtTheBoardOfALotThatSellsForWeeks(int found, int tax, int lots)
    {
        using var run = FromAList(460, Lot(801, (uint)found, 99, (uint)tax));
        Complete(run);
        Assert.Equal(lots, run.Game.Bought.Count);
        Assert.Equal(lots == 0, PassedOver(run, "x99 on Gilgamesh: it would take about 17 days to sell at our pace, and 10 days of sales only bring back 144,360 gil"));
    }

    [Fact]
    public void ASmallerLotThatSellsForWeeksIsMeasuredByItsOwnUnits()
    {
        using var run = FromAList(460, Lot(801, 700, 70, 0));
        Complete(run);
        Assert.Empty(run.Game.Bought);
        Assert.True(PassedOver(run, "x70 on Gilgamesh: it would take about 12 days to sell at our pace, and 10 days of sales only bring back 144,360 gil"));
    }

    [Fact]
    public void WhatStandsInPlaceOfALotThatSellsForWeeksIsNoReallyGoodDealForThat()
    {
        // Fifty at 700 are sold within ten days, but earn under 10,000 gil a day, and plenty waits in the bags.
        using var run = FromAList(425, [Lot(801, 700, 50, 0)], popcornDays: 3.7m);
        Complete(run);
        Assert.Empty(run.Game.Bought);
        Assert.True(PassedOver(run, "x50 on Gilgamesh: enough waits in the bags, so of goods that are not preferred only a really good deal is bought"));
    }

    [Theory]
    [InlineData(3.7, 0)]
    [InlineData(0, 1)]
    public void ALotThatSellsForWeeksAndGotDearerIsNoReallyGoodDealAnyMore(double popcornDays, int lots)
    {
        using var run = FromAList(425, [Lot(802, 427, 99)], popcornDays: (decimal)popcornDays);
        Complete(run);
        Assert.Contains(run.Game.Commands, x => x == "/li Gilgamesh");
        Assert.Equal(lots, run.Game.Bought.Count);
        Assert.Equal(lots == 0, PassedOver(run, "x99 on Gilgamesh: enough waits in the bags, so of goods that are not preferred only a really good deal is bought"));
        // The lot that was just passed over does match the plan. Nothing else did.
        Assert.Equal(lots == 0, run.Log.Messages.Any(x => x.Contains("no other live listing matched the plan") && x.EndsWith("the board showed 0 other matching-quality listing(s).")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheEqualLotBehindASmallOneIsTakenWhenThePlannedOneIsGone(bool worldsCompared)
    {
        // Thirty at 420 are listed first. They are no really good deal, and bought they would keep the ninety-nine away.
        LivePurchaseListing[] seen = [Lot(803, 420, 30), Lot(801, 425, 99), Lot(802, 425, 99)];
        var there = seen.Where(x => x.ListingId != 801).ToArray();
        using var run = worldsCompared ? SellsSixADay([new("Gilgamesh", Potion, 425, 99, 2)]) : FromAList(425, there, popcornDays: 3.7m);
        if (worldsCompared) Board(run, seen, there);
        Complete(run);
        Assert.Equal(("Gilgamesh", Potion, 99u), Assert.Single(run.Game.Bought));
    }

    [Fact]
    public void ALotThatWouldTakeTooLongDoesNotHideTheOneBehindIt()
    {
        // Twelve a day are sold at home and three to four of them are ours, so ninety-nine take four weeks and are too dear for that.
        using var run = FromAList(277, [Lot(802, 1_300, 99), Lot(803, 1_500, 36)], perDay: 12m, share: 30);
        Complete(run);
        Assert.Equal(("Gilgamesh", Potion, 36u), Assert.Single(run.Game.Bought));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public void ALotThatSellsForWeeksIsNotBoughtOnTopOfWhatCameInMeanwhile(bool someLeft, int lots)
    {
        using var run = FromAList(460, [Lot(801, 460, 99)], alsoHeld: someLeft);
        Complete(run);
        Assert.Contains(run.Game.Commands, x => x == "/li Gilgamesh");
        Assert.Equal(lots, run.Game.Bought.Count);
        Assert.Equal(someLeft, PassedOver(run, "Only one lot that takes so long is bought, and only when there is none of it: 3 are in stock or already chosen"));
    }

    [Theory]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0)]
    public void WithoutLookingAtEveryRetainerNoLotThatSellsForWeeksIsBought(bool allRetainers, bool aList, int lots)
    {
        // What the other retainers sell is not known then, and every trip would bring one more.
        using var run = aList ? FromAList(425, Lot(801, 425, 99)) : SellsSixADay([new("Gilgamesh", Potion, 425, 99, 1)]);
        run.Config.Current.ProcessAllRetainers = allRetainers;
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(lots, run.Game.Bought.Count);
    }

    [Theory]
    [InlineData(45)]
    // No really good deals, or only at eleven times the price: then it was planned like any other lot, and is bought like one.
    [InlineData(0)]
    [InlineData(1_000)]
    public void AsPlannedALotThatSellsForWeeksIsBoughtWhateverMakesAReallyGoodDeal(int margin)
    {
        // The popcorn that is bought before it takes the last listing for other goods.
        using var run = SellsSixADay([new("Gilgamesh", Potion, 425, 99, 1), new("Gilgamesh", Popcorn, At(PopcornPrice, 150), 99, 2)]);
        run.Config.Current.ProcurementGoodDealRoiPercent = margin;
        run.Game.OtherGoods[(Popcorn, true)] = 700;
        Complete(run);
        Assert.Single(run.Game.Bought, x => x.Item == Potion);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void BeforeTheFirstCheckNoLotThatSellsForWeeksIsBought(bool isChecked, int lots)
    {
        // "Buy the plan" pressed right after the start: it may well be on sale already.
        using var run = FromAList(425, Lot(801, 425, 99));
        if (!isChecked)
            (run.Repricing.LastKnownFreeSaleSlots, run.Repricing.ListedStock) = (null, []);
        run.Controller.RunNow();
        for (var i = 0; i < 3000 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(lots, run.Game.Bought.Count);
    }

    /// <summary>The potion is a good like any other, and forty a day are sold at home, six of them by us. By default plenty of popcorn waits.</summary>
    private static Route SellsSixADay(Offer[] offers, decimal popcornDays = 3.7m, decimal perDay = 40m, int share = 15)
    {
        var run = December24(popcornDays * 15m / share, potionDays: 0m, share: share, open: popcornDays > 0 ? 1 : 12, offers: offers);
        var rule = run.Config.Current.ProcurementRules[1];
        rule.PreferredStock = rule.Consumable = false;
        run.Game.DemandMarkets = run.Game.DemandMarkets!.Select(x => x.ItemId == Potion ? x with { HqSalesPerDay = perDay } : x).ToArray();
        run.Memory!.RecordHome(new HomeMarketSnapshot(Potion, true, PriceSource.Universalis, run.Now.AddSeconds(1), PotionPrice, 40, 3_960, perDay, 1m,
            PotionPrice, 40, PotionPrice, 7, 280));
        return run;
    }

    private static LivePurchaseListing Lot(ulong id, uint price, uint units, uint? tax = null) =>
        new((int)(id % 10), Potion, id, 40, price, units, true, tax ?? price * units / 20);

    /// <summary>The board of the potion on Gilgamesh while the worlds are compared, and when the trip comes back to buy.</summary>
    private static void Board(Route run, LivePurchaseListing[] seen, LivePurchaseListing[] there)
    {
        var others = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) => world != "Gilgamesh" || item != Potion ? others(world, item)
            : (run.Controller.CurrentTrip?.Buying == true ? there : seen).Where(x => !run.Game.BoughtListingIds.Contains(x.ListingId)).ToArray();
    }

    private static Route FromAList(uint planned, params LivePurchaseListing[] there) => FromAList(planned, there, popcornDays: 0m);

    /// <summary>Ninety-nine of the potion are bought off a list of prices, without comparing the worlds first, and this stands on their board.</summary>
    private static Route FromAList(uint planned, LivePurchaseListing[] there, decimal popcornDays = 0m, decimal perDay = 40m, int share = 15, bool alsoHeld = false)
    {
        var run = SellsSixADay([], popcornDays, perDay, share);
        var arrived = false;
        Board(run, there, there);
        var board = run.Game.LiveProvider!;
        run.Game.LiveProvider = (world, item) =>
        {
            // Three of them turn up in the bags on the way, past the hundred that are kept.
            if (alsoHeld && !arrived && world == "Gilgamesh") (arrived, run.Game.OtherGoods[(Potion, true)]) = (true, 103);
            return board(world, item);
        };
        run.Config.Current.PriorityShoppingEnabled = false;
        run.Game.DemandMarkets = run.Game.DemandMarkets!.Select(x => x.ItemId != Potion ? x : x with
        {
            Listings = [.. x.Listings, new(Potion, 801, 40, "Gilgamesh", 3, planned, 99, true)],
        }).ToArray();
        return run;
    }

    private static bool PassedOver(Route run, string why) => run.Log.Messages.Any(x => x.Contains("PASSED OVER") && x.Contains(why));
}
