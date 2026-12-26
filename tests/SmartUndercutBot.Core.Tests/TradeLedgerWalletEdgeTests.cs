using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// The proof by the wallet where the simple case ends: two retainers that sell the same, two qualities
/// of one item, a wallet that cannot be read, and saved files that are older or broken.
/// </summary>
public sealed class TradeLedgerWalletEdgeTests
{
    private const uint Popcorn = 1, Strength = 2;
    private const ulong First = 11, Second = 12;
    private const uint Kugane = 7;
    private static readonly DateTimeOffset Start = new(2026, 12, 24, 17, 0, 0, TimeSpan.Zero);
    private readonly Dictionary<ulong, (uint Gil, List<TrackedListing> Listed)> retainers = [];
    private readonly Dictionary<uint, long> bags = [];
    private readonly List<LedgerSale> paid = [];
    private TradeLedger books = new(null, TimeZoneInfo.Utc);
    private DateTimeOffset now = Start;
    private uint wallet = 300_000;

    private TradeTotals Today => books.Totals(now, 2);
    private RetainerState State(ulong retainer) => books.ToData().Retainers[retainer];

    private static TrackedListing Stack(short slot, uint item, uint quantity, uint price, bool highQuality = true) => new()
    {
        Slot = slot, ItemId = item, ItemName = $"Item {item}", IsHighQuality = highQuality, Quantity = quantity, UnitPrice = price,
    };

    private void Have(ulong retainer, params TrackedListing[] listed)
    {
        retainers[retainer] = (0, [.. listed]);
        foreach (var x in listed)
            books.RecordPurchase(Start.AddDays(-1), x.ItemId, x.ItemName, x.IsHighQuality, x.Quantity, x.Quantity * 1_000UL, "Siren");
        books.RecordTownFees([new(Kugane, 0m)], Start, null);
    }

    /// <summary>A stack leaves, and this much of its gil stays on the retainer.</summary>
    private void Leaves(ulong retainer, short slot, uint gil = 0)
    {
        retainers[retainer].Listed.RemoveAll(x => x.Slot == slot);
        retainers[retainer] = (retainers[retainer].Gil + gil, retainers[retainer].Listed);
    }

    private void Look(ulong retainer) => books.ObserveRetainer(retainer, Kugane, retainers[retainer].Gil,
        retainers[retainer].Listed.Select(x => x with { }), now, newVisit: true);

    private void Count()
    {
        var held = retainers.Values.SelectMany(x => x.Listed).Select(x => (Line: (x.ItemId, x.IsHighQuality), Units: (long)x.Quantity))
            .Concat(bags.Select(x => (Line: (x.Key, true), Units: x.Value)))
            .GroupBy(x => x.Line).ToDictionary(x => x.Key, x => new HeldStock("Item", x.Sum(y => y.Units)));
        books.RecordPass(now, held.Count);
        books.Reconcile(held, now, wallet: wallet, paid: paid);
    }

    private void Check(double minutes = 10)
    {
        now += TimeSpan.FromMinutes(minutes);
        foreach (var id in retainers.Keys)
            Look(id);
        Count();
    }

    private void Announce(double minutes, uint quantity, ulong gil, uint item = Popcorn) =>
        Assert.NotNull(books.RecordSaleMessage(new(now.AddMinutes(minutes), item, true, quantity, gil, Kugane, $"Item {item}")));

    private void Load(Action<TradeLedgerData>? change = null)
    {
        var data = books.ToData();
        change?.Invoke(data);
        books = new(JsonSerializer.Deserialize<TradeLedgerData>(JsonSerializer.Serialize(data)), TimeZoneInfo.Utc);
    }

    [Fact]
    public void ASaleOfOneOfTwoRetainersWaitsForItsGil()
    {
        // The message does not say whose it was.
        Have(First, Stack(0, Popcorn, 50, 2_012));
        Have(Second, Stack(0, Popcorn, 50, 2_012));
        Check();
        Check();
        Announce(8, 50, 100_600);
        Leaves(First, 0);
        Check();
        Assert.Single(books.ToData().OpenMessages);

        Leaves(First, 0, 100_600);
        for (var i = 0; i < 4; i++) Check();

        Assert.Equal((1, 100_600UL, 0UL, 0UL), (Today.Sales, Today.Revenue, Today.UnitsGone, Today.UnexplainedIncome));
    }

    [Fact]
    public void ASaleOfOneOfTwoRetainersStaysOpenWhileOneWasLastReadBeforeIt()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012));
        Have(Second, Stack(0, Popcorn, 50, 2_012));
        Check();
        Check();
        now += TimeSpan.FromMinutes(10);
        Look(Second);
        Announce(1, 50, 100_600);
        now += TimeSpan.FromMinutes(7);
        Look(First);
        Count();
        Leaves(Second, 0, 100_600);
        Check();
        Check();

        Assert.Equal((1, 100_600UL, 0UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Fact]
    public void ADismissedRetainerDoesNotKeepASaleOpenWhoseGilWasTaken()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012));
        Have(Second, Stack(0, Popcorn, 50, 2_012));
        Check();
        Check();
        retainers.Remove(Second);
        for (var i = 0; i < 12; i++) Check();
        Announce(1, 50, 100_600);
        Leaves(First, 0);
        wallet += 100_600;
        Check();

        Assert.Empty(books.ToData().OpenMessages);
    }

    [Fact]
    public void AnAnnouncedSaleOfOneRetainerDoesNotStandInForThatOfAnother()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012));
        Have(Second, Stack(0, Popcorn, 50, 2_012));
        Check();
        Check();
        // The fifty of the first sold last night, those of the second just now.
        Leaves(First, 0);
        wallet += 100_600;
        Check();
        for (var i = 0; i < 2; i++)
        {
            now = now.AddSeconds(20);
            Look(First);
        }
        Assert.Single(State(First).OpenForWallet);
        Announce(1, 50, 100_600);
        Leaves(Second, 0);
        wallet += 100_600;
        Check();

        Assert.Equal((2, 201_200UL, 1), (Today.Sales, Today.Revenue, paid.Count));
    }

    [Fact]
    public void AnAnnouncedSaleOfOneQualityDoesNotStandInForTheOther()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012, highQuality: false), Stack(1, Popcorn, 50, 2_012));
        Check();
        Check();
        Leaves(First, 0);
        wallet += 100_600;
        Check();
        Announce(1, 50, 100_600);
        Leaves(First, 1);
        wallet += 100_600;
        Check();

        Assert.Equal((2, 201_200UL, 1), (Today.Sales, Today.Revenue, paid.Count));
    }

    /// <summary>Taken for the dearer stack, the message left a used one to be paid for with that stack's gil.</summary>
    [Fact]
    public void AnAnnouncedSaleIsNotTakenForAnotherStackOfTheLine()
    {
        Have(First, Stack(0, Popcorn, 99, 3_897), Stack(1, Popcorn, 99, 2_622));
        Have(Second, Stack(0, Strength, 99, 3_830));
        Check();
        Check();
        // The dearer one sells while the game is closed, and the Strength is taken down and drunk.
        Leaves(First, 0);
        Leaves(Second, 0);
        wallet += 385_803;
        Check();
        Announce(1, 99, 259_578);
        Leaves(First, 1);
        wallet += 259_578;
        Check();

        var sale = Assert.Single(paid);
        Assert.Equal((Popcorn, 3_897u), (sale.ItemId, sale.AskingUnitPrice));
        Assert.Equal((2, 645_381UL, 99UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Theory]
    // Just before the second check, and its gil is taken by hand at once.
    [InlineData(8, false, true, false)]
    [InlineData(8, false, true, true)]
    // The same early enough to be sure that nothing more comes of it.
    [InlineData(1, false, true, false)]
    [InlineData(1, false, true, true)]
    // Its retainer had been read already, so its gil is not seen before the next check.
    [InlineData(11, false, false, false)]
    [InlineData(4, true, false, false)]
    [InlineData(4, true, false, true)]
    public void ASaleBetweenTheTwoCountsDoesNotHideTheNight(int minute, bool onTheRetainer, bool byHand, bool alike)
    {
        var overnight = alike ? Stack(2, Popcorn, 50, 2_012) : Stack(2, Strength, 99, 2_075);
        var gil = overnight.Quantity * overnight.UnitPrice;
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Strength, 50, 2_000), overnight);
        Check();
        Check();
        Leaves(First, 2);
        wallet += gil;
        Check();
        now += TimeSpan.FromMinutes(10);
        if (byHand || onTheRetainer)
        {
            Announce(minute - 10, 50, 100_600);
            Leaves(First, 0, onTheRetainer ? 100_600u : 0);
            if (byHand) wallet += 100_600;
        }
        Look(First);
        if (!byHand && !onTheRetainer)
            Announce(minute - 10, 50, 100_600);
        now += TimeSpan.FromMinutes(2);
        Count();

        Assert.Equal((overnight.ItemId, (ulong)gil), (Assert.Single(paid).ItemId, paid[0].GilAfterFees));
        Assert.Equal((2, 100_600UL + gil, 0UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Fact]
    public void AnUnannouncedSaleBetweenTheTwoCountsDoesNotHideTheNightEither()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Strength, 50, 2_000), Stack(2, Strength, 99, 2_075));
        Check();
        Check();
        Leaves(First, 2);
        wallet += 205_425;
        Check();
        // The popcorn's gil is on the retainer, and the player takes another stack back into the bags.
        Leaves(First, 0, 100_600);
        Leaves(First, 1);
        bags[Strength] = 50;
        Check();

        Assert.Equal((Strength, 99u), (Assert.Single(paid).ItemId, paid[0].Quantity));
        Assert.Equal((2, 306_025UL, 0UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Fact]
    public void TwoAnnouncedSalesStandForTwoStacks()
    {
        // Nobody announced the third, and 900 gil went for a teleport.
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Popcorn, 50, 2_012), Stack(2, Popcorn, 50, 2_500), Stack(3, Strength, 50, 2_000));
        Check();
        Check();
        Announce(1, 50, 100_600);
        Announce(1, 50, 100_600);
        for (short slot = 0; slot < 3; slot++) Leaves(First, slot);
        wallet += 325_300;
        // Both counts come so soon that the gil of the two may still be on its way.
        Check(1.5);
        Check(2);

        Assert.Equal(2_500u, Assert.Single(paid).AskingUnitPrice);
        Assert.Equal((3, 326_200UL, 0UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASaleAtANewPriceIsNotTakenForOneThatFitsItElsewhere(bool anotherRetainer)
    {
        // The other retainer's, or the plain ones beside the high-quality ones.
        Have(First, Stack(0, Popcorn, 50, 2_100, highQuality: anotherRetainer), Stack(1, Strength, 50, 2_000));
        if (anotherRetainer) Have(Second, Stack(0, Popcorn, 50, 2_012));
        else Have(First, [.. retainers[First].Listed, Stack(2, Popcorn, 50, 2_012)]);
        Check();
        Check();
        Leaves(First, 0);
        wallet += 105_000;
        Check();
        for (var i = 0; i < 2; i++)
        {
            now = now.AddSeconds(20);
            Look(First);
        }
        // Its price was changed by hand to that of the one that had sold.
        Announce(1, 50, 105_000);
        if (anotherRetainer) Leaves(Second, 0); else Leaves(First, 2);
        wallet += 105_000;
        Check();

        Assert.Equal(2_100u, Assert.Single(paid).AskingUnitPrice);
        Assert.Equal((2, 210_000UL), (Today.Sales, Today.Revenue));
    }

    /// <summary>
    /// The player takes a retainer's gil, and the next sale brings just as much again. It looks as if nothing had changed.
    /// </summary>
    [Fact]
    public void GilThatLiesWhereAsMuchWasTakenPaysOnlyOnce()
    {
        Have(First, Stack(0, Popcorn, 99, 4_750), Stack(1, Popcorn, 99, 4_750), Stack(2, Popcorn, 20, 4_750));
        Have(Second, Stack(0, Strength, 99, 4_750));
        Check();
        Check();
        Leaves(First, 0, 470_250);
        Check();
        // The wallet and the retainer together have as much more as the Strength was listed for, which was drunk.
        wallet += 470_250;
        Leaves(First, 1);
        Leaves(Second, 0);
        Check();
        Leaves(First, 2, 95_000);
        Check();

        Assert.Empty(paid);
        Assert.Equal((3, 1_035_500UL, 99UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Fact]
    public void ATakenSaleIsSettledWhereOtherGilIsLeftOnTheRetainer()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Strength, 99, 2_075), Stack(2, Strength, 50, 2_000));
        Check();
        Check();
        Leaves(First, 1, 205_425);
        Check();
        // The popcorn's gil is taken by hand and the Strength's is left there. Then the other Strength sells overnight.
        Announce(9, 50, 100_600);
        Leaves(First, 0);
        wallet += 100_600;
        Check();
        Leaves(First, 2);
        wallet += 100_000;
        Check(600);
        Check();

        Assert.Equal((Strength, 50u), (Assert.Single(paid).ItemId, paid[0].Quantity));
        Assert.Equal((3, 406_025UL, 0UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Theory]
    // One of three equal stacks was used, before the last count or after it.
    [InlineData(true)]
    [InlineData(false)]
    public void AnAnnouncedSaleIsNotBookedAgainWithTheNextOne(bool before)
    {
        Have(First, Stack(0, Popcorn, 99, 5_000), Stack(1, Popcorn, 99, 5_000), Stack(2, Popcorn, 99, 5_000), Stack(3, Popcorn, 20, 5_000));
        Check(60);
        Leaves(First, 0, 495_000);
        Check(60);
        retainers[First] = (0, retainers[First].Listed);
        wallet += 495_000;
        Leaves(First, 1);
        if (before) Check(60);
        Announce(20, 99, 495_000);
        Leaves(First, 2, 495_000);
        Check(60);
        Announce(40, 20, 100_000);
        Leaves(First, 3, 100_000);
        Check(60);

        Assert.Equal((3, 1_090_000UL), (Today.Sales, Today.Revenue));
    }

    [Fact]
    public void ALittleGilTheBooksCannotExplainDoesNotKeepATakenSaleOpen()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Strength, 50, 2_000));
        Check();
        Check();
        Announce(1, 50, 100_600);
        Leaves(First, 0, 77);
        wallet += 100_600;
        Check();

        Assert.Empty(books.ToData().OpenMessages);
    }

    [Fact]
    public void AStackWrittenOffWhileTheWalletCannotBeReadIsTakenBackToo()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012));
        Check();
        Check();
        wallet = 0;
        Leaves(First, 0);
        Check();
        Check();
        Assert.Equal(50UL, Today.UnitsGone);
        Leaves(First, 0, 100_600);
        Check();

        Assert.Equal((1, 50_600L, 0UL), (Today.Sales, Today.Profit, Today.UnitsGone));
    }

    [Fact]
    public void AStackMissedOnlyOnceDoesNotTakeBackWhatWasWrittenOff()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012));
        books.RecordPurchase(Start, Popcorn, "Item 1", true, 30, 30_000, "Siren");
        bags[Popcorn] = 30;
        Check();
        Check();
        // Thirty from the bags are eaten. The stack goes a check later, and its gil is on the retainer.
        bags.Clear();
        Check();
        Leaves(First, 0);
        Check();
        Assert.Equal(30UL, Today.UnitsGone);
        Leaves(First, 0, 100_600);
        Check();

        Assert.Equal((1, 30UL, 0), (Today.Sales, Today.UnitsGone, books.Positions().Count));
    }

    [Fact]
    public void WhatIsBeingSavedDoesNotChangeWhenTradingGoesOn()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Strength, 50, 2_000));
        Check();
        Check();
        Leaves(First, 0);
        Check();
        for (var i = 0; i < 2; i++)
        {
            now = now.AddSeconds(20);
            Look(First);
        }
        var saving = books.ToData();
        Assert.Single(saving.Retainers[First].OpenForWallet);
        var before = JsonSerializer.Serialize(saving);
        Leaves(First, 1);
        wallet += 100_000;
        for (var i = 0; i < 3; i++) Check();

        Assert.Equal(before, JsonSerializer.Serialize(saving));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    public void ABrokenFileIsRefused(string broken)
    {
        Have(First, Stack(0, Popcorn, 50, 2_012));
        Check();
        var json = JsonSerializer.Serialize(books.ToData());
        Assert.True(TradeLedger.IsUsable(JsonSerializer.Deserialize<TradeLedgerData>(json)));
        foreach (var name in new[] { "Unpaid", "OpenForWallet" })
        {
            Assert.Contains($"\"{name}\":[]", json);
            Assert.False(TradeLedger.IsUsable(JsonSerializer.Deserialize<TradeLedgerData>(json.Replace($"\"{name}\":[]", $"\"{name}\":{broken}"))));
        }
    }

    [Fact]
    public void AnOlderFileSavedBetweenTwoCountsWhilePlayingLosesNoProof()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Strength, 50, 2_000));
        Check();
        Check();
        Leaves(First, 0);
        wallet += 100_600;
        Check();
        Load(AsOlder);
        Check();

        Assert.Equal((1, 100_600UL, 0UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Fact]
    public void AnOlderFileSavedRightAfterAWriteOffStillTakesItBack()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Strength, 50, 2_000));
        Check();
        Check();
        Leaves(First, 0);
        Check();
        Check();
        Assert.Equal(50UL, Today.UnitsGone);
        Load(AsOlder);
        Leaves(First, 0, 100_600);
        Check();

        Assert.Equal((1, 50_600L, 0UL), (Today.Sales, Today.Profit, Today.UnitsGone));
    }

    // Before v1.0.0.86 none of this was noted.
    private static void AsOlder(TradeLedgerData data)
    {
        foreach (var x in data.Retainers.Values)
        {
            x.OpenedAt = default;
            x.OpenForWallet.Clear();
            x.Unpaid.ForEach(y => y.CountsGone = 0);
        }
    }

    [Fact]
    public void AMessageDatedAtTheEndOfTimeDoesNotStopTheCount()
    {
        Have(First, Stack(0, Popcorn, 50, 2_012));
        Check();
        Check();
        books.RecordSaleMessage(new(DateTimeOffset.MaxValue, Strength, true, 1, 5, Kugane, "Item 2"));
        Check();

        Assert.Single(books.ToData().OpenMessages);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NobodyWaitsForASaleOfARetainerThatIsGone(bool sold)
    {
        Have(First, Stack(0, Strength, 99, 2_075), Stack(1, Strength, 40, 2_000));
        Have(Second, Stack(0, Popcorn, 50, 2_012));
        Check();
        Check();
        // Its last goods sell or are taken down, the player takes the gil and dismisses it.
        if (sold)
        {
            Announce(1, 50, 100_600);
            wallet += 100_600;
        }
        else
            bags[Popcorn] = 50;
        retainers.Remove(Second);
        // Ten complete checks without it say that it is gone.
        for (var i = 0; i < 12; i++) Check();
        Assert.Empty(books.ToData().OpenMessages);
        Leaves(First, 0);
        wallet += 205_425;
        Check(600);
        Check();

        Assert.Equal(205_425UL, Assert.Single(paid).GilAfterFees);
    }

    [Theory]
    [InlineData(9, 2_400)]
    [InlineData(10, 2_400)]
    [InlineData(10, 2_012)]
    [InlineData(20, 2_400)]
    public void ARetainerThatIsBackAfterLongDoesNotSellTheSameTwice(int checksWithoutIt, uint priceOfAnother)
    {
        Have(First, Stack(0, Strength, 99, 2_075));
        Have(Second, Stack(0, Popcorn, 50, 2_500), Stack(1, Popcorn, 50, 2_012), Stack(2, Popcorn, 20, 2_000), Stack(3, Popcorn, 50, priceOfAnother));
        Check();
        Check();
        // Another one was used up before.
        Leaves(Second, 3);
        Check();
        Announce(1, 50, 100_600);
        Leaves(Second, 1, 100_600);
        var away = retainers[Second];
        var kept = away.Listed.Sum(x => x.Quantity);
        retainers.Remove(Second);
        bags[Popcorn] = kept;
        for (var i = 0; i < checksWithoutIt; i++) Check();
        retainers[Second] = away;
        bags[Popcorn] = 0;
        for (var i = 0; i < 4; i++) Check();

        Assert.Equal((1, 100_600UL, 50UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
        // What else it sells counts as ever.
        Leaves(Second, 0, 125_000);
        Check();
        Assert.Equal((2, 225_600UL), (Today.Sales, Today.Revenue));
    }

    [Theory]
    [InlineData(9, true)]
    [InlineData(10, true)]
    [InlineData(10, false)]
    public void WhatARetainerSoldWhileItCouldNotBeOpenedIsBookedWhenItIsBack(int checksWithoutIt, bool announced)
    {
        Have(First, Stack(0, Strength, 99, 2_075));
        Have(Second, Stack(0, Popcorn, 50, 2_500), Stack(1, Popcorn, 50, 2_012), Stack(2, Popcorn, 20, 2_000));
        Check();
        Check();
        if (announced) Announce(1, 50, 100_600);
        Leaves(Second, 1, 100_600);
        var away = retainers[Second];
        retainers.Remove(Second);
        bags[Popcorn] = announced ? 70 : 120;
        for (var i = 0; i < checksWithoutIt; i++) Check();
        retainers[Second] = away;
        bags[Popcorn] = 0;
        // Of this one no message was seen.
        Leaves(Second, 0, 125_000);
        for (var i = 0; i < 4; i++) Check();

        Assert.Equal((2, 225_600UL, 0UL), (Today.Sales, Today.Revenue, Today.UnitsGone));
    }

    [Fact]
    public void ASaleAtAnotherPriceIsNotThatOfARetainerThatCannotBeOpened()
    {
        Have(First, Stack(0, Strength, 99, 2_075));
        Have(Second, Stack(0, Popcorn, 50, 2_500));
        Check();
        Check();
        var away = retainers[Second];
        retainers.Remove(Second);
        bags[Popcorn] = 100;
        for (var i = 0; i < 12; i++) Check();
        // The player put one up on the first retainer by hand. It sold at once, and they took the gil.
        Announce(1, 50, 75_000);
        bags[Popcorn] = 50;
        wallet += 75_000;
        for (var i = 0; i < 3; i++) Check();
        retainers[Second] = away;
        bags[Popcorn] = 0;
        Leaves(Second, 0, 125_000);
        for (var i = 0; i < 4; i++) Check();

        Assert.Equal((2, 200_000UL), (Today.Sales, Today.Revenue));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAnnouncedSaleThatIsForgottenTakesItsStackAlong(bool used)
    {
        // Its gil is taken by hand, and the check that finds it gone breaks off. Then four days pass.
        Have(First, Stack(0, Popcorn, 50, 2_012), Stack(1, Popcorn, 50, 2_500), Stack(2, Strength, 30, 4_100));
        Check();
        Check();
        Announce(1, 50, 100_600);
        Leaves(First, 0);
        wallet += 100_600;
        now += TimeSpan.FromMinutes(10);
        Look(First);
        now += TimeSpan.FromDays(4);
        Load();
        books.Prune(now);
        Assert.Empty(books.ToData().OpenMessages);
        books.RecordTownFees([new(Kugane, 0m)], now, null);
        // The other one was sold meanwhile. The player paid a teleport from that gil, or used up something worth nearly as much.
        Leaves(First, 1);
        wallet += used ? 125_000u : 124_500u;
        if (used) Leaves(First, 2);
        for (var i = 0; i < 3; i++) Check();

        var sale = Assert.Single(paid);
        Assert.Equal((Popcorn, 125_000UL), (sale.ItemId, sale.GilAfterFees));
        Assert.Equal(used ? 30UL : 0UL, books.Totals(now, 10).UnitsGone);
    }
}
