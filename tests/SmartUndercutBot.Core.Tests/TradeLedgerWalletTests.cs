using System.Text.Json;
using System.Text.Json.Nodes;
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
        public DateTimeOffset Now => Start.AddMinutes(10 * checks) + Later;
        /// <summary>How long after its last check it is.</summary>
        public TimeSpan Later;
        /// <summary>How long after the look at the retainer all stock is counted.</summary>
        public TimeSpan CountedAfter;

        /// <summary>Ten hours without the game.</summary>
        public void Night() => checks += 60;

        public void Check()
        {
            checks++;
            Later = TimeSpan.Zero;
            Look();
            Count();
        }

        /// <summary>A visit without a count, such as the one that puts new stock into the free slots.</summary>
        public void Visit(params TrackedListing[] listed)
        {
            Later += TimeSpan.FromSeconds(20);
            foreach (var x in listed)
                Bags[x.ItemId] -= x.Quantity;
            Listed.AddRange(listed);
            Look();
        }

        public void Look(bool newVisit = true) =>
            Books.ObserveRetainer(Retainer, Kugane, RetainerGil, Listed.Select(x => x with { }), Now, newVisit);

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

        /// <summary>The file as v1.0.0.85 would have written it, which did not note any of this.</summary>
        public void LoadAsOlder(Action<TradeLedgerData>? change = null)
        {
            var data = Books.ToData();
            change?.Invoke(data);
            var file = JsonNode.Parse(JsonSerializer.Serialize(data))!;
            Forget(file);
            Books = new(JsonSerializer.Deserialize<TradeLedgerData>(file.ToJsonString()), TimeZoneInfo.Utc);
            Assert.True(TradeLedger.IsUsable(Books.ToData()));

            static void Forget(JsonNode? node)
            {
                if (node is JsonArray list)
                    foreach (var x in list) Forget(x);
                if (node is not JsonObject item) return;
                foreach (var name in new[] { "OpenedAt", "OpenForWallet", "CountsGone", "MissedAt" }) item.Remove(name);
                foreach (var x in item) Forget(x.Value);
            }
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

    [Theory]
    [InlineData(1)] // the free slots are filled after the check that found them, as always
    [InlineData(4)] // and more checks are broken off than a stack stays open for at its retainer
    public void VisitsBetweenTheTwoCountsDoNotCostTheProof(int visits)
    {
        var game = new Game(Sold);
        game.Books.RecordPurchase(Start.AddDays(-1), Strength, "Item 2", true, 4 * 99, 4 * 99_000, "Siren");
        game.Bags[Strength] = 4 * 99;
        game.Check();
        game.Check();
        game.Away(Gross - 451, Sold); // the night of 26 December: a teleport less than the listings asked for
        game.Check();
        for (var i = 0; i < visits; i++)
        {
            game.Visit(Stack((short)i, Strength, 99, 2_075));
            game.Reload();
        }
        game.Check();

        Assert.Equal(9, game.Paid.Count);
        Assert.Equal((9, (ulong)Units, (ulong)Gross, 0UL),
            (game.Today.Sales, game.Today.UnitsSold, game.Today.Revenue, game.Today.UnitsGone));
        Assert.Equal((Strength, 4 * 99UL), game.Books.Positions().Select(x => (x.ItemId, x.Units)).Single());
        // Nothing is kept of what is settled.
        Assert.All(game.Books.ToData().Retainers.Values, x => Assert.Empty(x.Unpaid.Concat(x.OpenForWallet)));
    }

    [Fact]
    public void StacksLastSeenAfterTheLastCountAreProvenToo()
    {
        var game = Counted(Sold);
        // The last thing before the game was closed was filling a free slot.
        game.Visit();
        game.Away(Gross, Sold);
        game.Check();
        game.Visit();
        game.Check();

        Assert.Equal((9, (ulong)Gross, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void GilOfAnAnnouncedSaleTakenByHandDoesNotHideTheSalesOfTheNextNight()
    {
        var announced = Stack(0, Popcorn, 50, 2_012);
        var first = Stack(1, Strength, 99, 2_075);
        var second = Stack(2, Dexterity, 99, 2_282);
        var alike = Stack(3, Popcorn, 50, 2_012);
        var game = Counted(announced, first, second, alike);
        // The evening of 25 December: one sale is announced, the game crashes, and more sells overnight.
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Away(100_600 + 205_425, announced, first);
        game.Check();
        game.Visit();
        game.Check();
        Assert.Equal((2, 306_025UL), (game.Today.Sales, game.Today.Revenue));

        Assert.Empty(game.Books.ToData().OpenMessages);

        game.Check();
        game.Away(225_918 + 100_600 - 451, second, alike);
        game.Check();
        game.Visit();
        game.Check();

        Assert.Equal((4, 632_543UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    /// <summary>
    /// The books of 26 December 2026, 00:40: popcorn was announced as sold the evening before, the game crashed 30 seconds
    /// later, and the player took its gil. Both looks since then still waited for it.
    /// </summary>
    [Fact]
    public void AnOlderFileThatStillWaitsForGilTakenLongAgoDoesNotSpoilTheNextNight()
    {
        var game = Counted(Sold);
        game.LoadAsOlder(x =>
        {
            x.OpenMessages.Add(new(Start.AddHours(-6), Popcorn, true, 50, 100_600, 0, Kugane));
            foreach (var look in x.Looks) look.Explained += 100_600;
        });
        // Another one was announced after the last look.
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_200, Kugane, "Item 1")));
        game.Night();
        game.Away(Gross, Sold);
        game.Check();
        game.Visit();
        game.Check();

        Assert.Equal((9, (ulong)Gross, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
        Assert.Empty(game.Books.ToData().OpenMessages);
    }

    [Theory]
    // Two or four days away. The books forget an announced sale after three, and with it what they waited for.
    [InlineData(5, true)]
    [InlineData(10, false)]
    [InlineData(10, true)]
    public void AnAnnouncedSaleThatIsForgottenDoesNotHideWhatSoldMeanwhile(int nights, bool forgotten)
    {
        var announced = Stack(0, Popcorn, 50, 2_012);
        var overnight = Stack(1, Strength, 99, 2_075);
        var game = Counted(announced, overnight, Stack(2, Materia, 30, 4_491));
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(8), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Away(100_600u, announced);
        game.Check();
        for (var i = 0; i < nights; i++) game.Night();
        game.Reload();
        // As the plugin does when it opens the books.
        if (forgotten) game.Books.Prune(game.Now);
        game.Away(205_425, overnight);
        game.Check();
        game.Visit();
        game.Check();

        var totals = game.Books.Totals(game.Now, 10);
        Assert.Equal((2, 306_025UL, 0UL), (totals.Sales, totals.Revenue, totals.UnitsGone));
    }

    [Fact]
    public void AnOlderFileForgetsAnAnnouncedSaleTogetherWithItsGil()
    {
        var game = Counted(Sold);
        game.LoadAsOlder(x =>
        {
            x.OpenMessages.Add(new(Start.AddDays(-2.9), Popcorn, true, 50, 100_600, 0, Kugane));
            foreach (var look in x.Looks) look.Explained += 100_600;
        });
        game.Night();
        game.Books.Prune(game.Now);
        Assert.Empty(game.Books.ToData().OpenMessages);
        game.Away(Gross, Sold);
        game.Check();
        game.Visit();
        game.Check();

        Assert.Equal((9, (ulong)Gross, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUpdateAfterSomeOfTheSameWasUsedDoesNotCostTheProof(bool updated)
    {
        // Ten popcorn were used in the evening. The first count of the morning writes them off and misses nine stacks, two of popcorn.
        var game = new Game(Sold);
        game.Books.RecordPurchase(Start.AddDays(-1), Popcorn, "Item 1", true, 10, 10_000, "Siren");
        game.Bags[Popcorn] = 10;
        game.Check();
        game.Check();
        game.Bags[Popcorn] = 0;
        game.Check();
        game.Night();
        game.Away(Gross, Sold);
        var lastThere = game.Books.ToData().Looks[^2].At;
        game.Check();
        Assert.Equal(10UL, game.Today.UnitsGone);
        if (updated) game.LoadAsOlder(x => x.LastWriteOff!.LastThere = lastThere);
        game.Check();

        Assert.Equal((9, (ulong)Gross, 10UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void AnUpdateBetweenTheTwoCountsDoesNotCostTheProof()
    {
        var game = Counted(Sold);
        game.Night();
        game.Away(Gross, Sold);
        game.Check();
        game.Visit();
        game.LoadAsOlder();
        game.Check();

        Assert.Equal((9, (ulong)Gross, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Theory]
    // Its gil was taken before the last check of the evening, which began two minutes after the sale.
    [InlineData(true, false)]
    // It was only late, and the next check found it on the retainer.
    [InlineData(false, true)]
    // It was late, and taken by hand in the morning.
    [InlineData(false, false)]
    public void ASaleJustBeforeTheLastCountDoesNotHideTheNight(bool takenAtOnce, bool seenLater)
    {
        var announced = Stack(0, Popcorn, 50, 2_012);
        var overnight = Stack(1, Strength, 99, 2_075);
        var game = Counted(announced, overnight, Stack(2, Materia, 30, 4_491));
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(8), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Away(takenAtOnce ? 100_600u : 0, announced);
        game.Check();
        if (seenLater)
        {
            game.RetainerGil = 100_600;
            game.Check();
        }
        game.Night();
        (game.Wallet, game.RetainerGil) = (Wallet + 100_600, 0);
        game.Away(205_425, overnight);
        game.Check();
        game.Visit();
        game.Check();

        // Late gil that was never seen cannot be told from gil that was there. Then the night stays unproven.
        var lost = !takenAtOnce && !seenLater;
        Assert.Equal(lost ? (1, 100_600UL, 99UL) : (2, 306_025UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void ASaleAfterItsRetainerWasReadIsStillToComeAtThatCount()
    {
        var announced = Stack(0, Popcorn, 50, 2_012);
        var overnight = Stack(1, Strength, 99, 2_075);
        var game = Counted(announced, overnight);
        // The last check of the evening reads the retainer, the popcorn sells, and then everything is counted.
        (game.Later, game.CountedAfter) = (TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(2));
        game.Look();
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Count();
        game.Night();
        game.Away(100_600 + 205_425, announced, overnight);
        game.Check();
        game.Visit();
        game.Check();

        Assert.Equal((2, 306_025UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void ARestartDoesNotTakeAnnouncedSalesForMissed()
    {
        var announced = Stack(0, Popcorn, 50, 2_012);
        var overnight = Stack(1, Strength, 99, 2_075);
        var game = Counted(announced, overnight);
        // As above, with a player who left the count waiting for most of an hour, and a restart after it.
        (game.Later, game.CountedAfter) = (TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(40));
        game.Look();
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Count();
        game.Reload();
        game.CountedAfter = TimeSpan.Zero;
        game.Night();
        game.Away(100_600 + 205_425, announced, overnight);
        game.Check();
        game.Visit();
        game.Check();

        Assert.Equal((2, 306_025UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void TwoCountsRightAfterASaleBothWaitedForGilThatWasThere()
    {
        var announced = Stack(0, Popcorn, 50, 2_012);
        var unseen = Stack(1, Strength, 99, 2_075);
        var overnight = Stack(2, Dexterity, 99, 2_282);
        var game = Counted(announced, unseen, overnight);
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        // Its gil is taken by hand at once, and so is that of another one, which sells between two counts.
        game.Away(100_600, announced);
        game.Later = TimeSpan.FromMinutes(2);
        game.Look();
        game.Count();
        game.Away(205_425, unseen);
        game.Later = TimeSpan.FromMinutes(4);
        game.Look();
        game.Count();
        game.Night();
        game.Away(225_918, overnight);
        game.Check();
        Assert.Equal((2, 306_025UL), (game.Today.Sales, game.Today.Revenue));
        game.Check();

        Assert.Equal((3, 531_943UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void AnAnnouncedSaleWasTheStackThatWasThereUntilThen()
    {
        var before = Stack(0, Popcorn, 50, 2_012);
        var announced = Stack(1, Popcorn, 50, 2_012);
        var game = Counted(before, announced);
        // One sells unseen, then an equal one is announced. The gil of both is taken by hand.
        game.Away(100_600, before);
        game.Check();
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Away(100_600, announced);
        game.Check();

        Assert.Equal((2, 201_200UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void AnAnnouncedSaleWhoseGilWasTakenDoesNotStandInForTheNextOnTheRetainer()
    {
        var announced = Stack(0, Popcorn, 50, 2_012);
        var next = Stack(1, Popcorn, 50, 2_012);
        var game = Counted(announced, next);
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Away(100_600, announced);
        game.Check();
        // The next one sells while the game is closed, and its gil is still on the retainer.
        game.Away(0, next);
        game.RetainerGil = 100_600;
        game.Check();

        Assert.Equal((2, 201_200UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void AnAnnouncedSaleOfAStackNeverSeenHereDoesNotStandInForAnother()
    {
        var alike = Stack(0, Popcorn, 50, 2_012);
        var other = Stack(1, Strength, 99, 2_075);
        var game = new Game(alike, other);
        game.Books.RecordPurchase(Start.AddDays(-1), Popcorn, "Item 1", true, 50, 50_000, "Siren");
        game.Bags[Popcorn] = 50;
        game.Check();
        game.Check();
        // The player lists the fifty by hand, they sell at once, and their gil is taken off the retainer.
        game.Bags.Clear();
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Wallet += 100_600;
        game.Later = TimeSpan.FromMinutes(7);
        game.Visit();
        // What was up at that visit sells while the game is closed.
        game.Away(100_600 + 205_425 - 451, alike, other);
        game.Check();
        game.Visit();
        game.Check();

        Assert.Equal((3, 406_625UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void ARetainerOpenSinceBeforeTheSaleDoesNotShowThatItsGilWasTaken()
    {
        var sold = Stack(0, Popcorn, 50, 2_012);
        var game = Counted(sold);
        game.Look();
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        // It still shows the list and the gil it was opened with.
        game.Later = TimeSpan.FromMinutes(8);
        game.Look(newVisit: false);
        game.Count();
        game.Away(0, sold);
        game.RetainerGil = 100_600;
        game.Check();
        game.Check();

        Assert.Equal((1, 100_600UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void GilOnAnotherRetainerIsNotThatOfTheAnnouncedSale()
    {
        var announced = Stack(0, Popcorn, 50, 2_012);
        var next = Stack(1, Strength, 99, 2_075);
        var game = new Game(announced, next);
        void Other(uint gil) => game.Books.ObserveRetainer(Retainer + 1, Kugane, gil, [], game.Now, newVisit: true);
        Other(0);
        game.Check();
        Other(0);
        game.Check();
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        // The player takes the gil of the sale and leaves more than that with the other retainer.
        game.Away(100_600, announced);
        Other(500_000);
        game.Check();

        Assert.Empty(game.Books.ToData().OpenMessages);
        Assert.All(game.Books.ToData().Retainers.Values, x => Assert.Empty(x.Unpaid));
    }

    [Fact]
    public void GilThatFollowsItsMessageLaterDoesNotPayForAStackThatWasUsed()
    {
        var sold = Stack(0, Popcorn, 50, 2_012);
        var used = Stack(1, Strength, 50, 2_010);
        var game = Counted(sold, used);
        // The message comes shortly before the check, and the retainer does not show the gil yet.
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(8), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.Away(0, sold);
        game.Check();
        game.Away(0, used);
        game.RetainerGil = 100_600;
        for (var i = 0; i < 4; i++)
            game.Check();

        Assert.Empty(game.Paid);
        Assert.Equal((1, 50UL, 0UL), (game.Today.Sales, game.Today.UnitsGone, game.Today.UnexplainedIncome));
    }

    [Fact]
    public void GilTheRetainerHoldsWithoutKnowingWhyMayStillBeTheAnnouncedSale()
    {
        // Longer after the message than gil takes to follow, but the retainer holds it, with some more
        // that the books cannot explain. It is settled later, and must not pay for what was used by then.
        var sold = Stack(0, Popcorn, 50, 2_012);
        var used = Stack(1, Strength, 50, 2_012);
        var game = Counted(sold, used);
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Popcorn, true, 50, 100_600, Kugane, "Item 1")));
        game.RetainerGil = 100_600; // the list still shows the stack
        game.Check();
        game.Away(0, sold, used);
        game.Check();
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
        Assert.Equal((1, 50UL, 0UL), (game.Today.Sales, game.Today.UnitsGone, game.Today.UnexplainedIncome));
    }

    [Fact]
    public void ASecondNightRightAfterTheFirstIsProvenToo()
    {
        var first = Stack(0, Popcorn, 50, 2_004);
        var second = Stack(1, Strength, 99, 2_075);
        var game = Counted(first, second);
        game.Away(100_200, first);
        game.Check();
        // The game goes down again before the first is confirmed.
        game.Away(205_425 - 451, second);
        game.Check();
        game.Check();

        Assert.Equal((2, 305_625UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void WhatTheWalletDoesNotPayForIsWrittenOffAndForgotten()
    {
        var game = Counted(Sold);
        game.Away(0, Sold);
        game.Check();
        game.Visit();
        game.Visit();
        game.Check();
        Assert.Equal((0, (ulong)Units), (game.Today.Sales, game.Today.UnitsGone));
        Assert.All(game.Books.ToData().Retainers.Values, x => Assert.Empty(x.OpenForWallet));

        // Gil of the same amount from elsewhere is no late payment.
        game.Wallet += Gross;
        game.Check();
        game.Check();
        Assert.Empty(game.Paid);
    }

    [Fact]
    public void ASaleAnnouncedAfterItsVisitsWereUsedUpIsNotBookedAgainFromTheWallet()
    {
        var stack = Stack(0, Popcorn, 50, 2_004);
        var game = Counted(stack);
        game.Away(100_200, stack);
        game.Check();
        game.Visit();
        game.Visit();
        Assert.NotNull(game.Books.RecordSaleMessage(new(game.Now, Popcorn, true, 50, 100_200, Kugane, "Item 1")));
        game.Check();
        game.Check();

        Assert.Empty(game.Paid);
        Assert.Equal((1, 100_200UL, 0UL), (game.Today.Sales, game.Today.Revenue, game.Today.UnitsGone));
    }

    [Fact]
    public void AStackUsedUpBeforeDoesNotHideTheNextOneThatSells()
    {
        var used = Stack(0, Popcorn, 50, 2_004);
        var sold = Stack(1, Popcorn, 50, 2_004);
        var game = Counted(used, sold);
        game.Away(0, used);
        game.Check();
        game.Away(100_200 - 300, sold);
        game.Check();
        game.Visit();
        game.Check();

        Assert.Equal((1, 50UL, 50UL), (game.Today.Sales, game.Today.UnitsSold, game.Today.UnitsGone));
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
        // The other one's gil arrives as this one is taken down, and its message only after the check.
        game.Away(100_200, used, other);
        game.Check();
        game.Books.RecordSaleMessage(new(game.Now.AddMinutes(1), Strength, true, 50, 100_200, Kugane, "Item 2"));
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
    public void AWriteOffIsTakenBackForAStackLastSeenAfterACountToo()
    {
        var stack = Stack(0, Popcorn, 50, 2_004);
        var game = Counted(stack);
        game.Visit();
        game.Away(0, stack);
        game.Check();
        game.Check();
        Assert.Equal(50UL, game.Today.UnitsGone);

        // The retainer's gil shows up two checks late.
        game.RetainerGil = 100_200;
        game.Check();

        Assert.Equal((1, 100_200UL - 50_000UL), (game.Today.Sales, (ulong)game.Today.Profit));
        Assert.Equal((0UL, 0UL), (game.Today.UnitsGone, game.Today.CostGone));
    }

    [Fact]
    public void AllThatWasWrittenOffTogetherIsTakenBackWhenItsSalesAreProven()
    {
        TrackedListing[] both = [Stack(0, Popcorn, 50, 2_004), Stack(1, Strength, 99, 2_075)];
        var game = Counted(both);
        game.Away(0, both);
        game.Check();
        game.Check();
        Assert.Equal(149UL, game.Today.UnitsGone);

        game.RetainerGil = 100_200 + 205_425;
        game.Check();

        Assert.Equal((2, 305_625L - 149_000, 0UL), (game.Today.Sales, game.Today.Profit, game.Today.UnitsGone));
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
