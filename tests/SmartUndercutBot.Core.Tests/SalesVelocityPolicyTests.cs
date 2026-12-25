using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class SalesVelocityPolicyTests
{
    [Fact]
    public void MissingHqRateUsesOnlyValidHqUnitsAcrossSevenDays()
    {
        var now = DateTimeOffset.UtcNow;
        var market = new ProcurementMarketItem(1, "Food", [], [
            new(100, 70, true, now.AddDays(-1)),
            new(100, 7000, false, now.AddDays(-1)),
            new(100, 7000, true, now.AddDays(-8)),
            new(100, 7000, true, now.AddMinutes(1)),
            new(0, 7000, true, now.AddDays(-1)),
        ], NqSalesPerDay: 9000);
        Assert.Equal(10m, SalesVelocityPolicy.DailyUnits(market, true, now));
        Assert.Equal(9000m, SalesVelocityPolicy.DailyUnits(market, false, now));
    }

    [Fact]
    public void ReportedZeroDefersToObservedSalesButInventsNothing()
    {
        // Universalis reports 0 both for "nothing sold" and for "no window of data
        // for this quality". Taken literally it used to veto the seven-day fallback,
        // so an item with 700 observed HQ sales scored as if it never moved - which
        // then denied it the volume margin bar and made coverage refuse to size a
        // position. Recorded sales are unambiguous evidence; the zero is not.
        var withHistory = new ProcurementMarketItem(1, "Food", [],
            [new(100, 700, true, DateTimeOffset.UtcNow.AddDays(-1))], HqSalesPerDay: 0);
        Assert.Equal(100m, SalesVelocityPolicy.DailyUnits(withHistory, true));

        // With nothing to corroborate it, a reported zero still yields zero. The
        // fallback reports what was observed; it never manufactures demand.
        var withoutHistory = new ProcurementMarketItem(1, "Food", [], [], HqSalesPerDay: 0);
        Assert.Equal(0m, SalesVelocityPolicy.DailyUnits(withoutHistory, true));

        // A quality with no sales of its own is not lent the other quality's rate.
        var otherQualityOnly = new ProcurementMarketItem(1, "Food", [],
            [new(100, 700, false, DateTimeOffset.UtcNow.AddDays(-1))], HqSalesPerDay: 0);
        Assert.Equal(0m, SalesVelocityPolicy.DailyUnits(otherQualityOnly, true));
    }

    [Fact]
    public void ProfitVelocityBeatsALargerProfitThatSitsInTheSlotForWeeks()
    {
        // Both stacks are worth trading, so both reach the secondary tier and the
        // plan is decided on profit per day of slot occupancy: 8,450 gil turning
        // over in hours is worth more than 17,950 gil that takes five days.
        var now = DateTimeOffset.UtcNow;
        var markets = new[] {
            new ProcurementMarketItem(1, "Slow food", [new(1, 11, 21, "Cactuar", 1, 1_000, 100, false)],
                [new(20_000, 700, false, now.AddDays(-1))], NqSalesPerDay: 20),
            new ProcurementMarketItem(2, "Fast food", [new(2, 12, 22, "Cactuar", 1, 1_000, 100, false)],
                [new(10_000, 700, false, now.AddDays(-1))], NqSalesPerDay: 500),
        };
        var rules = new[] {
            new ProcurementRule { ItemId = 1, ItemName = "Slow food", TourPriority = 0, TargetStackSize = 100 },
            new ProcurementRule { ItemId = 2, ItemName = "Fast food", TourPriority = 5, TargetStackSize = 100 },
        };
        var plan = new ProcurementPlannerService().BuildPlan(new(markets, rules, 500_000, 1, 10,
            MinimumRoiPercent: 20, MinimumProfitPerUnit: 10, Portfolio: PortfolioGates.Default));
        var order = Assert.Single(plan.Orders);
        Assert.Equal(2u, order.ItemId);
        Assert.Equal(PortfolioTier.Secondary, order.Tier);
        Assert.Equal(500m, order.SalesPerDay);
        Assert.True(order.ExpectedProfit > 0);
    }

    [Fact]
    public void ASalesListThatWasCutOffIsMeasuredOverTheDaysItCovers()
    {
        var now = DateTimeOffset.UtcNow;
        // A hundred sales of 50 units in two and a half days: 2,000 a day. Universalis
        // spreads the same hundred over a week and calls it 714.
        var sales = Enumerable.Range(0, 100)
            .Select(i => new ProcurementSale(2_000, 50, true, now.AddDays(-2.5 * (i + 1) / 100))).ToArray();
        var measured = SalesVelocityPolicy.Measured(714m, sales, true, requested: 100, now)!.Value;
        Assert.InRange(measured, 1_950m, 2_000m);
        // The other quality did not sell at all, and is not given this one's rate.
        Assert.Equal(0m, SalesVelocityPolicy.Measured(0m, sales, false, requested: 100, now));
    }

    [Fact]
    public void ACutOffListIsRecognisedThoughTheOtherQualityWasTakenOutOfIt()
    {
        var now = DateTimeOffset.UtcNow;
        // Three hundred sales were asked for, six of them were of the other quality. What is
        // left covers three and a half days of a holiday rush, 4,200 units a day.
        var sales = Enumerable.Range(0, 294)
            .Select(i => new ProcurementSale(2_000, 50, true, now.AddDays(-3.5 * (i + 1) / 294))).ToArray();
        Assert.InRange(SalesVelocityPolicy.Measured(2_100m, sales, true, requested: 300, now)!.Value, 4_150m, 4_200m);
        // Clearly fewer than were asked for: that is every sale there was.
        Assert.Equal(2_100m, SalesVelocityPolicy.Measured(2_100m, sales[..260], true, requested: 300, now));
    }

    [Fact]
    public void ACompleteSalesListKeepsTheReportedRate()
    {
        var now = DateTimeOffset.UtcNow;
        var sales = Enumerable.Range(0, 60).Select(i => new ProcurementSale(2_000, 50, true, now.AddHours(-i))).ToArray();
        // Fewer than were asked for: this is every sale there was.
        Assert.Equal(400m, SalesVelocityPolicy.Measured(400m, sales, true, requested: 300, now));
        Assert.Null(SalesVelocityPolicy.Measured(null, sales, true, requested: 300, now));
        Assert.Equal(400m, SalesVelocityPolicy.Measured(400m, [], true, requested: 0, now));
        // Full, but it reaches back the whole week anyway.
        var week = Enumerable.Range(0, 60).Select(i => new ProcurementSale(2_000, 50, true, now.AddHours(-3 * i))).ToArray();
        Assert.Equal(400m, SalesVelocityPolicy.Measured(400m, week, true, requested: 60, now));
    }

    [Fact]
    public void OneBusyEveningIsNotADailyRate()
    {
        var now = DateTimeOffset.UtcNow;
        // A hundred units in two hours is at most a hundred a day until more is known.
        var sales = Enumerable.Range(0, 10).Select(i => new ProcurementSale(2_000, 10, true, now.AddMinutes(-12 * (i + 1)))).ToArray();
        Assert.Equal(90m, SalesVelocityPolicy.Measured(14m, sales, true, requested: 10, now));
        // Never below what was reported.
        Assert.Equal(250m, SalesVelocityPolicy.Measured(250m, sales, true, requested: 10, now));
    }

    [Fact]
    public void HighVelocityDoesNotBypassBudgetOrProfitGuards()
    {
        var market = new ProcurementMarketItem(1, "Fast dye", [new(1, 11, 21, "Cactuar", 1, 1000, 10, false)],
            [new(1000, 700, false, DateTimeOffset.UtcNow.AddDays(-1))], NqSalesPerDay: 10000);
        var rules = new[] { new ProcurementRule { ItemId = 1, ItemName = "Fast dye", TargetStackSize = 10 } };
        var planner = new ProcurementPlannerService();
        Assert.Empty(planner.BuildPlan(new([market], rules, 500_000, 1, 10,
            MinimumRoiPercent: 20, MinimumProfitPerUnit: 10)).Orders);
        var profitable = market with { RecentSales = [new(4000, 700, false, DateTimeOffset.UtcNow.AddDays(-1))] };
        Assert.Empty(planner.BuildPlan(new([profitable], rules, 100, 1, 10,
            MinimumRoiPercent: 20, MinimumProfitPerUnit: 10)).Orders);
    }
}
