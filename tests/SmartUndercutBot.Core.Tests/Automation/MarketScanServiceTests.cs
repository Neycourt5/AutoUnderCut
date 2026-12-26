using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests.Automation;

public sealed class MarketScanServiceTests
{
    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(1793508000);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan by) => now += by;
    }

    private sealed class FakeSource : IMarketScanSource
    {
        public bool Answer { get; set; } = true;
        // Sources that stay silent, by the first word of the call.
        public HashSet<string> Silent { get; } = [];
        // A second market in the ranking: a reagent nobody trades yet.
        public bool WithReagent { get; set; }
        // A dish sold in both qualities, with a few normal-quality units listed at half price.
        public bool WithSteak { get; set; }
        public List<string> Calls { get; } = [];

        public Task<JsonDocument?> RegionListingsAsync(IReadOnlyList<uint> itemIds, string region, bool highQuality,
            int listings, CancellationToken token)
        {
            Calls.Add($"region {region} {string.Join(',', itemIds)} hq={highQuality}");
            if (Silent.Contains("region") && itemIds.Contains(Reagent)) return Task.FromResult<JsonDocument?>(null);
            if (itemIds.Contains(Steak)) return Reply("""
            {"items":{"45":{"itemID":45,"worldUploadTimes":{"64":1793507000000},"listings":[
              {"lastReviewTime":1793506900,"pricePerUnit":800,"quantity":50,"worldName":"Leviathan","worldID":64,"hq":true}]}}}
            """);
            if (itemIds.Contains(Reagent)) return Reply("""
            {"items":{"43":{"itemID":43,"worldUploadTimes":{"64":1793507000000},"listings":[
              {"lastReviewTime":1793506900,"pricePerUnit":1000,"quantity":99,"worldName":"Leviathan","worldID":64,"hq":false},
              {"lastReviewTime":1793506900,"pricePerUnit":1010,"quantity":1,"worldName":"Leviathan","worldID":64,"hq":false}]}}}
            """);
            return Reply("""
            {"items":{"49240":{"itemID":49240,"worldUploadTimes":{"64":1793507000000},"listings":[
              {"lastReviewTime":1793506900,"pricePerUnit":1500,"quantity":99,"worldName":"Leviathan","worldID":64,"hq":true}]}}}
            """);
        }

        public Task<JsonDocument?> WorldMarketAsync(IReadOnlyList<uint> itemIds, string world, bool highQuality,
            CancellationToken token)
        {
            Calls.Add($"world {world} {string.Join(',', itemIds)} hq={highQuality}");
            if (itemIds.Contains(Steak)) return Reply("""
            {"items":{"45":{"itemID":45,"lastUploadTime":1793507900000,"hqSaleVelocity":90,
              "listings":[{"pricePerUnit":2100,"quantity":20,"hq":true,"retainerName":"Other"}],
              "recentHistory":[SALES]}}}
            """.Replace("SALES", string.Join(",", Enumerable.Range(1, 42).Select(i =>
                $"{{\"hq\":true,\"pricePerUnit\":2000,\"quantity\":15,\"timestamp\":{1793507900 - i * 14_000}}}"))));
            if (itemIds.Contains(Reagent)) return Reply("""
            {"items":{"43":{"itemID":43,"lastUploadTime":1793507900000,"nqSaleVelocity":700,
              "listings":[{"pricePerUnit":2000,"quantity":99,"hq":false,"retainerName":"Other"}],
              "recentHistory":[SALES]}}}
            """.Replace("SALES", string.Join(",", Enumerable.Range(1, 50).Select(i =>
                $"{{\"hq\":false,\"pricePerUnit\":2000,\"quantity\":99,\"timestamp\":{1793507900 - i * 12_000}}}"))));
            return Reply("""
            {"items":{"49240":{"itemID":49240,"lastUploadTime":1793507900000,"hqSaleVelocity":1600,
              "listings":[{"pricePerUnit":2895,"quantity":99,"hq":true,"retainerName":"Other"},
                          {"pricePerUnit":2500,"quantity":99,"hq":true,"retainerName":"Mine"}],
              "recentHistory":[{"hq":true,"pricePerUnit":2900,"quantity":50,"timestamp":1793505970}]}}}
            """);
        }

        public Task<JsonDocument?> AggregatedAsync(IReadOnlyList<uint> itemIds, string scope, CancellationToken token)
        {
            Calls.Add($"aggregated {scope} {string.Join(',', itemIds)}");
            if (Silent.Contains("aggregated")) return Task.FromResult<JsonDocument?>(null);
            return Reply("""
            {"results":[{"itemId":49240,"hq":{"minListing":{"world":{"price":2895},"dc":{"price":1899,"worldId":40},
              "region":{"price":1450,"worldId":404}}}},
              {"itemId":45,"nq":{"minListing":{"world":{"price":1000},"dc":{"price":900,"worldId":40},"region":{"price":500,"worldId":404}},
                "averageSalePrice":{"world":{"price":1050.5}},"dailySaleVelocity":{"world":{"quantity":6.1}}},
               "hq":{"minListing":{"world":{"price":2100},"dc":{"price":1500,"worldId":40},"region":{"price":800,"worldId":404}},
                "averageSalePrice":{"world":{"price":2068.7}},"dailySaleVelocity":{"world":{"quantity":85.2}}}},
              {"itemId":43,"nq":{"minListing":{"world":{"price":2000},"dc":{"price":1900,"worldId":40},
              "region":{"price":1000,"worldId":404}}}}]}
            """);
        }

        public string? TownFees { get; set; }
        public Task<JsonDocument?> TownFeesAsync(string world, CancellationToken token)
        {
            Calls.Add($"fees {world}");
            return Task.FromResult(TownFees is null ? null : JsonDocument.Parse(TownFees));
        }

        public Task<JsonDocument?> MarketshareAsync(string world, int hours, int minimumSales, int minimumAveragePrice,
            IReadOnlyList<int> filters, string sortBy, CancellationToken token)
        {
            Calls.Add($"marketshare {world} {hours}h");
            if (Silent.Contains("marketshare")) return Task.FromResult<JsonDocument?>(null);
            if (WithSteak) return Reply("""
            {"data":[{"avg":1790,"itemID":"45","marketValue":1194000,"median":2000,"minPrice":1000,"name":"Rroneek Steak","purchaseAmount":46,"quantitySold":672,"state":"stable"}]}
            """);
            if (WithReagent) return Reply("""
            {"data":[{"avg":2672,"itemID":"49240","marketValue":39103799,"median":2694,"minPrice":2895,"name":"Caramel Popcorn","purchaseAmount":248,"quantitySold":14567,"state":"stable"},
                     {"avg":2000,"itemID":"43","marketValue":9800000,"median":2000,"minPrice":2000,"name":"Everkeep Resin","purchaseAmount":50,"quantitySold":4950,"state":"stable"},
                     {"avg":40000,"itemID":"44","marketValue":9000000,"median":40000,"minPrice":40000,"name":"Timeworn Map","purchaseAmount":225,"quantitySold":225,"state":"stable"}]}
            """);
            return Reply("""
            {"data":[{"avg":2672,"itemID":"49240","marketValue":39103799,"median":2694,"minPrice":2895,"name":"Caramel Popcorn","purchaseAmount":248,"quantitySold":14567,"state":"stable"},
                     {"avg":10,"itemID":"777","marketValue":5000,"median":10,"minPrice":10,"name":"Untradable","purchaseAmount":40,"quantitySold":500,"state":"stable"}]}
            """);
        }

        private Task<JsonDocument?> Reply(string json) =>
            Task.FromResult(Answer ? JsonDocument.Parse(json) : null);
    }

    private const uint Reagent = 43;
    private const uint Steak = 45;

    private static (MarketScanService Scan, PriceMemory Memory, FakeSource Source, Clock Clock, AutomationLog Log)
        Create(string? home = "Siren", Action<IReadOnlyList<ProcurementRule>>? offer = null, bool anyCategory = false,
            Func<IReadOnlyList<string>>? regions = null)
    {
        var config = new ConfigurationService();
        config.Current.ProcurementRules.Add(new()
        {
            ItemId = 49240, ItemName = "Caramel Popcorn", Enabled = true,
            AllowHighQuality = true, RequireHighQuality = true, PreferredStock = true,
        });
        config.Current.MarketDiscoveryAnyCategory = anyCategory;
        var memory = new PriceMemory();
        var source = new FakeSource();
        var clock = new Clock();
        var log = new AutomationLog();
        var worlds = new Dictionary<uint, string> { [40] = "Jenova", [404] = "Marilith", [57] = "Siren" };
        var scan = new MarketScanService(source, config, () => memory, () => home,
            () => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Mine" }, () => new HashSet<ulong>(),
            id => id switch
            {
                49240 => new MarketItemFacts(id, "Caramel Popcorn", true, true, true, 999, "Meals"),
                43 => new MarketItemFacts(id, "Everkeep Resin", true, false, false, 999, "Reagents"),
                44 => new MarketItemFacts(id, "Timeworn Map", true, false, false, 1, "Miscellany", true),
                45 => new MarketItemFacts(id, "Rroneek Steak", true, true, true, 999, "Meals"),
                _ => null,
            },
            id => worlds.GetValueOrDefault(id), log, clock, offer, regions: regions);
        return (scan, memory, source, clock, log);
    }

    private static void WaitFor(MarketScanService scan)
    {
        for (var i = 0; i < 500 && scan.IsScanning; i++)
            Thread.Sleep(10);
        Assert.False(scan.IsScanning);
    }

    [Fact]
    public void CityFeesAreReadWithTheFirstScanAndThenOnceADay()
    {
        var (scan, _, source, clock, _) = Create();
        int Asked() => source.Calls.Count(x => x == "fees Siren");
        void Next(TimeSpan wait)
        {
            clock.Advance(wait);
            scan.Update();
            WaitFor(scan);
        }
        // No answer: asked again with the next scan, not tomorrow.
        Next(TimeSpan.Zero);
        Assert.Equal(1, Asked());
        Assert.Empty(scan.TownFees);
        source.TownFees = "{\"Limsa Lominsa\":5,\"Kugane\":0}";
        Next(TimeSpan.FromMinutes(11));
        Assert.Equal(new Dictionary<uint, decimal> { [1] = 5, [7] = 0 }, scan.TownFees);
        for (var i = 0; i < 6; i++)
            Next(TimeSpan.FromMinutes(11));
        Assert.Equal(2, Asked());
        // An answer that makes no sense does not wipe what is known.
        source.TownFees = "{\"Limsa Lominsa\":\"?\"}";
        Next(TimeSpan.FromHours(24));
        Assert.Equal(3, Asked());
        Assert.Equal(0m, scan.TownFees[7]);
    }

    [Fact]
    public void ADueScanFillsTheMemoryWithCheapWorldsHomeMarketAndCandidates()
    {
        var (scan, memory, source, clock, log) = Create();
        scan.Update();
        WaitFor(scan);

        var now = clock.GetUtcNow();
        var leviathan = memory.Latest("Leviathan", 49240, true, now, TimeSpan.FromHours(1))!;
        Assert.Equal(1_500u, leviathan.Lowest);
        Assert.Equal(PriceSource.Universalis, leviathan.Source);
        // Our own retainer's cheaper row is not the home floor.
        var home = memory.LatestHome(49240, true, now, TimeSpan.FromHours(1))!;
        Assert.Equal(2_895u, home.LowestCompetitor);
        Assert.Equal(1_600m, home.UnitsPerDay);

        var candidate = Assert.Single(memory.Candidates);
        Assert.Equal("Meals", candidate.Category);
        Assert.Equal(1_450u, candidate.CheapestElsewhere);
        Assert.Equal("Marilith", candidate.CheapestWorld);
        Assert.Contains(log.Messages, x => x.StartsWith("MARKET SCAN:"));
        Assert.Contains(source.Calls, x => x.StartsWith("aggregated Siren"));
    }

    [Fact]
    public void EveryShoppingRegionIsPricedSoATripCanBeAimedAtEurope()
    {
        // North America <-> Europe travel opened on 1 December 2026. Memory only
        // knew North American worlds, so no trip could ever be aimed at Europe.
        var (scan, _, source, _, log) = Create(regions: () => [WorldDirectory.NorthAmerica, WorldDirectory.Europe]);
        scan.Update();
        WaitFor(scan);

        Assert.Contains(source.Calls, x => x.StartsWith("region North-America 49240"));
        Assert.Contains(source.Calls, x => x.StartsWith("region Europe 49240"));
        // Still one home-market read per batch, whatever the number of regions.
        Assert.Single(source.Calls, x => x.StartsWith("world Siren"));
        Assert.Contains(log.Messages, x => x.Contains("across North-America and Europe"));
    }

    [Fact]
    public void BothRegionsAreReadAgainWhileTheHomeMarketIsStillFresh()
    {
        var regions = new List<string> { WorldDirectory.NorthAmerica, WorldDirectory.Europe };
        var (scan, _, source, clock, _) = Create(regions: () => regions);
        int Reads(string of) => source.Calls.Count(x => x.StartsWith(of));
        void Scan() { scan.Update(); WaitFor(scan); }
        Scan();
        var (america, europe, home) = (Reads("region North-America"), Reads("region Europe"), Reads("world"));
        Assert.True(america > 0 && europe == america);
        clock.Advance(TimeSpan.FromMinutes(10));
        Scan();
        Assert.Equal((2 * america, 2 * europe, home), (Reads("region North-America"), Reads("region Europe"), Reads("world")));
        // A region that is left out for a while is not asked about either.
        regions.Remove(WorldDirectory.Europe);
        clock.Advance(TimeSpan.FromMinutes(10));
        Scan();
        Assert.Equal((3 * america, 2 * europe), (Reads("region North-America"), Reads("region Europe")));
    }

    [Fact]
    public void WithoutARegionListOnlyTheHomeRegionIsPriced()
    {
        var (scan, _, source, _, _) = Create();
        scan.Update();
        WaitFor(scan);

        Assert.Contains(source.Calls, x => x.StartsWith("region North-America"));
        Assert.DoesNotContain(source.Calls, x => x.StartsWith("region Europe"));
    }

    [Fact]
    public void NothingRunsBeforeTheIntervalOrWithoutAHomeWorld()
    {
        var (scan, _, source, clock, _) = Create();
        scan.Update();
        WaitFor(scan);
        var calls = source.Calls.Count;
        clock.Advance(TimeSpan.FromMinutes(9));
        scan.Update();
        WaitFor(scan);
        Assert.Equal(calls, source.Calls.Count);
        clock.Advance(TimeSpan.FromMinutes(25));
        scan.Update();
        WaitFor(scan);
        // The price scan is due again; the daily ranking is not.
        Assert.True(source.Calls.Count > calls);
        Assert.Single(source.Calls, x => x.StartsWith("marketshare"));

        var (offline, _, offlineSource, _, _) = Create(home: null);
        offline.Update();
        Assert.False(offline.IsScanning);
        Assert.Empty(offlineSource.Calls);
    }

    [Fact]
    public void OtherWorldsAreReadEveryTenMinutesAndTheHomeMarketEveryHalfHour()
    {
        var (scan, _, source, clock, _) = Create();
        int Region() => source.Calls.Count(x => x.StartsWith("region"));
        int Home() => source.Calls.Count(x => x.StartsWith("world"));
        scan.Update();
        WaitFor(scan);
        var (region, home) = (Region(), Home());
        Assert.True(region > 0 && home > 0);
        for (var n = 1; n <= 2; n++)
        {
            clock.Advance(TimeSpan.FromMinutes(10));
            scan.Update();
            WaitFor(scan);
            Assert.Equal(region * (n + 1), Region());
            Assert.Equal(home, Home());
        }
        clock.Advance(TimeSpan.FromMinutes(10));
        scan.Update();
        WaitFor(scan);
        Assert.Equal(home * 2, Home());
    }

    [Fact]
    public void AnUnansweredHomeMarketIsAskedAgainAtTheNextLook()
    {
        var (scan, memory, source, clock, _) = Create();
        source.Answer = false;
        scan.Update();
        WaitFor(scan);
        source.Answer = true;
        clock.Advance(TimeSpan.FromMinutes(10));
        scan.Update();
        WaitFor(scan);
        Assert.NotNull(memory.LatestHome(49240, true, clock.GetUtcNow(), TimeSpan.FromHours(1)));
    }

    [Fact]
    public void ASourceThatDoesNotAnswerLeavesTheMemoryAloneAndNeverThrows()
    {
        var (scan, memory, source, _, log) = Create();
        source.Answer = false;
        scan.Update();
        WaitFor(scan);
        Assert.Equal(0, memory.WorldSnapshotCount);
        Assert.Empty(memory.Candidates);
        Assert.Contains(log.Messages, x => x.Contains("unanswered") || x.Contains("did not answer"));
    }

    [Fact]
    public void AMarketNobodyTradesYetIsJudgedByWhatTheRulesWouldBuy()
    {
        IReadOnlyList<ProcurementRule>? offered = null;
        var (scan, memory, source, clock, log) = Create(offer: x => offered = x);
        source.WithReagent = true;
        scan.Update();
        WaitFor(scan);

        // Best first, and the map that can only be held once is not among them.
        Assert.Equal([43u, 49240u], memory.Candidates.Select(x => x.ItemId));
        var reach = memory.Candidates[0].Reach!;
        // The single unit next to it is not worth buying.
        Assert.Equal((1, 1, "Leviathan"), (reach.Lots, reach.Worlds, reach.BestWorld));
        Assert.InRange(reach.Profit, 75_000m, 85_000m);
        // What is traded already is judged by the shopper, not here.
        Assert.Null(memory.Candidates[1].Reach);
        Assert.Contains(log.Messages, x => x.Contains("worth buying now") && x.Contains("Everkeep Resin"));
        // Reported, not added: only food and medicine are, unless asked for.
        Assert.NotNull(offered);
        Assert.Empty(offered);

        IReadOnlyList<ProcurementRule>? any = null;
        var (open, _, openSource, _, _) = Create(offer: x => any = x, anyCategory: true);
        openSource.WithReagent = true;
        open.Update();
        WaitFor(open);
        Assert.Equal(43u, Assert.Single(any!).ItemId);
    }

    [Fact]
    public void ACheapNormalQualityListingDoesNotHideAHighQualityMarket()
    {
        IReadOnlyList<ProcurementRule>? offered = null;
        var (scan, memory, source, _, _) = Create(offer: x => offered = x);
        source.WithSteak = true;
        scan.Update();
        WaitFor(scan);

        // The ranking counts both qualities as one and names the cheapest listing of either:
        // 1,000 gil, which leaves nothing on a unit bought for 800. The high quality, which
        // is all that would be bought, sells for 2,000.
        var steak = Assert.Single(memory.Candidates);
        Assert.Equal((true, 2_000u, 800u), (steak.IsHighQuality, steak.HomePrice, steak.CheapestElsewhere));
        Assert.InRange(steak.UnitsPerDay, 85m, 95m);
        Assert.InRange(steak.UnitsPerSale, 14m, 16m);
        Assert.InRange(steak.Reach!.Profit, 45_000m, 55_000m);
        Assert.Equal(45u, Assert.Single(offered!).ItemId);
    }

    [Theory]
    [InlineData("marketshare")]
    [InlineData("aggregated")]
    [InlineData("region")]
    public void AnUnfinishedRankingIsRepeatedWithinTheHourAndCountsAgainstNothing(string silent)
    {
        var offers = 0;
        var (scan, memory, source, clock, _) = Create(offer: _ => offers++);
        source.WithReagent = true;
        scan.Update();
        WaitFor(scan);
        Assert.Equal(1, offers);
        var kept = memory.Candidates;

        clock.Advance(TimeSpan.FromHours(25));
        source.Silent.Add(silent);
        scan.Update();
        WaitFor(scan);
        Assert.Equal(1, offers);
        Assert.Equal(kept.Select(x => x.ItemId).Order(), memory.Candidates.Select(x => x.ItemId).Order());
        Assert.Equal(2, source.Calls.Count(x => x.StartsWith("marketshare")));

        // Not every half hour, but not tomorrow either.
        clock.Advance(TimeSpan.FromMinutes(31));
        scan.Update();
        WaitFor(scan);
        Assert.Equal(2, source.Calls.Count(x => x.StartsWith("marketshare")));
        source.Silent.Clear();
        clock.Advance(TimeSpan.FromMinutes(31));
        scan.Update();
        WaitFor(scan);
        Assert.Equal(3, source.Calls.Count(x => x.StartsWith("marketshare")));
        Assert.Equal(2, offers);
        clock.Advance(TimeSpan.FromHours(2));
        scan.Update();
        WaitFor(scan);
        Assert.Equal(3, source.Calls.Count(x => x.StartsWith("marketshare")));
    }

    [Fact]
    public void ScansThePlayerAsksForDoNotCountAsDaysALineWentWithout()
    {
        var offers = 0;
        var (scan, _, _, clock, _) = Create(offer: _ => offers++);
        for (var i = 0; i < 4; i++)
        {
            scan.Update(force: true);
            WaitFor(scan);
            clock.Advance(TimeSpan.FromMinutes(5));
        }
        Assert.Equal(1, offers);
    }

    [Fact]
    public void ScanningCanBeSwitchedOffButForcedFromTheDashboard()
    {
        var (scan, _, source, _, _) = Create();
        var config = typeof(MarketScanService)
            .GetField("configuration", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(scan) as ConfigurationService;
        config!.Current.MarketScanEnabled = false;
        scan.Update();
        Assert.Empty(source.Calls);
        scan.Update(force: true);
        WaitFor(scan);
        Assert.NotEmpty(source.Calls);
    }
}

public sealed class PriceMemoryServiceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "sub-memory-" + Guid.NewGuid().ToString("N"));

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 11, 1, 6, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void MemorySurvivesAReloadAndARecoveredBackup()
    {
        var clock = new Clock();
        var log = new AutomationLog();
        var service = new PriceMemoryService(directory, () => 42, log, clock);
        service.Update();
        service.Memory.RecordSale(new(clock.Now, 49240, true, 99, 270_000, 1, "Caramel Popcorn"));
        service.Update();
        service.Flush();
        var path = Path.Combine(directory, "price-memory-42.json");
        Assert.True(File.Exists(path));

        // A second save rotates the first into the backup.
        clock.Now = clock.Now.AddMinutes(3);
        service.Memory.RecordSale(new(clock.Now, 49234, true, 99, 390_000, 1, "Grade 4 Gemdraught of Strength"));
        service.Dispose();
        Assert.True(File.Exists(path + ".bak"));

        var reloaded = new PriceMemoryService(directory, () => 42, log, clock);
        reloaded.Update();
        Assert.Equal(2, reloaded.Memory.SaleCount);

        File.WriteAllText(path, "{ not json");
        var recovered = new PriceMemoryService(directory, () => 42, log, clock);
        recovered.Update();
        Assert.Equal(1, recovered.Memory.SaleCount);
        Assert.Contains(log.Messages, x => x.Contains("could not read price-memory-42.json"));
        // Recovering from the backup repairs the damaged primary on the next save.
        recovered.Dispose();
        Assert.Equal(1, new PriceMemory(System.Text.Json.JsonSerializer.Deserialize<PriceMemoryData>(
            File.ReadAllText(path))).SaleCount);
    }

    [Fact]
    public void AnOlderFileIsSaidOnceAndWrittenAgainAtOnce()
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "price-memory-42.json");
        var memory = new PriceMemory();
        memory.RecordWorld("Exodus", 1, false, PriceSource.LiveBoard, DateTimeOffset.UtcNow,
            [new(1, 1, 1, "Exodus", 0, 100, 1, false)]);
        var data = memory.ToData();
        data.Version = 1;
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(data));
        var log = new AutomationLog();

        using (var service = new PriceMemoryService(directory, () => 42, log, new Clock()))
        {
            service.Update();
            Assert.Equal(0, service.Memory.WorldSnapshotCount);
        }
        Assert.Contains(log.Messages, x => x.Contains("1 price reading(s) taken at market boards"));
        Assert.Equal(PriceMemoryData.CurrentVersion, System.Text.Json.JsonSerializer
            .Deserialize<PriceMemoryData>(File.ReadAllText(path))!.Version);

        var again = new AutomationLog();
        using var reloaded = new PriceMemoryService(directory, () => 42, again, new Clock());
        reloaded.Update();
        Assert.DoesNotContain(again.Messages, x => x.Contains("left out"));
    }

    [Fact]
    public void NothingIsWrittenWithoutACharacter()
    {
        var service = new PriceMemoryService(directory, () => 0, new AutomationLog(), new Clock());
        service.Update();
        service.Memory.RecordSale(new(DateTimeOffset.UtcNow, 1, true, 1, 1, 0));
        service.Dispose();
        Assert.False(Directory.Exists(directory) && Directory.EnumerateFiles(directory).Any());
    }

    public void Dispose()
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }
}

public sealed class ReviewFixTests
{
    [Fact]
    public void AMissingSaleHistoryNoLongerLetsUnknownCostStockFollowATrollListing()
    {
        var pricing = new PricingStrategyService();
        var rule = new PricingRule { PriceWarDropPercent = 60m, PriceWarAction = PriceWarAction.LeaveUnchanged };
        // No tracked cost, and the history packet did not arrive.
        var listing = new RetainerListing(1, "Mine", 0, 49238, "Grade 4 Gemdraught of Mind", 99, 4_400, true);
        var troll = new MarketSnapshot(49238, DateTimeOffset.UtcNow, [new(1, 99, true, "Troll", 2)], null);
        var decision = pricing.Evaluate(new(listing, troll, rule, null, FeeModel.Default));
        Assert.Equal(PriceDecisionKind.PriceWar, decision.Kind);
        Assert.Null(decision.TargetPrice);

        // An ordinary undercut with no history still goes through.
        var normal = new MarketSnapshot(49238, DateTimeOffset.UtcNow, [new(4_300, 99, true, "Other", 2)], null);
        var update = pricing.Evaluate(new(listing, normal, rule, null, FeeModel.Default));
        Assert.Equal(PriceDecisionKind.Update, update.Kind);
        Assert.Equal(4_299u, update.TargetPrice);
    }

    [Theory]
    [InlineData(49234u, 1_049_234u, true)]
    [InlineData(1_049_234u, 49234u, true)]
    [InlineData(49234u, 49234u, true)]
    [InlineData(49234u, 49235u, false)]
    [InlineData(0u, 0u, false)]
    [InlineData(2_000_001u, 2_000_001u, false)]
    public void PurchaseAnswersMatchWhateverQualityOffsetTheyCarry(uint first, uint second, bool same) =>
        Assert.Equal(same, ItemIdentity.SameItem(first, second));
}
