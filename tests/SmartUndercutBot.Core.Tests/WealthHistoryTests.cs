using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class WealthHistoryTests
{
    private static readonly DateTimeOffset Start = new(2026, 9, 7, 12, 0, 0, TimeSpan.Zero);

    private static WealthSample Sample(int minutes, ulong total) =>
        new(Start.AddMinutes(minutes), total / 2, total / 2, total);

    [Fact]
    public void RapidScansPreserveTheStartingPointAndUpdateTheLatestPoint()
    {
        var history = new WealthHistory();
        var interval = TimeSpan.FromMinutes(15);
        Assert.True(history.Record(Sample(0, 1_000), interval));
        Assert.True(history.Record(Sample(5, 2_000), interval));
        Assert.True(history.Record(Sample(10, 3_000), interval));

        Assert.Equal([1_000ul, 3_000ul], history.Samples.Select(x => x.Total));

        // A new fixed interval appends, without erasing the original baseline.
        Assert.True(history.Record(Sample(30, 4_000), interval));
        Assert.Equal(3, history.Samples.Count);
    }

    [Fact]
    public void FrequentScansCannotSlideTheIntervalForwardForever()
    {
        var history = new WealthHistory();
        for (var minute = 0; minute <= 60; minute += 5)
            history.Record(Sample(minute, (ulong)(1_000 + minute)), TimeSpan.FromMinutes(15));

        Assert.Equal([0, 10, 25, 40, 55, 60],
            history.Samples.Select(x => (int)(x.At - Start).TotalMinutes));
    }

    [Fact]
    public void AnIdenticalTimestampReplacesThePointWithoutAddingAZeroLengthSegment()
    {
        var history = new WealthHistory([Sample(0, 1_000)]);
        history.Record(Sample(0, 2_000), TimeSpan.Zero);
        Assert.Equal(2_000ul, Assert.Single(history.Samples).Total);
    }

    [Fact]
    public void AnOutOfOrderSampleIsRefusedRatherThanDrawingBackwards()
    {
        var history = new WealthHistory();
        history.Record(Sample(60, 5_000), TimeSpan.FromMinutes(15));
        Assert.False(history.Record(Sample(30, 1_000), TimeSpan.FromMinutes(15)));
        Assert.Single(history.Samples);
    }

    [Fact]
    public void OnlyACompleteFullBellScanBecomesAPoint()
    {
        Assert.Null(WealthHistory.FromValuation(Valuation(isComplete: false, isFullBell: true), Start));
        Assert.Null(WealthHistory.FromValuation(Valuation(isComplete: true, isFullBell: false), Start));

        var sample = WealthHistory.FromValuation(Valuation(isComplete: true, isFullBell: true), Start);
        Assert.NotNull(sample);
        Assert.Equal(500ul, sample.Gil);
        Assert.Equal(9_000ul, sample.Total);
    }

    [Fact]
    public void BagStockIsPreservedAsASeparateComponentWithoutAddingItToTheTotalTwice()
    {
        var valuation = Valuation(isComplete: true, isFullBell: true) with
        {
            EstimatedBagNetValue = 2_000,
            ProjectedWealthMarketAligned = 11_000,
        };
        var sample = WealthHistory.FromValuation(valuation, Start)!;
        Assert.Equal(2_000ul, sample.BagNet);
        Assert.Equal(8_500ul, sample.ListedNet);
        Assert.Equal(11_000ul, sample.Total);
    }

    [Fact]
    public void OlderSavedHistoryWithoutBagValuesStillLoads()
    {
        var sample = System.Text.Json.JsonSerializer.Deserialize<WealthSample>(
            """{"At":"2026-09-07T12:00:00+00:00","Gil":500,"ListedNet":8500,"Total":9000}""");
        Assert.NotNull(sample);
        Assert.Equal(9_000ul, sample.Total);
        Assert.Equal(0ul, sample.BagNet);
    }

    [Fact]
    public void BuyingLeavesNetWorthAsItIsAndOnlyTheSaleMovesIt()
    {
        var before = Sample(0, 0) with { Gil = 1_000_000, StockCost = 5_000_000 };
        var bought = before with { Gil = 200_000, StockCost = 5_800_000 };
        var sold = bought with { Gil = 1_250_000, StockCost = 5_000_000 };
        Assert.Equal(6_000_000ul, before.Worth);
        Assert.Equal(before.Worth, bought.Worth);
        Assert.Equal(6_250_000ul, sold.Worth);
    }

    [Fact]
    public void TheCostOfTheStockIsSavedAndWhatFollowsFromItIsNot()
    {
        var saved = System.Text.Json.JsonSerializer.Serialize(Sample(0, 1_000) with { StockCost = 700 });
        Assert.DoesNotContain("\"Worth\"", saved);
        Assert.Equal(1_200ul, System.Text.Json.JsonSerializer.Deserialize<WealthSample>(saved)!.Worth);
        // Points saved before the cost was recorded.
        Assert.Null(Sample(0, 1_000).Worth);
    }

    [Fact]
    public void ALongHistoryThinsWithoutLosingWhereItStarted()
    {
        var history = new WealthHistory();
        var interval = TimeSpan.FromMinutes(15);
        for (var i = 0; i <= WealthHistory.MaximumSamples * 2; i++)
            history.Record(Sample(i * 20, (ulong)(1_000 + i)), interval);

        Assert.InRange(history.Samples.Count, 2, WealthHistory.MaximumSamples);
        Assert.Equal(Start, history.Samples[0].At);
        Assert.Equal((ulong)(1_000 + WealthHistory.MaximumSamples * 2), history.Samples[^1].Total);
        // Still ordered after thinning, or the plot would zigzag in time.
        Assert.Equal(history.Samples.OrderBy(x => x.At), history.Samples);
    }

    [Fact]
    public void StoredSamplesAreRestoredInOrder()
    {
        var history = new WealthHistory([Sample(60, 2_000), Sample(0, 1_000)]);
        Assert.Equal([1_000ul, 2_000ul], history.Samples.Select(x => x.Total));
    }

    [Fact]
    public void RestoringAnOversizedHistoryStillPreservesTheOriginalBaseline()
    {
        var history = new WealthHistory(Enumerable.Range(0, WealthHistory.MaximumSamples * 4)
            .Select(x => Sample(x, (ulong)x)));
        Assert.InRange(history.Samples.Count, 2, WealthHistory.MaximumSamples);
        Assert.Equal(Start, history.Samples[0].At);
        Assert.Equal((ulong)(WealthHistory.MaximumSamples * 4 - 1), history.Samples[^1].Total);
    }

    private static PortfolioValuation Valuation(bool isComplete, bool isFullBell) => new(
        Start, Start, isFullBell, isComplete, 1, 1, 1, 1,
        GrossAskingValue: 10_000,
        EstimatedGrossValue: 9_000,
        EstimatedNetAtAsking: 9_500,
        EstimatedNetMarketAligned: 8_500,
        EstimatedMarkdown: 1_000,
        PlayerGil: 500,
        RetainerGil: 0,
        CurrentGil: 500,
        ProjectedWealthAtAsking: 10_000,
        ProjectedWealthMarketAligned: 9_000,
        LiveEstimatedListings: 1,
        Retainers: []);
}
