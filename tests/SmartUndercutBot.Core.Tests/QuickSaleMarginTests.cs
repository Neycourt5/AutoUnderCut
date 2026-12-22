using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Core.Tests.Automation;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// The optional thinner margin for stock that sells within a day. It is off unless the
/// player sets it, and it never applies to stock that would have to wait its turn.
/// </summary>
public sealed class QuickSaleMarginTests
{
    private const uint Home = 10_000;
    // Bought at 7,900 and sold just under 10,000 a lot returns about 14.5% after both fees.
    private const uint ThinLot = 7_900;
    private const uint GoodLot = 7_000;

    private static ProcurementEconomicPolicy Policy(decimal quickSale) => new(
        PreferredCoverageDays: 7m, CoreHighVolumeRoiPercent: 20m, HighVolumeRoiPercent: 25m, StandardRoiPercent: 25m,
        LowValueRoiPercent: 35m, AbsoluteMinimumRoiPercent: 20m, EmergencyMaximumSlotsPerItem: 9,
        BulkPreferredPurchases: true, CaptureShare: 0.5m, QuickSaleRoiPercent: quickSale, QuickSaleDays: 1m);

    private static ProcurementPlan Plan(decimal quickSale, uint[] lots, uint held = 0, int sales = 4)
    {
        var now = DateTimeOffset.UtcNow;
        // Three hundred a day on the whole market, half of them ours.
        var market = new ProcurementMarketItem(1, "Raid Food",
            [new(1, 100, 200, "Siren", 1, Home, 99, true),
             .. lots.Select((price, i) => new ProcurementMarketListing(1, 101 + (ulong)i, 201 + (ulong)i, "Cactuar", 2, price, 99, true))],
            Enumerable.Range(1, sales).Select(i => new ProcurementSale(Home, 525, true, now.AddDays(-i * 0.5))).ToArray(),
            HqSalesPerDay: 300m);
        var rule = new ProcurementRule
        {
            ItemId = 1, ItemName = "Raid Food", TargetStackSize = 99, MaximumSaleSlots = 8, MinimumWeeklyUnitsSold = 20,
            PreferredStock = true, AllowHighQuality = true, RequireHighQuality = true,
        };
        return new ProcurementPlannerService().BuildPlan(new([market], [rule], 50_000_000, 20, 60, 25m, 100,
            HomeWorld: "Siren", OwnedStock: held == 0 ? null : [new(1, true, held, 1)], MaximumWeeklySalesSharePercent: 25m,
            Portfolio: new(75m, 10m, 25_000), PortfolioCapacitySlots: 60, Economics: Policy(quickSale)));
    }

    [Theory]
    [InlineData(0, 0.5, 20)] // off
    [InlineData(12, 0.5, 12)]
    [InlineData(12, 1, 12)]
    [InlineData(12, 1.01, 20)] // more stock than a day clears
    [InlineData(30, 0.5, 20)] // it can only lower the bar
    public void TheThinnerMarginIsOnlyForWhatSellsWithinTheDay(double quickSale, double daysToClear, double expected) =>
        Assert.Equal((decimal)expected, PortfolioPolicy.RoiPercentFor(Policy((decimal)quickSale), 20m, (decimal)daysToClear));

    [Fact]
    public void AThinLotIsLeftUnlessThePlayerAllowsIt()
    {
        Assert.Empty(Plan(0m, [ThinLot]).Orders);
        var order = Assert.Single(Plan(12m, [ThinLot]).Orders);
        Assert.Equal(12m, order.RequiredRoiPercent);
        Assert.InRange(order.NetRoiPercent, 12m, 20m);
        // Fifteen per cent is still too much to ask of this one.
        Assert.Empty(Plan(15m, [ThinLot]).Orders);
    }

    [Fact]
    public void StockAlreadyWaitingUsesUpTheDay()
    {
        // 50 held and 99 more are a day's worth of our own sales; 60 held are more.
        Assert.Single(Plan(12m, [ThinLot], held: 50).Orders);
        Assert.Empty(Plan(12m, [ThinLot], held: 60).Orders);
        // Good lots do not depend on it.
        Assert.Single(Plan(12m, [GoodLot], held: 60).Orders);
    }

    [Fact]
    public void ASecondThinLotDoesNotRideOnTheFirst()
    {
        var plan = Plan(12m, [ThinLot, ThinLot]);
        Assert.Single(plan.Orders);
        Assert.Contains(plan.DecisionLog, x => !x.Selected && x.Reason.Contains("only taken on stock that sells within"));
        // Behind a good lot there is no day left for a thin one either.
        Assert.Equal(GoodLot, Assert.Single(Plan(12m, [ThinLot, GoodLot]).Orders).PricePerUnit);
        Assert.Equal(2, Plan(12m, [GoodLot, GoodLot]).Orders.Count);
    }

    [Fact]
    public void AMarketWithHardlyAnySalesKeepsTheOrdinaryMargin() =>
        Assert.Empty(Plan(12m, [ThinLot], sales: 2).Orders);

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(12, 0, 1)]
    // The trip was planned with nothing in the bags, but 400 are there by the time it buys.
    [InlineData(12, 400, 0)]
    public void TheBoardIsCheckedAgainstTheSameMarginAndTheStockHeldNow(double quickSale, int arrivedMeanwhile, int purchases)
    {
        using var run = new ProcurementControllerTests.Route(priority: true);
        run.Config.Current.EnableStockAutomation();
        run.Config.Current.ContinueShoppingWhenStocked = true;
        run.Config.Current.ProcurementFastMoverRoiPercent = 20m;
        run.Config.Current.ProcurementAbsoluteMinimumRoiPercent = 20m;
        run.Config.Current.ProcurementFillRoiPercent = 25m;
        run.Config.Current.ProcurementMinimumRoiPercent = 25m;
        run.Config.Current.ProcurementHighVolumeRoiPercent = 25m;
        run.Config.Current.ProcurementQuickSaleRoiPercent = (decimal)quickSale;
        run.Config.Current.BagListingReservePerItem = 0;
        run.Config.Current.ProcurementRules[0].PreferredStock = true;
        run.Repricing.LastKnownFreeSaleSlots = 10;
        run.Repricing.ListedStock = [new(999, false, 1200, 50)];
        run.Game.Gil = 4_000_000;
        run.Game.AutomaticWorldArrival = run.Game.AutomaticPurchaseConfirmation = true;
        run.Game.DemandMarkets = [new(1, "Popcorn", [],
            Enumerable.Range(1, 3).Select(i => new ProcurementSale(15_000, 700, true,
                DateTimeOffset.UtcNow.AddDays(-i))).ToArray(), HqSalesPerDay: 300m)];
        var compared = false;
        run.Game.LiveProvider = (world, item) =>
        {
            if (world != "Cactuar")
                return world == "Siren" ? [new(0, item, 11, 21, 15_000, 99, true, 0)] : [];
            // Its first reading is the comparison, the second the purchase.
            if (compared && arrivedMeanwhile > 0)
                run.Game.Inventory = arrivedMeanwhile;
            compared = true;
            return [new(0, item, 10, 20, 12_000, 99, true, 59_400)]; // about 13% after fees
        };
        run.Tick();
        for (var i = 0; i < 500 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.Equal(purchases, run.Game.Purchases);
        Assert.Equal(quickSale > 0, run.Log.Messages.Any(x => x.StartsWith("SCOUT BUY")));
    }
}
