using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// Weeks of random selling where the player also takes gil off retainers by hand, uses stock
/// up, spends and is away, with every booked sale looked up among what was really sold. Each
/// stack is seen on the list before it can sell, as after the plugin lists it: gil from stock
/// the books never saw would be gil from elsewhere, which no rule can tell from a sale.
/// In the game that is a visit of its own after the check, and some checks are broken off.
/// </summary>
public sealed class TradeLedgerWalletTruthTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Start = new(2026, 9, 14, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0.0, 0.0, false)]
    [InlineData(0.5, 0.0, false)]
    [InlineData(0.0, 0.15, false)] // the player takes stacks down and uses them
    [InlineData(0.5, 0.15, false)]
    [InlineData(0.0, 0.0, true)]
    [InlineData(0.5, 0.15, true)]
    public void NoMoreIsBookedThanWasSold(double announced, double used, bool visitsBetween)
    {
        var (real, booked, proven, twice, wrong) = (0, 0, 0, 0, new List<string>());
        for (var seed = 1; seed <= 300; seed++)
        {
            var run = Trade(seed, announced, used, visitsBetween);
            real += run.Real;
            booked += run.Booked;
            proven += run.Wallet;
            twice += run.Twice;
            wrong.AddRange(run.Wrong);
        }
        output.WriteLine($"{booked} of {real} sales booked, {proven} by the wallet, {wrong.Count} that never sold, {twice} booked twice");
        foreach (var sale in wrong.Take(5)) output.WriteLine(sale);
        // Of what was paid for by hand or while away. A visit more must not cost the proof.
        Assert.True(proven > real / 10, $"only {proven} of {real}");
        Assert.Empty(wrong);
        Assert.Equal(0, twice);
    }

    private static (int Real, int Booked, int Wallet, int Twice, string[] Wrong) Trade(int seed, double announced, double used, bool visitsBetween)
    {
        var random = new Random(seed);
        var now = Start;
        var books = new TradeLedger(null, TimeZoneInfo.Utc);
        ulong[] ids = [11, 12];
        var gil = new uint[2];
        var slots = new TrackedListing?[2][];
        var wallet = 100_000_000L;
        var sold = new List<(uint, uint, uint)>();
        uint[] sizes = [50, 99];
        books.RecordTownFees([new(1, 5m)], now, now.AddDays(60));
        for (var r = 0; r < 2; r++) slots[r] = new TrackedListing?[6];

        void Fill()
        {
            for (var r = 0; r < 2; r++)
                for (var i = 0; i < slots[r].Length; i++)
                    if (slots[r][i] is null && random.NextDouble() < 0.5)
                    {
                        var item = (uint)random.Next(1, 4);
                        var quantity = sizes[random.Next(2)];
                        books.RecordPurchase(now, item, $"Item {item}", true, quantity, quantity * 100UL, "Siren");
                        wallet -= quantity * 100;
                        slots[r][i] = new()
                        {
                            Slot = (short)i, ItemId = item, ItemName = $"Item {item}", IsHighQuality = true,
                            Quantity = quantity, UnitPrice = (uint)(2_000 + random.Next(2_000)),
                        };
                    }
        }

        void Look(bool newVisit)
        {
            for (var r = 0; r < 2; r++)
                books.ObserveRetainer(ids[r], 1, gil[r], slots[r].OfType<TrackedListing>().Select(x => x with { }), now, newVisit);
        }

        Look(newVisit: true);
        var real = 0;
        for (var step = 0; step < 150; step++)
        {
            // What was just listed is read back before anyone can buy it.
            if (visitsBetween)
                now = now.AddSeconds(30);
            Fill();
            Look(newVisit: visitsBetween);
            now = now.AddHours(1);
            var away = random.NextDouble() < 0.1;
            for (var r = 0; r < 2; r++)
                for (var i = 0; i < slots[r].Length; i++)
                {
                    if (slots[r][i] is not { } up)
                        continue;
                    if (random.NextDouble() < (away ? 0.6 : 0.08))
                    {
                        var paid = SaleReconciler.Proceeds(up.UnitPrice, up.Quantity, 5);
                        gil[r] += (uint)paid;
                        real++;
                        sold.Add((up.ItemId, up.Quantity, up.UnitPrice));
                        slots[r][i] = null;
                        if (random.NextDouble() < announced)
                            books.RecordSaleMessage(new(now, up.ItemId, true, up.Quantity, paid, 1, up.ItemName));
                    }
                    else if (random.NextDouble() < used / 10)
                        slots[r][i] = null;
                }
            // Gil taken off by hand, and a few teleports.
            for (var r = 0; r < 2; r++)
                if (random.NextDouble() < (away ? 0.9 : 0.2))
                {
                    wallet += gil[r];
                    gil[r] = 0;
                }
            if (random.NextDouble() < 0.3)
                wallet -= random.Next(1, 1_000);
            Look(newVisit: true);
            if (visitsBetween && random.NextDouble() < 0.1)
                continue;
            var held = slots.SelectMany(x => x).OfType<TrackedListing>().GroupBy(x => x.ItemId)
                .ToDictionary(x => (x.Key, true), x => new HeldStock($"Item {x.Key}", x.Sum(y => (long)y.Quantity)));
            books.Reconcile(held, now, wallet: (uint)wallet);
        }
        var sales = books.SalesSince(Start);
        // Whatever proved it: of no stack more are booked than were sold for that much gil.
        var paidFor = sold.CountBy(x => (x.Item1, x.Item2, SaleReconciler.Proceeds(x.Item3, x.Item2, 5))).ToDictionary();
        var twice = sales.CountBy(x => (x.ItemId, x.Quantity, x.GilAfterFees)).Sum(x => Math.Max(0, x.Value - paidFor.GetValueOrDefault(x.Key)));
        // A message names no price, so only the proofs that pick a stack are looked up.
        var wrong = sales.Where(x => x.Evidence == SaleEvidence.Wallet && !sold.Remove((x.ItemId, x.Quantity, x.AskingUnitPrice)))
            .Select(x => $"seed {seed}: {x.ItemName} x{x.Quantity} at {x.AskingUnitPrice}").ToArray();
        return (real, sales.Count, sales.Count(x => x.Evidence == SaleEvidence.Wallet), twice, wrong);
    }
}
