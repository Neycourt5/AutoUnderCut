using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

/// <summary>What the daily look found, as it is kept between sessions. No buyer is ever kept.</summary>
public sealed class SteadyGoodsData
{
    public string World { get; set; } = string.Empty;
    public DateTimeOffset? LookedAt { get; set; }
    public List<SteadyGood> Goods { get; set; } = [];
}

/// <summary>
/// Finds goods that sell only a few times a week, but at a price that has held for weeks.
///
/// Once a day it goes through everything the home world buys: first the cached averages of a
/// hundred items at a time, then eight weeks of real sales for what could qualify. Every hour
/// it asks where the ones that passed are cheapest, and the best of those cheap enough to
/// buy become lines of their own. One request runs at a time, with a pause between two, so
/// the first look takes some minutes in the background.
///
/// It only decides where to look. What a trip buys is still read live from the boards and
/// held to every limit there is. Nothing here ever throws.
/// </summary>
public sealed class SteadyGoodsService : IDisposable
{
    /// <summary>Lines kept at once. More would crowd the busy lines out of the regular price scan.</summary>
    public const int MaximumLines = 60;
    public const int AveragesPerRequest = 100;
    public const int HistoriesPerRequest = 25;
    private static readonly TimeSpan LookInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan OfferInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan BetweenRequests = TimeSpan.FromSeconds(1);

    private readonly IMarketScanSource source;
    private readonly ConfigurationService configuration;
    private readonly Func<string?> homeWorld;
    private readonly Func<IReadOnlyList<uint>> tradeable;
    private readonly Func<uint, MarketItemFacts?> lookup;
    private readonly Func<uint, string?> worldName;
    private readonly Func<IReadOnlyList<string>> regions;
    private readonly Func<bool> mayChangeLines;
    private readonly Func<uint, bool> isHeld;
    private readonly Func<decimal>? gilForATrip;
    private readonly Func<bool> tradesThem;
    private readonly AutomationLog log;
    private readonly TimeProvider time;
    private readonly Func<TimeSpan, CancellationToken, Task> pause;
    private readonly CharacterFile<SteadyGoodsData> file;
    private readonly CancellationTokenSource stopping = new();
    private readonly object sync = new();
    private Task? running;
    private bool disposed;
    private SteadyGoodsData data = new();
    private long revision;
    private int logins;
    private string status = "Not looked yet.";
    private IReadOnlyList<SteadyOffer>? found;
    private DateTimeOffset nextLook = DateTimeOffset.MinValue;
    private DateTimeOffset nextOffers = DateTimeOffset.MinValue;

    public SteadyGoodsService(
        IMarketScanSource source,
        ConfigurationService configuration,
        string directory,
        Func<ulong> characterId,
        Func<string?> homeWorld,
        Func<IReadOnlyList<uint>> tradeable,
        Func<uint, MarketItemFacts?> lookup,
        Func<uint, string?> worldName,
        Func<IReadOnlyList<string>> regions,
        Func<bool> mayChangeLines,
        Func<uint, bool> isHeld,
        AutomationLog log,
        TimeProvider? timeProvider = null,
        Func<TimeSpan, CancellationToken, Task>? pause = null,
        Func<decimal>? gilForATrip = null,
        Func<bool>? tradesThem = null)
    {
        this.source = source;
        this.configuration = configuration;
        this.homeWorld = homeWorld;
        this.tradeable = tradeable;
        this.lookup = lookup;
        this.worldName = worldName;
        this.regions = regions;
        this.mayChangeLines = mayChangeLines;
        this.isHeld = isHeld;
        this.gilForATrip = gilForATrip;
        this.tradesThem = tradesThem ?? (() => true);
        this.log = log;
        time = timeProvider ?? TimeProvider.System;
        this.pause = pause ?? ((wait, token) => Task.Delay(wait, time, token));
        file = new(directory, "steady-goods", "STEADY GOODS", characterId, x => x.Goods is not null, log,
            TimeSpan.FromMinutes(1), time);
    }

    /// <summary>What passed the last look, whether or not it is cheap anywhere.</summary>
    public IReadOnlyList<SteadyGood> Goods { get { lock (sync) return data.Goods.ToArray(); } }
    public DateTimeOffset? LookedAt { get { lock (sync) return data.LookedAt; } }

    /// <summary>The ones cheap enough somewhere to buy, best first, from the last hourly look.</summary>
    public IReadOnlyList<SteadyOffer> Offers { get; private set; } = [];

    /// <summary>Whether that look was made at all since this character logged in.</summary>
    public bool OffersKnown { get; private set; }
    public string Status => tradesThem() ? status : "Only the character whose purchases are on record trades these.";
    public bool IsLooking { get { lock (sync) return running is { IsCompleted: false }; } }

    /// <summary>Called on every frame. Starts what is due and takes over what is finished.</summary>
    public void Update()
    {
        if (file.CharacterChanged)
            LoadCharacter();
        // All characters share the lines. One whose purchases are not the ones on record can
        // neither buy nor sell any of them, and leaves them as they are.
        var trades = tradesThem();
        if (trades)
            TakeOver();
        if (file.Character == 0)
            return;
        file.SaveWhenDue(Volatile.Read(ref revision), Copy);
        if (!trades)
            return;
        var config = configuration.Current;
        var now = time.GetUtcNow();
        if (!config.MayBuySteadyGoods(now) || IsLooking || homeWorld() is not { Length: > 0 } home)
            return;
        var look = now >= nextLook && !(LookedAt is { } last && now - last < LookInterval && data.World == home);
        if (!look && (now < nextOffers || Goods.Count == 0))
            return;
        // Everything read from the settings is read here, on the framework thread.
        var request = new Request(logins, home, config.BuyHighQualityOnly, config.Fees, config.ProcurementCaptureSharePercent / 100m, config.EconomicPolicy,
            SteadyGoodsPolicy.MinimumGilPerDay(config.ProcurementMinimumProfitPerSaleSlot), gilForATrip?.Invoke() ?? decimal.MaxValue,
            config.ProcurementMinimumProfitPerSaleSlot,
            config.ProcurementRules.Where(x => x.ItemId != 0 && !x.Steady).Select(x => x.ItemId).Concat(config.DismissedDiscoveries).ToHashSet(),
            config.ProcurementRules.Where(x => x is { Steady: true, Enabled: true, LiquidateOnly: false }).Select(x => x.ItemId).ToHashSet(),
            regions().Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        nextOffers = now + OfferInterval;
        if (look)
            nextLook = now + OfferInterval;
        lock (sync)
            running = Task.Run(() => RunAsync(request, look, stopping.Token));
    }

    private sealed record Request(int Login, string Home, bool HighQualityOnly, FeeModel Fees, decimal Share, ProcurementEconomicPolicy Margins,
        decimal LeastPerDay, decimal Gil, decimal LeastPerListing, IReadOnlySet<uint> NotThese, IReadOnlySet<uint> Traded,
        IReadOnlyList<string> Regions);

    /// <summary>Somebody else may have logged in since a look began. What it finds is not theirs.</summary>
    private void Report(Request request, string text)
    {
        lock (sync)
            if (request.Login == logins)
                status = text;
    }

    private async Task RunAsync(Request request, bool look, CancellationToken token)
    {
        try
        {
            if (look && !await LookAsync(request, token).ConfigureAwait(false))
                return;
            await FindOffersAsync(request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Report(request, "The last look failed and is repeated within the hour.");
            log.Add(AutomationLogLevel.Warning, $"STEADY GOODS: the look failed: {ex.Message}");
        }
    }

    /// <summary>The daily look at everything. False when too little of it was answered to go by, or nobody waits for it any more.</summary>
    private async Task<bool> LookAsync(Request request, CancellationToken token)
    {
        var started = time.GetUtcNow();
        var facts = tradeable().Where(x => !request.NotThese.Contains(x)).Select(lookup).OfType<MarketItemFacts>()
            .Where(x => x is { IsTradable: true, IsUnique: false } && !ResaleStockPolicy.IsTomeMaterial(x.Name))
            .DistinctBy(x => x.ItemId).ToDictionary(x => x.ItemId);
        Report(request, $"Looking through {facts.Count:N0} items.");
        var promising = new List<uint>();
        var unread = new HashSet<uint>();
        var unanswered = 0;
        var batches = facts.Keys.Chunk(AveragesPerRequest).ToArray();
        foreach (var batch in batches)
        {
            using var answer = await source.AggregatedAsync(batch, request.Home, token).ConfigureAwait(false);
            if (answer is null)
            {
                unanswered++;
                unread.UnionWith(batch);
            }
            else
                promising.AddRange(UniversalisAggregatedParser.ParseWorld(answer.RootElement)
                    .Where(x => facts.TryGetValue(x.Key.ItemId, out var item) && MayTrade(item, x.Key.HighQuality, request) &&
                        SteadyGoodsPolicy.MayBeSteady(x.Value, item.StackSize))
                    .Select(x => x.Key.ItemId).Distinct());
            if (IsBadHour(unanswered, batches.Length))
            {
                Report(request, "Universalis did not answer; the look is repeated within the hour.");
                log.Add(AutomationLogLevel.Warning, "STEADY GOODS: Universalis did not answer; the look is repeated within the hour.");
                return false;
            }
            await pause(BetweenRequests, token).ConfigureAwait(false);
        }

        var goods = new List<SteadyGood>();
        batches = promising.Distinct().Chunk(HistoriesPerRequest).ToArray();
        unanswered = 0;
        foreach (var batch in batches)
        {
            // What was read by then still counts, and the rest is not asked for in vain.
            if (IsBadHour(unanswered, batches.Length))
            {
                unread.UnionWith(batch);
                continue;
            }
            using var answer = await source.SalesHistoryAsync(batch, request.Home, (int)SteadyGoodsPolicy.History.TotalDays, token).ConfigureAwait(false);
            if (answer is null)
            {
                unanswered++;
                unread.UnionWith(batch);
            }
            else
                goods.AddRange(UniversalisHistoryParser.Parse(answer.RootElement).GroupBy(x => x.Key.ItemId)
                    .Where(x => facts.ContainsKey(x.Key))
                    .Select(x => Judge(facts[x.Key], x.ToDictionary(y => y.Key.HighQuality, y => y.Value), request, started))
                    .OfType<SteadyGood>());
            await pause(BetweenRequests, token).ConfigureAwait(false);
        }
        var complete = !IsBadHour(unanswered, batches.Length);
        lock (sync)
        {
            if (request.Login != logins)
                return false;
            // What could not be read today is taken from the last look, for as long as that may stand.
            var known = data.World.Equals(request.Home, StringComparison.OrdinalIgnoreCase) ? data : new();
            goods.AddRange(known.Goods.Where(x => unread.Contains(x.ItemId) && started - x.JudgedAt < SteadyGoodsPolicy.GoodFor));
            data = new() { World = request.Home, LookedAt = complete ? started : known.LookedAt, Goods = goods };
            revision++;
        }
        log.Add(complete ? AutomationLogLevel.Information : AutomationLogLevel.Warning,
            $"STEADY GOODS: looked through {facts.Count:N0} items on {request.Home}; {promising.Count:N0} sell for enough, " +
            $"{goods.Count:N0} of them often enough, to several buyers and at a price that held for weeks." +
            (complete ? string.Empty : " Too many of their sales went unanswered, so the look is repeated within the hour."));
        return true;
    }

    /// <summary>One request in twenty without an answer is enough to try again later.</summary>
    private static bool IsBadHour(int unanswered, int requests) => unanswered * 20 > requests;

    private static bool MayTrade(MarketItemFacts item, bool highQuality, Request request) =>
        highQuality ? item.CanBeHighQuality : !item.CanBeHighQuality || !request.HighQualityOnly;

    /// <summary>One line an item, so of two steady qualities the one that turns over more.</summary>
    private static SteadyGood? Judge(MarketItemFacts item, IReadOnlyDictionary<bool, IReadOnlyList<HomeSale>> sales,
        Request request, DateTimeOffset now) => new[] { true, false }
        .Where(quality => sales.ContainsKey(quality) && MayTrade(item, quality, request))
        .Select(quality => (Quality: quality,
            Verdict: SteadyGoodsPolicy.Judge(sales[quality], item.StackSize, now, request.Traded.Contains(item.ItemId))))
        .Where(x => x.Verdict.IsSteady)
        .OrderByDescending(x => x.Verdict.Market!.PlanPrice * x.Verdict.Market.ServedPerDay)
        .Select(x => new SteadyGood(item.ItemId, item.Name, x.Quality, item.StackSize, item.IsFoodOrMedicine, item.Category,
            x.Verdict.Market!, now))
        .FirstOrDefault();

    /// <summary>Where each steady line is cheapest now, and which of them that is cheap enough for.</summary>
    private async Task FindOffersAsync(Request request, CancellationToken token)
    {
        var now = time.GetUtcNow();
        var goods = Goods.Where(x => now - x.JudgedAt < SteadyGoodsPolicy.GoodFor && !request.NotThese.Contains(x.ItemId)).ToArray();
        var cheapest = new Dictionary<(uint, bool), MarketPriceHint>();
        var unanswered = 0;
        foreach (var region in request.Regions)
            foreach (var batch in goods.Select(x => x.ItemId).Distinct().Chunk(AveragesPerRequest))
            {
                using var answer = await source.AggregatedAsync(batch, region, token).ConfigureAwait(false);
                if (answer is null)
                    unanswered++;
                else
                    foreach (var hint in UniversalisAggregatedParser.ParseHints(answer.RootElement, worldName)
                                 .Where(x => !x.WorldName.Equals(request.Home, StringComparison.OrdinalIgnoreCase)))
                        if (!cheapest.TryGetValue((hint.ItemId, hint.IsHighQuality), out var have) || hint.PricePerUnit < have.PricePerUnit)
                            cheapest[(hint.ItemId, hint.IsHighQuality)] = hint;
                await pause(BetweenRequests, token).ConfigureAwait(false);
            }
        // Dropping lines because a site was down would lose what is known about them.
        if (unanswered > 0)
        {
            Report(request, $"{goods.Length:N0} steady goods known; where they are cheap went unanswered and is asked again within the hour.");
            return;
        }
        var offers = goods.Where(x => cheapest.ContainsKey((x.ItemId, x.IsHighQuality))).Select(x =>
            {
                var at = cheapest[(x.ItemId, x.IsHighQuality)];
                return new SteadyOffer(x, at.PricePerUnit, at.WorldName, SteadyGoodsPolicy.GilPerDay(x, at.PricePerUnit, request.Fees,
                    RequiredRoiPercent(x, request.Margins), request.Share));
            }).Where(x => x.GilPerDay > 0 && x.GilPerDay >= request.LeastPerDay && x.ProfitOfOne(request.Fees) >= request.LeastPerListing)
            // What there is not enough gil for would only take the place of what could be bought.
            .OrderByDescending(x => x.CostOfOne(request.Fees) <= request.Gil).ThenByDescending(x => x.GilPerDay).ToArray();
        lock (sync)
            if (request.Login == logins)
                found = offers;
        Report(request, $"{goods.Length:N0} steady goods known, {offers.Length:N0} of them cheap enough somewhere now.");
    }

    /// <summary>The margin a trip will ask of it, so that no line is looked for that is then turned down.</summary>
    private static decimal RequiredRoiPercent(SteadyGood good, ProcurementEconomicPolicy margins)
    {
        var line = new ProcurementRule { Steady = true };
        Describe(line, good);
        return PortfolioPolicy.UsualRoiPercent(margins, line, good.Market.UnitsPerDay, good.Market.PlanPrice, (uint)line.ListingStackSize);
    }

    /// <summary>
    /// Make the best offers lines of their own and let go of lines nothing is left of. Only
    /// between trips: a trip under way keeps what it was planned with.
    /// </summary>
    private void TakeOver()
    {
        IReadOnlyList<SteadyOffer>? offers;
        lock (sync)
            offers = found;
        var config = configuration.Current;
        var buying = config.MayBuySteadyGoods(time.GetUtcNow());
        // Switched off, or past the last day: nothing is wanted, and what is held sells off.
        if (!buying)
            offers = config.ProcurementRules.Any(x => x is { Steady: true, LiquidateOnly: false }) ? [] : null;
        if (offers is null || !mayChangeLines())
            return;
        lock (sync)
            found = null;
        Offers = offers;
        OffersKnown = buying;
        var rules = config.ProcurementRules;
        var steady = buying ? Goods.DistinctBy(x => x.ItemId).ToDictionary(x => x.ItemId) : [];
        offers = offers.Take(MaximumLines).ToArray();
        var wanted = offers.Select(x => x.Good.ItemId).ToHashSet();
        List<string> added = [], ended = [];
        var changed = false;
        foreach (var rule in rules.Where(x => x.Steady && !wanted.Contains(x.ItemId)).ToArray())
        {
            // One the player switched off stays, or it would be back within the hour, switched on.
            if (!isHeld(rule.ItemId) && rule.Enabled)
            {
                rules.Remove(rule);
                changed = true;
                continue;
            }
            // Held and steady but nowhere cheap: it stays as it is. Not steady any more: it is
            // sold like everything else and not bought again.
            if (steady.ContainsKey(rule.ItemId) || rule.LiquidateOnly || !rule.Enabled)
                continue;
            rule.LiquidateOnly = changed = true;
            ended.Add(rule.ItemName);
        }
        foreach (var good in offers.Select(x => x.Good))
        {
            var rule = rules.FirstOrDefault(x => x.ItemId == good.ItemId);
            // The player's own line, or one the player removed since the look began.
            if (rule is { Steady: false } || rule is null && config.DismissedDiscoveries.Contains(good.ItemId))
                continue;
            if (rule is null)
            {
                rules.Add(rule = new() { ItemId = good.ItemId, Steady = true, ReserveHeldUnits = true, ListFromBags = true });
                added.Add(good.ItemName);
            }
            else if (rule.IsHighQualityOnly() != good.IsHighQuality)
            {
                if (isHeld(rule.ItemId))
                    continue; // Sold in the other quality first.
                // What there is of this quality was none of the line until now, and is the player's.
                (rule.ReserveHeldUnits, rule.OwnUnits) = (true, 0);
            }
            changed |= Describe(rule, good);
        }
        foreach (var rule in rules.Where(x => x.Steady && !wanted.Contains(x.ItemId) && steady.ContainsKey(x.ItemId)))
            if (steady[rule.ItemId].IsHighQuality == rule.IsHighQualityOnly())
                changed |= Describe(rule, steady[rule.ItemId]);
        if (!changed)
            return;
        configuration.Save();
        if (added.Count + ended.Count > 0)
            log.Add(AutomationLogLevel.Information, $"STEADY GOODS: {rules.Count(x => x is { Steady: true, LiquidateOnly: false })} line(s) now." +
                (added.Count > 0 ? $" New: {string.Join(", ", added)}." : string.Empty) +
                (ended.Count > 0 ? $" Only sold from now on: {string.Join(", ", ended)}." : string.Empty));
    }

    /// <summary>Bring a line up to date with how its market was last judged. True when that changed it.</summary>
    private static bool Describe(ProcurementRule rule, SteadyGood good)
    {
        var stack = Math.Clamp(good.StackSize, 1, ListingSizePolicy.GameMaximum);
        if (rule.PlanPriceAt == good.JudgedAt && !rule.LiquidateOnly)
            return false;
        rule.PlanPriceAt = good.JudgedAt;
        rule.ItemName = good.ItemName;
        rule.LiquidateOnly = false;
        rule.PlanPrice = rule.LastObservedUnitPrice = good.Market.PlanPrice;
        rule.LastObservedSalesPerDay = good.Market.UnitsPerDay;
        rule.TargetStackSize = stack;
        rule.ListingStackSize = Math.Clamp(good.Market.ListingUnits, 1, stack);
        rule.ListByValue = true;
        rule.MaximumSaleSlots = 1;
        // How often it sells was judged over eight weeks. One quiet week says nothing.
        rule.MinimumWeeklyUnitsSold = 0;
        rule.Consumable = good.IsFoodOrMedicine;
        rule.AllowHighQuality = rule.RequireHighQuality = good.IsHighQuality;
        rule.TourPriority = 5;
        return true;
    }

    private void LoadCharacter()
    {
        if (file.Character != 0)
            file.SaveNow(Volatile.Read(ref revision), Copy);
        file.Load(read =>
        {
            lock (sync)
            {
                data = read ?? new();
                data.World ??= string.Empty;
                data.Goods.RemoveAll(x => x?.Market is null || x.ItemId == 0);
                logins++;
                found = null;
                status = data.Goods.Count == 0 ? "Not looked yet." : $"{data.Goods.Count:N0} steady goods known; where they are cheap is looked up next.";
                return revision;
            }
        });
        Offers = [];
        OffersKnown = false;
        nextLook = nextOffers = time.GetUtcNow();
    }

    private SteadyGoodsData Copy()
    {
        lock (sync)
            return new() { World = data.World, LookedAt = data.LookedAt, Goods = [.. data.Goods] };
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        stopping.Cancel();
        file.SaveNow(Volatile.Read(ref revision), Copy);
        stopping.Dispose();
    }
}
