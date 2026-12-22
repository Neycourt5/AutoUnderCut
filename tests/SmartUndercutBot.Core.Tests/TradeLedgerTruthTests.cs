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

    private void Report(IReadOnlyCollection<Result> runs)
    {
        foreach (var run in runs.Where(x => x.Booked != x.Real).Take(5)) output.WriteLine($"{run}");
        output.WriteLine($"{runs.Sum(x => x.Booked.Sales)} of {runs.Sum(x => x.Real.Sales)} sales booked");
    }

    private sealed record Result(int Seed, (int Sales, long Gil) Real, (int Sales, long Gil) Booked, ulong Unexplained);

    private sealed class Retainer(ulong id, uint town, int fee)
    {
        public ulong Id { get; } = id;
        public uint Town { get; } = town;
        public int Fee { get; } = fee;
        public uint Gil { get; set; }
        public uint LastSale { get; set; }
        public TrackedListing?[] Slots { get; } = new TrackedListing?[8];
    }

    private static Result Trade(int seed, double announced, double emptiedAfterVisit = 0, double emptiedAnyTime = 0, double late = 0)
    {
        var random = new Random(seed);
        var now = Start;
        var books = new TradeLedger(null, TimeZoneInfo.Utc);
        // Two in one city and one in another with a lower fee.
        Retainer[] retainers = [new(11, 1, 5), new(12, 1, 5), new(13, 4, 3)];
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
            if (random.NextDouble() < emptiedAnyTime)
            {
                var emptied = retainers[random.Next(retainers.Length)];
                emptied.Gil = emptied.LastSale = 0;
            }
            if (random.NextDouble() < 0.6)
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
