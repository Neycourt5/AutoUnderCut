using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// How a pile of stock becomes listings: by what a sale slot should hold, never larger
/// than home buyers have been seen to take, and without spending slots on scraps.
/// </summary>
public sealed class ListingSizeAndBagPolicyTests
{
    private static ProcurementRule ByValue(int lot = 99, int size = 0) => new()
    {
        ItemId = 7, ItemName = "Some Reagent", TargetStackSize = lot, ListingStackSize = size, ListByValue = true,
    };

    [Theory]
    [InlineData(0, 60, 50_000)] // nothing owned yet: small listings, more buyers
    [InlineData(4_500_000, 60, 75_000)]
    [InlineData(12_000_000, 60, 200_000)]
    [InlineData(90_000_000, 60, 400_000)] // no larger than the measurements support
    [InlineData(5_000_000, 0, 100_000)]
    public void AListingIsWorthTheStockSpreadOverTheSlots(int stock, int slots, uint expected) =>
        Assert.Equal(expected, ListingSizePolicy.TargetValue(stock, slots));

    [Fact]
    public void ALineSizedByValueGrowsWithTheStockButNotPastItsBuyers()
    {
        // 1,000 gil a unit: 200,000 is two hundred units, and the board stops at 99.
        Assert.Equal(99, ListingSizePolicy.Units(ByValue(), "Some Reagent", 1_000, 200_000, 0));
        Assert.Equal(40, ListingSizePolicy.Units(ByValue(), "Some Reagent", 5_000, 200_000, 0));
        Assert.Equal(12, ListingSizePolicy.Units(ByValue(), "Some Reagent", 5_000, 200_000, 12));
        // A size somebody decided is the least it will be, whatever buyers take.
        Assert.Equal(15, ListingSizePolicy.Units(ByValue(size: 15), "Some Reagent", 5_000, 200_000, 12));
    }

    [Fact]
    public void AnExpensiveDyeIsListedInOnesInsteadOfTwenties()
    {
        // Twenty at 435,000 locked 8.7 million in one slot. Buyers take one or two.
        var dye = ByValue();
        Assert.Equal(1, ListingSizePolicy.Units(dye, "General-purpose Jet Black Dye", 435_000, 200_000, 2));
        Assert.Equal(2, ListingSizePolicy.Units(dye, "General-purpose Pastel Pink Dye", 37_000, 200_000, 2));
    }

    [Fact]
    public void FoodKeepsTheSizeItsBuyersTakeHoweverMuchStockThereIs()
    {
        var popcorn = new ProcurementRule { ItemId = 1, ItemName = "Popcorn", PreferredStock = true, TargetStackSize = 99, ListingStackSize = 50 };
        Assert.Equal(50, ListingSizePolicy.Units(popcorn, "Popcorn", 2_600, 400_000, 99));
        // Still lifted to the fixed least listing value when it is cheap.
        Assert.Equal(77, ListingSizePolicy.Units(popcorn, "Popcorn", 1_300, 400_000, 99));
    }

    [Fact]
    public void LinesNobodySizedKeepTheirSize()
    {
        var old = new ProcurementRule { ItemId = 7, ItemName = "Some Reagent", TargetStackSize = 20 };
        Assert.Equal(20, ListingSizePolicy.Units(old, "Some Reagent", 5_000, 400_000, 99));
        Assert.Equal(1, ListingSizePolicy.Units(null, "Some Reagent", 5_000, 400_000, 99));
    }

    [Fact]
    public void GearIsListedOneByOne() =>
        Assert.Equal(1, ListingSizePolicy.Units(ByValue(lot: 1), "Some Ring", 40_000, 200_000, 99));

    [Fact]
    public void WithoutAPriceTheOldTwentiesStand()
    {
        Assert.Equal(20, ListingSizePolicy.Units(ByValue(), "Some Reagent", 0, 200_000, 0));
        Assert.Equal(4, ListingSizePolicy.Units(ByValue(size: 4), "Some Reagent", 0, 200_000, 0));
    }

    [Theory]
    [InlineData(30u, 50, 30u)]
    [InlineData(50u, 50, 50u)]
    [InlineData(70u, 50, 70u)] // 20 over is less than half a listing: they go up together
    [InlineData(75u, 50, 50u)] // 25 over is worth a slot of its own
    [InlineData(140u, 50, 50u)]
    [InlineData(110u, 99, 99u)] // the board takes no more than 99
    public void AScrapGoesUpWithTheLastFullListing(uint available, int size, uint expected) =>
        Assert.Equal(expected, ListingSizePolicy.Next(available, size));

    [Fact]
    public void CountingListingsAgreesWithCuttingThem()
    {
        foreach (var size in new[] { 1, 2, 7, 20, 50, 66, 70, 99 })
            for (var units = 0u; units <= 400; units++)
            {
                var (left, made) = (units, 0);
                while (left > 0)
                {
                    left -= ListingSizePolicy.Next(left, size);
                    made++;
                }
                Assert.Equal(made, ListingSizePolicy.Count(units, size));
            }
    }

    [Fact]
    public void BuyingMoreNeverLowersTheNumberOfListings()
    {
        foreach (var size in new[] { 1, 3, 20, 50, 70, 99 })
            for (var units = 1UL; units <= 600; units++)
                Assert.True(ListingSizePolicy.Count(units, size) >= ListingSizePolicy.Count(units - 1, size), $"{units} at {size}");
    }

    [Fact]
    public void TheLargestListingIsTheOneSomebodyWouldTakeEveryOtherDay()
    {
        // Seven days: thirty purchases of one or two, four of twenty, one of 99.
        PurchaseSize[] seen = [new(1, 20), new(2, 10), new(20, 4), new(99, 1)];
        Assert.Equal(40, ListingSizePolicy.LargestWanted(seen, 7m));
        // Over two weeks those four are too few.
        Assert.Equal(4, ListingSizePolicy.LargestWanted(seen, 14m));
        Assert.Equal(1, ListingSizePolicy.LargestWanted([new(1, 2)], 30m));
        Assert.Equal(0, ListingSizePolicy.LargestWanted([], 7m));
        Assert.Equal(0, ListingSizePolicy.LargestWanted(null, 7m));
    }

    [Fact]
    public void OnlyBuyersWhoTakeOurSizeCountAsOurDemand()
    {
        // 90 units in ones and twos, 90 in thirties: a listing of twenty serves half.
        PurchaseSize[] seen = [new(1, 30), new(2, 30), new(30, 3)];
        Assert.Equal(0.5m, ListingSizePolicy.DemandShare(seen, 20));
        Assert.Equal(1m, ListingSizePolicy.DemandShare(seen, 2));
        Assert.Equal(1m, ListingSizePolicy.DemandShare(null, 20));

        Assert.Equal(0.15m, ListingSizePolicy.ExpectedShare(ByValue(), seen, 20, 0.3m));
        // Food is listed in the sizes its buyers take, so its share is not touched.
        Assert.Equal(0.3m, ListingSizePolicy.ExpectedShare(new() { Consumable = true }, seen, 99, 0.3m));
        // A market nobody buys our size in still counts for something: it may be a quiet week.
        Assert.Equal(CaptureShareEstimator.MinimumShare, ListingSizePolicy.ExpectedShare(ByValue(), [new(1, 30)], 99, 0.3m));
    }

    [Fact]
    public void PurchasesAreCountedBySize() =>
        Assert.Equal([new(1, 2), new(20, 1)], ListingSizePolicy.CountSizes([20, 1, 1, 0]));

    private static BagLine Line(uint id, uint surplus, int size, int slotsLeft = 9, uint price = 1_000, decimal perDay = 100m,
        bool fullOnly = false, bool sellOff = false, uint[]? stacks = null) =>
        new(id, false, stacks ?? [surplus], surplus, size, slotsLeft, price, perDay, 0, fullOnly, sellOff);

    [Fact]
    public void LeftoversOnlyTakeSlotsThatWouldStandEmpty()
    {
        BagLine[] bags = [Line(1, 150, 60), Line(2, 30, 60, perDay: 500m), Line(3, 30, 60)];

        // Three slots: two full listings of the first line, and one to spare.
        // It goes to the leftover that sells fastest.
        var some = BagListingPolicy.Choose(bags, 3).ToDictionary(x => x.Line.ItemId);
        Assert.Equal((2, 120u, 30u), (some[1].Listings, some[1].Units, some[1].Rest));
        Assert.Equal((1, 30u, 0u), (some[2].Listings, some[2].Units, some[2].Rest));
        Assert.Equal((0, 0u, 30u), (some[3].Listings, some[3].Units, some[3].Rest));

        var none = BagListingPolicy.Choose(bags, 2).ToDictionary(x => x.Line.ItemId);
        Assert.Equal((0, 30u), (none[2].Listings, none[2].Rest));
        // No slot is left empty while anything can fill it.
        Assert.Equal(5, BagListingPolicy.Choose(bags, 60).Sum(x => x.Listings));
    }

    [Fact]
    public void MoreThanItsUsualListingsOnlyGoUpWhereASlotWouldStayEmpty()
    {
        // Popcorn has its nine listings and thousands of units left, and a dye waits for its slot.
        BagLine[] bags =
        [
            Line(1, 4_159, 50, slotsLeft: 0, price: 2_017, perDay: 1_143m, fullOnly: true, stacks: [999, 999, 999, 999, 263]) with
                { ListingsUp = 9, UnitsListed = 597, FillerDays = 14m },
            Line(2, 1, 1, price: 60_000, perDay: 0.5m),
        ];
        var one = BagListingPolicy.Choose(bags, 1).ToDictionary(x => x.Line.ItemId);
        Assert.Equal((0, 0), (one[1].Listings, one[1].PastLimit));
        Assert.Equal(1, one[2].Listings);

        var four = BagListingPolicy.Choose(bags, 4).ToDictionary(x => x.Line.ItemId);
        Assert.Equal((3, 3, 150u), (four[1].Listings, four[1].PastLimit, four[1].Units));

        // Never more than twenty of one item, however many slots stand empty.
        Assert.Equal(11, BagListingPolicy.Choose(bags, 50).Single(x => x.Line.ItemId == 1).Listings);
        // And none of a line that does not do it.
        bags[0] = bags[0] with { FillerDays = 0m };
        Assert.Equal(0, BagListingPolicy.Choose(bags, 50).Single(x => x.Line.ItemId == 1).Listings);
    }

    /// <summary>
    /// Once a restart has made nobody remember that ninety-six materia were bought as one lot, forty-six were left in the
    /// bags behind the first fifty, worth 218,000 gil, for as long as anything else waited.
    /// </summary>
    [Theory]
    [InlineData(96, 5_000, 2, 96)]
    // Twenty-five for 50,000 gil together are worth a slot, and for less they wait.
    [InlineData(75, 2_000, 2, 75)]
    [InlineData(75, 1_999, 1, 50)]
    public void WhatIsWorthASlotByItselfDoesNotWaitForAnEmptyOne(uint units, uint price, int listings, uint listed)
    {
        var popcorn = new BagLine(1, true, [999], 999, 50, 0, 2_004, 500m, 450, true, false, 9, 14m);
        var materia = new BagLine(2, false, [units], units, 50, 9, price, 5.4m, 0, false, false);
        var chosen = BagListingPolicy.Choose([popcorn, materia], 1)[1];
        Assert.Equal((listings, listed), (chosen.Listings, chosen.Units));
    }

    [Theory]
    [InlineData(1_000)]
    // Also when it would be worth one: 60,000 gil.
    [InlineData(2_000)]
    public void FoodLeftOverNeverTakesASlot(uint price) => Assert.Equal(0, Assert.Single(BagListingPolicy.Choose(
        [Line(1, 30, 50, fullOnly: true) with { FillerDays = 14m, UnitPrice = price }], 5)).Listings);

    [Fact]
    public void ASlotIsNotFilledWithWhatWouldStayUpForWeeks()
    {
        // Nine listings of 99 are up. At 65 a day that is nearly fourteen days; at 100 there is room for five more.
        Assert.Equal(0, BagListingPolicy.FillersFor(9, 891, 2_000, 99, 65m, 14m));
        Assert.Equal(5, BagListingPolicy.FillersFor(9, 891, 2_000, 99, 100m, 14m));
        // Whole listings only, and none when nobody is known to buy it.
        Assert.Equal(1, BagListingPolicy.FillersFor(9, 891, 197, 99, 200m, 14m));
        Assert.Equal(0, BagListingPolicy.FillersFor(9, 891, 2_000, 99, 0m, 14m));
    }

    [Fact]
    public void ASlowGoodGetsASecondListingOnlyIfItSellsWithinAWeek()
    {
        var days = ResaleStockPolicy.FillerDays(new() { Steady = true });
        Assert.Equal((7m, 14m, 14m), (days, ResaleStockPolicy.FillerDays(new()), ResaleStockPolicy.FillerDays(null)));
        BagLine Waiting(decimal perDay) => Line(1, 99, 99, slotsLeft: 0, price: 3_816, perDay: perDay) with
            { ListingsUp = 1, UnitsListed = 99, FillerDays = days };
        // The food that waited on 25 December beside a slot nothing else could fill: 49 a day are ours.
        Assert.Equal((1, 1), Chosen(Waiting(49m), 1));
        Assert.Equal((0, 0), Chosen(Waiting(49m), 0));
        Assert.Equal((0, 0), Chosen(Waiting(20m), 1));

        static (int, int) Chosen(BagLine line, int open) => BagListingPolicy.Choose([line], open).Select(x => (x.Listings, x.PastLimit)).Single();
    }

    [Fact]
    public void EmptySlotsGoToWhateverBringsInMostADay()
    {
        BagLine Full(uint id, uint price, decimal perDay, ulong up) => Line(id, 900, 99, slotsLeft: 0, price: price, perDay: perDay) with
            { ListingsUp = 9, UnitsListed = up, FillerDays = 14m };
        // The slower good is worth more a listing until enough of it is up.
        var chosen = BagListingPolicy.Choose([Full(1, 2_000, 1_000m, 891), Full(2, 2_400, 900m, 891)], 4).ToDictionary(x => x.Line.ItemId);
        Assert.Equal(4, chosen[1].Listings + chosen[2].Listings);
        Assert.True(chosen[1].Listings >= 1 && chosen[2].Listings >= 1);
    }

    [Fact]
    public void FoodWaitsForAWholeListingAndSellOffNeverWaits()
    {
        var chosen = BagListingPolicy.Choose([Line(1, 120, 50, fullOnly: true), Line(2, 7, 50, sellOff: true)], 0)
            .ToDictionary(x => x.Line.ItemId);
        Assert.Equal((2, 100u, 20u), (chosen[1].Listings, chosen[1].Units, chosen[1].Rest));
        Assert.Equal((1, 7u, 0u), (chosen[2].Listings, chosen[2].Units, chosen[2].Rest));
    }

    [Fact]
    public void TheRestOfASteadyLotFollowsAsSoonAsItsListingIsGone()
    {
        // Thirty were bought for listings of twenty. Nothing new is bought before all of them are gone.
        BagListings Choose(ProcurementRule rule, int slotsLeft, int freeSlots = 0) => Assert.Single(BagListingPolicy.Choose(
            [Line(1, 10, 20, slotsLeft: slotsLeft, sellOff: ResaleStockPolicy.ListsLeftovers(rule))], freeSlots));

        Assert.Equal((0, 0u), (Choose(new() { ItemId = 1, Steady = true }, 0) is var waiting ? waiting.Listings : -1, waiting.Units));
        Assert.Equal((1, 10u), (Choose(new() { ItemId = 1, Steady = true }, 1) is var follows ? follows.Listings : -1, follows.Units));
        // Any other line waits for more of it to come, unless a slot would stay empty meanwhile.
        Assert.Equal((0, 0u), (Choose(new() { ItemId = 1 }, 1) is var ordinary ? ordinary.Listings : -1, ordinary.Units));
        Assert.Equal(1, Choose(new() { ItemId = 1 }, 1, freeSlots: 1).Listings);
        Assert.False(ResaleStockPolicy.ListsLeftovers(null));
    }

    [Fact]
    public void AListingComesOutOfOneBagSlot()
    {
        // Sixty units in three slots of twenty make three listings of twenty, not one of sixty.
        var line = Line(1, 60, 40, stacks: [20, 20, 20]);
        var chosen = Assert.Single(BagListingPolicy.Choose([line], 60));
        Assert.True(chosen.Units <= 60);
        Assert.Equal(20u, chosen.Units / (uint)chosen.Listings);
    }

    [Fact]
    public void NoMoreIsListedThanTheItemsOwnLimitAndTheReserveAllow()
    {
        // 300 in the bags, 100 of them kept back, and one more listing allowed.
        var chosen = Assert.Single(BagListingPolicy.Choose([Line(1, 200, 50, slotsLeft: 1, stacks: [300])], 60));
        Assert.Equal((1, 50u), (chosen.Listings, chosen.Units));
        var kept = Assert.Single(BagListingPolicy.Choose([Line(1, 200, 50, stacks: [300])], 60));
        Assert.Equal(200u, kept.Units);
    }

    [Fact]
    public void ALotIsJudgedByItsOwnWorthExceptForFood()
    {
        var materia = ByValue();
        Assert.Equal(99u, PortfolioPolicy.UnitsJudgedByBar(materia, 99));
        Assert.Equal(40u, PortfolioPolicy.UnitsJudgedByBar(materia, 40));
        Assert.Equal(20u, PortfolioPolicy.UnitsJudgedByBar(materia, 3));
        Assert.Equal(99u, PortfolioPolicy.UnitsJudgedByBar(new() { Consumable = true, TargetStackSize = 99 }, 3));
        Assert.Equal(1u, PortfolioPolicy.UnitsJudgedByBar(ByValue(lot: 1), 1));
    }

    [Fact]
    public void TheSeasonWindsConsumablesDownAndNothingElse()
    {
        var now = new DateTimeOffset(2027, 2, 1, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(7m, ConsumableSeasonPolicy.CoverageDays(7m, null, now));
        Assert.Equal(7m, ConsumableSeasonPolicy.CoverageDays(7m, new DateTime(2027, 2, 23), now));
        // Five and a half days left: stock for four and a half of them.
        Assert.Equal(4.5m, ConsumableSeasonPolicy.CoverageDays(7m, new DateTime(2027, 2, 7), now));
        Assert.True(ConsumableSeasonPolicy.IsBuying(null, now));
        Assert.True(ConsumableSeasonPolicy.IsBuying(new DateTime(2027, 2, 7), now));
        Assert.False(ConsumableSeasonPolicy.IsBuying(new DateTime(2027, 2, 4), now));
        Assert.False(ConsumableSeasonPolicy.IsBuying(new DateTime(2027, 1, 20), now));
        // A coverage of zero would switch the limit off, so it never gets there.
        Assert.True(ConsumableSeasonPolicy.CoverageDays(7m, new DateTime(2027, 1, 20), now) > 0m);
    }
}
