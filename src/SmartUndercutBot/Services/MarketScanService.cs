using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

/// <summary>
/// Raw market data the scanner asks for. Every member returns null when its source
/// does not answer; parsing lives in Core so it can be tested against real shapes.
/// </summary>
public interface IMarketScanSource
{
    /// <summary>The cheapest listings of one quality across a whole region (Universalis current data).</summary>
    Task<JsonDocument?> RegionListingsAsync(IReadOnlyList<uint> itemIds, string region, bool highQuality, int listings,
        CancellationToken token);

    /// <summary>One world's listings and last week of sales for one quality (Universalis current data).</summary>
    Task<JsonDocument?> WorldMarketAsync(IReadOnlyList<uint> itemIds, string world, bool highQuality, CancellationToken token);

    /// <summary>Universalis' cached aggregate: cheapest listing per world, data centre and region. At most 100 ids.</summary>
    Task<JsonDocument?> AggregatedAsync(IReadOnlyList<uint> itemIds, string scope, CancellationToken token);

    /// <summary>Saddlebag Exchange's ranking of what sold on one world over a window.</summary>
    Task<JsonDocument?> MarketshareAsync(string world, int hours, int minimumSales, int minimumAveragePrice,
        IReadOnlyList<int> filters, string sortBy, CancellationToken token);

    /// <summary>Every sale of these items on one world over so many days, a thousand of each at most.</summary>
    Task<JsonDocument?> SalesHistoryAsync(IReadOnlyList<uint> itemIds, string world, int days, CancellationToken token) =>
        Task.FromResult<JsonDocument?>(null);

    /// <summary>What each city charges sellers on one world this week. Shown as advice, never used in a calculation.</summary>
    Task<JsonDocument?> TownFeesAsync(string world, CancellationToken token) => Task.FromResult<JsonDocument?>(null);
}

/// <summary>
/// Keeps the price memory current without anyone travelling.
///
/// Every <see cref="Configuration.MarketScanIntervalMinutes"/> it reads, for each
/// traded item, the cheapest listings across every region shopping may travel to
/// (where the cheap stock is, dated by each world's last upload) and the home
/// market (floor, depth, a week of sales). One request per region and one for
/// home, per twenty items. Once a day it asks
/// Saddlebag what actually sold on the home world, and Universalis where each of
/// those items is cheapest. The most promising ones that are not traded yet go
/// through the buying rules, so the dashboard can show what else is worth trading and
/// what it would earn.
///
/// All of it is intelligence. Shopping still reads every board live and checks
/// every profit guard before a purchase; a source that is down only means older
/// memory. One scan runs at a time and nothing here ever throws.
/// </summary>
public sealed class MarketScanService : IDisposable
{
    public const string Region = "North-America";
    public const int RegionListings = 100;
    public const int ItemsPerRequest = 20;
    public const int DiscoveryWindowHours = 168;
    public const int DiscoveryMinimumWeeklySales = 20;
    public const int DiscoveryMinimumAveragePrice = 300;
    public const int MaximumCandidates = 150;

    private readonly IMarketScanSource source;
    private readonly ConfigurationService configuration;
    private readonly Func<PriceMemory> memory;
    private readonly Func<string?> homeWorld;
    private readonly Func<IReadOnlySet<string>> ownRetainerNames;
    private readonly Func<IReadOnlySet<ulong>> ownRetainerIds;
    private readonly Func<uint, MarketItemFacts?> lookup;
    private readonly Func<uint, string?> worldName;
    // The regions shopping may travel to right now, home region first.
    private readonly Func<IReadOnlyList<string>> regions;
    // Lines the daily ranking qualifies, handed to the discovery merge.
    private readonly Action<IReadOnlyList<ProcurementRule>>? offerLines;
    private readonly Func<uint>? listingValue;
    private readonly IProcurementPlannerService planner = new ProcurementPlannerService();
    private readonly AutomationLog log;
    private readonly TimeProvider timeProvider;
    private readonly CancellationTokenSource stopping = new();
    private readonly object sync = new();
    private Task? running;
    private DateTimeOffset nextTrackedScan = DateTimeOffset.MinValue;
    private DateTimeOffset nextDiscoveryScan = DateTimeOffset.MinValue;
    private bool discoveryUnfinished;
    private DateTimeOffset linesOfferedAt = DateTimeOffset.MinValue;
    private DateTimeOffset nextTownFeeRead = DateTimeOffset.MinValue;

    public MarketScanService(
        IMarketScanSource source,
        ConfigurationService configuration,
        Func<PriceMemory> memory,
        Func<string?> homeWorld,
        Func<IReadOnlySet<string>> ownRetainerNames,
        Func<IReadOnlySet<ulong>> ownRetainerIds,
        Func<uint, MarketItemFacts?> lookup,
        Func<uint, string?> worldName,
        AutomationLog log,
        TimeProvider? timeProvider = null,
        Action<IReadOnlyList<ProcurementRule>>? offerLines = null,
        Func<uint>? listingValue = null,
        Func<IReadOnlyList<string>>? regions = null)
    {
        this.regions = regions ?? (() => [Region]);
        this.source = source;
        this.configuration = configuration;
        this.memory = memory;
        this.homeWorld = homeWorld;
        this.ownRetainerNames = ownRetainerNames;
        this.ownRetainerIds = ownRetainerIds;
        this.lookup = lookup;
        this.worldName = worldName;
        this.offerLines = offerLines;
        this.listingValue = listingValue;
        this.log = log;
        this.timeProvider = timeProvider ?? TimeProvider.System;
    }

    public DateTimeOffset? LastTrackedScanAt { get; private set; }
    public DateTimeOffset? LastDiscoveryScanAt { get; private set; }
    public DateTimeOffset NextTrackedScanAt => nextTrackedScan;

    /// <summary>
    /// What each city charges sellers this week, by the game's town numbers. For the advice
    /// on the dashboard only: every purchase is judged by the fee the retainers really pay.
    /// </summary>
    public IReadOnlyDictionary<uint, decimal> TownFees { get; private set; } = new Dictionary<uint, decimal>();
    public string Status { get; private set; } = "Market scans have not run yet.";

    public bool IsScanning
    {
        get { lock (sync) return running is { IsCompleted: false }; }
    }

    private TimeSpan TrackedInterval =>
        TimeSpan.FromMinutes(Math.Clamp(configuration.Current.MarketScanIntervalMinutes, 10, 240));

    private TimeSpan DiscoveryInterval =>
        TimeSpan.FromHours(Math.Clamp(configuration.Current.MarketDiscoveryScanHours, 6, 168));

    // Bargains on other worlds come and go within the hour. The home market's own sales
    // history is most of the download and moves slowly.
    private static readonly TimeSpan HomeInterval = TimeSpan.FromMinutes(30);

    // Written by the scan and read before the next one starts, never at the same time.
    private DateTimeOffset nextHomeRead = DateTimeOffset.MinValue;
    private HashSet<(uint ItemId, bool HighQuality)> homeItems = [];

    // The cities change their fees once a week.
    private static readonly TimeSpan TownFeeInterval = TimeSpan.FromHours(24);

    // A source that did not answer once is asked again soon, not tomorrow.
    private static readonly TimeSpan DiscoveryRetry = TimeSpan.FromHours(1);

    /// <summary>Call on the framework thread. Starts whichever scan is due; never blocks.</summary>
    public void Update(bool force = false)
    {
        var config = configuration.Current;
        if (!config.MarketScanEnabled && !force)
            return;
        var home = homeWorld();
        if (string.IsNullOrWhiteSpace(home))
            return;
        var now = timeProvider.GetUtcNow();
        lock (sync)
        {
            if (running is { IsCompleted: false })
                return;
            var tracked = force || now >= nextTrackedScan;
            var discovery = force || now >= nextDiscoveryScan &&
                (discoveryUnfinished || memory().CandidatesObservedAt is not { } scanned || now - scanned >= DiscoveryInterval);
            if (!tracked && !discovery)
                return;
            // Snapshot everything the background task needs here, on the framework
            // thread: the rule list is edited by the controllers and the dashboard.
            var items = TrackedItems(config);
            var readHome = force || now >= nextHomeRead || items.Any(x => !homeItems.Contains(x));
            var names = ownRetainerNames();
            var ids = ownRetainerIds();
            // Lines the player already has a rule for, discovered ones aside: those
            // may be proposed again, which is what keeps them from being retired.
            var configured = config.ProcurementRules.Where(x => x.ItemId != 0 && !x.DiscoveredAutomatically)
                .Select(x => x.ItemId).ToHashSet();
            var traded = config.ProcurementRules.Where(x => x.ItemId != 0 && x.Enabled && !x.LiquidateOnly)
                .Select(x => x.ItemId).ToHashSet();
            var scanRegions = regions().Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (scanRegions.Length == 0)
                scanRegions = [Region];
            var context = new DiscoveryContext(configured, traded, config.Fees, config.EconomicPolicy.AnchorAbsorptionDays,
                LimitsWithRoomToSpare(config, home!), listingValue?.Invoke() ?? ResaleStockPolicy.MinimumListingValue,
                config.MarketDiscoveryAnyCategory);
            if (tracked)
                nextTrackedScan = now + TrackedInterval;
            if (discovery)
            {
                nextDiscoveryScan = now + DiscoveryRetry;
                discoveryUnfinished = true;
            }
            var target = memory();
            running = Task.Run(() => RunAsync(target, home!, items, names, ids, tracked, readHome, discovery, context,
                scanRegions, stopping.Token));
        }
    }

    /// <summary>The traded lines: every enabled, buyable rule, in each quality it may be bought.</summary>
    public static IReadOnlyList<(uint ItemId, bool HighQuality)> TrackedItems(Configuration config)
    {
        var lines = config.ProcurementRules
            .Where(x => x.Enabled && x.ItemId != 0 && !x.LiquidateOnly)
            .DistinctBy(x => x.ItemId)
            .OrderByDescending(x => x.PreferredStock || x.AlwaysScout)
            .ThenBy(x => x.TourPriority)
            .SelectMany(rule => new[] { true, false }
                .Where(q => ResaleStockPolicy.BuyableQuality(rule, q, config.BuyHighQualityOnly))
                .Select(q => (rule.Steady, Line: (rule.ItemId, q))))
            .ToLookup(x => x.Steady, x => x.Line);
        // Steady lines come on top; their number is kept small where they are chosen. A trip only
        // looks for what was priced here.
        return [.. lines[false].Take(120), .. lines[true]];
    }

    private sealed record DiscoveryContext(IReadOnlySet<uint> Configured, IReadOnlySet<uint> Traded, FeeModel Fees,
        decimal AbsorptionDays, ProcurementPlanRequest Limits, uint ListingValue, bool AnyCategory);

    /// <summary>
    /// The configured margins and demand limits, with gil and slots to spare: a market is
    /// judged by what it offers, not by what happens to be in the wallet today.
    /// </summary>
    private static ProcurementPlanRequest LimitsWithRoomToSpare(Configuration config, string home) => new([], [],
        GilBudget: 50_000_000, FreeSaleSlots: 60, FreeInventorySlots: 140,
        config.ProcurementMinimumRoiPercent, config.ProcurementMinimumProfitPerUnit,
        MarketTaxPercent: config.Fees.MarketTaxPercent, HomeWorld: home,
        MaximumWeeklySalesSharePercent: config.ProcurementWeeklySalesSharePercent,
        HighQualityOnly: config.BuyHighQualityOnly, Portfolio: config.PortfolioGates, PortfolioCapacitySlots: 60,
        Economics: config.EconomicPolicy);

    private async Task RunAsync(PriceMemory target, string home, IReadOnlyList<(uint ItemId, bool HighQuality)> items,
        IReadOnlySet<string> names, IReadOnlySet<ulong> ids, bool tracked, bool readHome, bool discovery, DiscoveryContext context,
        IReadOnlyList<string> scanRegions, CancellationToken token)
    {
        var parts = new List<string>();
        try
        {
            await ReadTownFeesAsync(home, token).ConfigureAwait(false);
            if (tracked)
                parts.Add(await ScanTrackedAsync(target, home, items, names, ids, context.AbsorptionDays, readHome, scanRegions, token)
                    .ConfigureAwait(false));
            if (discovery)
                parts.Add(await ScanDiscoveryAsync(target, home, context, scanRegions, token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            parts.Add($"stopped by {ex.GetType().Name}: {ex.Message}");
        }
        Status = "MARKET SCAN: " + string.Join(" ", parts.Where(x => x.Length > 0));
        log.Add(AutomationLogLevel.Information, Status);
    }

    // With the first scan after a start and once a day. A source that does not answer is
    // asked again with the next scan.
    private async Task ReadTownFeesAsync(string home, CancellationToken token)
    {
        var now = timeProvider.GetUtcNow();
        if (now < nextTownFeeRead)
            return;
        using var fees = await source.TownFeesAsync(home, token).ConfigureAwait(false);
        if (fees is null || SellerCities.ParseRates(fees.RootElement) is not { Count: > 0 } rates)
            return;
        TownFees = rates;
        nextTownFeeRead = now + TownFeeInterval;
    }

    private async Task<string> ScanTrackedAsync(PriceMemory target, string home,
        IReadOnlyList<(uint ItemId, bool HighQuality)> items, IReadOnlySet<string> names, IReadOnlySet<ulong> ids,
        decimal absorptionDays, bool readHome, IReadOnlyList<string> scanRegions, CancellationToken token)
    {
        if (items.Count == 0)
            return "No traded lines to price.";
        int worlds = 0, homes = 0, failed = 0, requests = 0, homeFailed = 0;
        foreach (var quality in new[] { true, false })
        {
            foreach (var batch in items.Where(x => x.HighQuality == quality).Select(x => x.ItemId).Distinct()
                         .Chunk(ItemsPerRequest))
            {
                token.ThrowIfCancellationRequested();
                foreach (var scanRegion in scanRegions)
                {
                    requests++;
                    var fetchedAt = timeProvider.GetUtcNow();
                    using var region = await source.RegionListingsAsync(batch, scanRegion, quality, RegionListings, token)
                        .ConfigureAwait(false);
                    if (region is null)
                    {
                        failed++;
                        continue;
                    }
                    foreach (var snapshot in UniversalisMemoryParser.ParseWorldSnapshots(
                                 region.RootElement, quality, home, RegionListings, fetchedAt, worldName))
                    {
                        target.RecordWorld(snapshot);
                        worlds++;
                    }
                }
                if (!readHome)
                    continue;
                requests++;
                using (var market = await source.WorldMarketAsync(batch, home, quality, token).ConfigureAwait(false))
                {
                    if (market is null)
                    {
                        failed++;
                        homeFailed++;
                    }
                    else
                        foreach (var snapshot in UniversalisMemoryParser.ParseHomeSnapshots(
                                     market.RootElement, quality, names, timeProvider.GetUtcNow(), ids, absorptionDays,
                                     SalesVelocityPolicy.HistoryEntries))
                        {
                            target.RecordHome(snapshot);
                            homes++;
                        }
                }
            }
        }
        if (failed < requests)
            LastTrackedScanAt = timeProvider.GetUtcNow();
        if (readHome && homeFailed == 0)
            (nextHomeRead, homeItems) = (timeProvider.GetUtcNow() + HomeInterval, items.ToHashSet());
        return $"{items.Count} traded line(s): {worlds} cheapest-world reading(s) across {string.Join(" and ", scanRegions)}" +
               (readHome ? $", {homes} {home} market reading(s)" : string.Empty) +
               (failed > 0 ? $"; {failed} of {requests} request(s) went unanswered." : ".");
    }

    private async Task<string> ScanDiscoveryAsync(PriceMemory target, string home, DiscoveryContext context,
        IReadOnlyList<string> scanRegions, CancellationToken token)
    {
        using var ranking = await source.MarketshareAsync(home, DiscoveryWindowHours, DiscoveryMinimumWeeklySales,
            DiscoveryMinimumAveragePrice, [0], "marketValue", token).ConfigureAwait(false);
        if (ranking is null)
            return "Saddlebag's sales ranking did not answer; the last scan's candidates stand.";
        var observedAt = timeProvider.GetUtcNow();
        var rows = SaddlebagParser.ParseMarketshare(ranking.RootElement)
            .Where(x => x.Sales >= DiscoveryMinimumWeeklySales && x.UnitsSold > 0)
            .OrderByDescending(x => x.MarketValue)
            .ToArray();
        var candidates = new List<MarketCandidate>();
        foreach (var row in rows)
        {
            if (candidates.Count >= MaximumCandidates)
                break;
            // Local game data is the authority on what an item is: a remote id that is
            // untradable or unknown never becomes a candidate, and neither does something
            // that can only be held once.
            if (lookup(row.ItemId) is not { IsTradable: true, IsUnique: false } facts)
                continue;
            candidates.Add(SaddlebagParser.ToCandidate(row, DiscoveryWindowHours, facts.CanBeHighQuality,
                string.IsNullOrWhiteSpace(facts.Category) ? "Other" : facts.Category, observedAt) with
            {
                ItemName = string.IsNullOrWhiteSpace(facts.Name) ? row.Name : facts.Name,
            });
        }
        // Where each candidate is cheapest elsewhere, from the cached aggregate.
        var cheapest = new Dictionary<(uint, bool), (uint Price, string World)>();
        var atHome = new Dictionary<uint, WorldQualityFigures>();
        var unanswered = 0;
        foreach (var batch in candidates.Select(x => x.ItemId).Distinct().Chunk(100))
        {
            token.ThrowIfCancellationRequested();
            using var aggregate = await source.AggregatedAsync(batch, home, token).ConfigureAwait(false);
            if (aggregate is null)
            {
                unanswered++;
                continue;
            }
            foreach (var (item, figures) in UniversalisAggregatedParser.ParseWorld(aggregate.RootElement))
                if (item.HighQuality)
                    atHome[item.ItemId] = figures;
            foreach (var hint in UniversalisAggregatedParser.ParseHints(aggregate.RootElement, worldName))
            {
                if (hint.WorldName.Equals(home, StringComparison.OrdinalIgnoreCase))
                    continue;
                var key = (hint.ItemId, hint.IsHighQuality);
                if (!cheapest.TryGetValue(key, out var have) || hint.PricePerUnit < have.Price)
                    cheapest[key] = (hint.PricePerUnit, hint.WorldName);
            }
        }
        // Without every spread, markets that are still worth it would drop out of the list
        // for a day. What yesterday found says more than half of today's answer.
        if (unanswered > 0 && target.Candidates.Count > 0)
            return $"{unanswered} spread request(s) went unanswered; the last scan's candidates stand and the scan is repeated within the hour.";
        // An item that comes in one quality only is what the ranking says it is.
        var priced = candidates.Select(c => c.IsHighQuality && atHome.TryGetValue(c.ItemId, out var own)
                ? c.InOwnQuality(own.LowestPrice, own.AverageSalePrice, own.UnitsPerDay) : c)
            .Select(c => cheapest.TryGetValue((c.ItemId, c.IsHighQuality), out var at)
                ? c with { CheapestElsewhere = at.Price, CheapestWorld = at.World } : c).ToArray();
        var (reach, unread) = await MeasureReachAsync(priced, home, context, scanRegions, token).ConfigureAwait(false);
        priced = priced.Select(c => reach.TryGetValue((c.ItemId, c.IsHighQuality), out var found)
                ? c.InOwnQuality(found.Home.LowestCompetitor, found.Home.MedianSalePrice, found.Home.UnitsPerDay, found.Home.SalesPerDay)
                    with { Reach = found.Reach } : c)
            .OrderByDescending(x => x.Reach?.Profit ?? 0m).ThenByDescending(x => x.HomeGilPerDay).ToArray();
        target.ReplaceCandidates(priced, observedAt);
        LastDiscoveryScanAt = observedAt;
        // Unless the player asked for more, only food and medicine are ever added as
        // lines; the rest stays a suggestion.
        var lines = MarketDiscoveryPolicy.ProposeFromHomeRanking(priced, lookup, context.Configured, context.Fees, context.AnyCategory);
        // Without every spread a line that still qualifies would look as if it had
        // stopped, so an incomplete scan neither adds nor counts against anything.
        if (unanswered == 0 && unread == 0)
        {
            // A line is retired after missing several scans, meant as several days. Scans
            // the player asks for in between must not use those up.
            if (observedAt - linesOfferedAt >= DiscoveryInterval / 2)
            {
                linesOfferedAt = observedAt;
                offerLines?.Invoke(lines);
            }
            lock (sync)
            {
                discoveryUnfinished = false;
                nextDiscoveryScan = observedAt + DiscoveryInterval;
            }
        }
        var worthwhile = priced.Where(x => x.Reach is { Profit: > 0 }).ToArray();
        return $"Saddlebag ranked {rows.Length} {home} market(s) with {DiscoveryMinimumWeeklySales}+ sales a week; " +
               $"{priced.Length} tradeable candidate(s) kept, {lines.Count} line(s) qualify to be added" +
               (worthwhile.Length > 0
                   ? $". Not traded yet, but worth buying now: {worthwhile.Length} market(s), about " +
                     $"{worthwhile.Sum(x => x.Reach!.Profit):N0} gil, led by {worthwhile[0].ItemName} ({worthwhile[0].Reach!.Profit:N0})"
                   : string.Empty) +
               (unanswered + unread > 0 ? $"; {unanswered + unread} request(s) unanswered." : ".");
    }

    /// <summary>
    /// What the buying rules would take of the most promising markets not traded yet. One
    /// request per region and one for home per twenty items and quality, once a day.
    /// </summary>
    private async Task<(Dictionary<(uint, bool), (MarketReach Reach, HomeMarketSnapshot Home)> Found, int Unanswered)> MeasureReachAsync(
        IReadOnlyList<MarketCandidate> candidates, string home, DiscoveryContext context, IReadOnlyList<string> scanRegions,
        CancellationToken token)
    {
        var reach = new Dictionary<(uint, bool), (MarketReach, HomeMarketSnapshot)>();
        var unanswered = 0;
        var shortlist = MarketReachPolicy.Shortlist(candidates, context.Traded, context.Fees, context.Limits.HighQualityOnly,
            lookup, context.Limits.MinimumRoiPercent);
        foreach (var quality in new[] { true, false })
            foreach (var batch in shortlist.Where(x => x.IsHighQuality == quality).DistinctBy(x => x.ItemId).Chunk(ItemsPerRequest))
            {
                token.ThrowIfCancellationRequested();
                var ids = batch.Select(x => x.ItemId).ToArray();
                var fetchedAt = timeProvider.GetUtcNow();
                var elsewhere = new List<WorldPriceSnapshot>();
                var regionsRead = 0;
                foreach (var scanRegion in scanRegions)
                {
                    using var region = await source.RegionListingsAsync(ids, scanRegion, quality, RegionListings, token).ConfigureAwait(false);
                    if (region is null)
                        continue;
                    regionsRead++;
                    elsewhere.AddRange(UniversalisMemoryParser.ParseWorldSnapshots(region.RootElement, quality, home, RegionListings,
                        fetchedAt, worldName).Where(x => fetchedAt - x.ObservedAt <= TimeSpan.FromHours(24)));
                }
                using var market = await source.WorldMarketAsync(ids, home, quality, token).ConfigureAwait(false);
                if (regionsRead < scanRegions.Count || market is null)
                {
                    unanswered++;
                    continue;
                }
                var worlds = elsewhere.ToLookup(x => x.ItemId);
                var homes = UniversalisMemoryParser.ParseHomeSnapshots(market.RootElement, quality, new HashSet<string>(),
                    timeProvider.GetUtcNow(), null, context.AbsorptionDays, SalesVelocityPolicy.HistoryEntries)
                    .ToDictionary(x => x.ItemId);
                foreach (var candidate in batch)
                    if (lookup(candidate.ItemId) is { } facts && homes.TryGetValue(candidate.ItemId, out var line))
                        reach[(candidate.ItemId, quality)] = (MarketReachPolicy.Measure(planner, context.Limits,
                            MarketReachPolicy.RuleFor(candidate, facts), line, worlds[candidate.ItemId].ToArray(),
                            context.ListingValue, fetchedAt), line);
            }
        return (reach, unanswered);
    }

    public void Dispose()
    {
        stopping.Cancel();
        Task? pending;
        lock (sync)
            pending = running;
        try { pending?.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
        stopping.Dispose();
    }
}
