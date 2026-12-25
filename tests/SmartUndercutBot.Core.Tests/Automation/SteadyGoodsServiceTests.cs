using System.Globalization;
using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>The daily look for slow but steady goods, and what becomes of the lines it adds.</summary>
public sealed class SteadyGoodsServiceTests : IDisposable
{
    private const uint Mount = 101, Quiet = 102, Own = 103, Hoarded = 104, Dish = 105, Stone = 106;
    private readonly string folder = Path.Combine(Path.GetTempPath(), "steady-" + Guid.NewGuid().ToString("N"));
    private readonly Clock clock = new();
    private readonly ConfigurationService config = new();
    private readonly AutomationLog log = new();
    private readonly Market market;
    private readonly HashSet<uint> held = [];
    private uint[] others = [];
    private bool onATrip;
    private decimal gil = 1_000_000;
    private ulong character = 7;
    private string home = "Siren";
    private bool stockIsTheirs = true;
    private Task? gate;

    public SteadyGoodsServiceTests()
    {
        market = new(clock);
        config.Current.ProcurementRules.Clear();
        config.Current.ProcurementRules.Add(new() { ItemId = Own, ItemName = "My Own Line" });
    }

    [Fact]
    public async Task WhatHeldItsPriceAndIsCheapElsewhereBecomesALine()
    {
        using var service = Service();
        await Run(service);

        var rule = Assert.Single(config.Current.ProcurementRules, x => x.Steady);
        Assert.Equal((Mount, "Steady Mount", 500_000u, 1, 1), (rule.ItemId, rule.ItemName, rule.PlanPrice, rule.TargetStackSize, rule.MaximumSaleSlots));
        Assert.True(rule.ListFromBags);
        Assert.True(rule.ReserveHeldUnits);
        Assert.True(config.Current.MayBuy(rule, clock.GetUtcNow()));
        var offer = Assert.Single(service.Offers);
        Assert.Equal((200_000u, "Gilgamesh"), (offer.CheapestPrice, offer.World));
        // The dish held its price as well, but costs almost as much everywhere else.
        Assert.Equal([Mount, Dish], service.Goods.Select(x => x.ItemId).Order());
        Assert.Contains(log.Messages, x => x.Contains("STEADY GOODS") && x.Contains("New: Steady Mount"));
        // No request ever asked about the tomestone material or the player's own line.
        Assert.DoesNotContain(market.Calls, x => x.Contains(Own.ToString()) || x.Contains(Stone.ToString()));
        // And no buyer's name is kept.
        service.Dispose();
        Assert.DoesNotContain("Buyer 1", File.ReadAllText(Directory.GetFiles(folder, "steady-goods-*.json").Single()));
    }

    [Fact]
    public async Task EverythingIsLookedThroughOnceADayAndTheOffersEveryHour()
    {
        using (var service = Service())
        {
            await Run(service);
            var first = market.Calls.Count;
            await Run(service);
            Assert.Equal(first, market.Calls.Count);

            clock.Advance(TimeSpan.FromMinutes(61));
            await Run(service);
            Assert.Equal(["average North-America 101,105"], market.Calls.Skip(first));
        }
        // A restart keeps what was found and only asks where it is cheap.
        market.Calls.Clear();
        using var again = Service();
        await Run(again);
        Assert.Equal(["average North-America 101,105"], market.Calls);
        Assert.Single(again.Offers);

        market.Calls.Clear();
        clock.Advance(TimeSpan.FromHours(24));
        await Run(again);
        Assert.Contains(market.Calls, x => x.StartsWith("sales Siren"));
    }

    [Fact]
    public async Task ALineThatIsNoLongerCheapGoesUnlessSomeOfItIsHeld()
    {
        using var service = Service();
        await Run(service);
        held.Add(Mount);
        market.CheapestMount = 450_000;
        clock.Advance(TimeSpan.FromMinutes(61));
        await Run(service);
        // Still steady, so it may be bought again should it get cheap.
        Assert.False(Assert.Single(config.Current.ProcurementRules, x => x.Steady).LiquidateOnly);

        held.Clear();
        clock.Advance(TimeSpan.FromMinutes(61));
        await Run(service);
        Assert.DoesNotContain(config.Current.ProcurementRules, x => x.Steady);
        Assert.Contains(config.Current.ProcurementRules, x => x.ItemId == Own);
    }

    [Fact]
    public async Task AHeldLineWhosePriceBrokeIsOnlySoldFromThenOn()
    {
        using var service = Service();
        await Run(service);
        held.Add(Mount);
        // The last three went for a fifth of what the weeks before paid.
        market.MountPrice = sale => sale < 3 ? 100_000u : 500_000u;
        clock.Advance(TimeSpan.FromHours(25));
        await Run(service);

        var rule = Assert.Single(config.Current.ProcurementRules, x => x.Steady);
        Assert.True(rule.LiquidateOnly);
        Assert.True(ResaleStockPolicy.CanListFromBags(Kept(rule), rule.ItemName, false));
        Assert.Contains(log.Messages, x => x.Contains("Only sold from now on: Steady Mount"));
    }

    [Fact]
    public async Task ALineWhosePriceDippedIsBoughtOnForLess()
    {
        using var service = Service();
        await Run(service);
        held.Add(Mount);
        market.MountPrice = sale => sale < 3 ? 440_000u : 500_000u;
        clock.Advance(TimeSpan.FromHours(25));
        await Run(service);

        var rule = Assert.Single(config.Current.ProcurementRules, x => x.Steady);
        Assert.False(rule.LiquidateOnly);
        Assert.Equal(440_000u, rule.PlanPrice);
    }

    [Fact]
    public async Task ALineIsListedInTheSizeItsBuyersTake()
    {
        market.CheapestDish = 2_000;
        using var service = Service();
        await Run(service);

        var rules = config.Current.ProcurementRules.Where(x => x.Steady).ToDictionary(x => x.ItemId);
        // Thirty portions at a time, and bought in lots of up to a full stack.
        Assert.Equal((30, 99, false), (rules[Dish].ListingStackSize, rules[Dish].TargetStackSize, rules[Dish].IsSoldSingly()));
        Assert.Equal((1, 1, true), (rules[Mount].ListingStackSize, rules[Mount].TargetStackSize, rules[Mount].IsSoldSingly()));
    }

    [Fact]
    public async Task WhatThereIsNoGilForComesLast()
    {
        // The mount earns more a day, but one costs 210,000 and thirty portions of the dish 63,000.
        market.CheapestDish = 2_000;
        using var service = Service();
        await Run(service);
        Assert.Equal([Mount, Dish], service.Offers.Select(x => x.Good.ItemId));

        gil = 100_000;
        clock.Advance(TimeSpan.FromMinutes(61));
        await Run(service);
        Assert.Equal([Dish, Mount], service.Offers.Select(x => x.Good.ItemId));
    }

    [Fact]
    public async Task WhatNoLotCanEarnEnoughOnIsNotLookedFor()
    {
        // One mount costs 210,000 and brings 475,000 to 500,000, depending on the fee.
        var one = config.Current.Fees.NetProceeds(500_000, 1) - config.Current.Fees.LandedCost(200_000, 1);
        config.Current.ProcurementMinimumProfitPerSaleSlot = (uint)one + 1;
        using var service = Service();
        await Run(service);
        Assert.DoesNotContain(config.Current.ProcurementRules, x => x.Steady);

        config.Current.ProcurementMinimumProfitPerSaleSlot = (uint)one;
        clock.Advance(TimeSpan.FromMinutes(61));
        await Run(service);
        Assert.Single(config.Current.ProcurementRules, x => x.Steady);
    }

    [Theory]
    // Ninety portions a day, thirty at a time. One listing earns about 80,000, but of one sale
    // in a hundred no listing is gone within ten days.
    [InlineData(1, false)]
    [InlineData(10, true)]
    public async Task WhatBringsTooLittleADayIsNotLookedFor(int share, bool wanted)
    {
        config.Current.ProcurementCaptureSharePercent = share;
        config.Current.ProcurementMinimumProfitPerSaleSlot = 60_000;
        market.CheapestDish = 2_000;
        using var service = Service();
        await Run(service);
        Assert.Equal(wanted, config.Current.ProcurementRules.Any(x => x is { Steady: true, ItemId: Dish }));
    }

    [Fact]
    public async Task ALineThePlayerSwitchedOffStaysOff()
    {
        using var service = Service();
        await Run(service);
        var rule = Assert.Single(config.Current.ProcurementRules, x => x.Steady);
        rule.Enabled = false;

        clock.Advance(TimeSpan.FromMinutes(61));
        await Run(service);
        market.CheapestMount = 450_000; // cheap nowhere any more, and none of it is held
        clock.Advance(TimeSpan.FromMinutes(61));
        await Run(service);

        Assert.Same(rule, Assert.Single(config.Current.ProcurementRules, x => x.Steady));
        Assert.Equal((false, false), (rule.Enabled, rule.LiquidateOnly));
        Assert.False(config.Current.MayBuy(rule, clock.GetUtcNow()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheSwitchAndTheLastDayEndTheBuyingButNotTheSelling(bool bySwitch)
    {
        using var service = Service();
        await Run(service);
        held.Add(Mount);
        if (bySwitch)
            config.Current.SteadyGoodsEnabled = false;
        else
            config.Current.SteadyGoodsBuyUntil = clock.GetUtcNow().LocalDateTime.Date;
        service.Update();
        Assert.True(Assert.Single(config.Current.ProcurementRules, x => x.Steady).LiquidateOnly);

        market.Calls.Clear();
        clock.Advance(TimeSpan.FromHours(48));
        await Run(service);
        Assert.Empty(market.Calls);
    }

    [Fact]
    public async Task NothingChangesDuringATripOrInARuleOfThePlayers()
    {
        using var service = Service();
        onATrip = true;
        await Run(service);
        Assert.DoesNotContain(config.Current.ProcurementRules, x => x.Steady);
        // The player adds the same item by hand before the trip is over.
        config.Current.ProcurementRules.Add(new() { ItemId = Mount, ItemName = "Steady Mount", TargetStackSize = 7 });
        onATrip = false;
        service.Update();
        Assert.Equal((false, 7), config.Current.ProcurementRules.Where(x => x.ItemId == Mount).Select(x => (x.Steady, x.TargetStackSize)).Single());
    }

    [Fact]
    public async Task ARemovedLineDoesNotComeBack()
    {
        using var service = Service();
        await Run(service);
        config.Current.ProcurementRules.RemoveAll(x => x.Steady);
        config.Current.DismissedDiscoveries.Add(Mount);
        clock.Advance(TimeSpan.FromMinutes(61));
        await Run(service);
        Assert.DoesNotContain(config.Current.ProcurementRules, x => x.Steady);
    }

    [Fact]
    public async Task WhileTheSiteIsDownNothingIsForgottenAndNothingOldIsBought()
    {
        using var service = Service();
        await Run(service);
        var rule = Assert.Single(config.Current.ProcurementRules, x => x.Steady);
        market.Down = true;
        clock.Advance(TimeSpan.FromHours(25));
        await Run(service);
        Assert.Equal([Mount, Dish], service.Goods.Select(x => x.ItemId).Order());
        Assert.Same(rule, Assert.Single(config.Current.ProcurementRules, x => x.Steady));
        Assert.True(config.Current.MayBuy(rule, clock.GetUtcNow()));
        // Three days on, the plan price proves nothing any more.
        clock.Advance(TimeSpan.FromHours(48));
        await Run(service);
        Assert.False(config.Current.MayBuy(rule, clock.GetUtcNow()));
    }

    [Fact]
    public async Task OneUnansweredRequestForgetsNothing()
    {
        // Twenty-one requests for the averages, and the one with both steady goods in it fails.
        others = Enumerable.Range(2_000, 2_000).Select(x => (uint)x).ToArray();
        using var service = Service();
        await Run(service);
        held.Add(Mount);
        market.Unanswered = call => call.StartsWith("average Siren 101,");
        clock.Advance(TimeSpan.FromHours(25));
        await Run(service);

        Assert.Equal([Mount, Dish], service.Goods.Select(x => x.ItemId).Order());
        Assert.False(Assert.Single(config.Current.ProcurementRules, x => x.Steady).LiquidateOnly);
        Assert.Equal(clock.GetUtcNow(), service.LookedAt);
    }

    [Fact]
    public async Task SalesThatWentUnansweredAreAskedForAgainWithinTheHour()
    {
        market.Unanswered = call => call.StartsWith("sales");
        using var service = Service();
        await Run(service);
        Assert.Empty(service.Goods);
        Assert.Null(service.LookedAt);
        Assert.Contains(log.Messages, x => x.Contains("repeated within the hour"));

        market.Unanswered = _ => false;
        await Run(service);
        Assert.Empty(service.Goods);
        clock.Advance(TimeSpan.FromMinutes(61));
        await Run(service);
        Assert.Equal([Mount, Dish], service.Goods.Select(x => x.ItemId).Order());
        Assert.Single(config.Current.ProcurementRules, x => x.Steady);
    }

    [Theory]
    // Ninety portions a day at 5,000: busy and valuable enough for the thinner margin of food.
    [InlineData(5_000u, 3_700u, true)]
    [InlineData(5_000u, 3_900u, false)]
    // At 1,200 a stack is worth too little for that, and a trip would ask for the usual 25%.
    [InlineData(1_200u, 890u, false)]
    [InlineData(1_200u, 860u, true)]
    public async Task NothingIsLookedForThatATripWouldTurnDown(uint price, uint cheapest, bool wanted)
    {
        config.Current.ProcurementMinimumProfitPerSaleSlot = 1_000;
        (market.DishPrice, market.CheapestDish) = (price, cheapest);
        using var service = Service();
        await Run(service);
        Assert.Equal(wanted, config.Current.ProcurementRules.Any(x => x is { Steady: true, ItemId: Dish }));
    }

    [Fact]
    public async Task TheBestSixtyBecomeLinesAndTheRestStaysInSight()
    {
        others = Enumerable.Range(1_000, 80).Select(x => (uint)x).ToArray();
        using var service = Service();
        await Run(service);
        Assert.Equal(81, service.Offers.Count);
        Assert.Equal(SteadyGoodsService.MaximumLines, config.Current.ProcurementRules.Count(x => x.Steady));

        // And each of them is priced, however many lines there are besides.
        config.Current.ProcurementRules.AddRange(Enumerable.Range(5_000, 130).Select(x => new ProcurementRule { ItemId = (uint)x, ItemName = $"Line {x}" }));
        var priced = MarketScanService.TrackedItems(config.Current).Select(x => x.ItemId).ToHashSet();
        Assert.All(config.Current.ProcurementRules.Where(x => x.Steady), x => Assert.Contains(x.ItemId, priced));
        Assert.Equal(120, priced.Count(x => !config.Current.ProcurementRules.Single(y => y.ItemId == x).Steady));
    }

    [Fact]
    public async Task NormalQualityOfWhatAlsoComesInHighQualityIsLeftOutWhileOnlyThatIsBought()
    {
        market.DishInNormalQuality = true;
        config.Current.BuyHighQualityOnly = true;
        using (var service = Service())
        {
            await Run(service);
            Assert.DoesNotContain(service.Goods, x => x.ItemId == Dish);
        }
        Directory.Delete(folder, true);
        config.Current.BuyHighQualityOnly = false;
        using var both = Service();
        await Run(both);
        Assert.False(both.Goods.Single(x => x.ItemId == Dish).IsHighQuality);
    }

    [Fact]
    public void SalesAreReadWithoutTheOnesFromAMannequin()
    {
        using var answer = JsonDocument.Parse("""
            {"itemID":7,"entries":[
              {"hq":true,"pricePerUnit":500,"quantity":2,"buyerName":"A","onMannequin":false,"timestamp":1798022402},
              {"hq":true,"pricePerUnit":900,"quantity":1,"buyerName":"B","onMannequin":true,"timestamp":1798022402},
              {"hq":false,"pricePerUnit":300,"quantity":1,"buyerName":null,"timestamp":1798022402},
              {"hq":false,"pricePerUnit":0,"quantity":1,"timestamp":1798022402},
              {"hq":false,"pricePerUnit":10,"quantity":1,"timestamp":99999999999999999},
              {"hq":false,"pricePerUnit":"x","quantity":1,"timestamp":1798022402}, 5]}
            """);
        var sales = UniversalisHistoryParser.Parse(answer.RootElement);
        Assert.Equal(new HomeSale(500, 2, DateTimeOffset.FromUnixTimeSeconds(1798022402), "A"), Assert.Single(sales[(7, true)]));
        Assert.Equal((300u, ""), (Assert.Single(sales[(7, false)]).PricePerUnit, sales[(7, false)][0].Buyer));
        using var nothing = JsonDocument.Parse("[]");
        Assert.Empty(UniversalisHistoryParser.Parse(nothing.RootElement));
    }

    private static ProcurementRule Kept(ProcurementRule rule)
    {
        rule.ReserveHeldUnits = false; // done by the shopper as soon as the bags are readable
        return rule;
    }

    [Theory]
    [InlineData("average Siren")]
    [InlineData("sales Siren")]
    [InlineData("average North-America")]
    public async Task WhoeverLogsInDuringALookDoesNotGetWhatItFinds(string during)
    {
        var release = new TaskCompletionSource();
        // The look stands still in the pause after this request.
        market.Unanswered = call =>
        {
            if (call.StartsWith(during, StringComparison.Ordinal)) gate = release.Task;
            return false;
        };
        using var service = Service();
        Assert.False(service.OffersKnown);
        service.Update();
        for (var i = 0; i < 500 && gate is null; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(service.IsLooking);

        (character, home) = (8, "Cactuar");
        service.Update();
        release.SetResult();
        for (var i = 0; i < 500 && service.IsLooking; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Empty(service.Goods);
        Assert.Equal("Not looked yet.", service.Status);
        service.Update();
        Assert.False(service.OffersKnown);
        Assert.DoesNotContain(config.Current.ProcurementRules, x => x.Steady);
        // The look for this one is made right afterwards, on its own world.
        await Run(service);
        Assert.Contains(market.Calls, x => x.StartsWith("average Cactuar"));
    }

    [Fact]
    public async Task ACharacterWhoseStockIsNotOnRecordLeavesTheLinesAlone()
    {
        market.CheapestDish = 2_000;
        using var service = Service();
        await Run(service);
        held.Add(Mount);
        var before = market.Calls.Count;

        (character, home, stockIsTheirs) = (8, "Cactuar", false);
        await Run(service);
        Assert.Equal(before, market.Calls.Count);
        Assert.Contains("Only the character", service.Status);
        Assert.All(config.Current.ProcurementRules.Where(x => x.Steady), x => Assert.False(x.LiquidateOnly));

        (character, home, stockIsTheirs) = (7, "Siren", true);
        await Run(service);
        Assert.Equal([Mount, Dish], config.Current.ProcurementRules.Where(x => x.Steady).Select(x => x.ItemId).Order());
        Assert.Equal(2, service.Goods.Count);
        Assert.True(service.OffersKnown);
    }

    [Fact]
    public async Task WhatThePlayerHasOfTheOtherQualityIsKeptWhenALineChangesToIt()
    {
        market.CheapestDish = 2_000;
        using var service = Service();
        await Run(service);
        var rule = Assert.Single(config.Current.ProcurementRules, x => x.Steady && x.ItemId == Dish);
        // The shopper has read the bags since: three high-quality ones are the player's.
        (rule.ReserveHeldUnits, rule.OwnUnits) = (false, 3);
        Assert.False(ResaleStockPolicy.CanListFromBags(rule, rule.ItemName, false));

        config.Current.BuyHighQualityOnly = false;
        market.DishInNormalQuality = true;
        clock.Advance(TimeSpan.FromHours(25));
        await Run(service);
        Assert.False(rule.RequireHighQuality);
        // What there is of the normal quality is counted before any of it may go up.
        Assert.Equal((true, 0u), (rule.ReserveHeldUnits, rule.OwnUnits));
        Assert.False(ResaleStockPolicy.CanListFromBags(rule, rule.ItemName, false));
    }

    private SteadyGoodsService Service() => new(market, config, folder, () => character, () => home,
        () => [Mount, Quiet, Own, Hoarded, Dish, Stone, .. others], id => id switch
        {
            Mount => new(id, "Steady Mount", true, false, false, 1, "Mounts"),
            Quiet => new(id, "Quiet Mount", true, false, false, 1, "Mounts"),
            Own => new(id, "My Own Line", true, false, false, 99, "Reagents"),
            Hoarded => new(id, "Hoarded Mount", true, false, false, 1, "Mounts"),
            Dish => new(id, "Steady Dish", true, true, true, 999, "Meals"),
            Stone => new(id, ResaleStockPolicy.TomeMaterialNames[0], true, false, false, 999, "Reagents"),
            >= 1_000 and < 5_000 => new(id, $"Mount {id}", true, false, false, 1, "Mounts"),
            _ => null,
        }, id => id == 63 ? "Gilgamesh" : null, () => ["North-America"], () => !onATrip, held.Contains, log, clock,
        (_, _) => gate ?? Task.CompletedTask, () => gil, () => stockIsTheirs);

    private static async Task Run(SteadyGoodsService service)
    {
        service.Update();
        for (var i = 0; i < 500 && service.IsLooking; i++)
            await Task.Delay(10);
        Assert.False(service.IsLooking);
        service.Update();
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 12, 23, 18, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private sealed class Market(TimeProvider time) : IMarketScanSource
    {
        public List<string> Calls { get; } = [];
        public bool Down { get; set; }
        public Func<string, bool> Unanswered { get; set; } = _ => false;
        public bool DishInNormalQuality { get; set; }
        public uint DishPrice { get; set; } = 5_000;
        public uint CheapestMount { get; set; } = 200_000;
        public uint CheapestDish { get; set; } = 4_500;
        public Func<int, uint> MountPrice { get; set; } = _ => 500_000;

        public Task<JsonDocument?> RegionListingsAsync(IReadOnlyList<uint> itemIds, string region, bool highQuality, int listings, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<JsonDocument?> WorldMarketAsync(IReadOnlyList<uint> itemIds, string world, bool highQuality, CancellationToken token) =>
            throw new NotSupportedException();
        public Task<JsonDocument?> MarketshareAsync(string world, int hours, int minimumSales, int minimumAveragePrice,
            IReadOnlyList<int> filters, string sortBy, CancellationToken token) => throw new NotSupportedException();

        public Task<JsonDocument?> AggregatedAsync(IReadOnlyList<uint> itemIds, string scope, CancellationToken token)
        {
            Calls.Add($"average {scope} {string.Join(',', itemIds)}");
            if (Down || Unanswered(Calls[^1])) return Task.FromResult<JsonDocument?>(null);
            var home = scope == "Siren";
            object Side(uint price, decimal perDay, uint cheapest) => home
                ? new { minListing = new { world = new { price } }, averageSalePrice = new { world = new { price } }, dailySaleVelocity = new { world = new { quantity = perDay } } }
                : new { minListing = new { region = new { price = cheapest, worldId = 63 } } };
            return Reply(new
            {
                results = itemIds.Select(id => id switch
                {
                    Quiet or >= 2_000 => new { itemId = id, nq = Side(500_000, 0.1m, 100_000), hq = new object() },
                    Dish when !DishInNormalQuality => new { itemId = id, nq = new object(), hq = Side(DishPrice, 90m, CheapestDish) },
                    Dish => new { itemId = id, nq = Side(DishPrice, 90m, CheapestDish), hq = new object() },
                    _ => new { itemId = id, nq = Side(500_000, 0.9m, CheapestMount), hq = new object() },
                }).ToArray(),
            });
        }

        public Task<JsonDocument?> SalesHistoryAsync(IReadOnlyList<uint> itemIds, string world, int days, CancellationToken token)
        {
            Calls.Add($"sales {world} {string.Join(',', itemIds)} {days}");
            if (Down || Unanswered(Calls[^1])) return Task.FromResult<JsonDocument?>(null);
            return Reply(new
            {
                items = itemIds.ToDictionary(x => x.ToString(CultureInfo.InvariantCulture), id => new
                {
                    itemID = id,
                    entries = Enumerable.Range(0, 48).Select(i => new
                    {
                        hq = id == Dish && !DishInNormalQuality,
                        pricePerUnit = id == Dish ? DishPrice : MountPrice(i),
                        quantity = id == Dish ? 30 : 1,
                        buyerName = id == Hoarded ? "Buyer" : $"Buyer {i}",
                        onMannequin = false,
                        timestamp = time.GetUtcNow().AddDays(-56d / 48 * (i + 0.5)).ToUnixTimeSeconds(),
                    }).ToArray(),
                }),
            });
        }

        private static Task<JsonDocument?> Reply(object answer) =>
            Task.FromResult<JsonDocument?>(JsonDocument.Parse(JsonSerializer.Serialize(answer)));
    }
}
