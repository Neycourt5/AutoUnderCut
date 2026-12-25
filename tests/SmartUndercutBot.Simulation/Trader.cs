using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Simulation;

/// <summary>What the home board and its sales showed at one moment.</summary>
internal sealed record HomeReading(
    double At, uint Paid, uint Lowest, uint DepthFloor, decimal UnitsPerDay, IReadOnlyList<HomeSale> WeekSales,
    IReadOnlyList<(uint Price, uint Units, bool Ours, long Id)> Board)
{
#if !V77
    /// <summary>The sizes bought this week, worked out once.</summary>
    public PurchaseSize[] Sizes { get; } = ListingSizePolicy.CountSizes(WeekSales.TakeLast(SalesVelocityPolicy.HistoryEntries).Select(x => x.Units));
#endif
}

internal enum TripKind { Targeted, Survey, FullCircuit }

/// <param name="Stops">Worlds in visiting order with the lines to read there.</param>
/// <param name="HomeLines">Lines read on the home board before leaving.</param>
internal sealed record PlannedTrip(
    TripKind Kind, IReadOnlyList<(int World, int[] Lines)> Stops, int[] HomeLines, decimal ExpectedProfit);

internal sealed class Position
{
    /// <summary>Units owned, on sale and in the bags.</summary>
    public uint Units { get; set; }
    public uint InBags { get; set; }
    public double Cost { get; set; }
    public double UnitCost => Units == 0 ? 0 : Cost / Units;
}

/// <summary>
/// The bot: lists, reprices, decides about trips and buys, with nothing to go on but what
/// it could have read by then. Prices, purchases and trips are decided by the plugin's own
/// code; this class only carries them out and keeps the accounts.
/// </summary>
internal sealed class Trader
{
    public int SaleSlots => Settings.SaleSlots;
    private const int BagSlots = 110;
    private const uint TravelReserve = 5_000;
    private const double ReadMinutes = 0.1;
    /// <summary>One more lot of a board that is loaded already: 0.8 seconds on 25 December 2026.</summary>
    private const double SweepMinutes = 0.8 / 60;

    private readonly Scenario scenario;
    private readonly ulong seed;
    private readonly Decisions decisions;
    private readonly PricingStrategyService pricing = new();
    private readonly double?[] belowCostSince;
    private readonly (long Version, double At)[] priced;
    private readonly double[,] liveReads;
    private readonly HashSet<long> knownGone = [];
    // What is remembered of a board only changes with a new report, a visit or a lot found gone.
    private readonly ((double SeenAt, bool Live, IReadOnlyList<Offer> Rows)? Memory, double Until)[,] known;
    private readonly (long Version, double At)[] looked;
    private double clock;
    private double lastScan = double.NegativeInfinity;
    private long nothingWorthIt = -1;
    private long pendingGil;
    private bool travelling;

    public Trader(Scenario scenario, World world, Settings settings, ulong seed)
    {
        this.scenario = scenario;
        this.seed = seed;
        World = world;
        Settings = settings;
        var lines = world.Lines.Count;
        Positions = Enumerable.Range(0, lines).Select(_ => new Position()).ToArray();
        CostRules = Enumerable.Range(0, lines).Select(_ => new PricingRule { UndercutAmount = Math.Max(1, settings.Undercut), Mode = settings.Undercut == 0 ? PricingMode.MatchLowest : PricingMode.Undercut }).ToArray();
        belowCostSince = new double?[lines];
        priced = new (long, double)[lines];
        liveReads = new double[lines, World.Names.Length];
        for (var i = 0; i < lines; i++)
            for (var w = 0; w < World.Names.Length; w++)
                liveReads[i, w] = double.NegativeInfinity;
        known = new ((double, bool, IReadOnlyList<Offer>)?, double)[lines, World.Names.Length];
        looked = new (long, double)[lines];
        Readings = new HomeReading?[lines];
        TripReadings = new HomeReading?[lines];
        ListedMinutes = new double[lines];
        OwnSales = Enumerable.Range(0, lines).Select(_ => new List<HomeSale>()).ToArray();
        SoldBefore = world.Lines.Select(x => scenario.History.FirstOrDefault(y => x.Name.Contains(y.Line, StringComparison.Ordinal))).ToArray();
        decisions = new(this);
        Results = new(world, scenario);
    }

    public World World { get; }
    public Settings Settings { get; }
    public Results Results { get; }
    public long Gil { get; private set; }
    public Position[] Positions { get; }
    public PricingRule[] CostRules { get; }
    public List<OwnListing> Listings { get; } = [];
    /// <summary>The home market as of the last half-hourly look.</summary>
    public HomeReading?[] Readings { get; }
    /// <summary>The home boards read before the last trip.</summary>
    public HomeReading?[] TripReadings { get; }
    public double[] ListedMinutes { get; }
    /// <summary>Goes up with every purchase, listing, sale and look at a market, so that nothing is worked out twice in between.</summary>
    public long Changes { get; private set; }
    public List<HomeSale>[] OwnSales { get; }
    public SoldBefore?[] SoldBefore { get; }
    public double LastFullCircuit { get; private set; } = double.NegativeInfinity;
    public uint SpendableGil => (uint)Math.Clamp(Gil - TravelReserve, 0, uint.MaxValue);
    public int FreeSaleSlots => SaleSlots - Listings.Count;
    /// <summary>At the retainers, where listings go up and prices follow the market.</summary>
    public bool AtHome => Online && !travelling;
    public bool HasAmpleStock => decisions.HasAmpleStock;
    public double DaysHeld(int line) => decisions.DaysHeld(line);
    public IEnumerable<(int Line, uint Units, bool WholeListing)> UnlistableUnits() => decisions.UnlistableUnits();
    public int FreeInventorySlots => BagSlots - Positions.Sum(x => (int)((x.InBags + 98) / 99));

    public Results Run()
    {
        while (World.Now < World.Start)
            World.Step();
        World.Sold = OnSold;
        Open();
        while (World.Now < World.End)
        {
            clock = World.Now;
            if (Online)
            {
                Gil += pendingGil;
                pendingGil = 0;
                if (World.Now >= lastScan + Settings.ScanMinutes)
                    LookAtTheMarkets();
                Reprice();
                ListStock();
                Shop();
            }
            if (World.Now < World.End)
                Pass();
        }
        Gil += pendingGil;
        pendingGil = 0;
        Results.Close(this);
        return Results;
    }

    private bool Online => (World.Hour(World.Now) - (scenario.OnlineFrom ?? 24 - scenario.HoursOnline) + 24) % 24 < scenario.HoursOnline;

    /// <summary>The rows remembered of another world's board, and when they were seen.</summary>
    public (double SeenAt, bool Live, IReadOnlyList<Offer> Rows)? Known(int line, int world)
    {
        ref var kept = ref known[line, world];
        if (lastScan < kept.Until)
            return kept.Memory;
        var report = World.LastReport(line, world, lastScan) ?? double.NegativeInfinity;
        var live = liveReads[line, world];
        var at = Math.Max(report, live);
        kept = (double.IsNegativeInfinity(at) ? null : (at, live >= report, World.OffersAt(line, world, at)
            .Where(x => !Decisions.ForgetsWhatIsGone || !knownGone.Contains(x.Id)).Take(20).ToArray()), World.NextReport(line, world, lastScan));
        return kept.Memory;
    }

    private void Forget(int line, int world, Offer offer)
    {
        knownGone.Add(offer.Id);
        known[line, world].Until = double.NegativeInfinity;
    }

    private readonly Dictionary<(int Line, int World), List<double>> visits = [];

    /// <summary>Whether the trader itself read this board between two moments.</summary>
    public bool SawBetween(int line, int world, double from, double to) =>
        visits.TryGetValue((line, world), out var times) && times.Any(x => x >= from && x < to);

    public HomeReading Read(int line)
    {
        var board = World.Board(line).Take(100).Select(x => (x.Price, x.Units, Ours: x.Own is not null, x.Id)).ToArray();
        var week = World.Sales(line).Where(x => World.Now - x.At < 7 * 24 * 60).ToArray();
        var perDay = Decisions.UnitsPerDay(week, World.Now);
        var theirs = board.Where(x => !x.Ours).ToArray();
        return new(World.Now, Median(week.Select(x => x.Price)), theirs.Length == 0 ? 0 : theirs[0].Price,
            theirs.Length == 0 ? 0 : HomePriceReference.DepthAdjustedLowest(theirs.Select(x => new ProcurementMarketListing(
                World.Lines[line].ItemId, (ulong)x.Id, 0, World.Home, 0, x.Price, x.Units, World.Lines[line].HighQuality)).ToArray(), perDay, 0.5m),
            perDay, week, board);
    }

    public static uint Median(IEnumerable<uint> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted.Length % 2 == 1 ? sorted[sorted.Length / 2]
            : (uint)(((ulong)sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2);
    }

    // ---- at home -----------------------------------------------------------------

    private void Open()
    {
        Gil = scenario.Gil;
        foreach (var start in scenario.Stock)
        {
            var line = World.Lines.Select((x, i) => (x, i)).First(x => x.x.Name.Contains(start.Line, StringComparison.Ordinal)).i;
            var units = (uint)(start.Listings * start.UnitsEach + start.InBags);
            var cost = World.Lines[line].Price * start.CostShare * units;
            PositionCostPolicy.RecordPurchase(CostRules[line], Positions[line].Units, units, (ulong)cost, true, decisions.Fees);
            Positions[line].Units += units;
            Positions[line].InBags += units;
            Positions[line].Cost += cost;
            for (var n = 0; n < start.Listings && Listings.Count < SaleSlots; n++)
                Put(line, (uint)start.UnitsEach, World.Board(line).Count == 0 ? (uint)World.Fair(line) : World.Board(line)[0].Price);
        }
        Results.Open(this);
        LookAtTheMarkets();
    }

    private void LookAtTheMarkets()
    {
        lastScan = World.Now;
        for (var i = 0; i < Readings.Length; i++)
        {
            // On a quiet market the same board and the same sales give the same reading. Where
            // the list of sales is cut off, the days it covers count too, so it is worked out again.
            if (Readings[i] is { WeekSales.Count: < 250 } last && looked[i].Version == World.Version(i) &&
                (last.WeekSales.Count == 0 || World.Now - last.WeekSales[0].At < 7 * 24 * 60))
                Readings[i] = last with { At = World.Now };
            else
                Readings[i] = Read(i);
            looked[i] = (World.Version(i), World.Now);
        }
        Changes++;
        decisions.LookForSlowGoods();
        Changes++;
    }

    private void Reprice()
    {
        foreach (var group in Listings.GroupBy(x => x.Line).ToArray())
        {
            var line = group.Key;
            // Nothing on this board moved, so the answer is the same as last time. The
            // hourly look is for the clock on stock that sits below its cost.
            if (priced[line].Version == World.Version(line) && World.Now - priced[line].At < 60)
                continue;
            foreach (var listing in group)
                if (Decide(line, listing.Units, listing.Price) is { } price && price != listing.Price)
                    World.Reprice(listing, price);
            priced[line] = (World.Version(line), World.Now);
        }
    }

    private uint? Decide(int line, uint units, uint current)
    {
        var spec = World.Lines[line];
        var recent = Median(World.Sales(line).TakeLast(20).Select(x => x.Price));
        var market = new MarketSnapshot(spec.ItemId, Moment(World.Now), World.Board(line).Take(100).Select(x => new MarketListing(
                x.Price, x.Units, spec.HighQuality, null, x.Own is null ? 1_000UL + (ulong)x.Id : 1, (ulong)x.Id)).ToArray(),
            recent == 0 ? null : recent,
            HistoricalMedianHighQuality: spec.HighQuality && recent > 0 ? recent : null,
            HistoricalMedianNormalQuality: !spec.HighQuality && recent > 0 ? recent : null,
            AbsorbableUnits: (Readings[line]?.UnitsPerDay ?? 0) * (decimal)Settings.WaitHours / 24);
        var decision = pricing.Evaluate(new(
            new(1, "R", 0, spec.ItemId, spec.Name, units, current, spec.HighQuality), market, CostRules[line], OwnRetainers,
            decisions.Fees, new(TimeSpan.FromHours(decisions.HoursBeforeALoss(line)), Settings.StuckLossPercent),
            belowCostSince[line] is { } since ? Moment(since) : null, Moment(World.Now),
            PriceRaisePolicy.Default with { MedianCapPercent = Settings.RaiseCapPercent }));
        if (decision.Kind is not (PriceDecisionKind.InvalidData or PriceDecisionKind.NoMarketData))
            belowCostSince[line] = decision.MarketBelowCost ? belowCostSince[line] ?? World.Now : null;
        return decision.ShouldUpdate ? decision.TargetPrice : null;
    }

    public static readonly IReadOnlySet<ulong> OwnRetainers = new HashSet<ulong> { 1 };
    private static readonly DateTimeOffset Epoch = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static DateTimeOffset Moment(double minutes) => Epoch.AddMinutes(minutes);

    private void ListStock()
    {
        while (Listings.Count < SaleSlots && decisions.NextListing() is var (line, units) && units > 0)
        {
            var asked = Readings[line] is { } reading ? Math.Max(reading.Paid, reading.Lowest) : (uint)World.Lines[line].Price;
            Put(line, units, Decide(line, units, Math.Max(1, asked)) ?? Math.Max(1, asked));
        }
    }

    private void Put(int line, uint units, uint price)
    {
        var listing = new OwnListing(line, price, units, World.Now);
        Listings.Add(listing);
        Positions[line].InBags -= units;
        World.Put(listing);
        Changes++;
    }

    private void OnSold(HomeSale sale, OwnListing listing)
    {
        Listings.Remove(listing);
        Changes++;
        var gross = (long)sale.Price * sale.Units;
        var net = gross - (long)Math.Floor(gross * scenario.SellerFeePercent / 100m);
        var position = Positions[listing.Line];
        var cost = position.UnitCost * sale.Units;
        position.Cost -= cost;
        position.Units -= sale.Units;
        pendingGil += net;
        OwnSales[listing.Line].Add(sale);
        PositionCostPolicy.RecordSale(CostRules[listing.Line], sale.Units);
        if (position.Units == 0)
            belowCostSince[listing.Line] = null;
        Results.Sold(listing, sale, net, cost);
    }

    /// <summary>Five minutes pass, wherever the character is.</summary>
    private void Pass()
    {
        var lines = Listings.Select(x => x.Line).Distinct().ToArray();
        foreach (var line in lines)
            ListedMinutes[line] += World.StepMinutes;
        Results.Pass(this, pendingGil);
        var from = World.Now;
        World.Step();
        foreach (var line in lines)
        {
            var sales = World.Sales(line).Reverse().TakeWhile(x => x.At >= from).ToArray();
            Results.Seen(line, sales.Length, sales.Count(x => x.Ours));
        }
    }

    // ---- away --------------------------------------------------------------------

    private void Shop()
    {
        // Nothing has changed since it last found no trip worth its time.
        if (nothingWorthIt == Changes || !decisions.TimeToLeave())
            return;
        if (decisions.NextTrip() is not { } trip)
        {
            nothingWorthIt = Changes;
            return;
        }
        decisions.Left();
        travelling = true;
        var bought = Travel(trip);
        travelling = false;
        decisions.CameHome(bought);
    }

    private int Travel(PlannedTrip trip)
    {
        var left = World.Now;
        var (open, stocked) = (FreeSaleSlots, HasAmpleStock);
        clock = left;
        if (trip.Kind == TripKind.FullCircuit || trip.Kind == TripKind.Survey)
            LastFullCircuit = World.Now;
        Spend(trip.HomeLines.Length * ReadMinutes);
        foreach (var line in trip.HomeLines)
            TripReadings[line] = Read(line);
        Changes++;
        if (decisions.Reconsider(trip) is not { } route)
        {
            Results.Stayed(clock - left);
            return 0;
        }

        var seen = new Dictionary<(int Line, int World), IReadOnlyList<Offer>>();
        var home = Array.IndexOf(World.Names, World.Home);
        var at = home;
        var visited = new HashSet<int>();
        foreach (var (world, lines) in route.Stops)
        {
            if (!Hop(ref at, world))
                continue;
            visited.Add(world);
            foreach (var line in lines)
            {
                Spend(ReadMinutes);
                liveReads[line, world] = clock;
                known[line, world].Until = double.NegativeInfinity;
                (visits.TryGetValue((line, world), out var times) ? times : visits[(line, world)] = []).Add(clock);
                var up = World.OffersAt(line, world, clock).ToArray();
                seen[(line, world)] = up;
                if (Known(line, world) is { } remembered)
                    foreach (var row in remembered.Rows.Where(x => !x.IsUp(clock)))
                        Forget(line, world, row);
            }
        }

        var orders = decisions.Purchases(seen);
        var byWorld = orders.GroupBy(x => x.WorldName).ToDictionary(x => x.Key, x => x.ToArray());
        var bought = new List<Purchase>();
        var gone = 0;
        var stops = decisions.BuyingOrder(byWorld, World.Names[at]).ToArray();
        for (var stop = 0; stop < stops.Length; stop++)
        {
            var here = byWorld[stops[stop]];
            var world = Array.IndexOf(World.Names, stops[stop]);
            if (!here.Any(x => decisions.IsStillWanted(x, 1)) || at != world && !Hop(ref at, world))
                continue;
            visited.Add(world);
            foreach (var order in here.Where(x => decisions.IsStillWanted(x, x.Quantity)))
            {
                Spend(ReadMinutes);
                var line = LineOf(order);
                Take(order, line, world, seen[(line, world)].First(x => (ulong)x.Id == order.ListingId), pastThePlan: false);
            }
            foreach (var planned in here.GroupBy(x => x.ItemId).Select(x => x.ToArray()))
                while (decisions.NextPastThePlan(planned, stops.Skip(stop + 1).SelectMany(x => byWorld[x]),
                    World.OffersAt(LineOf(planned[0]), world, clock).ToArray()) is { } next)
                {
                    Spend(SweepMinutes);
                    var line = LineOf(next);
                    Take(next, line, world, World.AllOffers(line, world).First(x => (ulong)x.Id == next.ListingId), pastThePlan: true);
                }
        }
        if (at != home)
            Spend(HopTime(at, home));
        Results.Trip(new(route.Kind, left, clock - left, visited, bought, gone, open, stocked, Gil + pendingGil));
        return bought.Count;

        int LineOf(ProcurementOrder order) => World.Lines.Select((x, i) => (x, i)).First(x => x.x.ItemId == order.ItemId).i;

        void Take(ProcurementOrder order, int line, int world, Offer offer, bool pastThePlan)
        {
            Forget(line, world, offer);
            var cost = (long)FeeModel.Default.LandedCost(offer.Price, offer.Units);
            if (!offer.IsUp(clock) || cost > Gil - TravelReserve)
            {
                gone++;
                return;
            }
            bought.Add(new(line, world, offer.Units, cost, (double)order.ExpectedProfit / cost * 100, DaysHeld(line)) { PastThePlan = pastThePlan });
            offer.BoughtAt = clock;
            Gil -= cost;
            PositionCostPolicy.RecordPurchase(CostRules[line], Positions[line].Units, offer.Units, (ulong)cost, true, decisions.Fees);
            if (Positions[line].InBags == 0)
                decisions.FirstStackOf(line);
            Positions[line].Units += offer.Units;
            Positions[line].InBags += offer.Units;
            Positions[line].Cost += cost;
            Changes++;
        }
    }

    private bool Hop(ref int at, int world)
    {
        if (Luck.Uniform(Luck.Key(seed, 40, (long)World.Now, world)) < scenario.TravelFailure)
        {
            Spend(4);
            return false;
        }
        Spend(HopTime(at, world));
        at = world;
        return true;
    }

    private double HopTime(int from, int to) => from / 8 == to / 8 ? scenario.Hops.Near
        : World.IsEuropean(from) == World.IsEuropean(to) ? scenario.Hops.Far : scenario.Hops.Overseas;

    private void Spend(double minutes)
    {
        clock += minutes;
        while (World.Now + World.StepMinutes <= clock && World.Now < World.End)
            Pass();
    }
}
