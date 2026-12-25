using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Simulation;

/// <summary>
/// The choices the plugin's controllers make, on top of the Core library they share: which
/// limits a plan gets, whether to leave and where to, and what goes into a free slot. The
/// controllers themselves need the game, so their rules are repeated here. Parts marked
/// V77 repeat that release's and are only used when built against its Core.
/// </summary>
internal sealed class Decisions
{
#if V77
    public const string Version = "1.0.0.77";
    public const double ScanMinutes = 30;
    /// <summary>Whether lots bought or found gone are struck from memory at once.</summary>
    public const bool ForgetsWhatIsGone = false;
    /// <summary>It knew no slow goods.</summary>
    public const decimal SteadyPercent = 0;
    private const int SalesAskedFor = 100;
#else
    public const string Version = "current";
    public const double ScanMinutes = 10;
    public const bool ForgetsWhatIsGone = true;
    public const decimal SteadyPercent = 25;
    private const int SalesAskedFor = SalesVelocityPolicy.HistoryEntries;
#endif
    private const int ReadsPerWorld = 14;
    private static readonly DateTimeOffset Epoch = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly PortfolioGates Gates = new(75m, 10m, 25_000);
    private readonly Trader trader;
    private readonly ProcurementPlannerService planner = new();
    private readonly ProcurementRule[] rules;
    private readonly Dictionary<uint, int> lineOf;
    private readonly List<int> bagOrder = [];

    public Decisions(Trader trader)
    {
        this.trader = trader;
        rules = trader.World.Lines.Select(RuleFor).ToArray();
        lineOf = rules.Select((x, i) => (x.ItemId, i)).ToDictionary(x => x.ItemId, x => x.i);
#if !V77
        judged = new SteadyGood?[rules.Length];
        sizedRules = new ProcurementRule?[rules.Length];
        dealtIn = trader.World.Lines.Select(x => !x.Slow).ToArray();
#endif
        bagOrder.AddRange(Enumerable.Range(0, rules.Length));
    }

    private World World => trader.World;
    private Settings Settings => trader.Settings;

#if V77
    // The planner of that release reads the clock itself, so simulated moments are laid
    // out around the real one.
    private DateTimeOffset Moment(double minutes) => DateTimeOffset.UtcNow.AddMinutes(minutes - World.Now);
#else
    private static DateTimeOffset Moment(double minutes) => Epoch.AddMinutes(minutes);
#endif

    /// <summary>
    /// v1.0.0.77 always planned with 5%. Now the retainers' real rate is used once their
    /// sales have proved it, which takes about a day.
    /// </summary>
    public FeeModel Fees =>
#if V77
        FeeModel.Default;
#else
        World.Now < World.Start + 24 * 60 && !World.Scenario.FeeKnown ? FeeModel.Default : new(World.Scenario.SellerFeePercent);
#endif

    private static ProcurementRule RuleFor(LineSpec line)
    {
        var pinned = ResaleStockPolicy.IsCuratedConsumable(line.Name);
        var rule = new ProcurementRule
        {
            ItemId = line.ItemId, ItemName = line.Name, AllowHighQuality = line.HighQuality, RequireHighQuality = line.HighQuality,
            Consumable = line.Consumable, PreferredStock = pinned, ListFromBags = true, BagReserveQuantity = 0,
            TargetStackSize = 99, ListingStackSize = ResaleStockPolicy.DecidedListingSize(line.Name),
            MaximumSaleSlots = pinned ? 8 : 1, MinimumWeeklyUnitsSold = 20,
            AlwaysScout = line.Name is "General-purpose Jet Black Dye" or "General-purpose Pure White Dye",
        };
        if (line.Kind is LineKind.Dye or LineKind.Materia)
        {
            rule.MaximumSaleSlots = line.Kind == LineKind.Dye ? 2 : 1;
            rule.MinimumWeeklyUnitsSold = 50;
#if V77
            rule.TargetStackSize = 20;
#else
            rule.ListByValue = true;
#endif
        }
#if !V77
        else if (line.Kind == LineKind.Reagent)
            rule.ListByValue = true;
        rule.Steady = line.Slow;
#endif
        return rule;
    }

    // ---- slow goods --------------------------------------------------------------

#if V77
    private static bool IsSlow(int line) => false;
    private static bool MayBuy(int line) => true;
    public void LookForSlowGoods() { }
    public double HoursBeforeALoss(int line) => Settings.StuckHours;
#else
    private const int MostSlowLines = 60;
    private readonly SteadyGood?[] judged;
    private readonly ProcurementRule?[] sizedRules;
    private readonly bool[] dealtIn;
    private double lastJudged = double.NegativeInfinity;
    private double lastOffers = double.NegativeInfinity;

    private bool IsSlow(int line) => rules[line].Steady;

    private bool MayBuy(int line) => !rules[line].Steady || dealtIn[line] && !rules[line].LiquidateOnly &&
        rules[line].PlanPriceAt is { } at && Moment(World.Now) - at < SteadyGoodsPolicy.GoodFor;

    public double HoursBeforeALoss(int line) => IsSlow(line) ? Math.Max(Settings.StuckHours, SteadyGoodsPolicy.HoursBeforeALoss) : Settings.StuckHours;

    /// <summary>
    /// What the plugin does in the background: judge every slow market once a day, and once an
    /// hour deal in the best of those that are cheap somewhere.
    /// </summary>
    public void LookForSlowGoods()
    {
        if (Settings.SteadyPercent <= 0 || World.Now < lastOffers + 60)
            return;
        lastOffers = World.Now;
        var slow = Enumerable.Range(0, rules.Length).Where(IsSlow).ToArray();
        if (World.Now >= lastJudged + 24 * 60)
        {
            lastJudged = World.Now;
            foreach (var i in slow)
            {
                // Every sale is another buyer's here, so that check never says no.
                var verdict = SteadyGoodsPolicy.Judge(World.Sales(i).Select((x, n) =>
                    new Core.Services.HomeSale(x.Price, x.Units, Moment(x.At), $"{n}")).ToArray(), World.Lines[i].Stack, Moment(World.Now));
                judged[i] = verdict.IsSteady ? new(rules[i].ItemId, rules[i].ItemName, false, World.Lines[i].Stack, false, string.Empty,
                    verdict.Market!, Moment(World.Now)) : null;
            }
        }
        var gil = SteadyGoodsPolicy.GilLeft(trader.SpendableGil, SteadyGates);
        var wanted = slow.Where(i => judged[i] is not null).Select(i => (Line: i, Price: CheapestElsewhere(i))).Where(x => x.Price > 0)
            .Select(x => (x.Line, Offer: new SteadyOffer(judged[x.Line]!, x.Price, string.Empty, SteadyGoodsPolicy.GilPerDay(
                judged[x.Line]!, x.Price, Fees, Settings.RoiPercent, Settings.AssumedSharePercent / 100m))))
            .Where(x => x.Offer.GilPerDay > 0 && x.Offer.GilPerDay >= SteadyGoodsPolicy.MinimumGilPerDay(Settings.LotProfit))
            .OrderByDescending(x => x.Offer.CostOfOne(Fees) <= gil).ThenByDescending(x => x.Offer.GilPerDay)
            .Take(MostSlowLines).Select(x => x.Line).ToHashSet();
        foreach (var i in slow)
        {
            dealtIn[i] = wanted.Contains(i) || dealtIn[i] && trader.Positions[i].Units > 0;
            rules[i].LiquidateOnly = dealtIn[i] && judged[i] is null;
            sizedRules[i] = null;
            if (!dealtIn[i] || judged[i] is not { } good)
                continue;
            rules[i].PlanPrice = good.Market.PlanPrice;
            rules[i].PlanPriceAt = good.JudgedAt;
            rules[i].TargetStackSize = good.StackSize;
            rules[i].ListingStackSize = Math.Clamp(good.Market.ListingUnits, 1, good.StackSize);
            rules[i].ListByValue = true;
            rules[i].MinimumWeeklyUnitsSold = 0;
        }
    }

    private uint CheapestElsewhere(int line)
    {
        var cheapest = 0u;
        for (var w = 0; w < World.Names.Length; w++)
            if (World.Names[w] != World.Home && trader.Known(line, w) is { Rows: [var first, ..] } && (cheapest == 0 || first.Price < cheapest))
                cheapest = first.Price;
        return cheapest;
    }

    private PortfolioGates SteadyGates => Gates with
    {
        MinimumProfitPerSaleSlot = Settings.LotProfit, SteadyMaximumPercent = Settings.SteadyPercent,
        StockCost = (ulong)trader.Positions.Sum(x => x.Cost), SteadyCost = (ulong)trader.Positions.Where((_, i) => IsSlow(i)).Sum(x => x.Cost),
    };
#endif

    // ---- the market as the plugin reads it ---------------------------------------

    /// <summary>Units a day, worked out from as many sales as each version asks Universalis for.</summary>
    public static decimal UnitsPerDay(IReadOnlyList<HomeSale> week, double now)
    {
        // Universalis divides whatever it returned by the whole week.
        var returned = week.TakeLast(SalesAskedFor).ToArray();
        var reported = returned.Sum(x => (decimal)x.Units) / 7m;
#if V77
        return reported;
#else
        return SalesVelocityPolicy.Measured(reported, returned.Select(x => new ProcurementSale(x.Price, x.Units, true, Epoch.AddMinutes(x.At))).ToArray(),
            true, SalesAskedFor, Epoch.AddMinutes(now)) ?? 0m;
#endif
    }

    private HomeReading? Latest(int line) => trader.TripReadings[line] is { } trip && World.Now - trip.At <= 30 &&
        !(trader.Readings[line]?.At > trip.At) ? trip : trader.Readings[line];

    private uint KnownPrice(int line) => Latest(line) is { } home && home.Paid > 0
        ? Math.Min(home.Paid, Math.Max(1, home.Lowest)) : trader.CostRules[line].CostBasis;

    private bool HasHomeDemand(int line) =>
        MayBuy(line) && Latest(line)?.WeekSales.TakeLast(SalesAskedFor).Sum(x => (long)x.Units) >= rules[line].MinimumWeeklyUnitsSold;

    private (double At, long Changes, ProcurementEconomicPolicy Policy)? economics;

    private ProcurementEconomicPolicy Economics
    {
        get
        {
            if (economics is not { } known || known.At != World.Now || known.Changes != trader.Changes)
                economics = known = (World.Now, trader.Changes, WorkOutEconomics());
            return known.Policy;
        }
    }

    private ProcurementEconomicPolicy WorkOutEconomics()
    {
        var shares = new Dictionary<(uint, bool), decimal>();
        var assumed = Settings.AssumedSharePercent / 100m;
        for (var i = 0; i < rules.Length; i++)
        {
            if (Latest(i) is not { } home || !MayBuy(i) && trader.Positions[i].Units == 0)
                continue;
            var own = trader.OwnSales[i];
#if V77
            var measured = CaptureShareEstimator.Measure(own.Select(x => new RetainerSale(Moment(x.At), rules[i].ItemId, World.Lines[i].HighQuality,
                    x.Units, (ulong)x.Price * x.Units, 1)).ToArray(), [new(Moment(World.Start), Moment(World.Now))],
                rules[i].ItemId, World.Lines[i].HighQuality, home.UnitsPerDay, Moment(World.Now)) ?? assumed;
#else
            var size = ListingUnits(i, KnownPrice(i));
            var expected = ListingSizePolicy.ExpectedShare(rules[i], Purchases(home), size, assumed);
            var before = trader.SoldBefore[i];
            var days = (decimal)(trader.ListedMinutes[i] / (24 * 60) + (before?.Days ?? 0));
            var measured = CaptureShareEstimator.Estimate(new(own.Count + (before?.Sales ?? 0),
                    own.Aggregate((ulong)(before?.Units ?? 0), (sum, x) => sum + x.Units), days, days),
                home.UnitsPerDay, (uint)size, expected) ?? expected;
#endif
            if (measured != assumed)
                shares[(rules[i].ItemId, World.Lines[i].HighQuality)] = measured;
        }
        return new(Settings.CoverageDays, Settings.SecondaryCoverageDays, 0.5m, 1m, 10m, 150_000,
            Settings.FoodRoiPercent, Settings.RoiPercent, Settings.RoiPercent, Settings.LowValueRoiPercent, Settings.FoodRoiPercent,
            EmergencyMaximumSlotsPerItem: Settings.MostListingsPerItem, AnchorAbsorptionDays: 0.5m, BulkPreferredPurchases: true,
            CaptureShare: assumed, MeasuredCaptureShares: shares
#if !V77
            , QuickSaleRoiPercent: Settings.QuickSaleRoiPercent, QuickSaleDays: Settings.QuickSaleDays
#endif
            );
    }

#if !V77
    private static PurchaseSize[] Purchases(HomeReading home) => home.Sizes;

    private (double At, long Changes, uint Value)? listingValue;

    private uint ListingValue
    {
        get
        {
            if (Settings.ListingValue > 0)
                return Settings.ListingValue;
            if (listingValue is { } known && known.At == World.Now && known.Changes == trader.Changes)
                return known.Value;
            var value = 0m;
            for (var i = 0; i < rules.Length; i++)
                if (trader.Positions[i].Units > 0)
                    value += (decimal)KnownPrice(i) * trader.Positions[i].Units;
            listingValue = (World.Now, trader.Changes, ListingSizePolicy.TargetValue(value, Settings.SaleSlots));
            return listingValue.Value.Value;
        }
    }

    private int ListingUnits(int line, uint price) => ListingSizePolicy.Units(rules[line], rules[line].ItemName, price, ListingValue,
        Latest(line) is { } home ? ListingSizePolicy.LargestWanted(Purchases(home), 7m) : 0);
#else
    private int ListingUnits(int line, uint price) => ResaleStockPolicy.ListingQuantity(rules[line], rules[line].ItemName, price);
#endif

    // ---- slots and gil -----------------------------------------------------------

    private uint Spare(int line)
    {
        var kept = rules[line].PreferredStock ? Settings.KeptBack : 0;
        return trader.Positions[line].InBags > kept ? trader.Positions[line].InBags - kept : 0;
    }

    /// <summary>Days until everything owned of a line is sold, as the planner reckons it.</summary>
    public double DaysHeld(int line)
    {
        var perDay = (Latest(line)?.UnitsPerDay ?? 0) * Economics.CaptureShareFor(rules[line].ItemId, World.Lines[line].HighQuality);
        return trader.Positions[line].Units == 0 ? 0 : perDay <= 0 ? 99 : Math.Min(99, trader.Positions[line].Units / (double)perDay);
    }

    /// <summary>What lies in the bags of items that have as many listings up as they may.</summary>
    public IEnumerable<(int Line, uint Units, bool WholeListing)> UnlistableUnits() => trader.Listings.GroupBy(x => x.Line)
        .Where(x => Spare(x.Key) > 0 && x.Count() >= (IsSlow(x.Key) ? 1 : Settings.MostListingsPerItem))
        .Select(x => (x.Key, Spare(x.Key), Spare(x.Key) >= ListingUnits(x.Key, KnownPrice(x.Key))));

    private IReadOnlyList<StockExposure> InBags()
    {
        var stock = new List<StockExposure>();
        var economics = (ProcurementEconomicPolicy?)null;
        for (var i = 0; i < rules.Length; i++)
        {
            // Slow goods that are only sold off still take a listing once they go up.
            if (Spare(i) is not (> 0 and var units) || rules[i].LiquidateOnly && !IsSlow(i))
                continue;
            var high = World.Lines[i].HighQuality;
#if V77
            var size = ResaleStockPolicy.ListingSize(rules[i], rules[i].ItemName);
            var slots = (int)((units + size - 1) / size);
#else
            var size = ListingUnits(i, KnownPrice(i));
            var slots = ListingSizePolicy.Count(units, size);
#endif
            if (!rules[i].PreferredStock)
            {
                economics ??= Economics;
                slots = Math.Min(slots, Math.Min(Settings.MostListingsPerItem, Math.Max(rules[i].MaximumSaleSlots,
                    InventoryCoveragePolicy.DemandJustifiedSlots((Latest(i)?.UnitsPerDay ?? 0) * economics.CaptureShareFor(rules[i].ItemId, high),
                        Settings.CoverageDays, size, Settings.MostListingsPerItem))));
            }
            stock.Add(new(rules[i].ItemId, high, units, slots));
        }
        return stock;
    }

    private IEnumerable<StockExposure> Listed() => trader.Listings.Select(x =>
        new StockExposure(rules[x.Line].ItemId, World.Lines[x.Line].HighQuality, x.Units, 1));

    private int Spares => ResaleStockPolicy.ComfortableBagTarget(Settings.SaleSlots);

    private int PinnedWanted(IReadOnlyList<StockExposure> bags)
    {
        bool Pinned(uint item) => rules[Line(item)].PreferredStock;
        return AdaptiveShoppingPolicy.PreferredRestockSlots(Settings.SaleSlots,
            Listed().Count(x => Pinned(x.ItemId)), bags.Where(x => Pinned(x.ItemId)).Sum(x => x.SaleSlots), 75m);
    }

    /// <summary>Full retainers with replacements ready: deals are then only looked for once an hour.</summary>
    public bool HasAmpleStock
    {
        get
        {
            if (trader.FreeSaleSlots > 0)
                return false;
            var bags = InBags();
            return PinnedWanted(bags) == 0 && bags.Where(x => !IsSlow(Line(x.ItemId))).Sum(x => x.SaleSlots) >= Math.Max(1, (Spares + 1) / 2);
        }
    }

    private int OrdinarySlots(IReadOnlyList<StockExposure> bags)
    {
        var free = trader.FreeSaleSlots;
#if V77
        var held = bags.Sum(x => x.SaleSlots);
        var ready = held;
#else
        var listed = trader.Listings.GroupBy(x => rules[x.Line].ItemId).ToDictionary(x => x.Key, x => x.Count());
        int Listable(IEnumerable<StockExposure> stock) => stock.Sum(x => Math.Min(x.SaleSlots,
            Math.Max(0, (IsSlow(Line(x.ItemId)) ? 1 : Settings.MostListingsPerItem) - listed.GetValueOrDefault(x.ItemId))));
        // Slow goods take their open slots, and are no spare stock for the others.
        free = Math.Max(0, free - Listable(bags.Where(x => IsSlow(Line(x.ItemId)))));
        bags = bags.Where(x => !IsSlow(Line(x.ItemId))).ToArray();
        var held = bags.Sum(x => x.SaleSlots);
        var ready = Listable(bags);
#endif
        return free > ready ? free - ready
            : Math.Min(Math.Max(0, free + Spares - held), Math.Max(0, trader.FreeInventorySlots - 5));
    }

    private uint OrdinaryGil(IReadOnlyList<StockExposure> bags)
    {
        var ordinary = bags.Where(x => !rules[Line(x.ItemId)].PreferredStock).ToArray();
        if (trader.FreeSaleSlots > ordinary.Sum(x => x.SaleSlots))
            return trader.SpendableGil;
        var cost = ordinary.Where(x => !IsSlow(Line(x.ItemId))).Aggregate(0UL, (sum, x) => sum + (ulong)x.Quantity * trader.CostRules[Line(x.ItemId)].CostBasis);
        return Math.Min(trader.SpendableGil, ResaleStockPolicy.BufferSpendableGil(trader.SpendableGil, cost, 20m));
    }

    private int Line(uint item) => lineOf[item];

    private ProcurementRule[] SizedRules() => rules.Select((rule, i) => (rule, i)).Where(x => MayBuy(x.i)).Select(x =>
    {
        var (rule, i) = x;
#if V77
        return rule;
#else
        var price = KnownPrice(i);
        if (price == 0 || rule.ListingStackSize <= 0 && !rule.ListByValue)
            return rule;
        // The planner only reads its rules, so one copy serves until the size or the rule changes.
        var units = ListingUnits(i, price);
        if (sizedRules[i] is { } before && before.MarketListingUnits == units)
            return before;
        var sized = rule.Clone();
        sized.MarketListingUnits = units;
        return sizedRules[i] = sized;
#endif
    }).ToArray();

    private ProcurementPlanRequest Limits(IReadOnlyList<ProcurementMarketItem> markets, IReadOnlyList<ProcurementMarketListing>? home)
    {
        var bags = InBags();
        var ordinary = OrdinarySlots(bags);
        return new(markets, SizedRules(), trader.SpendableGil,
            Math.Min(Math.Max(ordinary, Spares), Math.Max(0, trader.FreeInventorySlots - 5)), Math.Max(0, trader.FreeInventorySlots - 5),
            Settings.RoiPercent, 100, Fees.MarketTaxPercent, Fees.BuyerFeePercent, World.Home, Trader.OwnRetainers,
            Listed().Concat(bags).Select(x => x with { Tier = TierOf(x) }).ToArray(), 25m, true, home,
#if V77
            Gates with { MinimumProfitPerSaleSlot = Settings.LotProfit },
#else
            SteadyGates,
#endif
            Settings.SaleSlots, Economics, OrdinaryGil(bags), ordinary)
#if !V77
            { Now = Moment(World.Now) }
#endif
            ;
    }

    private PortfolioTier TierOf(StockExposure stock) =>
#if !V77
        IsSlow(Line(stock.ItemId)) ? PortfolioTier.Steady :
#endif
        rules[Line(stock.ItemId)].PreferredStock ? PortfolioTier.Core : PortfolioTier.Secondary;

    // ---- trips -------------------------------------------------------------------

#if V77
    /// <summary>
    /// v1.0.0.77: every world whose remembered rows clear the margin bar for one lot's
    /// worth of profit is a target, whatever is already owned and however little gil is left.
    /// </summary>
    private (int World, decimal Profit, HashSet<int> Lines)[] Targets()
    {
        var found = new Dictionary<int, (decimal Profit, HashSet<int> Lines)>();
        var economics = Economics;
        for (var i = 0; i < rules.Length; i++)
        {
            if (!HasHomeDemand(i))
                continue;
            // The home prices of the last trip count for as long as there is nothing newer
            // from another trip.
            var reference = trader.TripReadings[i] is { Board.Count: > 0 } trip
                ? HomePriceReference.Summarize(rules[i].ItemId, string.Empty, World.Lines[i].HighQuality, HomeRows(i, trip).Where(x => x.RetainerId != 1).ToArray()).Reference
                : 0;
            if (reference == 0)
                reference = trader.Readings[i] is { } home ? Math.Min(home.Paid == 0 ? uint.MaxValue : home.Paid, home.Lowest == 0 ? uint.MaxValue : home.Lowest) : 0;
            if (reference is 0 or uint.MaxValue)
                continue;
            var stack = (uint)rules[i].TargetStackSize;
            var required = PortfolioPolicy.RequiredRoiPercent(economics, rules[i].PreferredStock || rules[i].Consumable,
                Latest(i)?.UnitsPerDay ?? 0, (ulong)reference * stack);
            var net = (decimal)Fees.NetUnitProceeds(reference);
            for (var w = 0; w < World.Names.Length; w++)
            {
                if (World.Names[w] == World.Home || trader.Known(i, w) is not { } known ||
                    World.Now - known.SeenAt > (known.Live ? 24 * 60 : 3 * 60))
                    continue;
                var units = 0UL;
                var profit = 0m;
                foreach (var row in known.Rows)
                {
                    var landed = (decimal)Fees.LandedUnitCost(row.Price);
                    if (landed <= 0 || units >= stack * 4UL || (net - landed) / landed * 100m < required)
                        break;
                    var take = Math.Min(row.Units, stack * 4UL - units);
                    units += take;
                    profit += (net - landed) * take;
                }
                if (profit <= 0)
                    continue;
                var entry = found.TryGetValue(w, out var have) ? have : (0m, []);
                entry.Item2.Add(i);
                found[w] = (entry.Item1 + profit, entry.Item2);
            }
        }
        return found.Where(x => x.Value.Profit >= Settings.LotProfit).OrderByDescending(x => x.Value.Profit).ThenBy(x => x.Key)
            .Take(Settings.TripMaximumWorlds).Select(x => (x.Key, x.Value.Profit, x.Value.Lines)).ToArray();
    }

    public PlannedTrip? NextTrip()
    {
        var targets = Targets();
        var due = World.Now - trader.LastFullCircuit >= Settings.FullCircuitHours * 60;
        if (targets.Length == 0 && !due)
            return null;
        var home = Enumerable.Range(0, rules.Length).Where(HasHomeDemand).ToArray();
        var always = home.Where(i => rules[i].PreferredStock || rules[i].AlwaysScout).Select(i => rules[i].ItemId).ToArray();
        var others = home.Where(i => !(rules[i].PreferredStock || rules[i].AlwaysScout)).Select(i => rules[i].ItemId).ToArray();
        var aimed = targets.Length >= Settings.TripMinimumWorlds || targets.Length > 0 && !due;
        var scores = aimed ? targets.ToDictionary(x => World.Names[x.World], x => x.Profit)
            : World.Names.Where(x => x != World.Home).ToDictionary(x => x, x => targets.FirstOrDefault(t => World.Names[t.World] == x).Profit);
        var route = ShoppingScoutPolicy.BuildRoute(World.Names, World.Home, scores).Where(scores.ContainsKey).ToArray();
        return new(aimed ? TripKind.Targeted : TripKind.FullCircuit, route.Select((world, n) => (Array.IndexOf(World.Names, world),
            ShoppingScoutPolicy.SelectWorldItems(always, others,
                targets.Where(t => World.Names[t.World] == world).SelectMany(t => t.Lines).Select(i => rules[i].ItemId), [], n, ReadsPerWorld)
                .Select(Line).ToArray())).ToArray(), home, targets.Sum(x => x.Profit));
    }

    public PlannedTrip? Reconsider(PlannedTrip trip) => trip;

    public IEnumerable<string> BuyingOrder(IReadOnlyDictionary<string, ProcurementOrder[]> orders, string from) =>
        orders.OrderByDescending(x => x.Value.Sum(y => (long)y.ExpectedProfit)).Select(x => x.Key);

    public double Patience(int emptyTrips) => 1;
#else
    private TripForecast Forecast()
    {
        var lines = new List<RememberedMarket>();
        var offers = new List<RememberedOffers>();
        for (var i = 0; i < rules.Length; i++)
        {
            if (!MayBuy(i) || Latest(i) is not { Paid: > 0, DepthFloor: > 1 } home)
                continue;
            var high = World.Lines[i].HighQuality;
            lines.Add(new(rules[i].ItemId, rules[i].ItemName, high, Math.Min(home.Paid, home.DepthFloor - 1), home.UnitsPerDay,
                home.WeekSales.Count >= 3, [], home.WeekSales.Aggregate(0UL, (sum, x) => sum + x.Units)));
            for (var w = 0; w < World.Names.Length; w++)
                if (World.Names[w] != World.Home && trader.Known(i, w) is { } known && World.Now - known.SeenAt <= 24 * 60 && known.Rows.Count > 0)
                    offers.Add(new(rules[i].ItemId, high, World.Names[w], Moment(known.SeenAt),
                        known.Rows.Select(x => new RememberedListing((ulong)x.Id, 0, x.Price, x.Units)).ToArray()));
        }
        if (offers.Count == 0)
            return TripForecast.Nothing;
        var limits = Limits([], null);
        var forecast = TripPlanner.Forecast(planner, limits, lines, offers,
            new(Settings.TripMaximumWorlds, Settings.LotProfit, Settings.TripMinimumProfit, Settings.TripMinimumWorlds), Moment(World.Now));
        if (trader.Results.PassedOver is not null)
            Explain(limits, lines, forecast);
        return forecast;
    }

    /// <summary>Notes for every lot known right now what stands in its way, for the "why" command.</summary>
    private void Explain(ProcurementPlanRequest limits, IReadOnlyList<RememberedMarket> lines, TripForecast forecast)
    {
        var known = new List<(int Line, int World, Offer Offer)>();
        var markets = lines.Select(x =>
        {
            var i = Line(x.ItemId);
            var rows = new List<ProcurementMarketListing>();
            for (var w = 0; w < World.Names.Length; w++)
                if (World.Names[w] != World.Home && trader.Known(i, w) is { } seen && World.Now - seen.SeenAt <= 24 * 60)
                    foreach (var row in seen.Rows)
                    {
                        known.Add((i, w, row));
                        rows.Add(new(x.ItemId, (ulong)row.Id, 0, World.Names[w], 0, row.Price, row.Units, x.IsHighQuality));
                    }
            return x with { Listings = rows };
        }).ToArray();
        var plan = planner.BuildRememberedPlan(limits, markets);
        var chosen = plan.Orders.Select(x => x.ListingId).ToHashSet();
        foreach (var (i, w, offer) in known)
        {
            var home = Latest(i)!;
            var resale = Math.Min(home.Paid, home.DepthFloor - 1);
            var cost = (decimal)Fees.LandedCost(offer.Price, offer.Units);
            var gain = Fees.NetProceeds(resale, offer.Units) - cost;
            var note = plan.Decisions?.FirstOrDefault(x => !x.Selected && x.ItemId == rules[i].ItemId && x.Quantity == offer.Units && x.LandedCost == (ulong)cost);
            var reason = chosen.Contains((ulong)offer.Id) ? forecast.IsWorthwhile ? "wanted, trip went elsewhere or it was gone" : "wanted, but no trip for so little"
                : note is not null ? new string(note.Reason.Where(x => !char.IsDigit(x)).ToArray())
                : gain < cost * Settings.FoodRoiPercent / 100 ? "margin under the bar at the price we expect" : gain < Settings.LotProfit ? "lot profit under the minimum" : "margin under this line's bar";
            trader.Results.PassedOver![offer.Id] = (i, reason);
        }
    }

    public PlannedTrip? NextTrip()
    {
        var forecast = Forecast();
        var due = World.Now - trader.LastFullCircuit >= Settings.FullCircuitHours * 60;
        if (forecast.IsWorthwhile && (forecast.Worlds.Count() >= Settings.TripMinimumWorlds || forecast.IsFull || !due))
            return Aim(forecast);
        if (due)
        {
            // Slow goods are only looked for where one is known to be cheap.
            var known = new int[World.Names.Length];
            var ordinary = Enumerable.Range(0, rules.Length).Where(i => !IsSlow(i)).ToArray();
            foreach (var i in ordinary)
                for (var w = 0; w < known.Length; w++)
                    if (trader.Known(i, w) is { } seen && World.Now - seen.SeenAt <= Settings.FullCircuitHours * 60)
                        known[w]++;
            var unknown = World.Names.Where((x, w) => x != World.Home && known[w] * 2 < ordinary.Length).ToArray();
            if (unknown.Length > 0)
                return Route(forecast, unknown);
        }
        return forecast.IsWorthwhile ? Aim(forecast) : null;
    }

    private PlannedTrip Aim(TripForecast forecast) => Route(forecast, []);

    private PlannedTrip Route(TripForecast forecast, string[] unknown)
    {
        var stops = forecast.Worlds.ToDictionary(x => x.World);
        var scores = stops.Keys.Union(unknown).ToDictionary(x => x, x => stops.GetValueOrDefault(x)?.ExpectedProfit ?? 0m);
        var route = ShoppingScoutPolicy.BuildRoute(World.Names, World.Home, scores).Where(scores.ContainsKey).ToArray();
        var home = Enumerable.Range(0, rules.Length).Where(HasHomeDemand).ToArray();
        var always = home.Where(i => rules[i].PreferredStock || rules[i].AlwaysScout).Select(i => rules[i].ItemId).ToArray();
        var others = unknown.Length == 0 ? [] : home.Where(i => !(rules[i].PreferredStock || rules[i].AlwaysScout || IsSlow(i))).Select(i => rules[i].ItemId).ToArray();
        var reads = route.Select((world, n) => (Array.IndexOf(World.Names, world), ShoppingScoutPolicy.SelectWorldItems(always, others,
            stops.GetValueOrDefault(world)?.Items ?? [], [], n, ReadsPerWorld).Select(Line).ToArray())).ToArray();
        return new(unknown.Length == 0 ? TripKind.Targeted : route.Length >= World.Names.Length - 1 ? TripKind.FullCircuit : TripKind.Survey,
            reads, reads.SelectMany(x => x.Item2).Concat(unknown.Length == 0 ? [] : home.Where(i => !IsSlow(i))).Distinct().ToArray(), forecast.ExpectedProfit);
    }

    /// <summary>The home prices have just been read: go only if the trip still pays at them.</summary>
    public PlannedTrip? Reconsider(PlannedTrip trip) => trip.Kind != TripKind.Targeted ? trip
        : Forecast() is { IsWorthwhile: true } forecast ? Aim(forecast) with { HomeLines = trip.HomeLines } : null;

    public IEnumerable<string> BuyingOrder(IReadOnlyDictionary<string, ProcurementOrder[]> orders, string from) =>
        TripPlanner.BuyingOrder(orders.ToDictionary(x => x.Key, x => x.Value.Sum(y => (decimal)y.ExpectedProfit)), from, World.Home, WorldDirectory.Default);

    public double Patience(int emptyTrips) => emptyTrips switch { 0 => 1, 1 => 3, 2 => 6, _ => 12 };
#endif

    private IEnumerable<ProcurementMarketListing> HomeRows(int line, HomeReading home) => home.Board.Select(x => new ProcurementMarketListing(
        rules[line].ItemId, (ulong)x.Id, x.Ours ? 1UL : 1_000UL + (ulong)x.Id, World.Home, 0, x.Price, x.Units, World.Lines[line].HighQuality));

    /// <summary>What to buy of the rows read on this trip.</summary>
    public IReadOnlyList<ProcurementOrder> Purchases(IReadOnlyDictionary<(int Line, int World), IReadOnlyList<Offer>> seen)
    {
        var markets = new List<ProcurementMarketItem>();
        var home = new List<ProcurementMarketListing>();
        foreach (var group in seen.GroupBy(x => x.Key.Line))
        {
            var line = group.Key;
            if (trader.TripReadings[line] is not { } reading)
                continue;
            home.AddRange(HomeRows(line, reading));
            markets.Add(new(rules[line].ItemId, rules[line].ItemName, group.SelectMany(x => x.Value.Select(o => new ProcurementMarketListing(
                    rules[line].ItemId, (ulong)o.Id, 0, World.Names[x.Key.World], (uint)x.Key.World, o.Price, o.Units, World.Lines[line].HighQuality))).ToArray(),
                reading.WeekSales.TakeLast(SalesAskedFor).Select(x => new ProcurementSale(x.Price, x.Units, World.Lines[line].HighQuality, Moment(x.At))).ToArray(),
                World.Lines[line].HighQuality ? null : reading.UnitsPerDay, World.Lines[line].HighQuality ? reading.UnitsPerDay : null));
        }
        return planner.BuildPlan(Limits(markets, home)).Orders;
    }

    /// <summary>The first stack of a line goes into an empty bag slot, behind what is there already.</summary>
    public void FirstStackOf(int line)
    {
        bagOrder.Remove(line);
        bagOrder.Add(line);
    }

    // ---- listing -----------------------------------------------------------------

    /// <summary>The stack for the next free sale slot, or nothing.</summary>
    public (int Line, uint Units) NextListing()
    {
        var best = (Line: -1, Units: 0u);
#if !V77
        var bestWorth = -1m;
#endif
        foreach (var line in bagOrder)
        {
            var spare = Spare(line);
            if (spare == 0 || trader.Listings.Count(x => x.Line == line) >= (IsSlow(line) ? 1 : Settings.MostListingsPerItem))
                continue;
            var size = ListingUnits(line, KnownPrice(line));
#if V77
            var units = Math.Min(spare, (uint)size);
            if (rules[line].PreferredStock && units < size)
                continue;
            return (line, units);
#else
            var units = ListingSizePolicy.Next(Math.Min(spare, 99), size);
            if (rules[line].PreferredStock && units < size)
                continue;
            // There is one listing of each slow good, and it goes up before anything else.
            if (IsSlow(line))
                return (line, units);
            var listed = (ulong)trader.Listings.Where(x => x.Line == line).Sum(x => (long)x.Units);
            economicsForListing ??= (World.Now, Economics);
            if (World.Now - economicsForListing.Value.At > 30)
                economicsForListing = (World.Now, Economics);
            var worth = SaleSlotPolicy.GilPerDay(KnownPrice(line), units, listed, (Latest(line)?.UnitsPerDay ?? 0) *
                economicsForListing.Value.Policy.CaptureShareFor(rules[line].ItemId, World.Lines[line].HighQuality));
            if (worth > bestWorth)
                (best, bestWorth) = ((line, units), worth);
#endif
        }
        return best;
    }
#if !V77
    private (double At, ProcurementEconomicPolicy Policy)? economicsForListing;
#endif
}
