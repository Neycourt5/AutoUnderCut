using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// Weeks of random selling where the player also takes gil off retainers by hand, uses stock
/// up, spends and is away, with every booked sale looked up among what was really sold. Each
/// stack is seen on the list before it can sell, as after the plugin lists it: gil from stock
/// the books never saw would be gil from elsewhere, which no rule can tell from a sale.
/// </summary>
public sealed class TradeLedgerWalletTruthTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Start = new(2026, 9, 14, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.5, 0.0)]
    [InlineData(0.0, 0.15)] // the player takes stacks down and uses them
    [InlineData(0.5, 0.15)]
    public void NoMoreIsBookedThanWasSold(double announced, double used)
    {
        var (real, booked, proven, wrong) = (0, 0, 0, new List<string>());
        for (var seed = 1; seed <= 300; seed++)
        {
            var run = Trade(seed, announced, used);
            real += run.Real;
            booked += run.Booked;
            proven += run.Wallet;
            wrong.AddRange(run.Wrong);
        }
        output.WriteLine($"{booked} of {real} sales booked, {proven} by the wallet, {wrong.Count} that never sold");
        foreach (var sale in wrong.Take(5)) output.WriteLine(sale);
        Assert.True(proven > 0);
        Assert.Empty(wrong);
    }

    private static (int Real, int Booked, int Wallet, string[] Wrong) Trade(int seed, double announced, double used)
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
            Fill();
            Look(newVisit: false);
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
            var held = slots.SelectMany(x => x).OfType<TrackedListing>().GroupBy(x => x.ItemId)
                .ToDictionary(x => (x.Key, true), x => new HeldStock($"Item {x.Key}", x.Sum(y => (long)y.Quantity)));
            books.Reconcile(held, now, wallet: (uint)wallet);
        }
        var sales = books.SalesSince(Start);
        // A message names no price, so only the proofs that pick a stack are looked up.
        var wrong = sales.Where(x => x.Evidence == SaleEvidence.Wallet && !sold.Remove((x.ItemId, x.Quantity, x.AskingUnitPrice)))
            .Select(x => $"seed {seed}: {x.ItemName} x{x.Quantity} at {x.AskingUnitPrice}").ToArray();
        return (real, sales.Count, sales.Count(x => x.Evidence == SaleEvidence.Wallet), wrong);
    }
}
