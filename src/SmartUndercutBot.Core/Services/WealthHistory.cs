using System.Text.Json.Serialization;
using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <param name="Total">Gil and everything held for trade at today's prices, after fees.</param>
/// <param name="StockCost">What that stock had cost; the part nobody knows the cost of counts at today's price. Null for a point saved
/// before this was recorded.</param>
public sealed record WealthSample(DateTimeOffset At, ulong Gil, ulong ListedNet, ulong Total, ulong BagNet = 0, ulong? StockCost = null)
{
    /// <summary>
    /// Gil plus what the stock had cost. Buying leaves it as it is, because gil only turns into stock,
    /// and a sale moves it by what it earned. The total at today's prices would rise with every purchase.
    /// </summary>
    [JsonIgnore]
    public ulong? Worth => StockCost is { } cost ? Gil + cost : null;
}

/// <summary>
/// A thinned time series of account wealth, recorded from completed retainer
/// valuations. Only complete full-bell scans are worth plotting: a partial scan
/// sees some retainers and would draw a cliff that never happened.
/// </summary>
public sealed class WealthHistory
{
    public const int MaximumSamples = 720;

    private readonly List<WealthSample> samples = [];

    public WealthHistory(IEnumerable<WealthSample>? existing = null)
    {
        if (existing is null)
            return;
        samples.AddRange(existing.Where(x => x is not null).OrderBy(x => x.At));
        Thin();
    }

    public IReadOnlyList<WealthSample> Samples => samples;

    /// <summary>
    /// Keeps the first point and the latest point in each interval. Intervals are
    /// anchored to the start of the series, so frequent scans cannot keep moving
    /// the interval forward and erase all visible history.
    /// </summary>
    public bool Record(WealthSample sample, TimeSpan minimumInterval)
    {
        ArgumentNullException.ThrowIfNull(sample);
        if (samples.Count > 0)
        {
            var newest = samples[^1];
            // An out-of-order sample would draw the line backwards; ignore it.
            if (sample.At < newest.At)
                return false;
            if (sample.At == newest.At ||
                (samples.Count > 1 && minimumInterval > TimeSpan.Zero &&
                 (sample.At - samples[0].At).Ticks / minimumInterval.Ticks ==
                 (newest.At - samples[0].At).Ticks / minimumInterval.Ticks))
            {
                samples[^1] = sample;
                return true;
            }
        }
        samples.Add(sample);
        Thin();
        return true;
    }

    public static WealthSample? FromValuation(PortfolioValuation valuation, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(valuation);
        // Anything less than a finished full-bell pass is a partial view of the
        // account and would plot as a drop that never happened.
        if (!valuation.IsComplete || !valuation.IsFullBellRun)
            return null;
        return new(at, valuation.CurrentGil, valuation.EstimatedNetMarketAligned,
            valuation.ProjectedWealthMarketAligned, valuation.EstimatedBagNetValue);
    }

    // Halve the resolution of the oldest half rather than dropping the start of the
    // series, so a long history keeps its shape instead of losing where it began.
    private void Thin()
    {
        while (samples.Count > MaximumSamples)
        {
            var keep = new List<WealthSample>(samples.Count);
            var half = samples.Count / 2;
            for (var i = 0; i < samples.Count; i++)
                if (i >= half || i % 2 == 0)
                    keep.Add(samples[i]);
            samples.Clear();
            samples.AddRange(keep);
        }
    }
}
