using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class ProcurementPlannerServiceTests
{
    private readonly ProcurementPlannerService planner = new();

    [Theory]
    [InlineData(900u, false)]
    [InlineData(2_000u, true)]
    public void RegularShoppingRespectsHomeCompetitionIncludingOversizedStacks(uint homePrice, bool profitable)
    {
        var market = new ProcurementMarketItem(1, "Popcorn",
            [new(1, 10, 20, "Siren", 1, homePrice, 999, true),
             new(1, 11, 21, "Cactuar", 2, 1_000, 99, true)],
            [new(3_000, 99, true, DateTimeOffset.UtcNow)]);
        var plan = planner.BuildPlan(new([market], [new() { ItemId = 1, RequireHighQuality = true }],
            500_000, 5, 5, 20m, 100, HomeWorld: "Siren"));
        if (profitable)
            Assert.Equal(homePrice - 1, Assert.Single(plan.Orders).TargetSalePrice);
        else
            Assert.Empty(plan.Orders);
    }

    [Fact]
    public void RegularShoppingExcludesOwnedRetainersFromResaleAndPurchases()
    {
        var market = new ProcurementMarketItem(1, "Popcorn",
            [new(1, 10, 20, "Siren", 1, 1, 99, true),
             new(1, 11, 21, "Siren", 1, 2_000, 99, true),
             new(1, 12, 20, "Cactuar", 2, 1, 99, true),
             new(1, 13, 22, "Cactuar", 2, 1_000, 99, true)],
            [new(2_500, 99, true, DateTimeOffset.UtcNow)]);
        var plan = planner.BuildPlan(new([market], [new() { ItemId = 1, RequireHighQuality = true }],
            500_000, 5, 5, 20m, 100, HomeWorld: "Siren", OwnedRetainerIds: new HashSet<ulong> { 20 }));
        var order = Assert.Single(plan.Orders);
        Assert.Equal(22ul, order.RetainerId);
        Assert.Equal(1_999u, order.TargetSalePrice);
    }

    [Fact]
    public void SaleSlotsAreCountedInTheListingsALotWillFill()
    {
        // Popcorn is bought in 99s and listed in 50s: four open slots hold two lots, not
        // four. Counting lots bought twice what the retainers could then show.
        var market = new ProcurementMarketItem(1, "Popcorn",
            Enumerable.Range(1, 6).Select(i => new ProcurementMarketListing(1, (ulong)i, 20, "Cactuar", 2, 1_000, 99, true)).ToArray(),
            Enumerable.Range(1, 5).Select(i => new ProcurementSale(3_000, 5_000, true, DateTimeOffset.UtcNow.AddHours(-i))).ToArray());
        var rule = new ProcurementRule { ItemId = 1, RequireHighQuality = true, MaximumSaleSlots = 60, ListingStackSize = 50 };
        ProcurementPlan Plan(int slots, int bags = 20) => planner.BuildPlan(new([market], [rule], 50_000_000, slots, bags, 20m, 0));

        Assert.Equal((2, 4), (Plan(4).Orders.Count, Plan(4).SaleSlots));
        Assert.All(Plan(4).Orders, x => Assert.Equal(2, x.Listings));
        // Bags are filled by lots, whatever they become at home.
        Assert.Equal(3, Plan(60, bags: 3).Orders.Count);
        // The last open slot still takes a lot; the rest of it is the next refill.
        Assert.Single(Plan(1).Orders);
    }

    [Fact]
    public void ALotCountsForNoMoreSlotsThanItsItemMayUse()
    {
        // 99 units sold in threes make 33 listings, but the item may only hold eight at a time
        // and the rest waits in the bags. Counted in full, that one lot used up all twenty open
        // slots and the plan ended there.
        ProcurementMarketItem Market(uint id, uint bought, uint sold) => new(id, $"Item {id}",
            [new(id, id, 20, "Cactuar", 2, bought, 99, true)],
            Enumerable.Range(1, 5).Select(i => new ProcurementSale(sold, 5_000, true, DateTimeOffset.UtcNow.AddHours(-i))).ToArray());
        ProcurementRule Rule(uint id, int size) =>
            new() { ItemId = id, RequireHighQuality = true, MaximumSaleSlots = 8, ListingStackSize = size };

        var plan = planner.BuildPlan(new([Market(1, 10_000, 40_000), Market(2, 1_000, 3_000)], [Rule(1, 3), Rule(2, 50)],
            50_000_000, 20, 20, 20m, 0));

        Assert.Equal([(1u, 8), (2u, 2)], plan.Orders.Select(x => (x.ItemId, x.Listings)).Order());
        Assert.Equal(10, plan.SaleSlots);
    }

    [Fact]
    public void SmallLotsOfOneItemShareAListing()
    {
        // Nine lots of ten units make one listing of 99, so two open slots take them all.
        // Pinned stock: cheap filler is still held to one slot a lot by its own cap.
        var market = new ProcurementMarketItem(1, "Popcorn",
            Enumerable.Range(1, 9).Select(i => new ProcurementMarketListing(1, (ulong)i, 20, "Cactuar", 2, 1_000, 10, true)).ToArray(),
            Enumerable.Range(1, 5).Select(i => new ProcurementSale(3_000, 5_000, true, DateTimeOffset.UtcNow.AddHours(-i))).ToArray());
        var plan = planner.BuildPlan(new([market],
            [new() { ItemId = 1, RequireHighQuality = true, MaximumSaleSlots = 60, PreferredStock = true }],
            50_000_000, 2, 20, 20m, 0));
        Assert.Equal((9, 1), (plan.Orders.Count, plan.SaleSlots));
    }

    [Fact]
    public void WhenSlotsRunOutSeveralGoodLotsBeatOneThatFillsThemAll()
    {
        // The first lot is the best single buy, but sold in tens it takes all ten open slots.
        // Ten other lots earn less each and more together.
        var now = DateTimeOffset.UtcNow;
        ProcurementMarketItem Market(uint id, uint sold) => new(id, $"Item {id}", [new(id, id, 20, "Cactuar", 2, 1_000, 99, true)],
            Enumerable.Range(1, 5).Select(i => new ProcurementSale(sold, 5_000, true, now.AddHours(-i))).ToArray());
        ProcurementRule Rule(uint id, int size) => new() { ItemId = id, RequireHighQuality = true, MaximumSaleSlots = 20, ListingStackSize = size };
        ProcurementMarketItem[] markets = [Market(1, 4_000), .. Enumerable.Range(2, 10).Select(i => Market((uint)i, 3_000))];
        ProcurementRule[] rules = [Rule(1, 10), .. Enumerable.Range(2, 10).Select(i => Rule((uint)i, 99))];
        ProcurementPlan Plan(int slots, uint gil = 50_000_000, int bags = 60) =>
            planner.BuildPlan(new(markets, rules, gil, slots, bags, 20m, 0));

        Assert.Equal(Enumerable.Range(2, 10).Select(x => (uint)x), Plan(10).Orders.Select(x => x.ItemId).Order());
        // With room for all of them the best single buy is in again.
        Assert.Equal(11, Plan(20).Orders.Count);
        // The other limits hold as before: gil for three lots, bag space for two.
        Assert.Equal(3, Plan(10, gil: 320_000).Orders.Count);
        Assert.Equal(2, Plan(10, bags: 2).Orders.Count);
    }

    [Fact]
    public void WithLittleGilTheLotsWorthMostForItAreFoundWhicheverOrderTheyWereChosenIn()
    {
        // Two lots at most are within reach. Best lot first and best lot for each sale slot both
        // start from a poorer pair, and only the leading one used to be looked over for a better
        // use of the gil. Here that was the wrong one: it earned 210,000 instead of 327,000.
        var now = DateTimeOffset.UtcNow;
        ProcurementMarketItem Market(uint id, uint sellsFor, uint sold, uint price, uint quantity) => new(id, $"Item {id}",
            [new(id, id, 20, "Cactuar", 2, price, quantity, true)],
            Enumerable.Range(1, 6).Select(i => new ProcurementSale(sellsFor, sold, true, now.AddHours(-20 * i))).ToArray());
        ProcurementRule Rule(uint id, int size) => new()
        {
            ItemId = id, RequireHighQuality = true, PreferredStock = true, TargetStackSize = 99, MaximumSaleSlots = 9, ListingStackSize = size,
        };

        var plan = planner.BuildPlan(new(
            [Market(1, 2_600, 200, 1_014, 99), Market(2, 3_400, 225, 1_734, 50), Market(3, 3_800, 250, 1_634, 99)],
            [Rule(1, 99), Rule(2, 33), Rule(3, 20)], 360_000, 4, 60, 25m, 100,
            Portfolio: PortfolioGates.Default with { MinimumProfitPerSaleSlot = 25_000 }, PortfolioCapacitySlots: 60, Now: now,
            Economics: new(7m, 1.5m, 0.5m, 1m, CoreHighVolumeRoiPercent: 20, HighVolumeRoiPercent: 25, StandardRoiPercent: 25,
                LowValueRoiPercent: 35, AbsoluteMinimumRoiPercent: 20, EmergencyMaximumSlotsPerItem: 9, BulkPreferredPurchases: true,
                CaptureShare: 0.3m)));

        Assert.Equal([1u, 3u], plan.Orders.Select(x => x.ItemId).Order());
        Assert.InRange(plan.TotalCost, 1u, 360_000u);
    }

    [Fact]
    public void WithLittleGilOneLargeLotDoesNotCrowdOutTwoThatEarnMoreForLess()
    {
        // The lot of fifty is the best one, for itself and for its sale slot, and leaves no gil
        // for anything else. The two of twenty cost half as much and earn 55,756 instead of 37,760.
        var now = DateTimeOffset.UtcNow;
        ProcurementMarketItem Market(uint id, uint sellsFor, uint sold, params (uint Price, uint Quantity)[] rows) => new(id, $"Item {id}",
            rows.Select((x, i) => new ProcurementMarketListing(id, id * 10 + (ulong)i, 20, "Cactuar", 2, x.Price, x.Quantity, true)).ToArray(),
            Enumerable.Range(1, 6).Select(i => new ProcurementSale(sellsFor, sold, true, now.AddHours(-20 * i))).ToArray());
        ProcurementRule Rule(uint id, int size) => new()
        {
            ItemId = id, RequireHighQuality = true, PreferredStock = true, TargetStackSize = 99, MaximumSaleSlots = 9, ListingStackSize = size,
        };
        ProcurementPlan Plan(uint gil) => planner.BuildPlan(new(
            [Market(1, 3_200, 250, (2_176, 50), (1_472, 20)), Market(2, 2_900, 275, (1_392, 20))],
            [Rule(1, 99), Rule(2, 20)], gil, 5, 60, 25m, 100,
            Portfolio: PortfolioGates.Default with { MinimumProfitPerSaleSlot = 25_000 }, PortfolioCapacitySlots: 60, Now: now,
            Economics: new(7m, 1.5m, 0.5m, 1m, CoreHighVolumeRoiPercent: 20, HighVolumeRoiPercent: 25, StandardRoiPercent: 25,
                LowValueRoiPercent: 35, AbsoluteMinimumRoiPercent: 20, EmergencyMaximumSlotsPerItem: 9, BulkPreferredPurchases: true,
                CaptureShare: 0.3m)));

        Assert.Equal([11ul, 20ul], Plan(120_000).Orders.Select(x => x.ListingId).Order());
        Assert.Equal(3, Plan(1_000_000).Orders.Count);
    }

    [Fact]
    public void ALotThatOnlyTopsUpAListingIsBoughtBesidesThoseThatFillTheSlots()
    {
        // 60 units take a slot and 39 more fill it up. On its own the smaller lot is worth less
        // than any of the 99s, which would have taken the last slot and left it behind.
        var now = DateTimeOffset.UtcNow;
        ProcurementMarketItem Market(uint id, uint sold, params uint[] lots) => new(id, $"Item {id}",
            lots.Select((quantity, i) => new ProcurementMarketListing(id, id * 100 + (ulong)i, 20, "Cactuar", 2, 1_000, quantity, true)).ToArray(),
            Enumerable.Range(1, 5).Select(i => new ProcurementSale(sold, 5_000, true, now.AddHours(-i))).ToArray());
        ProcurementRule[] rules = [.. new uint[] { 1, 2 }.Select(id =>
            new ProcurementRule { ItemId = id, RequireHighQuality = true, MaximumSaleSlots = 20 })];

        var plan = planner.BuildPlan(new([Market(1, 5_000, 60, 39), Market(2, 3_000, 99, 99, 99)], rules, 50_000_000, 2, 20, 20m, 0));

        Assert.Equal(2, plan.SaleSlots);
        Assert.Equal([39u, 60u, 99u], plan.Orders.Select(x => x.Quantity).Order());
    }

    [Fact]
    public void NoPlanGoesPastItsLimitsWhateverIsOnOffer()
    {
        var now = DateTimeOffset.UtcNow;
        var bought = 0;
        for (var seed = 0; seed < 400; seed++)
        {
            var random = new Random(seed);
            ulong listing = 1;
            var rules = Enumerable.Range(1, random.Next(1, 10)).Select(id => new ProcurementRule
            {
                ItemId = (uint)id, ItemName = $"Item {id}", RequireHighQuality = true, PreferredStock = random.Next(3) == 0,
                Consumable = random.Next(2) == 0, TargetStackSize = 99, ListingStackSize = random.Next(5, 100), MaximumSaleSlots = 9,
            }).ToArray();
            var markets = rules.Select(rule =>
            {
                var price = random.Next(1_000, 20_000);
                return new ProcurementMarketItem(rule.ItemId, rule.ItemName,
                    Enumerable.Range(0, random.Next(1, 30)).Select(_ => new ProcurementMarketListing(rule.ItemId, listing++, 20, "Cactuar", 2,
                        (uint)(price * (0.3 + random.NextDouble())), (uint)random.Next(1, 100), true)).ToArray(),
                    Enumerable.Range(1, 6).Select(i => new ProcurementSale((uint)price, (uint)random.Next(1, 600), true, now.AddHours(-i * 20))).ToArray());
            }).ToArray();
            var request = new ProcurementPlanRequest(markets, rules, (uint)random.Next(100_000, 20_000_000), random.Next(1, 61), random.Next(1, 61),
                25m, 100, OwnedStock: [new((uint)random.Next(1, 4), true, 99, random.Next(1, 9))], Portfolio: PortfolioGates.Default with { MinimumProfitPerSaleSlot = 25_000 },
                PortfolioCapacitySlots: 60, Economics: new(7m, 1.5m, 0.5m, 1m, CoreHighVolumeRoiPercent: 20, HighVolumeRoiPercent: 25,
                    StandardRoiPercent: 25, LowValueRoiPercent: 35, AbsoluteMinimumRoiPercent: 20, EmergencyMaximumSlotsPerItem: 9, BulkPreferredPurchases: random.Next(2) == 0, CaptureShare: 0.3m),
                NonPreferredGilBudget: (uint)random.Next(50_000, 5_000_000));

            var plan = planner.BuildPlan(request);

            bought += plan.Orders.Count;
            Assert.Equal(plan.Orders.Sum(x => (long)x.CapitalAtRisk), plan.TotalCost);
            Assert.InRange(plan.TotalCost, 0u, request.GilBudget);
            Assert.InRange(plan.Orders.Where(x => !rules[x.ItemId - 1].PreferredStock).Sum(x => (long)x.CapitalAtRisk), 0, request.NonPreferredGilBudget!.Value);
            Assert.InRange(plan.Orders.Count, 0, request.FreeInventorySlots);
            // Only the last lot may fill more than what was still open.
            Assert.True(plan.Orders.Count == 0 || plan.Orders.SkipLast(1).Sum(x => x.Listings) < request.FreeSaleSlots);
            Assert.All(plan.Orders, x => Assert.True(x.NetRoiPercent >= 20 && x.ExpectedProfit >= 25_000));
            Assert.Equal(plan.Orders.Count, plan.Orders.Select(x => x.ListingId).Distinct().Count());
            foreach (var item in plan.Orders.Where(x => !request.Economics!.BulkPreferredPurchases || !rules[x.ItemId - 1].PreferredStock).GroupBy(x => x.ItemId))
                Assert.InRange(item.Sum(x => x.Listings) + request.OwnedStock!.Where(x => x.ItemId == item.Key).Sum(x => x.SaleSlots), 1, 9);
        }
        Assert.InRange(bought, 1_000, int.MaxValue);
    }

    [Fact]
    public void ARememberedPlanBuysWhatTheRealPlanWould()
    {
        // The same board, gil, slots and stock, once as live rows with a home market and
        // once as a memory of them. A trip is chosen by the second and buys by the first.
        var now = DateTimeOffset.UtcNow;
        ProcurementMarketListing Away(ulong id, string world, uint price, uint quantity) => new(1, id, 20, world, 2, price, quantity, true);
        ProcurementMarketListing[] away = [Away(1, "Cactuar", 1_000, 99), Away(2, "Faerie", 1_200, 99), Away(3, "Faerie", 1_500, 99),
            Away(4, "Cactuar", 1_000, 5), Away(5, "Jenova", 900, 400), Away(6, "Jenova", 1_100, 60)];
        var sales = Enumerable.Range(1, 7).Select(i => new ProcurementSale(2_000, 99, true, now.AddDays(-i).AddHours(1))).ToArray();
        var home = new ProcurementMarketListing(1, 9, 30, "Siren", 1, 1_900, 990, true);
        var rule = new ProcurementRule { ItemId = 1, ItemName = "Popcorn", RequireHighQuality = true, PreferredStock = true, MaximumSaleSlots = 9 };
        var request = new ProcurementPlanRequest([], [rule], 400_000, 5, 5, 20m, 0, HomeWorld: "Siren",
            Economics: new ProcurementEconomicPolicy(PreferredCoverageDays: 7m), Portfolio: PortfolioGates.Default with { MinimumProfitPerSaleSlot = 25_000 },
            OwnedStock: [new(1, true, 99, 1)], PortfolioCapacitySlots: 60);

        var real = planner.BuildPlan(request with { Markets = [new(1, "Popcorn", [.. away, home], sales, HqSalesPerDay: 99m)] });
        var remembered = planner.BuildRememberedPlan(request, [new(1, "Popcorn", true, 1_899, 99m, true, away, WeekUnits: 693)]);
        Assert.NotEmpty(real.Orders);
        Assert.Equal(real.Orders.Select(x => (x.WorldName, x.ListingId, x.TargetSalePrice, x.ExpectedProfit)),
            remembered.Orders.Select(x => (x.WorldName, x.ListingId, x.TargetSalePrice, x.ExpectedProfit)));
        Assert.Equal((real.TotalCost, real.ExpectedProfit, real.SaleSlots), (remembered.TotalCost, remembered.ExpectedProfit, remembered.SaleSlots));
        // The weekly minimum is held against what really sold, as the real plan does.
        rule.MinimumWeeklyUnitsSold = 700;
        Assert.Empty(planner.BuildRememberedPlan(request, [new(1, "Popcorn", true, 1_899, 101m, true, away, WeekUnits: 693)]).Orders);
    }

    [Fact]
    public void OversizedHomeStacksStillSetTheResaleFloor()
    {
        var market = new ProcurementMarketItem(1, "Popcorn",
            [new(1, 10, 20, "Siren", 1, 900, 999, true),
             new(1, 11, 21, "Siren", 1, 2_000, 99, true),
             new(1, 12, 22, "Cactuar", 2, 1_000, 99, true)], []);
        var rule = new ProcurementRule { ItemId = 1, RequireHighQuality = true };
        var plan = planner.BuildLiveMarketPlan(new([market], [rule], "Siren", new HashSet<ulong>(),
            500_000, 5, 5, 20m, 100));
        Assert.Empty(plan.Orders);
    }

    [Fact]
    public void LivePlanRejectsWrongItemAndZeroQuantityAnchors()
    {
        var market = new ProcurementMarketItem(1, "Popcorn",
            [new(2, 10, 20, "Siren", 1, 2_000, 99, true),
             new(1, 11, 21, "Siren", 1, 2_000, 0, true),
             new(1, 12, 22, "Cactuar", 2, 1_000, 99, true)], []);
        var rule = new ProcurementRule { ItemId = 1, RequireHighQuality = true };
        Assert.Empty(planner.BuildLiveMarketPlan(new([market], [rule], "Siren", new HashSet<ulong>(),
            500_000, 5, 5, 20m, 100)).Orders);
    }

    [Fact]
    public void BuildsProfitablePlanWithinBudgetAndSlots()
    {
        var now = DateTimeOffset.UtcNow;
        var market = new ProcurementMarketItem(1, "Caramel Popcorn",
            [
                new(1, 10, 20, "Alpha", 1, 1_000, 99, false),
                new(1, 11, 21, "Beta", 2, 1_100, 99, false),
            ],
            [new(2_000, 99, false, now), new(2_100, 99, false, now)]);
        var rule = new ProcurementRule { ItemId = 1, ItemName = market.ItemName, MaximumSaleSlots = 8 };

        var plan = planner.BuildPlan(new([market], [rule], 150_000, 10, 10, 20m, 100));

        Assert.Single(plan.Orders);
        Assert.Equal(103_950u, plan.TotalCost);
        Assert.Equal(2_050u, plan.Orders[0].TargetSalePrice);
    }

    [Fact]
    public void RejectsPriceThatOnlyLooksCheapWithoutSalesVelocity()
    {
        var market = new ProcurementMarketItem(1, "Slow Item",
            [new(1, 10, 20, "Alpha", 1, 1, 1, false)],
            [new(50_000, 1, false, DateTimeOffset.UtcNow)]);
        var rule = new ProcurementRule { ItemId = 1, MinimumWeeklyUnitsSold = 20 };

        var plan = planner.BuildPlan(new([market], [rule], 1_000_000, 10, 10, 20m, 100));

        Assert.Empty(plan.Orders);
    }

    [Fact]
    public void RespectsPerItemDiversificationLimit()
    {
        var now = DateTimeOffset.UtcNow;
        var listings = Enumerable.Range(1, 10)
            .Select(x => new ProcurementMarketListing(1, (ulong)x, (ulong)x, "Alpha", 1, 1_000, 1, false))
            .ToArray();
        var market = new ProcurementMarketItem(1, "Potion", listings, [new(2_000, 100, false, now)]);
        var rule = new ProcurementRule { ItemId = 1, MaximumSaleSlots = 3 };

        var plan = planner.BuildPlan(new([market], [rule], 1_000_000, 10, 10, 20m, 100));

        Assert.Equal(3, plan.Orders.Count);
    }

    [Fact]
    public void HighQualityOnlyRuleRejectsNqDealsAndUsesHqHistory()
    {
        var now = DateTimeOffset.UtcNow;
        var market = new ProcurementMarketItem(1, "Caramel Popcorn",
            [
                new(1, 10, 20, "Alpha", 1, 100, 99, false),
                new(1, 11, 21, "Alpha", 1, 1_000, 99, true),
            ],
            [
                new(200, 999, false, now),
                new(2_000, 99, true, now),
            ]);
        var rule = new ProcurementRule
        {
            ItemId = 1,
            ItemName = market.ItemName,
            AllowHighQuality = true,
            RequireHighQuality = true,
        };

        var plan = planner.BuildPlan(new([market], [rule], 200_000, 5, 5, 20m, 100));

        var order = Assert.Single(plan.Orders);
        Assert.True(order.IsHighQuality);
        Assert.Equal(1_000u, order.PricePerUnit);
        Assert.Equal(2_000u, order.TargetSalePrice);
    }

    [Fact]
    public void LiveMarketPlanUsesHomeWorldPriceAndIgnoresOwnedListings()
    {
        var market = new ProcurementMarketItem(1, "Caramel Popcorn",
            [
                new(1, 10, 100, "Siren", 1, 1, 99, true),
                new(1, 11, 101, "Siren", 1, 2_000, 99, true),
                new(1, 12, 102, "Cactuar", 2, 1_000, 99, true),
            ], []);
        var rule = new ProcurementRule
        {
            ItemId = 1,
            ItemName = market.ItemName,
            AllowHighQuality = true,
            RequireHighQuality = true,
            MaximumSaleSlots = 8,
        };

        var plan = planner.BuildLiveMarketPlan(new(
            [market], [rule], "Siren", new HashSet<ulong> { 100 },
            500_000, 5, 5, 20m, 100));

        var order = Assert.Single(plan.Orders);
        Assert.Equal("Cactuar", order.WorldName);
        Assert.Equal(2_000u, order.TargetSalePrice);
        Assert.Equal(1_000u, order.PricePerUnit);
    }

    [Fact]
    public void LiveMarketPlanRejectsDealWithoutLiveHomeWorldAnchor()
    {
        var market = new ProcurementMarketItem(1, "Caramel Popcorn",
            [new(1, 12, 102, "Cactuar", 2, 1, 99, true)], []);
        var rule = new ProcurementRule
        {
            ItemId = 1,
            AllowHighQuality = true,
            RequireHighQuality = true,
        };

        var plan = planner.BuildLiveMarketPlan(new(
            [market], [rule], "Siren", new HashSet<ulong>(),
            500_000, 5, 5, 20m, 100));

        Assert.Empty(plan.Orders);
    }

    [Fact]
    public void RejectsListingWhoseBuyerFeeBreaksTheRequiredRoi()
    {
        var now = DateTimeOffset.UtcNow;
        var market = new ProcurementMarketItem(1, "Caramel Popcorn",
            [new(1, 10, 20, "Alpha", 1, 1_550, 99, true)],
            [new(2_000, 99, true, now)]);
        var rule = new ProcurementRule
        {
            ItemId = 1,
            ItemName = market.ItemName,
            AllowHighQuality = true,
            RequireHighQuality = true,
        };

        var plan = planner.BuildPlan(new([market], [rule], 500_000, 5, 5, 20m, 100));

        Assert.Empty(plan.Orders);
    }

    [Fact]
    public void BuyerFeeCountsAgainstTheGilBudget()
    {
        var now = DateTimeOffset.UtcNow;
        var market = new ProcurementMarketItem(1, "Caramel Popcorn",
            [new(1, 10, 20, "Alpha", 1, 1_000, 99, true)],
            [new(2_000, 99, true, now)]);
        var rule = new ProcurementRule
        {
            ItemId = 1,
            ItemName = market.ItemName,
            AllowHighQuality = true,
            RequireHighQuality = true,
        };

        var plan = planner.BuildPlan(new([market], [rule], 100_000, 5, 5, 20m, 100));

        Assert.Empty(plan.Orders);
    }
}
