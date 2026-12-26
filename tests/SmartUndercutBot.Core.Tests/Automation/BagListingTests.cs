using FFXIVClientStructs.FFXIV.Client.Game;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>From the bags to the retainers: the plan, the queue and the visit that puts it up, as the plugin runs them.</summary>
public sealed class BagListingTests
{
    private const uint Popcorn = 49240, Dexterity = 49235, Dye = 900;

    [Fact]
    public void OpenSlotsAreFilledWithWholeListings()
    {
        using var bell = new Bell();
        bell.Sell(Popcorn, "Caramel Popcorn", 2_017, perDay: 2_287, listing: 50);
        bell.PutInBags(Popcorn, 999);
        bell.Fill();
        // Nothing else wants the slots: seventeen listings of fifty, and the hundred units kept back are among what stays.
        Assert.Equal(17, bell.Up(Popcorn).Length);
        Assert.All(bell.Up(Popcorn), x => Assert.Equal(50u, x.Quantity));
        Assert.Equal(149u, bell.InBags(Popcorn));
    }

    [Fact]
    public void WhereNoneWasThereBeforeAllThatWasBoughtGoesUp()
    {
        using var bell = Shelves(open: 5);
        bell.PutInBags(Popcorn, 200);
        bell.Ledger.RecordPurchase(Bought(200), 50, null, 0);
        bell.Fill();
        Assert.Equal((13, 0u), (bell.Up(Popcorn).Length, bell.InBags(Popcorn)));
    }

    [Fact]
    public void WhatThePlayerAddsToABoughtStackIsKeptAsAlways()
    {
        // The bags were empty when a hundred were bought. Then the player put three hundred of their own beside them.
        using var bell = Shelves(open: 20);
        bell.PutInBags(Popcorn, 100, 300);
        bell.Ledger.RecordPurchase(Bought(100), 50, null, 0);
        bell.Bags.Refresh();
        var popcorn = Assert.Single(bell.Bags.Stock, x => x.ItemId == Popcorn);
        Assert.Equal((300u, 100u), (popcorn.Surplus, popcorn.ReservedQuantity));
        bell.Fill();
        Assert.Equal(100u, bell.InBags(Popcorn));
    }

    [Fact]
    public void NothingGoesUpWhereLessIsLeftThanThePlayerKeeps()
    {
        // A hundred of their own were there when a hundred were bought. Then they used a hundred and fifty.
        using var bell = Shelves(open: 20);
        bell.PutInBags(Popcorn, 50);
        bell.Ledger.RecordPurchase(Bought(100), 50, null, 100);
        bell.Bags.Refresh();
        Assert.Equal(0u, Assert.Single(bell.Bags.Stock, x => x.ItemId == Popcorn).Surplus);
        bell.Fill();
        Assert.Equal((9, 50u), (bell.Up(Popcorn).Length, bell.InBags(Popcorn)));
    }

    [Theory]
    [InlineData(true)]
    // Checked one retainer at a time, the listings are never all counted, and nothing may wait for that.
    [InlineData(false)]
    public void WhatWentUpIsCountedWhenTheCheckIsOver(bool everyRetainer)
    {
        using var bell = Shelves(open: 5);
        bell.PutInBags(Popcorn, 200);
        bell.Ledger.RecordPurchase(Bought(200), 50, null, 0);
        bell.Config.Current.ProcessAllRetainers = bell.Config.Current.AutomaticCuratedBagListingEnabled = everyRetainer;
        if (!everyRetainer)
            bell.Game.RetainerIds = [bell.Game.RetainerIds[^1]];
        bell.Fill();
        Assert.True(bell.Up(Popcorn).Length > 9, "nothing went up");
        Assert.False(bell.Retainers.ListedSinceCounted);
        // Until then it is in neither the bags nor what was counted, and the net worth graph waits.
        Assert.Equal(everyRetainer, bell.WentUpUncounted);
    }

    [Theory]
    // The dye takes the only open slot.
    [InlineData(9, 1, 2_287, "and no open slot is left for more")]
    // Hardly any popcorn sells, so more of it would lie there for weeks while slots are open.
    [InlineData(9, 6, 100, "and one more would not sell within 14 days")]
    [InlineData(20, 6, 2_287, "as many as it may have")]
    // An open slot would not help it either.
    [InlineData(20, 1, 2_287, "as many as it may have")]
    public void TheLogSaysWhyStockStaysInTheBags(int up, int open, int perDay, string reason)
    {
        using var bell = Shelves(open, up, perDay);
        bell.Sell(901, "Jet Black Dye", 900_000, perDay: 3, listing: 1).ListFromBags = true;
        bell.PutInBags(901, 1);
        bell.PutInBags(Popcorn, 999);
        bell.Fill();
        Assert.Contains(bell.Log.Messages, x => x.Contains("BAG STOCK HELD Caramel Popcorn") && x.Contains(reason));
    }

    [Theory]
    // Thirteen at 5,594 gil would be worth the slot, but food waits until a listing is full. A tenth stack of popcorn earns more there.
    [InlineData(true, 0)]
    [InlineData(false, 13)]
    public void LeftoverFoodThatNoListNamesWaitsForMoreToo(bool food, int up)
    {
        const uint Nachos = 49239;
        using var bell = Shelves(open: 1);
        var rule = bell.Sell(Nachos, "Nachos", 5_594, perDay: 60, listing: 20);
        (rule.PreferredStock, rule.Consumable, rule.ListFromBags) = (false, food, true);
        bell.PutInBags(Popcorn, 999);
        bell.PutInBags(Nachos, 13);
        bell.Fill();
        Assert.Equal(up, bell.Up(Nachos).Sum(x => (int)x.Quantity));
        Assert.Equal(food ? 10 : 9, bell.Up(Popcorn).Length);
    }

    [Fact]
    public void WhatWasQueuedAndMayNoLongerGoUpIsForgotten()
    {
        // An earlier search queued a listing. Since then the player used all but what they keep.
        using var bell = Shelves(open: 5);
        bell.PutInBags(Popcorn, 100);
        bell.Ledger.QueueExistingStock(Popcorn, "Caramel Popcorn", 50, 2_016, 50, true, 100, mayPassLimit: true);
        bell.Fill();
        Assert.Contains(bell.Log.Messages, x => x.StartsWith("Sorting bags"));
        Assert.Equal((9, 100u), (bell.Up(Popcorn).Length, bell.InBags(Popcorn)));
        Assert.Empty(bell.Ledger.Snapshot());
        Assert.Equal(0, bell.Shopping.ListableBagSlots);
    }

    [Fact]
    public void WhatThePlayerDecidesToKeepIsNotListedFromAnEarlierSearch()
    {
        // The search filled the only open slot, and left more of the same ready for the next one.
        using var bell = Shelves(open: 1, popcorn: 5);
        bell.PutInBags(Popcorn, 999);
        bell.Fill();
        Assert.Equal((6, 949u), (bell.Up(Popcorn).Length, bell.InBags(Popcorn)));
        Assert.True(bell.Ledger.TryGetPending(Popcorn, true, out _));

        // Now the player wants to keep all that is left, and one of the dyes sells.
        bell.Config.Current.ProcurementRules.First(x => x.ItemId == Popcorn).BagReserveQuantity = 5_000;
        bell.Bags.AmountKeptChanged(Dye);
        Assert.True(bell.Ledger.TryGetPending(Popcorn, true, out _));
        bell.Bags.AmountKeptChanged(Popcorn);
        bell.Game.Listings.RemoveAt(bell.Game.Listings.FindIndex(x => x.ItemId == Dye));
        bell.Fill();
        Assert.Equal((6, 949u), (bell.Up(Popcorn).Length, bell.InBags(Popcorn)));
    }

    /// <summary>Sixty sale slots with some open, popcorn in part of them and dyes in the rest.</summary>
    private static Bell Shelves(int open, int popcorn = 9, decimal perDay = 2_287m)
    {
        var bell = new Bell();
        bell.Sell(Popcorn, "Caramel Popcorn", 2_017, perDay, listing: 50);
        var dye = bell.Sell(Dye, "Pure White Dye", 60_000, perDay: 3, listing: 1);
        dye.PreferredStock = dye.Consumable = false;
        bell.PutUp(Popcorn, 2_016, true, [.. Enumerable.Repeat(50u, popcorn)]);
        bell.PutUp(Dye, 59_999, false, [.. Enumerable.Repeat(1u, 60 - open - popcorn)]);
        return bell;
    }

    private static ProcurementOrder Bought(uint units) =>
        new(Popcorn, "Caramel Popcorn", 1, 1, "Gilgamesh", 1, 1_500, units, true, 2_016, 1_600, 88_000, 1);

    [Fact]
    public void WhatThePlayerKeepsOfAPotionStaysInTheBags()
    {
        using var bell = new Bell();
        bell.Sell(Dexterity, "Grade 4 Gemdraught of Dexterity", 2_000, perDay: 400, listing: 99);
        bell.PutInBags(Dexterity, 299);
        bell.Fill();
        // 199 above the hundred kept back is two listings and one unit over.
        Assert.Equal(2, bell.Up(Dexterity).Length);
        Assert.Equal(101u, bell.InBags(Dexterity));
        // The net worth is told of that hundred, or buying more of the potion would make the player richer.
        var held = bell.Shopping.HeldTradeStock()![(Dexterity, true)];
        Assert.Equal((299L, 100L), (held.Units, held.Kept));
    }

    [Theory]
    // Fifty-nine others are up: the last slot takes one of the three that were bought.
    [InlineData(59, 3, 1)]
    // Slots would stay empty. Of three a day one is ours, so all three sell within a week.
    [InlineData(0, 3, 3)]
    // At one a day a second one would wait too long behind the first.
    [InlineData(0, 1, 2)]
    public void OfASlowLineOnlyWhatThePluginBoughtIsSold(int others, int perDay, int up)
    {
        using var bell = new Bell();
        bell.Game.ItemNames[999] = "Something else";
        bell.PutUp(999, 1_000, highQuality: false, Enumerable.Repeat(1u, others).ToArray());
        var rule = bell.Sell(Dye, "Pure White Dye", 60_000, perDay: perDay, listing: 1);
        rule.PreferredStock = rule.Consumable = false;
        (rule.Steady, rule.ListFromBags, rule.MaximumSaleSlots, rule.OwnUnits) = (true, true, 1, 2);
        rule.AllowHighQuality = rule.RequireHighQuality = false;
        bell.Config.Current.PerItemRules[Dye] = new() { CostBasis = 40_000, CostBasisUnits = 3 };
        bell.PutInBags(Dye, 5, highQuality: false);
        bell.Fill();
        Assert.All(bell.Up(Dye), x => Assert.Equal(1u, x.Quantity));
        // Two are the player's own.
        Assert.Equal((up, 5u - (uint)up), (bell.Up(Dye).Length, bell.InBags(Dye)));
    }

    /// <summary>A summoning bell with three retainers, the player's bags, and the home market.</summary>
    internal sealed class Bell : IDisposable
    {
        private readonly Clock clock = new();
        private readonly ProcurementControllerTests.Game world = new();
        private readonly Dictionary<uint, ProcurementMarketItem> markets = [];
        private ushort nextSlot;
        // Whatever is up is one gil under the next seller, so no price has to change.
        public RetainerAutomationTests.Game Game { get; } = new() { RetainerIds = [1, 2, 3], LiveRepricing = true, CompetitorOffset = 1 };
        public ConfigurationService Config { get; } = new();
        public ProcurementLedger Ledger { get; } = new();
        public AutomationLog Log { get; } = new();
        public AutomationController Retainers { get; }
        public ProcurementController Shopping { get; }
        public BagListingController Bags { get; }

        public Bell()
        {
            Config.Current.EnableStockAutomation();
            Config.Current.RepeatMinimumMinutes = Config.Current.RepeatMaximumMinutes = 5;
            Config.Current.AutomaticProcurementEnabled = false;
            Retainers = new(Game, Game, Game, new PricingStrategyService(), new PortfolioValuationService(), Config, Ledger, Log, clock);
            Shopping = new(world, world, world, Game, world, new ProcurementPlannerService(), world, world, world, world, Ledger, Retainers, Config, Log, clock);
            Bags = new(Game, world, world, Game, world, new PricingStrategyService(), Config, Ledger, Retainers, Shopping, Log, clock);
        }

        /// <summary>A line the plugin trades, with a home market that sells it.</summary>
        public ProcurementRule Sell(uint item, string name, uint price, decimal perDay, int listing)
        {
            var rule = new ProcurementRule
            {
                ItemId = item, ItemName = name, TargetStackSize = 99, ListingStackSize = listing, MaximumSaleSlots = 8,
                AllowHighQuality = true, RequireHighQuality = true, PreferredStock = true, Consumable = true,
            };
            Config.Current.ProcurementRules.Add(rule);
            Game.ItemNames[item] = name;
            var sales = Enumerable.Range(1, 160).SelectMany(i => new[] { true, false }.Select(hq =>
                new ProcurementSale(price, (uint)Math.Max(1, perDay / 24m), hq, clock.GetUtcNow().AddHours(-i)))).ToArray();
            markets[item] = new(item, name, [.. new[] { true, false }.Select((hq, i) =>
                new ProcurementMarketListing(item, item * 10 + (ulong)i, 700, "Siren", 2, price, 5_000, hq))], sales, perDay, perDay);
            world.DemandMarkets = markets.Values.ToArray();
            return rule;
        }

        public void PutInBags(uint item, params uint[] stacks) => PutInBags(item, true, stacks);
        public void PutInBags(uint item, uint units, bool highQuality) => PutInBags(item, highQuality, units);
        private void PutInBags(uint item, bool highQuality, params uint[] stacks)
        {
            foreach (var units in stacks)
                Game.Bags.Add(new(InventoryType.Inventory1, nextSlot++, item, units, highQuality));
        }

        public void PutUp(uint item, uint price, bool highQuality, params uint[] listings)
        {
            foreach (var units in listings)
            {
                var retainer = Game.RetainerIds.First(x => Game.Listings.Count(y => y.RetainerId == x) < 20);
                Game.Listings.Add(new(retainer, $"Retainer {retainer}", (short)Game.Listings.Count(x => x.RetainerId == retainer),
                    item, Game.ItemNames[item], units, price, highQuality));
            }
        }

        /// <summary>Whether a listing that went up was seen waiting for the next count.</summary>
        public bool WentUpUncounted { get; private set; }

        public RetainerListing[] Up(uint item) => Game.Listings.Where(x => x.ItemId == item).ToArray();
        public uint InBags(uint item) => (uint)Game.Bags.Where(x => x.ItemId == item).Sum(x => (long)x.Quantity);

        /// <summary>One check of every retainer, then whatever the bags have for the open slots.</summary>
        public void Fill()
        {
            Retainers.StartNow();
            Run(() => Retainers.State == AutomationState.WaitingForScheduledRun);
            // Four quiet minutes: the bags have had their turn, and the next check is not due yet.
            var quiet = 0;
            Run(() => (quiet = Retainers.IsActive || Bags.IsBusy ? 0 : quiet + 1) > 240);
        }

        private void Run(Func<bool> done)
        {
            for (var i = 0; i < 20_000 && !done(); i++)
            {
                clock.Advance(1);
                Game.Tick();
                WentUpUncounted |= Retainers.ListedSinceCounted;
            }
            Assert.True(done(), $"{Retainers.State} / {Bags.Status}\n{string.Join('\n', Log.Messages.TakeLast(20))}");
        }

        public void Dispose()
        {
            Bags.Dispose();
            Shopping.Dispose();
            Retainers.Dispose();
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }
}
