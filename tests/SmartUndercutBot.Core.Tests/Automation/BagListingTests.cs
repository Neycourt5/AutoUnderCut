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
    public void WhatThePlayerKeepsOfAPotionStaysInTheBags()
    {
        using var bell = new Bell();
        bell.Sell(Dexterity, "Grade 4 Gemdraught of Dexterity", 2_000, perDay: 400, listing: 99);
        bell.PutInBags(Dexterity, 299);
        bell.Fill();
        // 199 above the hundred kept back is two listings and one unit over.
        Assert.Equal(2, bell.Up(Dexterity).Length);
        Assert.Equal(101u, bell.InBags(Dexterity));
    }

    [Fact]
    public void OfASlowLineOnlyWhatThePluginBoughtIsSoldAndOneAtATime()
    {
        using var bell = new Bell();
        var rule = bell.Sell(Dye, "Pure White Dye", 60_000, perDay: 3, listing: 1);
        rule.PreferredStock = rule.Consumable = false;
        (rule.Steady, rule.ListFromBags, rule.MaximumSaleSlots, rule.OwnUnits) = (true, true, 1, 2);
        rule.AllowHighQuality = rule.RequireHighQuality = false;
        bell.Config.Current.PerItemRules[Dye] = new() { CostBasis = 40_000, CostBasisUnits = 3 };
        bell.PutInBags(Dye, 5, highQuality: false);
        bell.Fill();
        Assert.Equal(1u, Assert.Single(bell.Up(Dye)).Quantity);
        Assert.Equal(4u, bell.InBags(Dye));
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

        public RetainerListing[] Up(uint item) => Game.Listings.Where(x => x.ItemId == item).ToArray();
        public uint InBags(uint item) => (uint)Game.Bags.Where(x => x.ItemId == item).Sum(x => (long)x.Quantity);

        /// <summary>One check of every retainer, then whatever the bags have for the open slots.</summary>
        public void Fill()
        {
            Retainers.StartNow();
            Run(() => Retainers.State == AutomationState.WaitingForScheduledRun);
            Run(() => Log.Messages.Any(x => x.Contains("no additional eligible stack") || x.Contains("20/20 listings")) &&
                Retainers.State == AutomationState.WaitingForScheduledRun || Bags.Status.State == BagListingState.Completed);
        }

        private void Run(Func<bool> done)
        {
            for (var i = 0; i < 20_000 && !done(); i++)
            {
                clock.Advance(1);
                Game.Tick();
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
