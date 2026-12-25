using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// Stock sold while nobody watched, with the gil taken off the retainers by hand: only the
/// wallet can still show that it was paid for.
/// </summary>
public sealed class TradeLedgerWalletTests
{
    private const uint Popcorn = 1, Strength = 2, Dexterity = 3, Intelligence = 4, Materia = 5;
    private const ulong Retainer = 11;
    private const uint Kugane = 7;
    private const uint Wallet = 300_000;
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 17, 0, 0, TimeSpan.Zero);
    // What sold on 24 December, to the gil what the wallet had more: 1,716,366 at Kugane's 0%.
    private static readonly TrackedListing[] Sold =
    [
        Stack(0, Popcorn, 50, 2_004), Stack(1, Popcorn, 99, 2_004), Stack(2, Popcorn, 99, 2_004),
        Stack(3, Dexterity, 99, 2_320), Stack(4, Intelligence, 99, 2_405), Stack(5, Strength, 99, 2_077),
        Stack(6, Strength, 99, 2_077), Stack(7, Strength, 99, 2_077), Stack(8, Materia, 30, 4_491),
    ];
    private const uint Gross = 1_716_366;
    private const uint Units = 773;

    private static TrackedListing Stack(short slot, uint item, uint quantity, uint price) =>
        new() { Slot = slot, ItemId = item, ItemName = $"Item {item}", IsHighQuality = true, Quantity = quantity, UnitPrice = price };

    /// <summary>A character with one retainer, counted the way a retainer pass does it.</summary>
    private sealed class Game
    {
        private int checks;

        public Game(params TrackedListing[] listed)
        {
            Listed = [.. listed];
            foreach (var x in listed)
                Books.RecordPurchase(Start.AddDays(-1), x.ItemId, x.ItemName, true, x.Quantity, x.Quantity * 1_000UL, "Siren");
            Books.RecordTownFees([new(Kugane, 0m)], Start, null);
        }

        public TradeLedger Books = new(null, TimeZoneInfo.Utc);
        public List<TrackedListing> Listed;
        public Dictionary<uint, long> Bags = [];
        public uint Wallet = TradeLedgerWalletTests.Wallet;
        public uint RetainerGil;
        public List<LedgerSale> Paid = [];
        public DateTimeOffset Now => Start.AddMinutes(10 * checks);
        /// <summary>How long after the look at the retainer all stock is counted.</summary>
        public TimeSpan CountedAfter;

        public void Check()
        {
            checks++;
            Look();
            Count();
        }

        public void Look() => Books.ObserveRetainer(Retainer, Kugane, RetainerGil, Listed.Select(x => x with { }), Now, newVisit: true);

        public long Count()
        {
            var held = Listed.Select(x => (x.ItemId, Units: (long)x.Quantity)).Concat(Bags.Select(x => (ItemId: x.Key, Units: x.Value)))
                .GroupBy(x => x.ItemId)
                .ToDictionary(x => (x.Key, true), x => new HeldStock($"Item {x.Key}", x.Sum(y => y.Units)));
            return Books.Reconcile(held, Now + CountedAfter, wallet: Wallet, paid: Paid);
        }

        /// <summary>Everything is as it was; then stacks leave and the wallet moves.</summary>
        public Game Away(uint rise, params TrackedListing[] left)
        {
            Listed.RemoveAll(x => left.Any(y => y.Slot == x.Slot));
            Wallet += rise;
            return this;
        }

        public void Reload() =>
            Books = new(JsonSerializer.Deserialize<TradeLedgerData>(JsonSerializer.Serialize(Books.ToData())), TimeZoneInfo.Utc);

        public TradeTotals Today => Books.Totals(Now, 2);
    }

    /// <summary>A game that has been counted once or twice, so there is a look to compare with.</summary>
    private static Game Counted(params TrackedListing[] listed)
    {
        var game = new Game(listed);
        game.Check();
        game.Check();
        return game;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_262)] // made up: a teleport was paid from it
    public void WhatSoldOnTheEveningOfDecember24IsBooked(int paidFromIt)
    {
        var game = Counted(Sold);
        game.Reload(); // the plugin is stopped and the game closed
        game.Away((uint)(Gross - paidFromIt), Sold);
        game.Bags[Popcorn] = 0;

        game.Check();
        Assert.Empty(game.Paid);
        game.Reload();
        game.Check();

        Assert.Equal(9, game.Paid.Count);
        Assert.All(game.Paid, x => Assert.Equal((SaleEvidence.Wallet, (decimal?)0m, false), (x.Evidence, x.FeePercent, x.MessageSeen)));
        Assert.Equal((9, (ulong)Units, (ulong)Gross, 0UL, 0UL),
            (game.Today.Sales, game.Today.UnitsSold, game.Today.Revenue, game.Today.UnitsGone, game.Today.CostGone));
        Assert.Equal(Gross - Units * 1_000, game.Today.Profit);
        Assert.Empty(game.Books.Positions());
        game.Check();
        Assert.Equal(9, game.Paid.Count);
    }

    [Fact]
    public void UnitsUsedUpBesideTheSalesStayWrittenOff()
    {
        var game = new Game(Sold);
        game.Books.RecordPurchase(Start.AddDays(-1), Strength, "Item 2", true, 54, 54_000, "Siren");
        game.Bags[Strength] = 54;
        game.Check();
        game.Check();
        game.Away(Gross, Sold);
        game.Bags.Clear();
        game.Check();
        game.Check();

        Assert.Equal((9, 54UL, 54_000UL), (game.Today.Sales, game.Today.UnitsGone, game.Today.CostGone));
    }

    [Theory]
    [InlineData(100_000u)] // used up, traded or moved, and nothing came in
    [InlineData(0u)]
    public void StockThatLeftWithoutTheGilIsWrittenOffAsBefore(uint rise)
    {
        var game = Counted(Sold);
        game.Away(rise, Sold);
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
        Assert.Equal((0, (ulong)Units), (game.Today.Sales, game.Today.UnitsGone));
    }

    [Fact]
    public void AStackWithdrawnAndKeptIsNotSoldByGilThatPaysForTheOthers()
    {
        var game = Counted(Sold);
        // All nine are off the retainer, the materia is in the bags, and the rest was sold.
        game.Away(Gross - 30 * 4_491, Sold);
        game.Bags[Materia] = 30;
        game.Check();
        game.Check();

        Assert.Equal(8, game.Paid.Count);
        Assert.DoesNotContain(game.Paid, x => x.ItemId == Materia);
        Assert.Equal((30UL, 0UL), (game.Books.Positions().Single().Units, game.Today.UnitsGone));
    }

    [Fact]
    public void GilFromElsewhereBooksNothingWhileTheStockIsThere()
    {
        var game = Counted(Sold);
        game.Wallet += Gross;
        game.Check();
        game.Check();
        // The stock being used up later is not paid for by gil that came in before.
        game.Away(0, Sold);
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
        Assert.Equal((ulong)Units, game.Today.UnitsGone);
    }

    [Fact]
    public void ARiseFarBeyondWhatTheStacksWereListedAtProvesNothing()
    {
        var game = Counted(Sold);
        game.Away(3 * Gross, Sold);
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
    }

    [Fact]
    public void OfTwoStacksTheRiseBooksTheOneItNamesToTheGil()
    {
        var game = Counted(Stack(0, Popcorn, 50, 2_004), Stack(1, Strength, 99, 2_320));
        game.Away(99 * 2_320, [.. game.Listed]);
        game.Check();
        game.Check();

        Assert.Equal(Strength, Assert.Single(game.Paid).ItemId);
        Assert.Equal(50UL, game.Today.UnitsGone);
    }

    [Fact]
    public void ASharePaidForOnlyRoughlyIsLeftUnknown()
    {
        var game = Counted(Stack(0, Popcorn, 50, 2_004), Stack(1, Strength, 99, 2_320));
        game.Away(99 * 2_320 - 500, [.. game.Listed]);
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
    }

    [Fact]
    public void AStackCheaperThanATeleportDoesNotHideInTheShortfall()
    {
        var game = Counted(Stack(0, Popcorn, 50, 2_004), Stack(1, Materia, 1, 3_000));
        game.Away(50 * 2_004, [.. game.Listed]);
        game.Check();
        game.Check();

        Assert.Equal(Popcorn, Assert.Single(game.Paid).ItemId);
    }

    [Fact]
    public void GilThatIsACheckLateStillProvesTheSales()
    {
        var game = Counted(Sold);
        game.Away(0, Sold);
        game.Check();
        game.Wallet += Gross;
        game.Check();

        Assert.Equal(9, game.Paid.Count);
        Assert.Equal(0UL, game.Today.UnitsGone);
    }

    [Fact]
    public void WithoutAProvenFeeOnlyAnExactSumCounts()
    {
        var stack = Stack(0, Popcorn, 50, 2_004);
        foreach (var (rise, booked) in new[] { (95_190u, 1), (95_000u, 0), (100_200u, 1) })
        {
            var game = new Game(stack);
            // A week on, the quoted rate no longer counts.
            var data = game.Books.ToData();
            data.TownFees.Clear();
            game.Books = new(data, TimeZoneInfo.Utc);
            game.Check();
            game.Check();
            game.Away(rise, stack);
            game.Check();
            game.Check();

            Assert.Equal(booked, game.Paid.Count);
        }
    }

    [Fact]
    public void ALateMessageForTheSameStackIsNotASecondSale()
    {
        var stack = Stack(0, Popcorn, 50, 2_004);
        var game = Counted(stack);
        game.Away(100_200, stack);
        game.Check();
        game.Check();

        // Even at another rate than the books assumed.
        Assert.Null(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(2), Popcorn, true, 50, 95_190, Kugane, "Item 1")));
        Assert.Equal((1, 100_200UL), (game.Today.Sales, game.Today.Revenue));
    }

    [Fact]
    public void AnAnnouncedSaleIsNotBookedAgainWhenItsGilWasTakenByHand()
    {
        // Two alike stacks: one is sold and announced, one is used up by the player.
        var game = Counted(Stack(0, Popcorn, 50, 2_004), Stack(1, Popcorn, 50, 2_004));
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_200, Kugane, "Item 1")));
        game.Away(100_200, [.. game.Listed]);
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
        Assert.Equal((1, 50UL), (game.Today.Sales, game.Today.UnitsGone));
    }

    [Fact]
    public void SalesAlreadyBookedFromRetainerGilDoNotPayAgainWhenItIsTakenByHand()
    {
        var first = Stack(0, Popcorn, 50, 2_004);
        var kept = Stack(1, Popcorn, 50, 2_004);
        var game = Counted(first, kept);
        game.Away(0, first);
        game.RetainerGil = 100_200;
        game.Check();
        game.Check();
        Assert.Equal(1, game.Today.Sales);

        // The player takes the gil off the retainer and moves the other stack to a chest.
        game.Away(0, kept);
        game.Wallet += game.RetainerGil;
        game.RetainerGil = 0;
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
        Assert.Equal((1, 50UL), (game.Today.Sales, game.Today.UnitsGone));
    }

    [Fact]
    public void GilThatPaidForOneStackDoesNotPayForAnotherThatLeavesAfterIt()
    {
        var first = Stack(0, Popcorn, 50, 2_004);
        var second = Stack(1, Popcorn, 50, 2_004);
        var game = Counted(first, second);
        game.Away(100_200, first);
        game.Check();
        // The second goes, without gil, before the first is confirmed.
        game.Away(0, second);
        game.Check();
        game.Check();
        game.Check();

        Assert.Single(game.Paid);
        Assert.Equal(50UL, game.Today.UnitsGone);
    }

    [Fact]
    public void GilThatArrivesAsAnotherStackVanishesIsNotLateGilForTheOneBefore()
    {
        var used = Stack(0, Popcorn, 50, 2_004);
        var other = Stack(1, Popcorn, 50, 2_003);
        var game = Counted(used, other);
        game.Away(0, used);
        game.Check();
        game.Away(100_150, other);
        game.Check();
        game.Check();

        Assert.Equal(2_003u, Assert.Single(game.Paid).AskingUnitPrice);
        Assert.Equal(50UL, game.Today.UnitsGone);
    }

    [Fact]
    public void GilSeenAsAnAnnouncedSaleAfterTheStockWentMissingPaysOnlyOnce()
    {
        var used = Stack(0, Popcorn, 50, 2_004);
        var other = Stack(1, Strength, 50, 2_004);
        var game = Counted(used, other);
        // The other stack's gil arrives as this one is taken down, and its message a check later.
        game.Away(100_200, used);
        game.Check();
        game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Strength, true, 50, 100_200, Kugane, "Item 2"));
        game.Listed.Clear();
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
    }

    [Fact]
    public void WhatThePluginCollectsBuysAndSpendsOnTravelDoesNotHideOrInventARise()
    {
        var game = Counted(Sold);
        game.RetainerGil = 50_000;
        game.Check();
        game.Check();
        game.Away(Gross, Sold);
        game.Check();
        // Between the two looks: the retainer is emptied, and a trip buys and teleports.
        game.Books.RecordCollected(Retainer, 50_000, game.Now);
        game.RetainerGil = 0;
        game.Wallet += 50_000;
        var trip = game.Books.BeginTrip(TripKind.Planned, game.Now, ["Cactuar"]);
        game.Books.RecordPurchase(game.Now, Popcorn, "Item 1", true, 99, 150_000, "Cactuar", tripId: trip);
        game.Books.EndTrip(trip, "Done", 2_000, game.Now);
        game.Wallet -= 152_000;
        game.Bags[Popcorn] = 99;
        game.Check();

        Assert.Equal(9, game.Paid.Count);
        Assert.Equal(0UL, game.Today.UnitsGone);
    }

    [Fact]
    public void TheFirstLookEverAndAnOlderLedgerFileBookNothing()
    {
        var game = new Game(Sold);
        game.Check();
        // An older file knows neither what the retainers held nor what was in the wallet.
        var data = game.Books.ToData();
        data.Looks.Clear();
        var json = JsonSerializer.Serialize(data).Replace("\"Looks\":[],", string.Empty).Replace("\"Gil\":0", "\"Old\":0");
        game.Books = new(JsonSerializer.Deserialize<TradeLedgerData>(json), TimeZoneInfo.Utc);
        Assert.True(TradeLedger.IsUsable(game.Books.ToData()));
        game.Away(Gross, Sold);
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
        Assert.Equal((ulong)Units, game.Today.UnitsGone);
    }

    [Fact]
    public void AnUnreadableWalletNeverBecomesTheStartOfARise()
    {
        var game = Counted(Sold);
        var wallet = game.Wallet;
        game.Wallet = 0;
        game.Check();
        game.Wallet = wallet;
        game.Away(0, Sold);
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
    }

    [Fact]
    public void ASaleProvenAtTheCheckAfterItsWriteOffTakesTheWriteOffBack()
    {
        var stack = Stack(0, Popcorn, 50, 2_004);
        var game = Counted(stack);
        game.Away(0, stack);
        game.Check();
        game.Check();
        Assert.Equal(50UL, game.Today.UnitsGone);

        var sale = game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_200, Kugane, "Item 1"))!;
        game.Check();
        game.Check();

        Assert.Equal((50u, 50_000UL), (sale.CostedUnits, sale.Cost));
        Assert.Equal((0UL, 0UL), (game.Today.UnitsGone, game.Today.CostGone));
        Assert.Empty(game.Books.Positions());
    }

    [Fact]
    public void AStackThatSellsAfterwardsIsNotTakenForTheStockThatWasWrittenOff()
    {
        var stack = Stack(0, Popcorn, 50, 2_004);
        var game = Counted(stack);
        game.CountedAfter = TimeSpan.FromMinutes(1);
        game.Books.RecordPurchase(game.Now, Popcorn, "Item 1", true, 30, 30_000, "Siren");
        game.Bags[Popcorn] = 30;
        game.Check();
        // The player eats the thirty. The stack on the retainer is still there when they are written off.
        game.Bags.Clear();
        game.Check();
        game.Check();
        Assert.Equal(30UL, game.Today.UnitsGone);

        game.Listed.Clear();
        game.RetainerGil += 100_200;
        game.Check();

        Assert.Equal((1, 50UL), (game.Today.Sales, game.Today.UnitsSold));
        Assert.Equal((30UL, 30_000UL), (game.Today.UnitsGone, game.Today.CostGone));
        Assert.Empty(game.Books.Positions());
    }

    [Fact]
    public void HowLongAStackSoldUnseenWasUpIsGuessedAsForRetainerGil()
    {
        var stack = Stack(0, Popcorn, 50, 2_004);
        var game = Counted(stack);
        game.Away(100_200, stack);
        game.Check();
        game.Check();

        // Last seen at the second check, booked at the fourth: the middle is the third.
        var sale = Assert.Single(game.Paid);
        Assert.Equal((decimal)TimeSpan.FromMinutes(20).TotalDays, sale.DaysListed!.Value, 6);
        Assert.False(sale.ListedSinceKnown);
    }
}
