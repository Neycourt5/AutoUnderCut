using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class AdaptiveShoppingTests
{
    [Theory]
    [InlineData(false, 100_000u, 10)]
    [InlineData(true, 100_000u, 10)]
    [InlineData(false, 4_000_000u, 0)]
    [InlineData(true, 4_000_000u, 0)]
    public void ExtraCapitalAndCapacityCannotLeakToNonPreferredStock(bool live, uint otherBudget, int otherSlots)
    {
        var markets = new[] { Market(1, 12_000), Market(2, 10_000) };
        var rules = new[] { Rule(1, true), Rule(2, false) };
        var planner = new ProcurementPlannerService();
        var plan = live
            ? planner.BuildLiveMarketPlan(new(markets, rules, "Siren", new HashSet<ulong>(),
                4_000_000, 10, 20, 20m, 100, Economics: ProcurementEconomicPolicy.Default,
                NonPreferredGilBudget: otherBudget, NonPreferredSaleSlots: otherSlots))
            : planner.BuildPlan(new(markets, rules, 4_000_000, 10, 20, 20m, 100, HomeWorld: "Siren",
                Economics: ProcurementEconomicPolicy.Default,
                NonPreferredGilBudget: otherBudget, NonPreferredSaleSlots: otherSlots));

        Assert.NotEmpty(plan.Orders);
        Assert.All(plan.Orders, o => Assert.Equal(1u, o.ItemId));
        Assert.True(plan.TotalCost > 1_000_000); // the old global 20% cap would reject every core stack
        Assert.True(plan.TotalCost <= 4_000_000);
        Assert.All(plan.Orders, o => Assert.InRange(o.NetRoiPercent, 10m, 20m));
    }

    [Fact]
    public void NonPreferredBudgetIsSharedAcrossTheBasketIncludingBuyerFees()
    {
        var planner = new ProcurementPlannerService();
        var plan = planner.BuildPlan(new([Market(1, 12_000), Market(2, 10_000)],
            [Rule(1, true), Rule(2, false)], 8_000_000, 10, 20, 20m, 100, HomeWorld: "Siren",
            Economics: ProcurementEconomicPolicy.Default, NonPreferredGilBudget: 2_000_000));
        var other = Assert.Single(plan.Orders, o => o.ItemId == 2);
        Assert.Equal(1_039_500UL, other.CapitalAtRisk);
        Assert.Contains(plan.Orders, o => o.ItemId == 1);
        Assert.True(plan.TotalCost > 2_000_000);
    }

    [Fact]
    public void AReallyGoodDealOfAnyGoodIsNotHeldToThePartOfTheGilForOtherStock()
    {
        // Item 2 would earn 36%, item 3 70%. Other stock may take little more than a million: one lot.
        var plan = new ProcurementPlannerService().BuildPlan(new([Market(1, 12_000), Market(2, 10_000), Market(3, 8_000)],
            [Rule(1, true), Rule(2, false), Rule(3, false)], 8_000_000, 20, 20, 20m, 100, HomeWorld: "Siren",
            Economics: ProcurementEconomicPolicy.Default with { GoodDealRoiPercent = 45m, SecondaryCoverageDays = 3m },
            NonPreferredGilBudget: 1_050_000, NonPreferredSaleSlots: 1));
        Assert.Equal((1, 3), (plan.Orders.Count(o => o.ItemId == 2), plan.Orders.Count(o => o.ItemId == 3)));
        Assert.Contains(plan.Orders, o => o.ItemId == 1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyReallyGoodDealsAreBoughtPastTheListingsOfATrip(bool buysAhead)
    {
        // Two listings are all a trip brings home. Items 1 and 2 would earn 14% and 36%, item 3 70%.
        var plan = new ProcurementPlannerService().BuildPlan(new([Market(1, 12_000), Market(2, 10_000), Market(3, 8_000)],
            [Rule(1, true), Rule(2, false), Rule(3, false)], 20_000_000, 2, 20, 20m, 100, HomeWorld: "Siren",
            Economics: ProcurementEconomicPolicy.Default with { GoodDealRoiPercent = 45m, SecondaryCoverageDays = 3m },
            GoodDealsNeedNoRoom: buysAhead));
        Assert.Equal(buysAhead ? 3 : 2, plan.Orders.Count);
        Assert.All(plan.Orders, o => Assert.Equal(3u, o.ItemId));
        Assert.Equal(["no room for another listing on this trip"],
            plan.DecisionLog.Where(x => x.ItemId is 1 or 2).Select(x => x.Reason).Distinct());
    }

    [Theory]
    // The trip has one listing, and the preferred line takes it. The other good would earn 70% as well.
    [InlineData(300, 3)]
    // Where it sells too little for an ordinary one, it needs a listing of the trip as before.
    [InlineData(3_000, 0)]
    public void AReallyGoodDealOfASmallGoodStillNeedsAListingOfTheTrip(int ordinaryFrom, int lots)
    {
        var plan = new ProcurementPlannerService().BuildPlan(new([Market(1, 8_000), Market(3, 8_000)],
            [Rule(1, true), Rule(3, false)], 20_000_000, 1, 20, 20m, 100, HomeWorld: "Siren",
            Economics: ProcurementEconomicPolicy.Default with
            {
                GoodDealRoiPercent = 45m, SecondaryCoverageDays = 3m, OpportunisticCoverageDays = 3m, HighVolumeMinimumSalesPerDay = ordinaryFrom,
            }, GoodDealsNeedNoRoom: true));
        Assert.Equal((3, lots), (plan.Orders.Count(o => o.ItemId == 1), plan.Orders.Count(o => o.ItemId == 3)));
    }

    [Theory]
    [InlineData(4_000_000u, 0, "enough waits in the bags, so of goods that are not preferred only a really good deal is bought")]
    [InlineData(4_000_000u, 1, "the 1 listing(s) for goods that are not preferred are taken; past them only a really good deal is bought")]
    [InlineData(1_050_000u, 9, "the part of the gil for other spare stock is used up; the rest is for preferred lines")]
    public void TheLogSaysWhetherTheGilOrTheListingsForOtherGoodsRanOut(uint gil, int listings, string reason)
    {
        var plan = new ProcurementPlannerService().BuildPlan(new([Market(2, 10_000)], [Rule(2, false)], 8_000_000, 20, 20, 20m, 100,
            HomeWorld: "Siren", Economics: ProcurementEconomicPolicy.Default with { SecondaryCoverageDays = 7m },
            NonPreferredGilBudget: gil, NonPreferredSaleSlots: listings));
        Assert.Equal(Math.Min(1, listings), plan.Orders.Count);
        Assert.Contains(plan.DecisionLog, x => !x.Selected && x.Reason == reason);
    }

    [Theory]
    // The lot promises 57,816 gil. Its listing earns that in a day, or in more than three.
    [InlineData(300, true)]
    [InlineData(30, false)]
    public void AHighMarginOnSomethingThatSitsForDaysIsNoGoodDeal(int salesPerDay, bool isOne)
    {
        ProcurementPlan Plan(uint? otherGil) => new ProcurementPlannerService().BuildPlan(new([Market(3, 800, 1_500, salesPerDay)],
            [Rule(3, false)], 8_000_000, 20, 20, 20m, 100, HomeWorld: "Siren", NonPreferredGilBudget: otherGil,
            Economics: ProcurementEconomicPolicy.Default with
            {
                GoodDealRoiPercent = 45m, GoodDealGilPerDay = 25_000m, SecondaryCoverageDays = 3m, OpportunisticCoverageDays = 3m,
            }));
        Assert.Equal(57_816u, Plan(null).Orders[0].ExpectedProfit);
        // Nothing is left for other spare stock, so only a really good deal is bought.
        Assert.Equal(isOne, Plan(0).Orders.Count > 0);
    }

    [Theory]
    // The 57,816 gil a day come from three listings of 33: 19,272 each.
    [InlineData(25_000, false)]
    [InlineData(19_000, true)]
    public void AGoodDealEarnsItsGilInEveryListingItFills(int gilPerDay, bool isOne)
    {
        var rule = Rule(3, false);
        rule.MarketListingUnits = 33;
        var plan = new ProcurementPlannerService().BuildPlan(new([Market(3, 800, 1_500, 3_000)], [rule], 8_000_000, 20, 20, 20m, 100,
            HomeWorld: "Siren", NonPreferredGilBudget: 0, Economics: ProcurementEconomicPolicy.Default with
            {
                GoodDealRoiPercent = 45m, GoodDealGilPerDay = gilPerDay, SecondaryCoverageDays = 3m, OpportunisticCoverageDays = 3m,
            }));
        Assert.Equal(isOne, plan.Orders.Count > 0);
    }

    [Fact]
    public void AReallyGoodDealIsStillHeldToWhatSmallGoodsMayTake()
    {
        ProcurementEconomicPolicy policy = ProcurementEconomicPolicy.Default with { GoodDealRoiPercent = 45m, HighVolumeMinimumSalesPerDay = 1_000m };
        var plan = new ProcurementPlannerService().BuildPlan(new([Market(3, 800, 1_500)], [Rule(3, false)], 8_000_000, 20, 20, 20m, 100,
            HomeWorld: "Siren", Economics: policy, Portfolio: new(OpportunisticMaximumPercent: 1m), NonPreferredGilBudget: 0, NonPreferredSaleSlots: 0));
        Assert.All(plan.Orders, o => Assert.Equal(PortfolioTier.Opportunistic, o.Tier));
        Assert.InRange(plan.TotalCost, 0u, 80_000u);
    }

    private static ProcurementRule Rule(uint item, bool preferred) => new()
    {
        ItemId = item, ItemName = $"Stock {item}", PreferredStock = preferred,
        RequireHighQuality = true, AllowHighQuality = true, TargetStackSize = 99, MaximumSaleSlots = 20,
    };

    private static ProcurementMarketItem Market(uint item, uint cost, uint home = 15_000, decimal salesPerDay = 300m) => new(item, $"Stock {item}",
        [new(item, 1, 1, "Siren", 1, home, 99, true),
         .. Enumerable.Range(2, 3).Select(i => new ProcurementMarketListing(item, (ulong)i, (ulong)i,
             "Cactuar", 2, cost, 99, true))],
        Enumerable.Range(1, 3).Select(i => new ProcurementSale(home, 700, true, DateTimeOffset.UtcNow.AddDays(-i))).ToArray(),
        HqSalesPerDay: salesPerDay);
}
