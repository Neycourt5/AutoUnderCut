using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>What was seen of one line on one world, and when.</summary>
public sealed record RememberedOffers(
    uint ItemId,
    bool IsHighQuality,
    string World,
    DateTimeOffset SeenAt,
    IReadOnlyList<RememberedListing> Rows);

/// <summary>What a trip may be, and what it has to be worth.</summary>
/// <param name="MaximumWorlds">The most away worlds one trip visits.</param>
/// <param name="MinimumWorldProfit">Expected profit that makes one more world worth the stop.</param>
/// <param name="MinimumTripProfit">Expected profit that makes leaving the retainers worth it at all.</param>
/// <param name="WorldsWithSpares">A shorter trip takes spare worlds along until it has this many.</param>
public sealed record TripLimits(
    int MaximumWorlds, decimal MinimumWorldProfit, decimal MinimumTripProfit, int WorldsWithSpares = 1);

/// <summary>One world of a trip: what it is expected to earn and the lines it is visited for.</summary>
public sealed record TripStop(
    string World,
    decimal ExpectedProfit,
    ulong Cost,
    int Lots,
    IReadOnlyList<uint> Items,
    DateTimeOffset OldestReading);

/// <param name="BestKnownProfit">What everything remembered would earn, before weak worlds are left out.</param>
public sealed record TripForecast(IReadOnlyList<TripStop> Stops, decimal BestKnownProfit, bool IsWorthwhile)
{
    public static TripForecast Nothing { get; } = new([], 0m, false);

    /// <summary>
    /// Worlds that hold what would be bought instead if a planned lot turned out to be
    /// gone. A stop on the way costs a minute; coming home short costs the whole lot. What
    /// they hold is not counted in the profit, because normally it is not needed.
    /// </summary>
    public IReadOnlyList<TripStop> Spares { get; init; } = [];

    /// <summary>
    /// The planned stock already takes every open slot or nearly all the gil, so knowing
    /// more prices would not buy more.
    /// </summary>
    public bool IsFull { get; init; }

    public IEnumerable<TripStop> Worlds => Stops.Concat(Spares);
    public decimal ExpectedProfit => Stops.Sum(x => x.ExpectedProfit);
    public ulong Cost => Stops.Aggregate(0UL, (sum, x) => sum + x.Cost);
}

/// <summary>
/// Which worlds a trip should visit, and whether it is worth leaving for at all.
///
/// The remembered prices go through the same planner that decides the purchases, with
/// the gil, the open slots, the stock already held and every margin rule applied. So a
/// world only counts for what would really be bought there: a trip is never sent for
/// stock the buying rules then refuse, and depth beyond what the trip can use adds
/// nothing. Prices age, so each lot counts for the chance that it is still there.
/// </summary>
public static class TripPlanner
{
    /// <summary>
    /// How long until half of the bargains seen on a board are gone. Of the profit in reach
    /// on 109 markets in December 2026, 87% was still there an hour later, 80% after two
    /// hours and 67% after four. Only used to weigh evidence of different ages; every
    /// purchase still reads the live board.
    /// </summary>
    public static readonly TimeSpan BargainHalfLife = TimeSpan.FromHours(6);

    // Dropping the weakest worlds frees gil and demand for the ones that stay, so the
    // basket is planned again. It settles after a pass or two.
    private const int MaximumPasses = 4;

    // Worlds per data center, in the order the world list is written.
    private const int DataCenterSize = 8;

    // Measured over the 264 hops and 3,779 item reads in the recorded September trips.
    private static readonly TimeSpan HopInsideDataCenter = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan HopBetweenDataCenters = TimeSpan.FromSeconds(136);
    private static readonly TimeSpan ItemRead = TimeSpan.FromSeconds(6);

    /// <summary>The chance that a bargain seen this long ago can still be bought.</summary>
    public static decimal StillThere(TimeSpan age) => age <= TimeSpan.Zero
        ? 1m
        : (decimal)Math.Pow(0.5, age / BargainHalfLife);

    /// <param name="limits">
    /// The limits the purchase itself will be held to. Its markets are ignored; the
    /// lines and offers take their place.
    /// </param>
    /// <param name="lines">What each line resells for at home. Their listings are ignored.</param>
    public static TripForecast Forecast(
        IProcurementPlannerService planner,
        ProcurementPlanRequest limits,
        IReadOnlyList<RememberedMarket> lines,
        IReadOnlyList<RememberedOffers> offers,
        TripLimits trip,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(planner);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(offers);
        ArgumentNullException.ThrowIfNull(trip);

        // Remembered rows often carry no listing id of their own. Number them, so two
        // rows at one price are two lots to the planner. The numbers never leave here.
        var seen = new Dictionary<ulong, DateTimeOffset>();
        var rows = new Dictionary<(uint, bool), List<ProcurementMarketListing>>();
        var resale = lines.ToDictionary(x => (x.ItemId, x.IsHighQuality), x => x.ResalePrice);
        foreach (var offer in offers)
        {
            if (!resale.TryGetValue((offer.ItemId, offer.IsHighQuality), out var price))
                continue;
            if (!rows.TryGetValue((offer.ItemId, offer.IsHighQuality), out var list))
                rows[(offer.ItemId, offer.IsHighQuality)] = list = [];
            foreach (var row in offer.Rows)
            {
                // Most of what is remembered costs more than it sells for at home.
                if (row.PricePerUnit >= price)
                    continue;
                var id = (ulong)seen.Count + 1;
                seen[id] = offer.SeenAt;
                list.Add(new(offer.ItemId, id, 0, offer.World, 0, row.PricePerUnit, row.Quantity, offer.IsHighQuality));
            }
        }

        (ProcurementPlan Plan, TripStop[] Worlds) PlanOver(Func<string, bool> mayVisit)
        {
            var plan = planner.BuildRememberedPlan(limits, lines
                .Where(x => rows.ContainsKey((x.ItemId, x.IsHighQuality)))
                .Select(x => x with
                {
                    Listings = rows[(x.ItemId, x.IsHighQuality)].Where(row => mayVisit(row.WorldName)).ToArray(),
                })
                .ToArray(), explain: false);
            return (plan, plan.Orders.GroupBy(x => x.WorldName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new TripStop(g.Key,
                    g.Sum(x => x.ExpectedProfit * StillThere(now - seen[x.ListingId])),
                    g.Aggregate(0UL, (sum, x) => sum + x.CapitalAtRisk),
                    g.Count(),
                    g.GroupBy(x => x.ItemId).OrderByDescending(x => x.Sum(y => (decimal)y.ExpectedProfit))
                        .Select(x => x.Key).ToArray(),
                    g.Min(x => seen[x.ListingId])))
                .OrderByDescending(x => x.ExpectedProfit)
                .ThenBy(x => x.World, StringComparer.OrdinalIgnoreCase)
                .ToArray());
        }

        var most = Math.Max(1, trip.MaximumWorlds);
        var stops = Array.Empty<TripStop>();
        var chosen = (HashSet<string>?)null;
        var plan = ProcurementPlan.Empty;
        var best = 0m;
        for (var pass = 0; pass < MaximumPasses; pass++)
        {
            (plan, var worlds) = PlanOver(world => chosen is null || chosen.Contains(world));
            if (pass == 0)
                best = worlds.Sum(x => x.ExpectedProfit);
            stops = worlds.Where(x => x.ExpectedProfit >= trip.MinimumWorldProfit).Take(most).ToArray();
            if (stops.Length == worlds.Length || stops.Length == 0)
                break;
            chosen = stops.Select(x => x.World).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        if (stops.Length == 0)
            return new([], best, false);

        // Where the trip would go if none of the chosen worlds existed.
        var missing = Math.Min(most, trip.WorldsWithSpares) - stops.Length;
        var spares = missing <= 0 ? [] : PlanOver(world => !stops.Any(x => x.World.Equals(world, StringComparison.OrdinalIgnoreCase)))
            .Worlds.Where(x => x.ExpectedProfit >= trip.MinimumWorldProfit).Take(missing).ToArray();
        return new(stops, best, stops.Sum(x => x.ExpectedProfit) >= trip.MinimumTripProfit)
        {
            Spares = spares,
            IsFull = plan.SaleSlots >= limits.FreeSaleSlots || plan.TotalCost >= limits.GilBudget * 0.9m,
        };
    }

    /// <summary>
    /// The order to buy in: finish the data center we are standing in, then the others by
    /// what they are worth, and the home one last because the way back leads through it.
    /// Crossing between data centers takes three times as long as a hop inside one, and
    /// buying strictly by profit crossed back and forth.
    /// </summary>
    public static IReadOnlyList<string> BuyingOrder(
        IReadOnlyDictionary<string, decimal> profits, string current, string home, IReadOnlyList<string> worlds)
    {
        ArgumentNullException.ThrowIfNull(profits);
        ArgumentNullException.ThrowIfNull(worlds);
        var here = DataCenterOf(current, worlds);
        var back = DataCenterOf(home, worlds);
        return profits.GroupBy(x => DataCenterOf(x.Key, worlds))
            .OrderByDescending(g => g.Key == here)
            .ThenBy(g => g.Key == back)
            .ThenByDescending(g => g.Sum(x => x.Value))
            .SelectMany(g => g.OrderByDescending(x => x.Key.Equals(current, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
            .Select(x => x.Key).ToArray();
    }

    /// <summary>
    /// Roughly how long a trip keeps the character away: the home prices, every hop out,
    /// the boards read, a second visit to the worlds that had something to buy, and the
    /// way back. For showing what a trip costs, not for deciding anything.
    /// </summary>
    public static TimeSpan EstimateDuration(
        IReadOnlyList<string> route, string home, IReadOnlyList<string> worlds, int homeReads, int readsPerWorld, int buyStops)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(worlds);
        var total = ItemRead * homeReads;
        var at = home;
        foreach (var world in route.Append(home))
        {
            total += DataCenterOf(world, worlds) == DataCenterOf(at, worlds) ? HopInsideDataCenter : HopBetweenDataCenters;
            if (!world.Equals(home, StringComparison.OrdinalIgnoreCase)) total += ItemRead * readsPerWorld;
            at = world;
        }
        return total + (HopInsideDataCenter + ItemRead * 3) * buyStops;
    }

    private static int DataCenterOf(string world, IReadOnlyList<string> worlds)
    {
        for (var i = 0; i < worlds.Count; i++)
            if (worlds[i].Equals(world, StringComparison.OrdinalIgnoreCase)) return i / DataCenterSize;
        return -1;
    }
}
