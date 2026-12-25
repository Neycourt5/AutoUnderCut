using System.Globalization;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// The net worth graph, worked out apart from its drawing: the points of each line, the round
/// figures beside and below them, and how far net worth has moved. Positions run from 0 to 1,
/// left to right and bottom to top.
/// </summary>
public sealed class WealthGraph
{
    // A fall this deep that mends itself this soon was never a loss: a retainer had not been
    // counted, or gil had been spent on stock that was not in the bags yet.
    private const double Dip = 0.05;
    private static readonly TimeSpan DipTime = TimeSpan.FromHours(2);

    /// <summary>What happened in a stretch this long is not known, so it is not drawn like one that was watched.</summary>
    public static readonly TimeSpan Unwatched = TimeSpan.FromHours(36);

    /// <param name="Sample">The saved point behind it, for its other figures.</param>
    /// <param name="AfterGap">Nothing was recorded for a long time before it.</param>
    public readonly record struct Point(WealthSample Sample, ulong Value, double X, double Y, bool AfterGap);

    public readonly record struct Amount(double Y, long Gil);
    public readonly record struct Moment(double X, string Text);

    /// <summary>Gil plus stock at what it cost.</summary>
    public IReadOnlyList<Point> Worth { get; private init; } = [];
    /// <summary>The same with the stock at today's prices. Empty unless it was asked for.</summary>
    public IReadOnlyList<Point> AtPrices { get; private init; } = [];
    public IReadOnlyList<Amount> Amounts { get; private init; } = [];
    public IReadOnlyList<Moment> Moments { get; private init; } = [];
    /// <summary>How far net worth moved from the first point shown to the last. Null while there is nothing to compare.</summary>
    public (long Gil, TimeSpan Time)? Change { get; private init; }

    /// <param name="samples">Every saved point, oldest first.</param>
    /// <param name="window">How far back to look; zero for everything.</param>
    /// <param name="mostMoments">How many times have room below the graph.</param>
    public static WealthGraph Build(IReadOnlyList<WealthSample> samples, TimeSpan window, DateTimeOffset now, bool atPrices,
        int mostMoments, TimeZoneInfo? localTime = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var from = window > TimeSpan.Zero ? now - window : DateTimeOffset.MinValue;
        var worth = Cut(samples.Where(x => x.Worth is not null).Select(x => (x, x.At, x.Worth!.Value)), from);
        var prices = atPrices ? Cut(samples.Select(x => (x, x.At, x.Total)), from) : [];
        var all = worth.Concat(prices).ToArray();
        if (all.Length == 0)
            return new();

        var (start, end) = (all.Min(x => x.At), all.Max(x => x.At));
        var (least, most) = (all.Min(x => (double)x.Value), all.Max(x => (double)x.Value));
        // A change of a few gil must not look like a mountain.
        var step = ChartScale.Step(Math.Max(most - least, Math.Max(most / 100, 3)));
        var bottom = Math.Floor(least / step) * step;
        var top = Math.Max(Math.Ceiling(most / step) * step, bottom + step);
        double X(DateTimeOffset at) => end > start ? (at - start) / (end - start) : 1;
        double Y(double gil) => (gil - bottom) / (top - bottom);
        Point[] Placed(IReadOnlyList<(WealthSample Sample, DateTimeOffset At, ulong Value)> line) => line.Select((x, i) =>
            new Point(x.Sample, x.Value, X(x.At), Y(x.Value), i > 0 && x.At - line[i - 1].At > Unwatched)).ToArray();

        var amounts = new List<Amount>();
        for (var i = 0; bottom + i * step <= top + step / 2; i++)
            amounts.Add(new(Y(bottom + i * step), (long)(bottom + i * step)));
        return new()
        {
            Worth = Placed(worth), AtPrices = Placed(prices), Amounts = amounts,
            Moments = MomentsBetween(start, end, Math.Max(1, mostMoments), localTime ?? TimeZoneInfo.Local)
                .Select(x => new Moment(X(x.At), x.Text)).ToArray(),
            Change = worth.Count > 1 ? ((long)worth[^1].Value - (long)worth[0].Value, worth[^1].At - worth[0].At) : null,
        };
    }

    /// <summary>The part of a line that is in sight. One that was already running enters at the edge.</summary>
    private static List<(WealthSample Sample, DateTimeOffset At, ulong Value)> Cut(
        IEnumerable<(WealthSample Sample, DateTimeOffset At, ulong Value)> line, DateTimeOffset from)
    {
        var points = WithoutDips(line.ToArray());
        var first = points.FindIndex(x => x.At >= from);
        if (first < 0)
            return [];
        var seen = points.GetRange(first, points.Count - first);
        if (first > 0 && points[first - 1] is var before && seen[0].At > from && seen[0].At - before.At <= Unwatched)
        {
            var part = (from - before.At) / (seen[0].At - before.At);
            seen.Insert(0, (before.Sample, from, (ulong)(before.Value + ((double)seen[0].Value - before.Value) * part)));
        }
        return seen;
    }

    private static List<(WealthSample Sample, DateTimeOffset At, ulong Value)> WithoutDips(
        (WealthSample Sample, DateTimeOffset At, ulong Value)[] line)
    {
        var kept = new List<(WealthSample Sample, DateTimeOffset At, ulong Value)>(line.Length);
        for (var i = 0; i < line.Length; i++)
        {
            var mended = line[i].Value * (1 + Dip);
            if (kept.Count > 0 && kept[^1].Value >= mended &&
                line.Skip(i + 1).TakeWhile(x => x.At - line[i].At <= DipTime).Any(x => x.Value >= mended))
                continue;
            kept.Add(line[i]);
        }
        return kept;
    }

    /// <summary>Round local times: hours while they fit, then days, then months.</summary>
    private static IEnumerable<(DateTimeOffset At, string Text)> MomentsBetween(DateTimeOffset from, DateTimeOffset to, int most, TimeZoneInfo zone)
    {
        var culture = CultureInfo.CurrentCulture;
        var midnight = TimeZoneInfo.ConvertTime(from, zone).Date;
        var span = to - from;
        IEnumerable<DateTime> times;
        if (new[] { 1, 2, 3, 6, 12 }.FirstOrDefault(x => span.TotalHours / x <= most) is > 0 and var hours)
            times = Enumerable.Range(0, (int)(span.TotalHours / hours) + 24 / hours + 1).Select(x => midnight.AddHours(x * hours));
        else if (new[] { 1, 2, 7, 14 }.FirstOrDefault(x => span.TotalDays / x <= most) is > 0 and var days)
            // Weeks begin on a Monday, as day 0 of the calendar did.
            times = Enumerable.Range(0, (int)span.TotalDays + 2).Select(x => midnight.AddDays(x))
                .Where(x => (x - DateTime.MinValue).Days % days == 0);
        else
        {
            var months = new[] { 1, 2, 3, 6, 12 }.FirstOrDefault(x => span.TotalDays / 30 / x <= most, 12);
            times = Enumerable.Range(0, (int)(span.TotalDays / 28) + 2).Select(x => new DateTime(midnight.Year, midnight.Month, 1).AddMonths(x))
                .Where(x => (x.Month - 1) % months == 0);
        }
        var hour = culture.DateTimeFormat.ShortTimePattern.Contains('t') ? "h tt" : "t";
        return times.Select(x => (At: new DateTimeOffset(x, zone.GetUtcOffset(x)),
                Text: x.ToString(x.TimeOfDay > TimeSpan.Zero ? hour : "d MMM", culture)))
            .Where(x => x.At >= from && x.At <= to);
    }
}
