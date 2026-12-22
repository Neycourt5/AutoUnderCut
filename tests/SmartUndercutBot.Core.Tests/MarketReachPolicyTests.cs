using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// What a market that is not traded yet would earn, judged by the rules that decide real
/// purchases instead of by one cheap listing.
/// </summary>
public sealed class MarketReachPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 6, 0, 0, TimeSpan.Zero);
    private static readonly FeeModel Fees = new(5m, 5m);
    private readonly ProcurementPlannerService planner = new();

    private static MarketCandidate Candidate(uint id, uint home, uint elsewhere, decimal perDay = 300m, decimal sales = 12m, bool hq = false) =>
        new(id, $"Item {id}", hq, "Reagents", perDay, sales, home, elsewhere, "Cactuar", "", PriceSource.Saddlebag, Now);

    private static MarketItemFacts Facts(uint id, bool hq = false, bool food = false, int stack = 999, bool unique = false, bool tradable = true) =>
        new(id, $"Item {id}", tradable, hq, food, stack, food ? "Meals" : "Reagents", unique);

    // The live margins: 25% for ordinary stock, 35% for what is worth little a listing,
    // and 25,000 gil a lot.
    private static ProcurementPlanRequest Limits() => new([], [], 50_000_000, 60, 140, 25m, 0,
        MarketTaxPercent: 5m, HomeWorld: "Siren", MaximumWeeklySalesSharePercent: 100m, HighQualityOnly: true,
        Portfolio: PortfolioGates.Default with { MinimumProfitPerSaleSlot = 25_000 }, PortfolioCapacitySlots: 60,
        Economics: ProcurementEconomicPolicy.Default with
        {
            CoreHighVolumeRoiPercent = 20m, HighVolumeRoiPercent = 25m, StandardRoiPercent = 25m, AbsoluteMinimumRoiPercent = 20m,
            CaptureShare = 0.3m,
        });

    private static HomeMarketSnapshot Home(uint price = 2_000, decimal perDay = 300m, PurchaseSize[]? purchases = null) =>
        new(9, false, PriceSource.Universalis, Now, price, 10, 990, perDay, 12m, price, 40, price, 84, 2_100,
            purchases ?? [new(20, 30), new(40, 30), new(99, 24)]);

    private static WorldPriceSnapshot World(string name, params (uint Price, uint Quantity)[] cheapest) =>
        new(name, 9, false, PriceSource.Universalis, Now, cheapest.Length, (ulong)cheapest.Sum(x => x.Quantity),
            cheapest.Select(x => new RememberedListing(0, 0, x.Price, x.Quantity)).ToArray());

    private MarketReach Measure(HomeMarketSnapshot home, params WorldPriceSnapshot[] worlds) => MarketReachPolicy.Measure(
        planner, Limits(), MarketReachPolicy.RuleFor(Candidate(9, 2_000, 1_000), Facts(9)), home, worlds, 100_000, Now);

    [Fact]
    public void OnlyWhatTheRulesWouldBuyCounts()
    {
        // A cheap single unit makes the ranking look good and earns nothing.
        Assert.Equal(MarketReach.Nothing, Measure(Home(), World("Cactuar", (500, 1))));

        var found = Measure(Home(perDay: 400m), World("Cactuar", (1_000, 99), (1_900, 99)), World("Faerie", (1_100, 99)));
        Assert.Equal((2, 2, "Cactuar"), (found.Lots, found.Worlds, found.BestWorld));
        // 99 bought at 1,000 and sold at 1,999, both fees taken: just under 85,000.
        Assert.InRange(found.BestWorldProfit, 80_000m, 85_000m);
        Assert.InRange(found.Profit, 145_000m, 165_000m);
        Assert.Equal(1_999u, found.ResalePrice);
    }

    [Fact]
    public void NothingIsPromisedWithoutAHomePrice()
    {
        Assert.Equal(MarketReach.Nothing, Measure(Home(price: 0), World("Cactuar", (500, 99))));
        Assert.Equal(MarketReach.Nothing, Measure(Home()));
    }

    [Fact]
    public void ALotThatOurShareOfTheBuyersWouldTakeWeeksToClearIsNotCounted()
    {
        // Fifteen units a day, bought in ones and twos: 99 would last for weeks.
        Assert.Equal(MarketReach.Nothing, Measure(Home(perDay: 15m, purchases: [new(1, 60), new(2, 20)]), World("Cactuar", (1_000, 99))));
    }

    [Fact]
    public void TheShortlistTakesWhatCouldBeStockedAndIsNotTradedYet()
    {
        MarketCandidate[] found =
        [
            Candidate(1, 2_000, 1_000),                 // traded already
            Candidate(2, 2_000, 1_000),                 // can only be held once
            Candidate(3, 2_000, 1_900),                 // no margin
            Candidate(4, 2_000, 0),                     // nobody else sells it
            Candidate(5, 2_000, 1_000, perDay: 100m),
            Candidate(6, 2_000, 1_000, perDay: 900m),
            Candidate(7, 2_000, 1_000),                 // untradable
        ];
        var chosen = MarketReachPolicy.Shortlist(found, new HashSet<uint> { 1 }, Fees, true,
            id => Facts(id, unique: id == 2, tradable: id != 7), 25m);
        Assert.Equal([6u, 5u], chosen.Select(x => x.ItemId));
        Assert.Single(MarketReachPolicy.Shortlist(found, new HashSet<uint> { 1 }, Fees, true, id => Facts(id), 25m, maximum: 1));
    }

    [Fact]
    public void OneAbsurdlyCheapListingDoesNotOutrankARealGap()
    {
        // One gil elsewhere is somebody's joke; the other market is twenty times larger.
        var chosen = MarketReachPolicy.Shortlist(
            [Candidate(1, 2_000, 1, perDay: 50m), Candidate(2, 2_000, 1_000, perDay: 1_000m)],
            new HashSet<uint>(), Fees, true, id => Facts(id), 25m);
        Assert.Equal([2u, 1u], chosen.Select(x => x.ItemId));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, false, true, false)]  // asked for high quality it cannot have
    [InlineData(false, true, true, false)]  // only high quality is bought, and it exists
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]  // materials have one quality
    public void OnlyTheQualityThatIsBoughtIsStocked(bool candidateHq, bool canBeHq, bool highQualityOnly, bool buyable) =>
        Assert.Equal(buyable, MarketReachPolicy.IsBuyable(Candidate(1, 2_000, 1_000, hq: candidateHq), Facts(1, hq: canBeHq), highQualityOnly));

    [Fact]
    public void ANewLineNeverSellsWhatThePlayerAlreadyHolds()
    {
        var material = MarketReachPolicy.RuleFor(Candidate(9, 2_000, 1_000), Facts(9));
        Assert.True(material.ReserveHeldUnits);
        Assert.False(material.PreferredStock);
        Assert.Equal((99, 0, true, false), (material.TargetStackSize, material.ListingStackSize, material.ListByValue, material.Consumable));
        // Until the bags have been looked at it is neither listed nor bought.
        Assert.False(ResaleStockPolicy.CanListFromBags(material, "Item 9", false));

        var food = MarketReachPolicy.RuleFor(Candidate(9, 2_000, 1_000, perDay: 240m, sales: 12m, hq: true), Facts(9, hq: true, food: true));
        Assert.Equal((20, false, true, true), (food.ListingStackSize, food.ListByValue, food.Consumable, food.RequireHighQuality));

        var gear = MarketReachPolicy.RuleFor(Candidate(9, 90_000, 20_000, hq: true), Facts(9, hq: true, stack: 1));
        Assert.Equal(1, gear.TargetStackSize);
    }

    [Fact]
    public void ALineThatStillHasToLookAtTheBagsIsNotBought()
    {
        var rule = MarketReachPolicy.RuleFor(Candidate(9, 2_000, 1_000), Facts(9));
        var market = new ProcurementMarketItem(9, "Item 9",
            [new(9, 1, 1, "Siren", 1, 2_000, 99, false), new(9, 2, 2, "Cactuar", 2, 1_000, 99, false)],
            Enumerable.Range(1, 6).Select(i => new ProcurementSale(2_000, 99, false, DateTimeOffset.UtcNow.AddHours(-i * 20))).ToArray());
        Assert.Empty(planner.BuildPlan(Limits() with { Markets = [market], Rules = [rule] }).Orders);
        rule.ReserveHeldUnits = false;
        Assert.Single(planner.BuildPlan(Limits() with { Markets = [market], Rules = [rule] }).Orders);
    }

    [Fact]
    public void OtherGoodsAreOnlyAddedWhenAskedForAndWithATripsWorthOfProfit()
    {
        MarketReach Worth(decimal profit) => new(profit, 100_000, 2, 1, "Cactuar", profit, 1_999, 99);
        MarketCandidate[] found =
        [
            Candidate(1, 2_000, 1_000) with { Reach = Worth(200_000) },
            Candidate(2, 2_000, 1_000) with { Reach = Worth(40_000) },
            Candidate(3, 2_000, 1_000),
            Candidate(4, 2_000, 1_000, sales: 2m) with { Reach = Worth(300_000) },
        ];
        IReadOnlyList<ProcurementRule> Propose(bool any) =>
            MarketDiscoveryPolicy.ProposeFromHomeRanking(found, id => Facts(id), new HashSet<uint>(), Fees, any);

        Assert.Empty(Propose(false));
        var line = Assert.Single(Propose(true));
        Assert.Equal((1u, true, true), (line.ItemId, line.DiscoveredAutomatically, line.ReserveHeldUnits));
    }

    [Fact]
    public void AMapThatCanOnlyBeHeldOnceIsNeverProposed()
    {
        var map = Candidate(1, 40_000, 10_000, perDay: 60m, sales: 60m) with { Reach = new(500_000m, 1, 1, 1, "Cactuar", 500_000m, 1, 1) };
        Assert.Empty(MarketDiscoveryPolicy.ProposeFromHomeRanking([map], id => Facts(id, unique: true), new HashSet<uint>(), Fees, true));
    }
}
