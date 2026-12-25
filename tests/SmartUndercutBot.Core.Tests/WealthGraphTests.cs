using System.Globalization;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class WealthGraphTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");
    // Noon on 24 December for the player.
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);

    private static WealthSample At(double hoursAgo, ulong worth, ulong? total = null) =>
        new(Now.AddHours(-hoursAgo), 1_000_000, 0, total ?? worth, 0, worth - 1_000_000);

    private static WealthGraph Build(TimeSpan window, params WealthSample[] samples) =>
        WealthGraph.Build(samples, window, Now, atPrices: false, mostMoments: 6, Chicago);

    [Fact]
    public void TheLineRunsFromTheOldestPointInSightToTheNewest()
    {
        var graph = Build(TimeSpan.FromDays(7), At(400, 9_000_000), At(48, 16_000_000), At(24, 15_500_000), At(0, 18_000_000));
        Assert.Equal([0, 0.5, 1], graph.Worth.Select(x => x.X));
        Assert.Equal((2_000_000L, TimeSpan.FromHours(48)), graph.Change);
        // Round figures that hold the whole line: 15, 16, 17 and 18 million.
        Assert.Equal([15_000_000L, 16_000_000, 17_000_000, 18_000_000], graph.Amounts.Select(x => x.Gil));
        Assert.Equal([1 / 3d, 1 / 6d, 1], graph.Worth.Select(x => Math.Round(x.Y, 9)), new Near());
        Assert.Empty(graph.AtPrices);
    }

    [Fact]
    public void ARangeThatBeginsBetweenTwoPointsStartsOnTheLine()
    {
        // The day began at 14 million on its way from 13 to 15.
        var graph = Build(TimeSpan.FromHours(24), At(30, 13_000_000), At(18, 15_000_000), At(0, 16_000_000));
        Assert.Equal(14_000_000ul, graph.Worth[0].Value);
        Assert.Equal(0, graph.Worth[0].X);
        Assert.Equal((2_000_000L, TimeSpan.FromHours(24)), graph.Change);
    }

    [Fact]
    public void ALongBreakIsNeitherWatchedNorCarriedIntoARange()
    {
        var samples = new[] { At(24 * 90, 19_000_000), At(50, 16_000_000), At(0, 18_000_000) };
        var month = Build(TimeSpan.FromDays(30), samples);
        Assert.Equal(TimeSpan.FromHours(50), month.Change!.Value.Time);

        var everything = Build(TimeSpan.Zero, samples);
        Assert.Equal([false, true, true], everything.Worth.Select(x => x.AfterGap));
        Assert.Equal(-1_000_000, everything.Change!.Value.Gil);
        // A night is not a break.
        Assert.DoesNotContain(Build(TimeSpan.Zero, At(12, 16_000_000), At(0, 18_000_000)).Worth, x => x.AfterGap);
    }

    [Fact]
    public void AFallThatMendsItselfWithinTheHourWasNeverALoss()
    {
        // One retainer's listings were not counted for an hour, as happened on 23 December.
        var graph = Build(TimeSpan.FromDays(7), At(11, 18_390_000), At(4, 15_070_000), At(3.5, 15_050_000), At(3, 17_100_000), At(0, 17_100_000));
        Assert.Equal([18_390_000ul, 17_100_000, 17_100_000], graph.Worth.Select(x => x.Value));
        // One that lasts is shown, and so is a small one.
        Assert.Equal(3, Build(TimeSpan.FromDays(7), At(11, 18_390_000), At(4, 15_070_000), At(0, 15_100_000)).Worth.Count);
        Assert.Equal(3, Build(TimeSpan.FromDays(7), At(5, 18_000_000), At(4, 17_500_000), At(3, 18_000_000)).Worth.Count);
    }

    [Fact]
    public void AFewGilMoreDoNotLookLikeAMountain()
    {
        var graph = Build(TimeSpan.FromDays(7), At(10, 18_000_000), At(5, 18_000_900), At(0, 18_000_300));
        Assert.True(graph.Worth.Max(x => x.Y) - graph.Worth.Min(x => x.Y) < 0.02);
        Assert.All(graph.Worth, x => Assert.InRange(x.Y, 0, 1));
        Assert.True(graph.Amounts.Count >= 2);
    }

    [Fact]
    public void TheLineAtPricesIsThereOnlyWhenAskedForAndReachesFurtherBack()
    {
        WealthSample[] samples = [new(Now.AddHours(-30), 1_000_000, 0, 17_000_000), At(20, 16_000_000, 20_000_000), At(0, 18_000_000, 23_000_000)];
        var graph = WealthGraph.Build(samples, TimeSpan.Zero, Now, atPrices: true, mostMoments: 6, Chicago);
        Assert.Equal([17_000_000ul, 20_000_000, 23_000_000], graph.AtPrices.Select(x => x.Value));
        Assert.Equal([16_000_000ul, 18_000_000], graph.Worth.Select(x => x.Value));
        // Both on one scale, and the later line starts where it began.
        Assert.Equal(1 / 3d, graph.Worth[0].X, 9);
        Assert.Equal(2_000_000, graph.Change!.Value.Gil);
        Assert.Empty(Build(TimeSpan.Zero, samples).AtPrices);
    }

    [Fact]
    public void ThereIsNothingToCompareInOnePointAndNothingToDrawInNone()
    {
        var one = Build(TimeSpan.FromDays(7), At(0, 18_000_000));
        Assert.Equal(1, Assert.Single(one.Worth).X);
        Assert.Null(one.Change);
        var none = Build(TimeSpan.FromHours(24), At(100, 18_000_000));
        Assert.Empty(none.Worth);
        Assert.Empty(none.Amounts);
        Assert.Empty(none.Moments);
    }

    [Theory]
    [InlineData(24, "12:00|18:00|24 Dec|06:00|12:00")]
    [InlineData(24 * 4, "21 Dec|22 Dec|23 Dec|24 Dec")]
    // Mondays, then every other one, then months, then quarters of a year.
    [InlineData(24 * 28, "30 Nov|7 Dec|14 Dec|21 Dec")]
    [InlineData(24 * 60, "26 Oct|9 Nov|23 Nov|7 Dec|21 Dec")]
    [InlineData(24 * 150, "1 Aug|1 Sept|1 Oct|1 Nov|1 Dec")]
    [InlineData(24 * 400, "1 Jan|1 Apr|1 Jul|1 Oct")]
    public void TimesBelowAreRoundOnThePlayersClock(int hours, string expected)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-GB");
        try
        {
            var graph = Build(TimeSpan.Zero, At(hours, 18_000_000), At(0, 18_000_000));
            Assert.Equal(expected, string.Join('|', graph.Moments.Select(x => x.Text)).Replace("Sep|", "Sept|"));
            Assert.All(graph.Moments, x => Assert.InRange(x.X, 0, 1));
            Assert.Equal(graph.Moments.OrderBy(x => x.X), graph.Moments);
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void HoursAreWrittenThePlayersWay()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            Assert.Equal(["12 PM", "6 PM", "24 Dec", "6 AM", "12 PM"],
                Build(TimeSpan.Zero, At(24, 18_000_000), At(0, 18_000_000)).Moments.Select(x => x.Text));
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void ADayStartsAtMidnightAlsoWhenTheClocksChange()
    {
        // The clocks go back on 1 November: that day has 25 hours.
        var end = new DateTimeOffset(2026, 11, 3, 6, 0, 0, TimeSpan.Zero);
        WealthSample Sample(double hoursAgo) => new(end.AddHours(-hoursAgo), 1, 0, 1, 0, 1);
        var graph = WealthGraph.Build([Sample(73), Sample(0)], TimeSpan.Zero, end, false, 6, Chicago);
        // Midnights of 31 October and of 1, 2 and 3 November, 24, 25 and 24 hours apart.
        Assert.Equal([0, 24 / 73d, 49 / 73d, 1], graph.Moments.Select(x => x.X), new Near());
    }

    private sealed class Near : IEqualityComparer<double>
    {
        public bool Equals(double x, double y) => Math.Abs(x - y) < 1e-6;
        public int GetHashCode(double obj) => 0;
    }
}
