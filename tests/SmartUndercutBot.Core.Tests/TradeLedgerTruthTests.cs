using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// Weeks of random trading on several retainers that all sell the same few lines, the way
/// the plugin stocks them, with the books compared to what was really sold.
/// </summary>
public sealed class TradeLedgerTruthTests(ITestOutputHelper output)
{
    private const int Runs = 60;
    private static readonly DateTimeOffset Start = new(2026, 9, 14, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1.0)] // the game never closed
    [InlineData(0.5)]
    [InlineData(0.0)] // everything sold while it was closed
    public void TheBooksMatchWhatWasSold(double announced)
    {
        var runs = Enumerable.Range(1, Runs).Select(seed => Trade(seed, announced)).ToArray();
        Report(runs);
        Assert.DoesNotContain(runs, x => x.Booked != x.Real || x.Unexplained > 0);
    }

    /// <summary>A stack can be gone from the list a visit before its proceeds show up.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(0.0)]
    public void GilThatShowsUpAVisitLateChangesNothing(double announced)
    {
        var runs = Enumerable.Range(1, Runs).Select(seed => Trade(seed, announced, late: 0.2)).ToArray();
        Report(runs);
        Assert.All(runs, x => Assert.True(x.Booked.Sales <= x.Real.Sales && x.Booked.Gil <= x.Real.Gil));
        Assert.True(runs.Sum(x => x.Booked.Sales) >= 0.995 * runs.Sum(x => x.Real.Sales));
    }

    /// <summary>
    /// The few that are missed brought exactly what had been taken out. That looks the same as
    /// a stack the player took down, and what could be either is not booked as a sale.
    /// </summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(0.0)]
    public void GilTakenOutByHandDoesNotHideTheSalesAfterIt(double announced)
    {
        var runs = Enumerable.Range(1, Runs).Select(seed => Trade(seed, announced, emptiedAfterVisit: 0.3)).ToArray();
        Report(runs);
        Assert.All(runs, x => Assert.True(x.Booked.Sales <= x.Real.Sales && x.Booked.Gil <= x.Real.Gil));
        Assert.True(runs.Sum(x => x.Booked.Sales) >= 0.99 * runs.Sum(x => x.Real.Sales));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.0)]
    public void ProceedsTakenOutUnseenAreMissedButNothingIsInvented(double announced)
    {
        var runs = Enumerable.Range(1, Runs).Select(seed => Trade(seed, announced, emptiedAnyTime: 0.1)).ToArray();
        Report(runs);
        Assert.All(runs, x => Assert.True(x.Booked.Sales <= x.Real.Sales && x.Booked.Gil <= x.Real.Gil));
    }

    /// <summary>Full retainers that nobody looks at for a day, so that a dozen stacks sell in between.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(0.0)]
    public void ADayAwayIsBookedAsWellAsAnHour(double announced)
    {
        var runs = Enumerable.Range(1, Runs).Select(seed => Trade(seed, announced, slots: 20, visits: 0.1)).ToArray();
        Report(runs);
        Assert.All(runs, x => Assert.Equal((x.Real, 0UL), (x.Booked, x.Unexplained)));
    }

    /// <summary>
    /// Only the player takes stacks down, and nothing says so. One that looks like a stack
    /// that was sold can be taken for it, so this is the one case that is not quite exact.
    /// </summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(0.0)]
    public void StacksThePlayerTakesDownAreHardlyEverTakenForSales(double announced)
    {
        var runs = Enumerable.Range(1, Runs).Select(seed => Trade(seed, announced, slots: 20, takenDown: 0.003)).ToArray();
        Report(runs);
        Assert.InRange(runs.Sum(x => x.Booked.Gil), 0.98 * runs.Sum(x => x.Real.Gil), 1.002 * runs.Sum(x => x.Real.Gil));
    }

    /// <summary>Cities change their fee. What sold on both sides of that between two visits cannot be told apart.</summary>
    [Theory]
    [InlineData(1.0)]
    [InlineData(0.5)]
    [InlineData(0.0)]
    public void ANewFeeHidesNoMoreThanTheSalesAroundIt(double announced)
    {
        var runs = Enumerable.Range(1, Runs).Select(seed => Trade(seed, announced, slots: 20, newFees: true)).ToArray();
        Report(runs);
        Assert.InRange(runs.Sum(x => x.Booked.Gil), 0.96 * runs.Sum(x => x.Real.Gil), 1.002 * runs.Sum(x => x.Real.Gil));
    }

    private void Report(IReadOnlyCollection<Result> runs)
    {
        foreach (var run in runs.Where(x => x.Booked != x.Real).Take(5)) output.WriteLine($"{run}");
        output.WriteLine($"{runs.Sum(x => x.Booked.Sales)} of {runs.Sum(x => x.Real.Sales)} sales booked, " +
            $"{(double)runs.Sum(x => x.Booked.Gil) / runs.Sum(x => x.Real.Gil):P2} of the gil");
    }

    private sealed record Result(int Seed, (int Sales, long Gil) Real, (int Sales, long Gil) Booked, ulong Unexplained);

    private sealed class Retainer(ulong id, uint town, int fee, int slots)
    {
        public ulong Id { get; } = id;
        public uint Town { get; } = town;
        public int Fee { get; set; } = fee;
        public uint Gil { get; set; }
        public uint LastSale { get; set; }
        public TrackedListing?[] Slots { get; } = new TrackedListing?[slots];
    }

    private static Result Trade(int seed, double announced, double emptiedAfterVisit = 0, double emptiedAnyTime = 0, double late = 0,
        int slots = 8, double visits = 0.6, double takenDown = 0, bool newFees = false)
    {
        var random = new Random(seed);
        var now = Start;
        var books = new TradeLedger(null, TimeZoneInfo.Utc);
        // Two in one city and one in another with a lower fee.
        Retainer[] retainers = [new(11, 1, 5, slots), new(12, 1, 5, slots), new(13, 4, 3, slots)];
        uint[] items = [100, 200, 300];
        var (sales, gil) = (0, 0L);
        foreach (var item in items) books.RecordPurchase(now, item, $"Item {item}", true, 90_000, 90_000_000, "Leviathan");

        IEnumerable<TrackedListing> Shown(Retainer x) => x.Slots.OfType<TrackedListing>().Select(y => y with { });
        void Visit(Retainer x)
        {
            var hidden = random.NextDouble() < late ? x.LastSale : 0;
            void Look(bool newVisit) => books.ObserveRetainer(x.Id, x.Town, x.Gil - hidden, Shown(x), now, newVisit);
            Look(true);
            for (var slot = 0; slot < x.Slots.Length; slot++)
                // Undercutting leaves the same line a gil or two apart, and sometimes equal.
                if (x.Slots[slot] is { } up)
                {
                    if (random.NextDouble() < 0.4) x.Slots[slot] = up with { UnitPrice = Price(up.ItemId) };
                }
                else if (random.NextDouble() < 0.7)
                {
                    var item = items[random.Next(items.Length)];
                    x.Slots[slot] = new()
                    {
                        Slot = (short)slot, ItemId = item, ItemName = $"Item {item}", IsHighQuality = true,
                        Quantity = item == 100 ? 50u : 99u, UnitPrice = Price(item),
                    };
                }
            now = now.AddSeconds(20);
            Look(false);
            x.LastSale = 0;
            // The player empties a retainer and nothing tells the books.
            if (random.NextDouble() < emptiedAfterVisit)
                x.Gil = 0;
            else if (random.NextDouble() < 0.8)
            {
                books.RecordCollected(x.Id, x.Gil - hidden, now);
                x.Gil = hidden;
            }
        }
        uint Price(uint item) => item * 20 + (uint)random.Next(0, 6);

        foreach (var x in retainers) Visit(x);
        for (var step = 0; step < 250; step++)
        {
            now = now.AddMinutes(random.Next(2, 90));
            if (newFees && step == 120)
                (retainers[0].Fee, retainers[1].Fee, retainers[2].Fee) = (3, 3, 0);
            foreach (var x in retainers)
                for (var slot = 0; slot < x.Slots.Length; slot++)
                    if (x.Slots[slot] is { } sold && random.NextDouble() < 0.05)
                    {
                        var paid = SaleReconciler.Proceeds(sold.UnitPrice, sold.Quantity, x.Fee);
                        x.Slots[slot] = null;
                        x.Gil += x.LastSale = (uint)paid;
                        sales++;
                        gil += (long)paid;
                        if (random.NextDouble() < announced)
                            books.RecordSaleMessage(new(now, sold.ItemId, true, sold.Quantity, paid, x.Town, sold.ItemName));
                    }
            if (takenDown > 0)
                foreach (var x in retainers)
                    for (var slot = 0; slot < x.Slots.Length; slot++)
                        if (x.Slots[slot] is not null && random.NextDouble() < takenDown)
                            x.Slots[slot] = null;
            if (random.NextDouble() < emptiedAnyTime)
            {
                var emptied = retainers[random.Next(retainers.Length)];
                emptied.Gil = emptied.LastSale = 0;
            }
            if (random.NextDouble() < visits)
                Visit(retainers[random.Next(retainers.Length)]);
            if (random.NextDouble() < 0.05)
                books = new(JsonSerializer.Deserialize<TradeLedgerData>(JsonSerializer.Serialize(books.ToData())), TimeZoneInfo.Utc);
        }
        foreach (var x in retainers) Visit(x);
        foreach (var x in retainers) Visit(x);
        var totals = books.Totals(now, 60);
        return new(seed, (sales, gil), (totals.Sales, (long)totals.Revenue), totals.UnexplainedIncome);
    }
}
