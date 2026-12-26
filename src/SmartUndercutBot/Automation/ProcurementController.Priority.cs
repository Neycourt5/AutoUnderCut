using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

public sealed record ShoppingObservation(DateTimeOffset At, string World, string Item, bool HighQuality,
    int Listings, long Units, uint Lowest, string Decision);

public sealed partial class ProcurementController
{
    private bool priorityShopping;
    private IReadOnlyList<ProcurementMarketItem> priorityDemand = [];
    private DateTimeOffset priorityDemandAt;
    private readonly Dictionary<uint, ProcurementMarketListing[]> homePrices = [];
    private readonly Dictionary<uint, DateTimeOffset> homePriceTimes = [];
    private readonly List<ShoppingObservation> observations = [];
    private DateTimeOffset priorityDepartedAt;
    private int priorityWorldsCompleted;
    private readonly List<ProcurementMarketListing> scoutListings = [];
    // Cached aggregate observations that only ever choose where to look.
    private IReadOnlyList<MarketPriceHint> regionHints = [];
    // Remember routing hints between trips. Prices can change within this window;
    // every selected purchase still needs a fresh live price and tax check.
    private readonly Dictionary<(string World, uint Item), DateTimeOffset> scoutObservedAt = new();
    private readonly Dictionary<string, HashSet<uint>> scoutItems = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? comparisonBuyingStarted;
    private bool priorityRefreshingHome;
    private bool priorityHomeRefreshAttempted;
    private string priorityComparisonReason = string.Empty;
    public IReadOnlyList<ShoppingObservation> RecentPrices => observations;

    /// <summary>The home-world prices every away deal is measured against.</summary>
    public IReadOnlyList<HomePriceSummary> HomeReferencePrices => homePrices
        .SelectMany(entry => new[] { false, true }
            .Select(quality => HomePriceReference.Summarize(entry.Key,
                stockHuntRules.FirstOrDefault(r => r.ItemId == entry.Key)?.ItemName ??
                configuration.Current.ProcurementRules.FirstOrDefault(r => r.ItemId == entry.Key)?.ItemName ??
                $"#{entry.Key}",
                quality, entry.Value)))
        .Where(x => x.Listings > 0)
        .OrderBy(x => x.ItemName, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public DateTimeOffset? HomePricesUpdatedAt =>
        homePriceTimes.Count == 0 ? null : homePriceTimes.Values.Max();

    public decimal HomeSalesPerDay(uint itemId, bool highQuality) => SalesVelocityPolicy.DailyUnits(
        priorityDemand.FirstOrDefault(m => m.ItemId == itemId), highQuality, timeProvider.GetUtcNow());

    /// <summary>Units the home market buys in a day, from the last trip or else from the last market scan.</summary>
    public decimal SoldAtHomePerDay(uint itemId, bool highQuality) => HomeSalesPerDay(itemId, highQuality) is > 0 and var live
        ? live : priceMemory?.Invoke()?.LatestHome(itemId, highQuality, timeProvider.GetUtcNow(), TimeSpan.FromDays(2))?.UnitsPerDay ?? 0m;

    private decimal RuleSalesPerDay(ProcurementRule rule) => new[] { false, true }
        .Where(q => ResaleStockPolicy.BuyableQuality(rule, q, configuration.Current.BuyHighQualityOnly))
        .Select(q => HomeSalesPerDay(rule.ItemId, q)).DefaultIfEmpty().Max();

    /// <summary>
    /// Two very different requests. The home world needs real competing listings
    /// and sale history, so it uses the full endpoint. The rest of the region only
    /// has to answer "where is this cheap and how fast does it move", which the
    /// cached aggregate endpoint does in one request per hundred items instead of
    /// a hundred listings and a hundred sales for every item on every data center.
    /// </summary>
    private async Task<IReadOnlyList<ProcurementMarketItem>> ScanPriorityRegionAsync(
        IReadOnlyList<ProcurementRule> rules, string home, CancellationToken token)
    {
        // One aggregate request per region in play: the home region, and the other
        // one when cross-region shopping is on. Each fails on its own, so Europe
        // not answering never costs the North American hints.
        var regions = ShoppingRegionsFor(home);
        var regional = regions.Select(region => FetchRegionHintsAsync(rules, region, token)).ToArray();
        var local = universalis.ScanAsync(rules, home, token);
        regionHints = (await Task.WhenAll(regional).ConfigureAwait(false)).SelectMany(x => x).ToArray();
        // The hints deliberately do not feed home demand. Their velocity is the
        // whole region's rate, and shopping priority is judged on what actually
        // sells on the home world.
        return await local.ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<MarketPriceHint>> FetchRegionHintsAsync(
        IReadOnlyList<ProcurementRule> rules, string region, CancellationToken token)
    {
        try { return await universalis.FetchPriceHintsAsync(rules, region, token).ConfigureAwait(false); }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // Cached scouting is a hint, never a prerequisite for live prices.
            log.Add(AutomationLogLevel.Warning,
                $"{region} price hints unavailable; its worlds are scouted live in rotation instead.");
            return [];
        }
    }

    /// <summary>
    /// Score each cached hint by the margin a target stack would carry against the home
    /// reference. Hints have no retainer id, but they only ever choose where to travel:
    /// the home world is excluded here, and every purchase is revalidated live with our
    /// own retainers excluded.
    /// </summary>
    private (MarketPriceHint Hint, decimal Score)[] RouteHints()
    {
        var config = configuration.Current;
        return regionHints
            .Where(h => !h.WorldName.Equals(homeWorld, StringComparison.OrdinalIgnoreCase) &&
                        ProcurementTravelPolicy.CanShopOnWorld(h.WorldName) && IsShoppingWorld(h.WorldName, homeWorld))
            .Select(h => (Hint: h, Rule: stockHuntRules.FirstOrDefault(r => r.ItemId == h.ItemId &&
                ResaleStockPolicy.BuyableQuality(r, h.IsHighQuality, config.BuyHighQualityOnly))))
            .Where(x => x.Rule is not null)
            .Select(x =>
            {
                var reference = HomePriceReference.Summarize(x.Hint.ItemId, x.Rule!.ItemName, x.Hint.IsHighQuality,
                    priorityDemand.FirstOrDefault(m => m.ItemId == x.Hint.ItemId)?.Listings
                        .Where(h => h.WorldName.Equals(homeWorld, StringComparison.OrdinalIgnoreCase)).ToArray() ?? []).Reference;
                var units = (uint)Math.Max(1, x.Rule.TargetStackSize);
                var fees = config.Fees;
                return (x.Hint, Score: Math.Max(0m,
                    fees.NetUnitProceeds(reference) - (decimal)fees.LandedUnitCost(x.Hint.PricePerUnit)) * units);
            })
            .ToArray();
    }

    /// <summary>
    /// Lay out this trip: straight to known stock, out to the worlds nobody has priced
    /// lately, or round every world. False when a scheduled trip is not worth making at
    /// all, which keeps the character home.
    /// </summary>
    private bool PrepareScoutRoute()
    {
        var config = configuration.Current;
        aimedTrip = surveyTrip = false;
        homeLegItems.Clear();
        if (config.TargetedTripsEnabled)
        {
            var decision = DecideTrip(tripRules, manualTripRequested);
            nextTrip = decision;
            nextTripAt = timeProvider.GetUtcNow();
            if (decision.Choice == TripChoice.StayHome)
            {
                log.Add(AutomationLogLevel.Information, $"STAYING HOME: {decision.Reason}. Undercutting carries on.");
                return false;
            }
            if (decision.Choice != TripChoice.Targeted)
                config.LastFullCircuitAt = timeProvider.GetUtcNow();
            if (decision.Choice != TripChoice.FullCircuit)
            {
                PrepareAimedRoute(decision);
                LogAimedTrip(decision);
                configuration.Save();
                return true;
            }
            log.Add(AutomationLogLevel.Information, $"FULL CIRCUIT: {decision.Reason}.");
        }
        // The snipe lines are all that is worth pricing at home before leaving. Every
        // other quote would have expired by the time the circuit is compared, and is
        // read then, for the lines that turned out to matter.
        homeLegItems.UnionWith(stockHuntRules.Where(IsScoutBlock).Select(x => x.ItemId));
        var hints = RouteHints();
        var scores = hints.GroupBy(x => x.Hint.WorldName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Score), StringComparer.OrdinalIgnoreCase);
        // Cheap stock the price memory has seen recently, live or from the
        // periodic regional scan, pulls its world forward in the same way.
        foreach (var (world, score) in MemoryRouteScores())
            scores[world] = scores.GetValueOrDefault(world) + score;
        var shoppingWorlds = ShoppingWorldsFor(homeWorld);
        var expectedWorlds = shoppingWorlds.Where(w => !w.Equals(homeWorld, StringComparison.OrdinalIgnoreCase)).ToArray();
        // Markets that were still selling cheaply when the last trip ran out of gil
        // or space. Their listings did not disappear because the wallet emptied, so
        // the circuit opens there rather than rediscovering them twenty stops later.
        var remembered = BargainMemoryPolicy.Fresh(config.RememberedBargains, timeProvider.GetUtcNow(),
            TimeSpan.FromHours(Math.Clamp(config.ScoutKnowledgeMaxAgeHours, 1, 168)));
        var revisit = BargainMemoryPolicy.RevisitOrder(remembered)
            .Where(w => !w.Equals(homeWorld, StringComparison.OrdinalIgnoreCase) &&
                        ProcurementTravelPolicy.CanShopOnWorld(w) && IsShoppingWorld(w, homeWorld))
            .ToArray();
        // The snipe block - food, potions and the rare dyes - is checked on every
        // world; only the secondary lines rotate. Rotating the whole list is what
        // let the window walk past the gemdraughts by the third stop of a circuit.
        var preferredItems = stockHuntRules.Where(IsScoutBlock).Select(r => r.ItemId).ToArray();
        var secondaryItems = stockHuntRules.Where(r => !IsScoutBlock(r) && !r.Steady).Select(r => r.ItemId).ToArray();
        // Keep the route stable across retainer checkpoints; repricing the hints
        // on each trip must not reorder worlds behind the saved cursor forever. A
        // new remembered market is the one thing that does justify reordering.
        // A route that already starts with the remembered markets only "leads" with
        // them if the saved cursor has not walked past them: resuming at the
        // eighth stop skipped exactly the markets the route was ordered for.
        var savedCursor = config.PriorityScoutRoute.FindIndex(w =>
            w.Equals(config.PriorityNextWorld, StringComparison.OrdinalIgnoreCase));
        var leadsRoute = revisit.Length == 0 ||
            config.PriorityScoutRoute.Take(revisit.Length).SequenceEqual(revisit, StringComparer.OrdinalIgnoreCase) &&
            savedCursor < revisit.Length;
        if (config.PriorityScoutRoute.Count != expectedWorlds.Length ||
            !config.PriorityScoutRoute.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(expectedWorlds) ||
            !leadsRoute)
        {
            config.PriorityScoutRoute = ShoppingScoutPolicy
                .BuildRoute(shoppingWorlds, homeWorld, scores, revisit, worlds).ToList();
            if (!leadsRoute)
            {
                // Start at the top of the new route instead of resuming behind the
                // markets we deliberately moved to the front.
                config.PriorityNextWorld = string.Empty;
                config.PriorityNextItem = 0;
                log.Add(AutomationLogLevel.Information,
                    "SHOPPING FIRST STOPS from the last trip: " + string.Join(", ", remembered
                        .OrderBy(x => Array.IndexOf(revisit, x.WorldName))
                        .Select(x => $"{x.ItemName} on {x.WorldName} at {x.UnitPrice:N0} gil ({x.StopReason})")));
            }
        }
        var resume = config.PriorityScoutRoute.FindIndex(w => w.Equals(config.PriorityNextWorld, StringComparison.OrdinalIgnoreCase));
        stockHuntWorlds = new[] { homeWorld }.Concat(config.PriorityScoutRoute.Skip(Math.Max(0, resume))).ToList();
        scoutItems.Clear();
        var limit = Math.Max(1, config.PriorityItemsPerWorld);
        for (var i = 0; i < config.PriorityScoutRoute.Count; i++)
        {
            var world = config.PriorityScoutRoute[i];
            // Cached bargains get a quarter of the stop rather than half: the rest
            // belongs to the food block and to the busiest lines by average volume,
            // which is what a sale slot can actually be turned over on.
            var hinted = hints.Where(x => x.Hint.WorldName.Equals(world, StringComparison.OrdinalIgnoreCase) && x.Score > 0)
                .OrderByDescending(x => HomeSalesPerDay(x.Hint.ItemId, x.Hint.IsHighQuality))
                .ThenByDescending(x => x.Score).Select(x => x.Hint.ItemId).Distinct().Take(Math.Max(1, limit / 4));
            // A remembered market is priced first on its own world: it is the whole
            // reason the circuit came back here.
            var resumed = BargainMemoryPolicy.RevisitItems(remembered, world)
                .Concat(world.Equals(config.PriorityNextWorld, StringComparison.OrdinalIgnoreCase) && config.PriorityNextItem != 0
                    ? [config.PriorityNextItem] : [])
                .ToArray();
            scoutItems[world] = ShoppingScoutPolicy
                .SelectWorldItems(preferredItems, secondaryItems, resumed, hinted, i, limit).ToHashSet();
        }
        // A fresh cached world needs no physical visit. Without this, "skip known
        // prices" travelled to empty scans and then treated them as server failures.
        stockHuntWorlds = new[] { homeWorld }.Concat(stockHuntWorlds.Skip(1)
            .Where(w => scoutItems[w].Any(item => !ScoutKnowledgeIsFresh(w, item)))).ToList();
        log.Add(AutomationLogLevel.Information,
            $"REGIONAL SCOUT: compared {hints.Length} cached offers; {preferredItems.Length} snipe line(s) " +
            $"are priced on every world. {stockHuntWorlds.Count - 1} world(s) this circuit, starting " +
            $"{string.Join(" > ", stockHuntWorlds.Skip(1).Take(6))}{(stockHuntWorlds.Count > 7 ? " > ..." : string.Empty)}. " +
            "Cached offers only choose where to look; purchasing requires live observations.");
        configuration.Save();
        return true;
    }

    private bool ShouldScoutItem(uint item) =>
        scoutItems.GetValueOrDefault(WorldName)?.Contains(item) == true && !ScoutKnowledgeIsFresh(WorldName, item);

    private TimeSpan ScoutKnowledgeLife =>
        TimeSpan.FromHours(Math.Max(1, configuration.Current.ScoutKnowledgeMaxAgeHours));

    /// <summary>Rules priced on every world rather than waiting for the rotation.</summary>
    private static bool IsScoutBlock(ProcurementRule rule) => rule.PreferredStock || rule.AlwaysScout;

    /// <summary>
    /// The snipe block is re-read on every visit. It is what the portfolio is built
    /// on plus the rare dyes worth catching, their prices move, and a good listing
    /// disappears fast - so a day-old reading is not a reason to skip them. Because
    /// every world's scan carries the block, no world is dropped from the circuit
    /// for being "already known" either.
    /// </summary>
    private bool ScoutKnowledgeIsFresh(string world, uint item) =>
        !IsAlwaysScouted(item) &&
        scoutObservedAt.TryGetValue((world, item), out var at) &&
        timeProvider.GetUtcNow() - at <= (aimedTrip && ScoutKnowledgeLife > OfferLife ? OfferLife : ScoutKnowledgeLife);

    private void PruneStaleScoutKnowledge()
    {
        var now = timeProvider.GetUtcNow();
        var memory = priceMemory?.Invoke();
        // Someone may have reported a board since we last stood in front of it. Their
        // newer reading replaces ours, or a stack sold hours ago keeps being compared.
        var stale = scoutObservedAt.Where(x => now - x.Value > ScoutKnowledgeLife || memory is not null &&
                new[] { false, true }.Any(quality => memory.LastSeen(x.Key.Item, quality).TryGetValue(x.Key.World, out var seen) &&
                    seen > x.Value.AddMinutes(1)))
            .Select(x => x.Key).ToArray();
        foreach (var key in stale)
        {
            scoutObservedAt.Remove(key);
            scoutListings.RemoveAll(l => l.ItemId == key.Item &&
                string.Equals(l.WorldName, key.World, StringComparison.OrdinalIgnoreCase));
        }
        if (stale.Length > 0)
            log.Add(AutomationLogLevel.Information,
                $"Dropped {stale.Length} price observation(s) older than {ScoutKnowledgeLife.TotalHours:N0}h or reported again since; " +
                $"{scoutObservedAt.Count} still current and will not be re-read.");
    }

    /// <summary>How much of the planned scouting is already known and need not be re-read.</summary>
    public (int Known, int Total) ScoutKnowledgeCoverage
    {
        get
        {
            int known = 0, total = 0;
            foreach (var (world, items) in scoutItems)
                foreach (var item in items)
                {
                    total++;
                    if (ScoutKnowledgeIsFresh(world, item)) known++;
                }
            return (known, total);
        }
    }

    private void FinishPriorityScouting(string reason)
    {
        // A circuit may outlast the resale quotes. Look at them again before committing
        // gil, but only for lines that could still be bought: reading every line seen on
        // the way kept the character off the retainers for prices nobody then used.
        if (!priorityHomeRefreshAttempted && AvailablePurchaseSlots() > 0 && SpendableGil() > 0)
        {
            var (possible, refreshRules) = LinesWorthRefreshing();
            if (possible is not null)
            {
                LogPortfolioDecisions("SCOUT", possible);
                FinishShopping(reason + " Nothing seen on the trip passes the buying rules at the home prices last read. " +
                               $"{possible.Summary}");
                return;
            }
            if (refreshRules.Count == 0)
            {
                CompareAndBuy(reason);
                return;
            }
            priorityHomeRefreshAttempted = priorityRefreshingHome = true;
            homeRefreshRetried = false;
            priorityComparisonReason = reason;
            stockHuntRules = refreshRules;
            foreach (var rule in refreshRules)
            {
                homePrices.Remove(rule.ItemId);
                homePriceTimes.Remove(rule.ItemId);
            }
            stockHuntWorlds = [homeWorld];
            stockHuntWorldIndex = stockHuntRuleIndex = worldSuccessfulScans = 0;
            currentStockHuntRule = null;
            priorityDepartedAt = timeProvider.GetUtcNow();
            market.CloseMarketBoard();
            log.Add(AutomationLogLevel.Information,
                $"Refreshing {refreshRules.Count} home resale price(s) before comparing the circuit's deals; old quotes cannot authorize a purchase.");
            TravelToCurrentWorld();
            return;
        }
        CompareAndBuy(reason);
    }

    /// <summary>
    /// What was seen on the boards that may still be bought from. On a trip aimed at
    /// known stock only recent sightings count: a visit for a listing seen this morning
    /// mostly finds it gone. A world that has just turned the character away does not count
    /// at all: its deals would take the gil and the sale slots of others that can be bought.
    /// </summary>
    private ProcurementMarketListing[] ComparableListings()
    {
        var now = timeProvider.GetUtcNow();
        return scoutListings.Where(x => !IsFull(x.WorldName, now) && (!aimedTrip ||
            scoutObservedAt.TryGetValue((x.WorldName, x.ItemId), out var at) && now - at <= OfferLife)).ToArray();
    }

    /// <summary>
    /// The lines whose home price has to be read again before anything is bought: those
    /// that would be bought at the last known price, and whose quote is missing or would
    /// run out before the buying is done. A plan is returned instead when not one line
    /// could be bought, to say why.
    /// </summary>
    private (ProcurementPlan? NothingPossible, List<ProcurementRule> Refresh) LinesWorthRefreshing()
    {
        var now = timeProvider.GetUtcNow();
        var memory = priceMemory?.Invoke();
        var seen = ComparableListings().ToLookup(x => (x.ItemId, x.IsHighQuality));
        var lines = new List<RememberedMarket>();
        var wanted = new HashSet<uint>();
        foreach (var rule in tripRules)
            foreach (var quality in new[] { false, true })
            {
                if (!seen.Contains((rule.ItemId, quality)))
                    continue;
                if (HomeLine(memory, rule, quality, now, freshQuoteOnly: false) is { } line)
                    lines.Add(line with { Listings = seen[(rule.ItemId, quality)].ToArray() });
                // Sold this week, but no price known at home: it takes a look to tell.
                else if (HomeSalesPerDay(rule.ItemId, quality) > 0)
                    wanted.Add(rule.ItemId);
            }
        // Judge by the lowest margin that may be used: slots left empty by the comparison
        // are topped up at the fill margin where that one is set lower.
        var config = configuration.Current;
        var limits = PlanLimits(tripRules);
        if (config.ProcurementFillRoiPercent < config.ProcurementMinimumRoiPercent)
            limits = limits with
            {
                MinimumRoiPercent = config.ProcurementFillRoiPercent,
                Economics = Economics.RelaxedTo(config.ProcurementFillRoiPercent),
            };
        var possible = planner.BuildRememberedPlan(limits, lines);
        wanted.UnionWith(possible.DecisionLog
            .Where(x => x.Selected || x.ExpectedProfit >= config.ProcurementMinimumProfitPerSaleSlot)
            .Select(x => x.ItemId));
        if (wanted.Count == 0)
            return (possible, []);

        // From here to the last purchase: a hop and a search per world, and a few
        // seconds for every lot.
        var stops = possible.Orders.Select(x => x.WorldName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var buying = TripPlanner.EstimateDuration(stops, CurrentWorldName, worlds, 0, 3, 0) +
            TimeSpan.FromSeconds(10 * possible.Orders.Count);
        return (null, tripRules.Where(x => wanted.Contains(x.ItemId) &&
            (!homePriceTimes.TryGetValue(x.ItemId, out var at) || now - at + buying >= HomeReferenceMaxAge)).ToList());
    }

    private void CompareAndBuy(string reason)
    {
        // The refresh narrowed the scan to a few lines; the comparison covers them all.
        stockHuntRules = tripRules.ToList();
        var seen = ComparableListings();
        var markets = priorityDemand.Select(m => m with
        {
            // Remembered prices outlive the setting and the breaker, so a region that
            // is not being shopped right now is left out of the comparison itself.
            Listings = seen.Where(l => l.ItemId == m.ItemId && HomePriceIsFresh(l.ItemId) &&
                !IsHeldRegionWorld(l.WorldName)).ToArray(),
        }).ToArray();
        var compared = planner.BuildPlan(PlanLimits(tripRules) with
        {
            Markets = markets, ResaleListings = homePrices.Values.SelectMany(x => x).ToArray(),
        });
        LogPortfolioDecisions("SCOUT", compared);
        compared = TopUpEmptySaleSlots(compared, markets);
        if (compared.Orders.Count == 0)
        {
            FinishShopping(reason + " No compared deal met the portfolio quality bar; leaving the slots empty " +
                           $"rather than buying low-value stock. {compared.Summary}");
            return;
        }
        // A more expensive replacement may still pass ROI, but was not the deal
        // that won this comparison. Allow the observed price or better only.
        Plan = compared with { Orders = compared.Orders.Select(o => o with
            { MaximumAcceptableUnitPrice = Math.Min(o.PricePerUnit, o.MaximumAcceptableUnitPrice) }).ToArray() };
        stockHuntScanning = false;
        currentStockHuntRule = null;
        comparisonBuyingStarted = timeProvider.GetUtcNow();
        log.Add(AutomationLogLevel.Information,
            $"SCOUT COMPARISON: {priorityWorldsCompleted} away world(s), {scoutListings.Count} observed listing(s); " +
            $"selected {Plan.Orders.Count} buy(s), expected profit {Plan.ExpectedProfit:N0}. {Plan.Summary}. " +
            "Revisiting selected deals for fresh price and tax checks.");
        BeginExecution(ProcurementRunMode.AutomaticPurchase, preserveTrip: true);
    }

    /// <summary>
    /// A thinner margin is worth taking on stock that belongs in the portfolio, but
    /// never as an excuse to occupy a slot. The fill pass runs with the
    /// opportunistic cap set to zero, so it can only reach preferred core stock and
    /// genuinely high-liquidity secondary stock; the slot-value gate and every other
    /// guard still apply, and the fill bar is still a real profit after fees.
    /// </summary>
    private ProcurementPlan TopUpEmptySaleSlots(ProcurementPlan compared, IReadOnlyList<ProcurementMarketItem> markets)
    {
        var config = configuration.Current;
        var uncovered = Math.Max(0, Math.Min(repricing.LastKnownFreeSaleSlots ?? 0, TargetSaleSlots) - ListableBagSlots);
        var free = Math.Min(AvailablePurchaseSlots(), uncovered) - compared.SaleSlots;
        if (free <= 0 || config.ProcurementFillRoiPercent >= config.ProcurementMinimumRoiPercent)
            return compared;

        var budget = (uint)Math.Max(0, (long)SpendableGil() - compared.TotalCost);
        if (budget == 0) return compared;

        var taken = compared.Orders.Select(x => (x.WorldName, x.ListingId)).ToHashSet();
        var remaining = markets.Select(m => m with
        {
            Listings = m.Listings.Where(l => !taken.Contains((l.WorldName, l.ListingId))).ToArray(),
        }).ToArray();
        var owned = CollectOwnedStock()
            .Concat(compared.Orders.Select(o => new StockExposure(o.ItemId, o.IsHighQuality, o.Quantity, o.Listings, o.Tier)))
            .ToArray();
        var fill = planner.BuildPlan(new(remaining, ShoppingRules(tripRules).Where(x => !x.Steady).ToArray(), budget, free,
            Math.Max(0, (int)market.FreeInventorySlots - config.ProcurementInventoryReserve - compared.Orders.Count),
            config.ProcurementFillRoiPercent, config.ProcurementMinimumProfitPerUnit,
            HomeWorld: homeWorld, OwnedRetainerIds: retainerListings.OwnedRetainerIds,
            OwnedStock: owned, MaximumWeeklySalesSharePercent: config.ProcurementWeeklySalesSharePercent,
            HighQualityOnly: config.BuyHighQualityOnly, ResaleListings: homePrices.Values.SelectMany(x => x).ToArray(),
            Portfolio: config.PortfolioGates with { OpportunisticMaximumPercent = 0m },
            PortfolioCapacitySlots: PortfolioCapacitySlots(),
            MarketTaxPercent: config.Fees.MarketTaxPercent,
            // The fill bar relaxes the preferred and high-volume margins only. The
            // absolute floor, the low-value bar and every coverage target stand, so
            // this can buy good stock a little cheaper - never junk, and never more
            // than the market's own demand supports.
            Economics: Economics.RelaxedTo(config.ProcurementFillRoiPercent),
            NonPreferredGilBudget: (uint)Math.Max(0m, NonPreferredSpendableGil() -
                compared.Orders.Where(o => !IsPreferredStock(o.ItemId)).Sum(o => (decimal)o.CapitalAtRisk)),
            NonPreferredSaleSlots: Math.Max(0, OrdinaryPurchaseSlots() -
                compared.Orders.Where(o => !IsPreferredStock(o.ItemId)).Sum(o => o.Listings))));
        // Belt and braces: the cap already excludes them, and PollListings refuses
        // one again before buying, but never carry an opportunistic fill order.
        var accepted = fill.Orders.Where(o => o.Tier != PortfolioTier.Opportunistic).ToArray();
        if (accepted.Length == 0)
        {
            log.Add(AutomationLogLevel.Information,
                $"STOCK TOP-UP: {free} sale slot(s) stay empty. No preferred or high-liquidity deal qualified at the " +
                $"{config.ProcurementFillRoiPercent:N0}% fill margin, and low-value stock is not worth a retainer slot.");
            return compared;
        }

        log.Add(AutomationLogLevel.Information,
            $"STOCK TOP-UP: {free} sale slot(s) would have been left empty; added {accepted.Length} preferred or " +
            $"high-liquidity deal(s) at the {config.ProcurementFillRoiPercent:N0}% fill margin. " +
            "Opportunistic stock cannot use this lower bar.");
        // Mirror the planner's landed cost, including the buyer fee, because
        // `accepted` may be a subset of the fill plan.
        var addedCost = accepted.Aggregate(0UL, (sum, o) => sum +
            o.CapitalAtRisk);
        return compared with
        {
            Orders = compared.Orders.Concat(accepted.Select(o => o with { IsFillOrder = true })).ToArray(),
            TotalCost = (uint)Math.Min(uint.MaxValue, (ulong)compared.TotalCost + addedCost),
            ExpectedProfit = (uint)Math.Min(uint.MaxValue,
                (ulong)compared.ExpectedProfit + accepted.Aggregate(0UL, (sum, o) => sum + o.ExpectedProfit)),
            SaleSlots = compared.SaleSlots + accepted.Sum(o => o.Listings),
        };
    }

    private void BeginPriorityShopping(IReadOnlyList<ProcurementMarketItem> markets)
    {
        priorityDemand = markets;
        priorityDemandAt = timeProvider.GetUtcNow();
        var config = configuration.Current;
        stockHuntRules = config.ProcurementRules.Where(MayBuy)
            .DistinctBy(x => x.ItemId)
            // The snipe block is never dropped for a thin sales week - a rare dye
            // barely trades at home yet is exactly what a far world underprices.
            // Everything else has to show the demand to earn a price check.
            .Where(rule => IsScoutBlock(rule) || HasHomeDemand(rule, markets))
            // The scan walks this order, so the block comes first on every world:
            // a trip cut short by the clock or a bad board still priced the food.
            .OrderBy(x => IsScoutBlock(x) ? 0 : 1)
            .ThenByDescending(RuleSalesPerDay)
            .ThenBy(x => x.TourPriority)
            .ThenBy(x => x.ItemName, StringComparer.OrdinalIgnoreCase).ToList();
        tripRules = stockHuntRules.ToList();
        var wait = WaitReason(manualTripRequested);
        if (stockHuntRules.Count == 0 || wait is not null)
        {
            detail = stockHuntRules.Count == 0
                ? "No recent home-world sales for the configured flips. Retainer checks and price searches will retry."
                : $"Price search finished; buying is {wait}. Retainer checks continue.";
            priorityShopping = false;
            log.Add(AutomationLogLevel.Information, detail);
            return;
        }
        if (!TryGetHomeWorld(out homeWorld) || !lifestream.IsAvailable || lifestream.IsBusy)
        {
            HaltForRetry("Wait for the home world and Lifestream before starting priority shopping.");
            return;
        }

        SeedHomePricesFromRepricing();
        PruneStaleScoutKnowledge();
        RestoreScoutKnowledge();
        if (!PrepareScoutRoute())
        {
            priorityShopping = false;
            detail = $"Price search finished; staying home because {nextTrip?.Reason ?? "no remembered world is worth a trip"}. " +
                     "Retainer checks continue.";
            return;
        }
        comparisonBuyingStarted = null;
        priorityRefreshingHome = priorityHomeRefreshAttempted = false;
        purchasedSlotsByItem.Clear();
        stockHuntWorldIndex = stockHuntRuleIndex = 0;
        successfulLiveScans = failedLiveScans = consecutiveFailedWorlds = worldSuccessfulScans = 0;
        consecutiveUnreachableWorlds = 0;
        deferredWorlds.Clear();
        priorityWorldsCompleted = 0;
        priorityDepartedAt = timeProvider.GetUtcNow();
        currentStockHuntRule = null;
        currentOrder = null;
        routeOutcome = string.Empty;
        activeRunMode = ProcurementRunMode.AutomaticPurchase;
        runAfterScan = ProcurementRunMode.None;
        stockHuntScanning = true;
        BeginTripRecord(surveyTrip ? TripKind.Survey : aimedTrip ? TripKind.Targeted : TripKind.FullCircuit,
            stockHuntWorlds.Skip(1), nextTrip?.Forecast.ExpectedProfit ?? 0m);
        ledger.ClearBagStockQueue();
        repricing.Pause("Paused for home price checks and priority shopping.");
        ownsRetainerPause = true;
        market.CloseRetainerList();
        log.Add(AutomationLogLevel.Debug,
            $"Travelling with Lifestream {lifestream.InstalledVersion?.ToString() ?? "of an unknown version"}.");
        log.Add(AutomationLogLevel.Information,
            $"PRIORITY SHOPPING: check {(homeLegItems.Count > 0 ? homeLegItems.Count : stockHuntRules.Count)} flip(s) on {homeWorld}, " +
            "then one data center at a time, starting with this character's own. " +
            (IsTargetedTrip
                ? "Only the lines the trip is for are priced. "
                : $"Check the {stockHuntRules.Count(IsScoutBlock)} snipe line(s) on every world plus " +
                  $"rotating flips, up to {config.PriorityItemsPerWorld} items per away world. " +
                  $"Compare after {config.PriorityWorldsPerTrip} worlds or {config.PriorityMinutesPerTrip} minutes; ") +
            "Aging home prices are read again before buying.");
        TravelToCurrentWorld();
    }

    /// <summary>Whether a line sold its weekly minimum at home in the last seven days.</summary>
    private bool HasHomeDemand(ProcurementRule rule, IReadOnlyList<ProcurementMarketItem> markets)
    {
        var config = configuration.Current;
        var now = timeProvider.GetUtcNow();
        return new[] { false, true }.Any(quality =>
            ResaleStockPolicy.BuyableQuality(rule, quality, config.BuyHighQualityOnly) &&
            markets.Where(m => m.ItemId == rule.ItemId).SelectMany(m => m.RecentSales)
                .Where(s => s.IsHighQuality == quality && s.PricePerUnit > 0 && s.SoldAt >= now.AddDays(-7) && s.SoldAt <= now)
                .Sum(s => (long)s.Quantity) >= Math.Max(1, rule.MinimumWeeklyUnitsSold));
    }

    private bool PriorityTripShouldReturn()
    {
        if (!priorityShopping) return false;
        if (stockHuntWorldIndex == 0)
        {
            // The home scan happens at home, so it is not time away from the
            // retainers and a flat 20 minutes is the wrong budget for it: with 51
            // flips to check it expired mid-scan, threw the prices away and started
            // over, which is why the route never left the home world. Budget it
            // against the size of the list instead.
            var homeBudget = TimeSpan.FromSeconds(Math.Max(1_200, stockHuntRules.Count * 30));
            if (timeProvider.GetUtcNow() - priorityDepartedAt < homeBudget) return false;
            if (homePrices.Count > 0)
            {
                // Prices already gathered are worth travelling on. Restarting the
                // scan from scratch would only expire again at the same point.
                log.Add(AutomationLogLevel.Warning,
                    $"Home price checks ran long; travelling with the {homePrices.Count} price(s) already gathered.");
                stockHuntRuleIndex = stockHuntRules.Count;
                FinishStockHuntWorld();
                return true;
            }
            FinishShopping("Home price checks ran long without gathering any prices. Returning to retainers.");
            return true;
        }
        var config = configuration.Current;
        // Continuous trading still scouts on its slower stocked schedule. A full
        // buffer may prevent buys, but must not turn the scheduled hunt into an
        // immediate return after the home price check.
        var roomToScout = config.ContinueShoppingWhenStocked || AvailablePurchaseSlots() > 0 ||
            !ResaleStockPolicy.BufferIsComfortable(ResaleBagSlots, ComfortableStockTarget,
                ResaleBagValue, config.ProcurementBufferValueTarget);
        // A targeted trip visits only its own few worlds, and keeps a quarter of its
        // time for buying the winners and getting home.
        var worldLimit = IsTargetedTrip ? int.MaxValue : config.PriorityWorldsPerTrip;
        var scouting = IsTargetedTrip
            ? TimeSpan.FromMinutes(Math.Max(1, config.TargetedTripMinutes) * 0.75)
            : TimeSpan.FromMinutes(config.PriorityMinutesPerTrip);
        if (roomToScout && SpendableGil() > 0 &&
            market.FreeInventorySlots > config.ProcurementInventoryReserve &&
            priorityWorldsCompleted < worldLimit &&
            timeProvider.GetUtcNow() - priorityDepartedAt < scouting)
            return false;
        SavePriorityCursor();
        FinishPriorityScouting(IsTargetedTrip
            ? "Targeted trip time limit reached; comparing what it saw."
            : surveyTrip ? "Survey limit reached; comparing what it saw."
            : "Scout checkpoint reached. The next trip resumes here.");
        return true;
    }

    /// <summary>
    /// Estimated resale value of the trading buffer, priced from the home reference.
    /// Items with no known home price contribute nothing rather than a guess.
    /// </summary>
    public ulong ResaleBagValue
    {
        get
        {
            ulong total = 0;
            foreach (var stock in CollectBagStock())
            {
                if (!homePrices.TryGetValue(stock.ItemId, out var listings)) continue;
                var reference = HomePriceReference.Summarize(
                    stock.ItemId, string.Empty, stock.IsHighQuality, listings).Reference;
                total += (ulong)reference * stock.Quantity;
            }
            return total;
        }
    }

    // A retainer pass reads the live home board for every listing it reprices, so
    // those prices are already paid for. Reuse anything inside the freshness window
    // instead of sweeping the same items again at the start of every trip.
    private void SeedHomePricesFromRepricing()
    {
        var maxAge = HomeReferenceMaxAge;
        var now = timeProvider.GetUtcNow();
        foreach (var stale in homePriceTimes.Where(x => now - x.Value > maxAge).Select(x => x.Key).ToArray())
        {
            homePrices.Remove(stale);
            homePriceTimes.Remove(stale);
        }
        var reused = 0;
        foreach (var (itemId, observed) in repricing.ObservedHomePrices)
        {
            if (now - observed.At > maxAge) continue;
            if (homePriceTimes.TryGetValue(itemId, out var have) && have >= observed.At) continue;
            if (!RepricingSnapshotAnchorsResale(itemId, observed.Listings)) continue;
            homePrices[itemId] = observed.Listings
                .Where(x => x.PricePerUnit > 0 && x.Quantity > 0)
                .Select(x => new ProcurementMarketListing(itemId, 0, x.RetainerId, homeWorld, 0,
                    x.PricePerUnit, x.Quantity, x.IsHighQuality))
                .ToArray();
            homePriceTimes[itemId] = observed.At;
            reused++;
        }
        if (reused > 0)
            log.Add(AutomationLogLevel.Information,
                $"Reused {reused} home price(s) already read during the retainer pass; those items are not re-checked.");
    }

    /// <summary>
    /// Whether a repricing snapshot can stand in for a home read. Repricing only
    /// needs the cheapest competitor, so its snapshot is usually the first page or
    /// two. The resale anchor needs more: it walks up the board until the cheaper
    /// competing stock outlasts half a day of demand, and on a shallow snapshot it
    /// runs off the end and takes the dearest row seen - an inflated quote that
    /// then counted as fresh, so the item was never read properly before buying.
    /// A snapshot holding only our own listings has no competitor at all.
    /// </summary>
    private bool RepricingSnapshotAnchorsResale(uint itemId, IReadOnlyList<MarketListing> listings)
    {
        var config = configuration.Current;
        var rule = config.ProcurementRules.FirstOrDefault(x => x.ItemId == itemId && x.Enabled && !x.LiquidateOnly);
        if (rule is null)
            return false;
        var owned = retainerListings.OwnedRetainerIds;
        foreach (var quality in new[] { false, true })
        {
            if (!ResaleStockPolicy.BuyableQuality(rule, quality, config.BuyHighQualityOnly)) continue;
            var competing = listings.Where(x => x.IsHighQuality == quality && x.PricePerUnit > 0 && x.Quantity > 0 &&
                    !owned.Contains(x.RetainerId))
                .Sum(x => (decimal)x.Quantity);
            var absorbable = decimal.Floor(HomeSalesPerDay(itemId, quality) * Economics.AnchorAbsorptionDays);
            if (competing == 0 || competing <= absorbable)
                return false;
        }
        return true;
    }

    // Use the same lifetime when skipping a home read and when permitting a buy.
    // Previously a quote was reused for 24 hours, then rejected after 30 minutes.
    private TimeSpan HomeReferenceMaxAge => TimeSpan.FromMinutes(Math.Clamp(configuration.Current.HomePriceMaxAgeMinutes, 5, 30));
    private bool HomePriceIsFresh(uint itemId) =>
        homePriceTimes.TryGetValue(itemId, out var at) &&
        timeProvider.GetUtcNow() - at <= HomeReferenceMaxAge;

    private void SavePriorityCursor()
    {
        // The cursor belongs to the full circuit; an aimed trip never moves it.
        if (!priorityShopping || aimedTrip || stockHuntWorldIndex == 0) return;
        configuration.Current.PriorityNextWorld = WorldName;
        configuration.Current.PriorityNextItem = stockHuntRuleIndex < stockHuntRules.Count
            ? stockHuntRules[stockHuntRuleIndex].ItemId : 0;
        configuration.Save();
    }

    private void ObservePriorityItem(IReadOnlyList<LivePurchaseListing> live, bool boardEmpty = false)
    {
        var rule = currentStockHuntRule!;
        var rows = live.Select(x => new ProcurementMarketListing(x.ItemId, x.ListingId, x.RetainerId,
            WorldName, 0, x.PricePerUnit, x.Quantity, x.IsHighQuality)).ToArray();
        // A board with no rows at all is the one reading that cannot be told apart
        // from a read that went wrong, and a traded line is almost never really
        // empty. Recording it as a fresh, empty home quote hid the item's resale
        // price for the whole circuit; leaving it unknown lets the pre-purchase
        // refresh read it again. A board with only a few offers is a real price and is kept.
        // Nor is a board of which not every offer arrived: the cheapest may be among the
        // missing ones, and the rest would set the resale price too high.
        var partial = market.IsListingBoardPartial(rule.ItemId);
        if (stockHuntWorldIndex == 0 && !boardEmpty && !partial)
        {
            homePrices[rule.ItemId] = rows;
            homePriceTimes[rule.ItemId] = timeProvider.GetUtcNow();
        }
        RememberLiveRead(rule.ItemId, rows, stockHuntWorldIndex == 0, boardEmpty);
        var sales = priorityDemand.FirstOrDefault(x => x.ItemId == rule.ItemId)?.RecentSales ?? [];
        var config = configuration.Current;
        var candidates = new List<ProcurementOrder>();
        var rules = ShoppingRules([rule]);
        var owned = CollectOwnedStock();
        var budget = SpendableGil();
        var slots = AvailablePurchaseSlots();
        if (HomePriceIsFresh(rule.ItemId) && homePrices.TryGetValue(rule.ItemId, out var home) && home.Length > 0)
        {
            // On the home world, a bargain must beat BOTH recorded sales and the
            // next competing listing. Never use the bargain itself as the resale
            // anchor, nor manufacture a price from our own retainers.
            foreach (var candidate in rows)
            {
                var resale = stockHuntWorldIndex == 0
                    ? home.Where(x => x.ListingId != candidate.ListingId).ToArray() : home;
                var plan = planner.BuildPlan(new(
                    [new(rule.ItemId, rule.ItemName, [candidate], sales)], rules,
                    budget, slots,
                    Math.Max(0, (int)market.FreeInventorySlots - config.ProcurementInventoryReserve),
                    config.ProcurementMinimumRoiPercent, config.ProcurementMinimumProfitPerUnit,
                    HomeWorld: homeWorld, OwnedRetainerIds: retainerListings.OwnedRetainerIds,
                    OwnedStock: owned, MaximumWeeklySalesSharePercent: config.ProcurementWeeklySalesSharePercent,
                    HighQualityOnly: config.BuyHighQualityOnly, ResaleListings: resale,
                    Portfolio: config.PortfolioGates, PortfolioCapacitySlots: PortfolioCapacitySlots(),
                    MarketTaxPercent: config.Fees.MarketTaxPercent,
                    Economics: Economics,
                    NonPreferredGilBudget: NonPreferredSpendableGil(),
                    NonPreferredSaleSlots: OrdinaryPurchaseSlots()));
                candidates.AddRange(plan.Orders);
            }
        }
        var order = candidates.OrderBy(x => PortfolioPolicy.Rank(x.Tier))
            .ThenByDescending(x => x.ExpectedProfit).ThenBy(x => x.PricePerUnit).FirstOrDefault();
        if (stockHuntWorldIndex > 0)
        {
            scoutListings.RemoveAll(x => x.WorldName == WorldName && x.ItemId == rule.ItemId);
            scoutListings.AddRange(rows);
            // An empty board does not count as knowing this world's price: stamped,
            // it kept the world off the next 24 hours of circuits for this item.
            if (boardEmpty) scoutObservedAt.Remove((WorldName, rule.ItemId));
            else scoutObservedAt[(WorldName, rule.ItemId)] = timeProvider.GetUtcNow();
        }
        foreach (var quality in new[] { false, true })
        {
            if (!ResaleStockPolicy.BuyableQuality(rule, quality, config.BuyHighQualityOnly)) continue;
            var qualified = rows.Where(x => x.IsHighQuality == quality && !retainerListings.OwnedRetainerIds.Contains(x.RetainerId)).ToArray();
            var decision = order is not null && order.IsHighQuality == quality
                ? $"{order.Tier.ToString().ToUpperInvariant()}. Save for comparison after scouting: x{order.Quantity} at {order.PricePerUnit:N0}; " +
                  $"resale {order.TargetSalePrice:N0}, ceiling {order.MaximumAcceptableUnitPrice:N0}, landed cost {order.CapitalAtRisk:N0}, " +
                  $"expected profit {order.ExpectedProfit:N0} ({order.NetRoiPercent:N1}% net ROI), " +
                  $"{order.ExpectedGilPerDay:N0} gil/day, coverage {order.InventoryCoverageDays:N1}d -> {order.CoverageDaysAfterPurchase:N1}d, " +
                  $"estimated turnover {order.EstimatedDaysToSell:N2} days."
                : stockHuntWorldIndex == 0 && boardEmpty
                    ? "The board came back empty; the home price stays unknown and is read again before buying."
                : stockHuntWorldIndex == 0 && partial && !HomePriceIsFresh(rule.ItemId)
                    ? "Not all offers on the board arrived, so this look gives no home price."
                : !HomePriceIsFresh(rule.ItemId) ? "Saved for comparison after refreshing the home resale price."
                : homePrices.GetValueOrDefault(rule.ItemId)?.Length is not > 0 ? "No confirmed home resale listings; skip buying."
                : boardEmpty ? "The board came back empty; this world is checked again next circuit."
                : "No deal passes home sales, ROI, portfolio quality, demand, budget and stock limits.";
            observations.Add(new(timeProvider.GetUtcNow(), WorldName, rule.ItemName, quality,
                qualified.Length, qualified.Sum(x => (long)x.Quantity), qualified.Select(x => x.PricePerUnit).DefaultIfEmpty().Min(), decision));
            if (observations.Count > 300) observations.RemoveAt(0);
            var observed = observations[^1];
            log.Add(AutomationLogLevel.Information,
                $"PRICE CHECK {observed.At:O} {WorldName}: {rule.ItemName} {(quality ? "HQ" : "NQ")}: " +
                $"{observed.Listings} listings / {observed.Units} units, lowest {observed.Lowest:N0}. " +
                $"Home sales {HomeSalesPerDay(rule.ItemId, quality):N1} units/day. {decision}");
        }
        // Nothing is bought here. Every observation goes into the end-of-circuit
        // comparison, so capital is committed once, against the whole field.
        AdvanceStockHuntRule();
    }
}
