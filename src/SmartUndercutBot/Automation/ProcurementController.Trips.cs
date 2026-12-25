using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

public enum TripChoice
{
    /// <summary>Nothing known is worth leaving the retainers for.</summary>
    StayHome,
    /// <summary>Straight to the few worlds that hold stock worth buying.</summary>
    Targeted,
    /// <summary>The worlds whose prices nobody has reported lately, with any known target on the way.</summary>
    Survey,
    /// <summary>Every away world.</summary>
    FullCircuit,
}

/// <summary>Where the next trip would go and why, or why there is none.</summary>
public sealed record TripDecision(
    TripChoice Choice, TripForecast Forecast, IReadOnlyList<string> UnknownWorlds, string Reason);

/// <summary>
/// Which trip to make, if any.
///
/// Repricing stands still while the character is away, and stock that is not the
/// cheapest hardly sells, so a trip has to earn its time. The price memory already
/// knows most of the region: every traded line's cheapest listings every ten minutes, and
/// every board read on a trip. Those remembered offers go through the same planner that
/// decides the purchases, so a trip only leaves for stock that would then be bought.
///
/// One decision serves the scheduler, the route and the dashboard. They used to work it
/// out separately, and trips left for lots the planner then refused.
/// </summary>
public sealed partial class ProcurementController
{
    /// <summary>
    /// How old an offer may be to be bought from without being looked at again first.
    /// Older ones still say where to look.
    /// </summary>
    private static readonly TimeSpan OfferLife = TimeSpan.FromHours(6);
    private static readonly TimeSpan HomeQuoteMemory = TimeSpan.FromHours(6);
    private static readonly TimeSpan AvoidUnreadableWorld = TimeSpan.FromHours(1);

    // This trip visits only the worlds chosen for it, and leaves the full circuit's
    // saved route and cursor alone.
    private bool aimedTrip;
    // An aimed trip to worlds nobody has priced lately, not only to known stock.
    private bool surveyTrip;
    // Set by a trip the user asked for, which travels even when a scheduled trip would not.
    private bool manualTripRequested;
    private TripDecision? nextTrip;
    private DateTimeOffset nextTripAt;
    // Every line this trip may buy. The scan list shrinks to a few of them for a refresh.
    private List<ProcurementRule> tripRules = [];
    // What the home board is read for before leaving.
    private readonly HashSet<uint> homeLegItems = [];
    // Worlds that could not be reached or read, when to try them again, and whether it was
    // the game that turned the character away.
    private readonly Dictionary<string, (DateTimeOffset Until, bool Full)> avoidedWorlds = new(StringComparer.OrdinalIgnoreCase);
    private int tripsWithoutPurchase;

    /// <summary>Whether the current or last trip went straight to known stock.</summary>
    public bool IsTargetedTrip => aimedTrip && !surveyTrip;

    private bool FullCircuitDue => configuration.Current.LastFullCircuitAt is not { } last ||
        timeProvider.GetUtcNow() - last >= FullCircuitInterval;

    private TimeSpan FullCircuitInterval => TimeSpan.FromHours(Math.Max(1, configuration.Current.FullCircuitIntervalHours));

    public DateTimeOffset? NextFullCircuitAllowedAt => configuration.Current.LastFullCircuitAt + FullCircuitInterval;

    /// <summary>
    /// What the next scheduled trip would be. Worked out at most once a minute: the
    /// scheduler and the dashboard ask on every frame.
    /// </summary>
    public TripDecision NextTrip
    {
        get
        {
            var now = timeProvider.GetUtcNow();
            if (nextTrip is null || !IsActive && now - nextTripAt >= TimeSpan.FromMinutes(1))
            {
                nextTrip = DecideTrip(configuration.Current.ProcurementRules
                    .Where(MayBuy).DistinctBy(x => x.ItemId).ToArray(), manual: false);
                nextTripAt = now;
            }
            return nextTrip;
        }
    }

    /// <summary>The worlds worth visiting now, best first.</summary>
    public IReadOnlyList<TripStop> TripTargets() => NextTrip.Forecast.Stops;

    /// <summary>
    /// Why a scheduled trip is not worth starting, or null when one should go ahead. A
    /// trip the user asked for is never held by this.
    /// </summary>
    private string? TargetedTripWaitReason => configuration.Current is { TargetedTripsEnabled: true, PriorityShoppingEnabled: true } &&
        NextTrip is { Choice: TripChoice.StayHome } home ? home.Reason : null;

    private TripDecision DecideTrip(IReadOnlyList<ProcurementRule> rules, bool manual)
    {
        var config = configuration.Current;
        var now = timeProvider.GetUtcNow();
        var enough = Math.Clamp(config.TargetedTripMinimumWorlds, 1, Math.Max(1, config.TargetedTripMaximumWorlds));
        // While plenty waits in the bags, only a good trip is worth the time.
        var stocked = !manual && PlentyWaits;
        var minimum = stocked ? Math.Max(config.TargetedTripMinimumProfit, config.StockedTripMinimumProfit) : config.TargetedTripMinimumProfit;
        var forecast = ForecastTrip(rules, now, new(
            Math.Clamp(config.TargetedTripMaximumWorlds, 1, 20),
            Math.Max(1u, config.ProcurementMinimumProfitPerSaleSlot),
            minimum, enough));
        var known = forecast.Worlds.Count();
        TripDecision Aim() => new(TripChoice.Targeted, forecast, [],
            $"{forecast.Stops.Count} world(s) hold stock worth about {forecast.ExpectedProfit:N0} gil of profit");

        var due = FullCircuitDue;
        // Finding out more only helps while there is room and gil to buy more with.
        if (forecast.IsWorthwhile && (known >= enough || forecast.IsFull || !due))
            return Aim();
        // Nor is a tour that only reads prices worth it then.
        if (due && !stocked || manual && forecast.Stops.Count == 0)
        {
            var open = ShoppingWorldsFor(TryGetHomeWorld(out var home) ? home : homeWorld).Where(w => CanVisit(w, now)).ToArray();
            var unknown = config.FullCircuitReadsEveryWorld ? open : UnknownWorlds(rules, open, now);
            // Asked to go anyway with nothing unknown: read them all.
            if (unknown.Count == 0 && manual && forecast.Stops.Count == 0)
                unknown = open;
            if (unknown.Count > 0)
            {
                var visits = unknown.Union(forecast.Worlds.Select(x => x.World), StringComparer.OrdinalIgnoreCase).Count();
                return visits >= open.Length
                    ? new(TripChoice.FullCircuit, forecast, unknown,
                        $"memory knows {known} world(s) with stock worth buying, fewer than the {enough} " +
                        "a targeted trip is aimed at, so every world is read this time")
                    : new(TripChoice.Survey, forecast, unknown,
                        $"{unknown.Count} world(s) have had no price report for {FullCircuitInterval.TotalHours:N0} hours, " +
                        "and only a visit can tell what they hold");
            }
        }
        if (forecast.IsWorthwhile || manual && forecast.Stops.Count > 0)
            return Aim();

        var next = stocked ? "No world is visited just to read its prices while plenty waits in your bags"
            : due ? $"Every world's prices are under {FullCircuitInterval.TotalHours:N0} hours old, so there is nothing to go and find out"
            : $"Worlds without recent prices are read again from {NextFullCircuitAllowedAt?.LocalDateTime:t}";
        return new(TripChoice.StayHome, forecast, [], (forecast.Stops.Count > 0
            ? $"the best trip known is worth about {forecast.ExpectedProfit:N0} gil, under the " +
              $"{minimum:N0} gil a trip has to earn{(stocked ? " with so much to sell" : string.Empty)}"
            : forecast.BestKnownProfit > 0
                ? $"no single world holds more than about {forecast.BestKnownProfit:N0} gil of profit"
                : "no remembered price on any world passes the buying rules") + $". {next}");
    }

    /// <summary>What the remembered offers would earn if they were bought by today's rules.</summary>
    private TripForecast ForecastTrip(IReadOnlyList<ProcurementRule> rules, DateTimeOffset now, TripLimits limits)
    {
        var config = configuration.Current;
        var memory = priceMemory?.Invoke();
        // A market still selling cheaply when buying last stopped is evidence too, for as
        // long as nobody has looked at that board since.
        var bargains = BargainMemoryPolicy.Fresh(config.RememberedBargains, now, ScoutKnowledgeLife);
        var lines = new List<RememberedMarket>();
        var offers = new List<RememberedOffers>();
        foreach (var rule in rules)
        {
            foreach (var quality in new[] { false, true })
            {
                if (!ResaleStockPolicy.BuyableQuality(rule, quality, config.BuyHighQualityOnly) ||
                    HomeLine(memory, rule, quality, now, freshQuoteOnly: true) is not { } line)
                    continue;
                lines.Add(line);
                offers.AddRange((memory?.FreshWorlds(rule.ItemId, quality, now, ScoutKnowledgeLife) ?? [])
                    .Where(x => CanVisit(x.World, now))
                    .Select(x => new RememberedOffers(rule.ItemId, quality, CanonicalWorld(x.World), x.ObservedAt, x.Cheapest)));
                var seen = memory?.LastSeen(rule.ItemId, quality);
                offers.AddRange(bargains
                    .Where(x => x.ItemId == rule.ItemId && x.IsHighQuality == quality && CanVisit(x.WorldName, now) &&
                        !(seen?.TryGetValue(x.WorldName, out var at) == true && at >= x.ObservedAt.AddMinutes(-1)))
                    .Select(x => new RememberedOffers(rule.ItemId, quality, CanonicalWorld(x.WorldName), x.ObservedAt,
                        [new(0, 0, x.UnitPrice, (uint)Math.Min(x.UnitsBought, (uint)Math.Max(1, rule.TargetStackSize)))])));
            }
        }
        return offers.Count == 0 ? TripForecast.Nothing
            : TripPlanner.Forecast(planner, PlanLimits(rules, newTrip: true), lines, offers, limits, now);
    }

    /// <summary>
    /// The limits every plan is held to: the gil, the open slots, what is already owned
    /// and each margin rule. The forecast and the purchase share them, so a trip cannot
    /// be sent out under looser rules than the ones it then buys by.
    /// </summary>
    private ProcurementPlanRequest PlanLimits(IReadOnlyList<ProcurementRule> rules, bool newTrip = false)
    {
        var config = configuration.Current;
        return new([], ShoppingRules(rules), SpendableGil(newTrip), AvailablePurchaseSlots(),
            Math.Max(0, (int)market.FreeInventorySlots - config.ProcurementInventoryReserve),
            config.ProcurementMinimumRoiPercent, config.ProcurementMinimumProfitPerUnit,
            HomeWorld: TryGetHomeWorld(out var home) ? home : homeWorld,
            OwnedRetainerIds: retainerListings.OwnedRetainerIds,
            OwnedStock: CollectOwnedStock(), MaximumWeeklySalesSharePercent: config.ProcurementWeeklySalesSharePercent,
            HighQualityOnly: config.BuyHighQualityOnly,
            Portfolio: config.PortfolioGates, PortfolioCapacitySlots: PortfolioCapacitySlots(),
            MarketTaxPercent: config.Fees.MarketTaxPercent,
            Economics: Economics,
            NonPreferredGilBudget: NonPreferredSpendableGil(newTrip),
            NonPreferredSaleSlots: OrdinaryPurchaseSlots(),
            GoodDealsNeedNoRoom: config.ContinueShoppingWhenStocked);
    }

    /// <summary>
    /// What a line resells for, worked out the way the purchase plan will: the lower of
    /// what buyers paid this week and one gil under the stock our units would queue
    /// behind. Null when nothing sold in a week or no home price is known, because the
    /// plan would refuse the line as well.
    /// </summary>
    /// <param name="freshQuoteOnly">False takes the last live quote however old it is.</param>
    private RememberedMarket? HomeLine(PriceMemory? memory, ProcurementRule rule, bool quality, DateTimeOffset now,
        bool freshQuoteOnly)
    {
        var remembered = memory?.LatestHome(rule.ItemId, quality, now, HomeQuoteMemory);
        // The sales list loaded for the last trip goes stale between trips; memory does not.
        var sales = now - priorityDemandAt > TimeSpan.FromHours(1) && remembered is not null ? []
            : priorityDemand.FirstOrDefault(x => x.ItemId == rule.ItemId)?.RecentSales
                .Where(x => x.IsHighQuality == quality && x.PricePerUnit > 0 && x.Quantity > 0 &&
                            x.SoldAt >= now.AddDays(-7) && x.SoldAt <= now).ToArray() ?? [];
        var perDay = sales.Length > 0 || remembered is null ? HomeSalesPerDay(rule.ItemId, quality) : remembered.UnitsPerDay;
        var paid = sales.Length > 0 ? Median(sales.Select(x => x.PricePerUnit)) : remembered?.MedianSalePrice ?? 0;
        if (paid == 0)
            return null;
        uint Floor(IEnumerable<ProcurementMarketListing> rows) => HomePriceReference.DepthAdjustedLowest(rows.Where(x =>
            x.IsHighQuality == quality && x.PricePerUnit > 0 && x.Quantity > 0 &&
            !retainerListings.OwnedRetainerIds.Contains(x.RetainerId)).ToArray(), perDay, Economics.AnchorAbsorptionDays);
        var asked = homePrices.TryGetValue(rule.ItemId, out var board) && (!freshQuoteOnly || HomePriceIsFresh(rule.ItemId))
            ? Floor(board)
            : remembered is not null ? remembered.DepthFloor > 0 ? remembered.DepthFloor : remembered.LowestCompetitor
            // Without a memory of its own, what was downloaded for this trip will do.
            : now - priorityDemandAt <= TimeSpan.FromHours(1)
                ? Floor(priorityDemand.FirstOrDefault(x => x.ItemId == rule.ItemId)?.Listings
                    .Where(x => x.WorldName.Equals(homeWorld, StringComparison.OrdinalIgnoreCase)) ?? [])
            : 0;
        if (asked <= 1)
            return null;
        var week = sales.Length > 0 ? sales.Length
            : remembered is null ? 0 : remembered.WeekSales > 0 ? remembered.WeekSales : (int)(remembered.SalesPerDay * 7m);
        return new(rule.ItemId, rule.ItemName, quality, Math.Min(paid, asked - 1), perDay, week >= 3, [],
            sales.Length > 0 ? sales.Aggregate(0UL, (sum, x) => sum + x.Quantity) : remembered?.WeekUnits ?? 0);
    }

    private bool CanVisit(string world, DateTimeOffset now)
    {
        // Asked before any trip has resolved the home world, so resolve it here: the home
        // board's own rows must never look like an away bargain.
        var home = TryGetHomeWorld(out var resolved) ? resolved : homeWorld;
        return !world.Equals(home, StringComparison.OrdinalIgnoreCase) &&
            IsShoppingWorld(world, home) && ProcurementTravelPolicy.CanShopOnWorld(world) &&
            !(avoidedWorlds.TryGetValue(world, out var left) && left.Until > now);
    }

    private string CanonicalWorld(string world) => worlds.Canonical(world) ?? world;

    /// <summary>
    /// Worlds where most of the traded lines have not been priced for a circuit's length,
    /// by anyone. Most of the region is reported by other players within the hour, so
    /// reading every board again found out little and took an hour and a half.
    /// </summary>
    private IReadOnlyList<string> UnknownWorlds(
        IReadOnlyList<ProcurementRule> rules, IReadOnlyList<string> open, DateTimeOffset now)
    {
        if (priceMemory?.Invoke() is not { } memory)
            return open;
        var known = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lines = 0;
        // Slow goods are only ever looked for where one is known to be cheap.
        foreach (var rule in rules.Where(x => !x.Steady))
            foreach (var quality in new[] { false, true })
            {
                if (!ResaleStockPolicy.BuyableQuality(rule, quality, configuration.Current.BuyHighQualityOnly))
                    continue;
                lines++;
                foreach (var (world, at) in memory.LastSeen(rule.ItemId, quality))
                    if (now - at <= FullCircuitInterval)
                        known[world] = known.GetValueOrDefault(world) + 1;
            }
        return open.Where(x => known.GetValueOrDefault(x) * 2 < lines).ToArray();
    }

    /// <summary>
    /// Lay out a targeted trip or a survey: home first, then the chosen worlds, own data
    /// center first and each one finished before the next.
    ///
    /// A target is priced for the lines that made it one, the lines checked everywhere
    /// and its cached hints, and nothing else. A surveyed world gets the full list. The
    /// full circuit's saved route and cursor are left exactly as they were.
    /// </summary>
    private void PrepareAimedRoute(TripDecision decision)
    {
        var config = configuration.Current;
        var stops = decision.Forecast.Worlds.ToDictionary(x => x.World, StringComparer.OrdinalIgnoreCase);
        var scores = stops.Keys.Union(decision.UnknownWorlds, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x, x => stops.GetValueOrDefault(x)?.ExpectedProfit ?? 0m, StringComparer.OrdinalIgnoreCase);
        var ordered = ShoppingScoutPolicy.BuildRoute(ShoppingWorldsFor(homeWorld), homeWorld, scores, directory: worlds)
            .Where(scores.ContainsKey).ToArray();
        aimedTrip = true;
        surveyTrip = decision.Choice == TripChoice.Survey;
        var hints = RouteHints();
        var remembered = BargainMemoryPolicy.Fresh(config.RememberedBargains, timeProvider.GetUtcNow(), ScoutKnowledgeLife);
        var everywhere = tripRules.Where(IsScoutBlock).Select(x => x.ItemId).ToArray();
        var others = surveyTrip ? tripRules.Where(x => !IsScoutBlock(x) && !x.Steady).Select(x => x.ItemId).ToArray() : [];
        var limit = Math.Max(1, config.PriorityItemsPerWorld);
        scoutItems.Clear();
        for (var i = 0; i < ordered.Length; i++)
        {
            var world = ordered[i];
            var evidence = (stops.GetValueOrDefault(world)?.Items ?? [])
                .Concat(BargainMemoryPolicy.RevisitItems(remembered, world));
            var hinted = hints.Where(x => x.Hint.WorldName.Equals(world, StringComparison.OrdinalIgnoreCase) && x.Score > 0)
                .OrderByDescending(x => x.Score).Select(x => x.Hint.ItemId).Distinct().Take(Math.Max(1, limit / 4));
            scoutItems[world] = ShoppingScoutPolicy
                .SelectWorldItems(everywhere, others, evidence, hinted, i, limit).ToHashSet();
        }
        // A world whose every line is already known needs no visit to be compared.
        stockHuntWorlds = [homeWorld, .. ordered.Where(w => scoutItems[w].Any(item => !ScoutKnowledgeIsFresh(w, item)))];
        homeLegItems.Clear();
        homeLegItems.UnionWith(surveyTrip ? everywhere : scoutItems.Values.SelectMany(x => x));
    }

    private void LogAimedTrip(TripDecision decision)
    {
        var away = stockHuntWorlds.Skip(1).ToArray();
        if (decision.Choice == TripChoice.Survey)
        {
            log.Add(AutomationLogLevel.Information,
                $"SURVEY: {decision.Reason}. Reading {away.Length} world(s): {string.Join(", ", away)}. " +
                "The other worlds' prices are known, so they are not visited.");
            return;
        }
        var time = TripPlanner.EstimateDuration(away, homeWorld, worlds, homeLegItems.Count,
            scoutItems.Values.Select(x => x.Count).DefaultIfEmpty().Max(), decision.Forecast.Stops.Count);
        log.Add(AutomationLogLevel.Information,
            $"TARGETED TRIP: {decision.Reason}: " + string.Join(", ", decision.Forecast.Stops.Select(x =>
                $"{x.World} (~{x.ExpectedProfit:N0} gil, {x.Lots} lot(s))")) +
            (decision.Forecast.Spares.Count > 0
                ? $"; {string.Join(" and ", decision.Forecast.Spares.Select(x => x.World))} as a spare in case something is gone"
                : string.Empty) +
            $". It should take about {Math.Max(1, time.TotalMinutes):N0} minutes.");
    }

    /// <summary>
    /// The home prices just read may have moved since the trip was chosen. Look once more
    /// before leaving: drop the worlds that no longer pay, and stay when none do.
    /// </summary>
    private bool StillWorthLeaving()
    {
        if (!aimedTrip || surveyTrip)
            return true;
        var decision = DecideTrip(tripRules, manualTripRequested);
        if (decision.Forecast.Stops.Count == 0 || !manualTripRequested && !decision.Forecast.IsWorthwhile)
        {
            FinishShopping("STAYING HOME: at the home prices just read the trip would no longer pay. " +
                           "Undercutting carries on.");
            return false;
        }
        if (!decision.Forecast.Worlds.Select(x => x.World).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(scoutItems.Keys))
        {
            PrepareAimedRoute(decision with { Choice = TripChoice.Targeted, UnknownWorlds = [] });
            log.Add(AutomationLogLevel.Information,
                "ROUTE CHANGED by the home prices just read: " + string.Join(", ", stockHuntWorlds.Skip(1)) + ".");
        }
        return true;
    }

    /// <summary>
    /// What a unit of this line goes for at home, from the best source at hand; zero when unknown. Never more
    /// than it sells for: a trip is chosen with that price, and with a dearer one read from the board
    /// before leaving its listings came out smaller, and one lot of 99 made two instead of one.
    /// </summary>
    public uint KnownUnitPrice(uint itemId, bool highQuality)
    {
        var home = priceMemory?.Invoke().LatestHome(itemId, highQuality, timeProvider.GetUtcNow(), TimeSpan.FromDays(1));
        if (homePrices.TryGetValue(itemId, out var listings) && listings.Length > 0 &&
            HomePriceReference.Summarize(itemId, string.Empty, highQuality, listings).Reference is > 0 and var live)
            return home is { MedianSalePrice: > 0 } ? Math.Min(live, home.MedianSalePrice) : live;
        if (home is not null)
            return home.MedianSalePrice > 0 ? Math.Min(home.MedianSalePrice, Math.Max(1, home.LowestCompetitor)) : home.LowestCompetitor;
        return configuration.Current.GetEffectiveRule(itemId).CostBasis;
    }

    /// <summary>
    /// How long to leave it after a trip that bought nothing. The forecast should not send
    /// another one for the same stock, but if it keeps being wrong, being wrong less often
    /// costs less. Full circuits alone keep their fixed rhythm: each covers other worlds.
    /// </summary>
    private TimeSpan ShoppingInterval => TimeSpan.FromMinutes(Math.Max(1, configuration.Current.ProcurementIntervalMinutes) *
        (!configuration.Current.TargetedTripsEnabled ? 1
            : tripsWithoutPurchase switch { 0 => 1, 1 => 3, 2 => 6, _ => 12 }));
}
