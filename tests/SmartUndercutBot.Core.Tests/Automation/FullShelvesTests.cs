using SmartUndercutBot.Core.Models;
using Xunit;
using Bell = SmartUndercutBot.Core.Tests.Automation.BagListingTests.Bell;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>While there is anything to sell in the bags, no sale slot stays empty.</summary>
public sealed class FullShelvesTests
{
    private const uint Popcorn = 49240, Dexterity = 49235, Intelligence = 49237, Strength = 49234, Nachos = 49239, Dye = 900;

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(13)]
    public void TheBagsOf24DecemberFillEverySlot(int open)
    {
        using var bell = new Bell();
        bell.Sell(Popcorn, "Caramel Popcorn", 2_017, perDay: 2_287, listing: 50);
        bell.Sell(Dexterity, "Grade 4 Gemdraught of Dexterity", 2_200, perDay: 430, listing: 99);
        bell.Sell(Intelligence, "Grade 4 Gemdraught of Intelligence", 2_407, perDay: 376, listing: 99);
        bell.Sell(Strength, "Grade 4 Gemdraught of Strength", 2_300, perDay: 500, listing: 99);
        var dye = bell.Sell(Dye, "Pure White Dye", 60_000, perDay: 3, listing: 1);
        dye.PreferredStock = dye.Consumable = false;
        bell.PutUp(Popcorn, 2_016, true, 72, 72, 72, 72, 72, 72, 55, 55, 55);
        bell.PutUp(Dexterity, 2_199, true, 99, 99, 99, 99, 99, 99, 99, 99, 99);
        bell.PutUp(Intelligence, 2_406, true, 99, 99, 99, 99, 99, 99, 99, 99, 99);
        bell.PutUp(Dye, 59_999, false, [.. Enumerable.Repeat(1u, 60 - 27 - open)]);
        bell.PutInBags(Popcorn, 999, 999, 999, 999, 263);
        bell.PutInBags(Dexterity, 710);
        bell.PutInBags(Intelligence, 265);
        bell.PutInBags(Strength, 71);
        bell.Fill();

        Assert.Equal(60, bell.Game.Listings.Count);
        // What the player keeps of each is never touched.
        Assert.True(bell.InBags(Popcorn) >= 100 && bell.InBags(Dexterity) >= 100 && bell.InBags(Intelligence) >= 100);
        Assert.Equal(71u, bell.InBags(Strength));
    }

    [Fact]
    public void AnotherGoodThatWaitsGoesUpBeforeMoreOfOneThatHasItsListings()
    {
        using var bell = new Bell();
        bell.Sell(Popcorn, "Caramel Popcorn", 2_017, perDay: 2_287, listing: 50);
        bell.Sell(Dexterity, "Grade 4 Gemdraught of Dexterity", 2_200, perDay: 430, listing: 99);
        var dye = bell.Sell(Dye, "Pure White Dye", 60_000, perDay: 3, listing: 1);
        dye.PreferredStock = dye.Consumable = false;
        bell.PutUp(Popcorn, 2_016, true, 50, 50, 50, 50, 50, 50, 50, 50, 50);
        bell.PutUp(Dye, 59_999, false, [.. Enumerable.Repeat(1u, 48)]);
        bell.PutInBags(Popcorn, 999, 999, 999);
        bell.PutInBags(Dexterity, 397);
        bell.Fill();
        Assert.Equal(3, bell.Up(Dexterity).Length);
        Assert.Equal(60, bell.Game.Listings.Count);
    }

    [Fact]
    public void StockBoughtOnATripDoesNotKeepTheRestOfItInTheBags()
    {
        using var bell = new Bell();
        bell.Sell(Popcorn, "Caramel Popcorn", 2_017, perDay: 2_287, listing: 50);
        var dye = bell.Sell(Dye, "Pure White Dye", 60_000, perDay: 3, listing: 1);
        dye.PreferredStock = dye.Consumable = false;
        bell.PutUp(Popcorn, 2_016, true, 50, 50, 50, 50, 50, 50, 50, 50, 50);
        bell.PutUp(Dye, 59_999, false, [.. Enumerable.Repeat(1u, 46)]);
        bell.PutInBags(Popcorn, 600);
        // One listing's worth came home from the last trip. It has its nine listings, so it waits like the rest.
        bell.Ledger.RecordPurchase(new(Popcorn, "Caramel Popcorn", 1, 1, "Gilgamesh", 1, 1_500, 50, true, 2_016, 1_600, 22_000, 1), 50, 1, 100);
        bell.Fill();
        Assert.Equal(60, bell.Game.Listings.Count);
        Assert.Equal(350u, bell.InBags(Popcorn));
    }

    [Fact]
    public void WhatThePlayerHadBeforeAPurchaseIsNotSoldWithIt()
    {
        using var bell = new Bell();
        bell.Sell(Strength, "Grade 4 Gemdraught of Strength", 2_300, perDay: 500, listing: 99);
        // 71 were in the bags, which is less than the hundred to keep. Four lots of 99 came home.
        bell.PutInBags(Strength, 71 + 4 * 99);
        bell.Ledger.RecordPurchase(new(Strength, "Grade 4 Gemdraught of Strength", 1, 1, "Gilgamesh", 1, 1_500, 396, true, 2_299, 1_600, 90_000, 4), 99, null, 71);
        bell.Fill();
        Assert.Equal(4, bell.Up(Strength).Length);
        Assert.Equal(71u, bell.InBags(Strength));
    }
}
