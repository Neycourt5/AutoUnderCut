using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Simulation;

/// <summary>
/// The rules of the plugin's controllers that a new version is likely to change: when there is
/// enough stock, when to leave, how much may be bought and what goes into a free sale slot. Each
/// stands under the name of the one it repeats. What changes is a setting, so that the old and
/// the new way can be played with the same luck.
/// </summary>
internal sealed partial class Decisions
{
    /// <summary>A pile that lasts longer than a week is not that much spare stock.</summary>
    private const decimal SpareStockDays = 7m;

    // ---- when there is enough stock, and when to leave ---------------------------

    private int Spares => ResaleStockPolicy.ComfortableBagTarget(Settings.SaleSlots);

    /// <summary>
    /// ProcurementController.HasAmpleResaleStock: deals are then only looked for once an hour. It
    /// takes stock for the next sales, and either no open slot and enough pinned lines, or (new)
    /// bags that can fill every open slot.
    /// </summary>
    public bool HasAmpleStock
    {
        get
        {
            var bags = InBags();
            return Waiting(bags) >= Math.Max(1, (Spares + 1) / 2) &&
                (Settings.EnoughFillsOpenSlots ? ListableSlots(bags) >= trader.FreeSaleSlots
                    : trader.FreeSaleSlots == 0 && PreferredRestockSlots(bags) == 0);
        }
    }

    /// <summary>
    /// ProcurementController.PlentyWaits: a trip then has to be a good one, and more of a pinned
    /// line takes a better margin than usual. A trip keeps to what was true when it left.
    /// </summary>
    private bool PlentyWaits => leftWithPlenty ?? (Settings.PlentyListings > 0 && InBags() is var bags
        ? Waiting(bags) >= Settings.PlentyListings && trader.FreeSaleSlots - ListableSlots(bags) <= Settings.SaleSlots / 20
        : HasAmpleStock);

    private bool? leftWithPlenty;

    /// <summary>Listings that wait in the bags, slow goods apart.</summary>
    private int Waiting(IReadOnlyList<StockExposure> bags) => bags.Where(x => !IsSlow(Line(x.ItemId))).Sum(Listings);

    private static int Listings(StockExposure stock) =>
#if V77
        stock.SaleSlots;
#else
        stock.WholeListings;
#endif

    /// <summary>Listings of pinned lines that 1.0.0.83 found missing until three quarters of all were, or the spares were full.</summary>
    private int PreferredRestockSlots(IReadOnlyList<StockExposure> bags)
    {
        bool Pinned(uint item) => rules[Line(item)].PreferredStock && !rules[Line(item)].LiquidateOnly;
        var missing = Math.Max(0, (int)Math.Ceiling(Settings.SaleSlots * 0.75) - Listed().Count(x => Pinned(x.ItemId)));
        return Math.Max(0, Math.Min(missing, Spares) - bags.Where(x => Pinned(x.ItemId)).Sum(x =>
        {
            var size = ResaleStockPolicy.ListingSize(rules[Line(x.ItemId)], rules[Line(x.ItemId)].ItemName);
            return (int)((x.Quantity + size - 1) / size);
        }));
    }

    private double nextLook;
    private double lastTripEnded = double.NegativeInfinity;
    private int slotsAtLastStart = -1;
    private uint gilAtLastStart;
    private int emptyTrips;

    /// <summary>
    /// ProcurementController.TryAutomaticStart: whether to look for a trip now. After one that
    /// bought something the next may follow at once when more gil or more room is there than when
    /// it left; otherwise it waits.
    /// </summary>
    public bool TimeToLeave()
    {
        if (trader.SpendableGil < TripMinimumGil || trader.FreeInventorySlots <= 5 ||
            World.Now < lastTripEnded + Settings.MinutesBetweenStockedTrips && HasAmpleStock)
            return false;
        var slots = PlannedSlots(OrdinarySlots(InBags()));
        var more = slots > slotsAtLastStart || trader.SpendableGil > gilAtLastStart;
        slotsAtLastStart = Math.Min(slotsAtLastStart, slots);
#if V77
        return more || World.Now >= nextLook;
#else
        return more && emptyTrips == 0 || World.Now >= nextLook;
#endif
    }

    /// <summary>ProcurementController.TripMinimumGil: what is saved up for good deals does not keep empty shelves empty.</summary>
    private uint TripMinimumGil => Settings.GilToFillShelves > 0 && Settings.GilToFillShelves < Settings.TripMinimumGil && !HasAmpleStock
        ? Settings.GilToFillShelves : Settings.TripMinimumGil;

    public void Left()
    {
        (slotsAtLastStart, gilAtLastStart) = (PlannedSlots(OrdinarySlots(InBags())), trader.SpendableGil);
        leftWithPlenty = PlentyWaits;
    }

    public void CameHome(int bought)
    {
        leftWithPlenty = null;
        lastTripEnded = World.Now;
        emptyTrips = bought > 0 ? 0 : emptyTrips + 1;
        nextLook = World.Now + Settings.MinutesBetweenTrips * Patience(emptyTrips);
    }

    /// <summary>ProcurementController.DecideTrip: what a trip must promise, which can be more while the bags fill the slots by themselves.</summary>
    private uint LeastTripProfit => Settings.StockedTripProfit > Settings.TripMinimumProfit && PlentyWaits
        ? Settings.StockedTripProfit : Settings.TripMinimumProfit;

    // ---- how much may be bought --------------------------------------------------

    /// <summary>ResaleStockPolicy.UsualListings: how many of a line go up before those of any other are held back for it.</summary>
    private int UsualListings(int line) => IsSlow(line) ? 1 : Settings.MostListingsPerItem;

    /// <summary>ProcurementController.ListableSlots: how many open slots the bags could fill right now.</summary>
    private int ListableSlots(IEnumerable<StockExposure> bags)
    {
        var listed = trader.Listings.ToLookup(x => x.Line);
        return bags.Sum(x =>
        {
            var line = Line(x.ItemId);
            var up = listed[line].Count();
            var usual = Math.Min(Listings(x), Math.Max(0, UsualListings(line) - up));
            if (Settings.MostListingsToFillSlots <= 0)
                return usual;
            var size = ListingUnits(line, KnownPrice(line));
            var taken = Math.Min(x.Quantity, (long)usual * size);
            return usual + Fillers(line, up + usual, listed[line].Sum(y => (long)y.Units) + taken, x.Quantity - taken, size);
        });
    }

    /// <summary>
    /// BagListingPolicy.FillersFor: whole listings past a line's usual number that could fill slots
    /// nothing else can. They have to sell within two weeks, slow goods sooner.
    /// </summary>
    private int Fillers(int line, int listingsUp, long unitsUp, long unitsLeft, int size) => size <= 0 ? 0
        : (int)Math.Clamp(Math.Min(decimal.Floor(((IsSlow(line) ? Settings.SlowFillerDays : 14m) * OwnUnitsPerDay(line) - unitsUp) / size), unitsLeft / size),
            0m, Math.Max(0, Settings.MostListingsToFillSlots - listingsUp));

    /// <summary>ProcurementController.OrdinaryPurchaseSlots: open slots nothing in the bags can fill, or else room for some spares.</summary>
    private int OrdinarySlots(IReadOnlyList<StockExposure> bags)
    {
        var free = trader.FreeSaleSlots;
#if V77
        var held = bags.Sum(x => x.SaleSlots);
        var ready = held;
#else
        // Slow goods take their open slots, and are no spare stock for the others.
        free = Math.Max(0, free - ListableSlots(bags.Where(x => IsSlow(Line(x.ItemId)))));
        bags = bags.Where(x => !IsSlow(Line(x.ItemId))).ToArray();
        var held = bags.Sum(Listings);
        var ready = ListableSlots(bags);
#endif
        return free > ready ? free - ready : Math.Min(Math.Max(0, free + Spares - held), Math.Max(0, trader.FreeInventorySlots - 5));
    }

    /// <summary>ProcurementController.PlannedSaleSlots.</summary>
    private int PlannedSlots(int ordinary) => Math.Min(Math.Max(ordinary, Spares), Math.Max(0, trader.FreeInventorySlots - 5));

    /// <summary>
    /// ProcurementController.NonPreferredSpendableGil: a fifth of the gil for lines that are not
    /// pinned, or all of it while there are more open slots than the bags can fill: with such lines
    /// alone, or (new) with anything in them.
    /// </summary>
    private uint OrdinaryGil(IReadOnlyList<StockExposure> bags)
    {
        var ordinary = bags.Where(x => !rules[Line(x.ItemId)].PreferredStock).ToArray();
#if V77
        var ready = ordinary.Sum(x => x.SaleSlots);
#else
        var ready = ListableSlots(Settings.PinnedStockFillsSlots ? bags : ordinary);
#endif
        if (trader.FreeSaleSlots > ready)
            return trader.SpendableGil;
        var cost = ordinary.Where(x => !IsSlow(Line(x.ItemId))).Aggregate(0UL, (sum, x) => sum + (ulong)x.Quantity * trader.CostRules[Line(x.ItemId)].CostBasis);
        return Math.Min(trader.SpendableGil, ResaleStockPolicy.BufferSpendableGil(trader.SpendableGil, cost, 20m));
    }

    /// <summary>ProcurementController.PlanLimits.</summary>
    private ProcurementPlanRequest Limits(IReadOnlyList<ProcurementMarketItem> markets, IReadOnlyList<ProcurementMarketListing>? home)
    {
        var bags = InBags();
        var ordinary = OrdinarySlots(bags);
        var request = new ProcurementPlanRequest(markets, SizedRules(), trader.SpendableGil, PlannedSlots(ordinary), Math.Max(0, trader.FreeInventorySlots - 5),
            Settings.RoiPercent, 100, Fees.MarketTaxPercent, Fees.BuyerFeePercent, World.Home, Trader.OwnRetainers,
            Listed().Concat(bags).Select(x => x with { Tier = TierOf(x) }).ToArray(), 25m, true, home,
#if V77
            Gates with { MinimumProfitPerSaleSlot = Settings.LotProfit },
#else
            SteadyGates,
#endif
            Settings.SaleSlots, BuyingRules, OrdinaryGil(bags), ordinary)
#if !V77
            { Now = Moment(World.Now) }
#endif
            ;
        Set(request, nameof(Settings.GoodDealsNeedNoRoom), Settings.GoodDealsNeedNoRoom);
        return request;
    }

    /// <summary>The margins and days of stock a lot is bought by, stricter for pinned lines while plenty waits.</summary>
    private ProcurementEconomicPolicy BuyingRules => Settings.PlentyCoverageDays > 0 && PlentyWaits
        ? Economics with { PreferredCoverageDays = Math.Min(Economics.PreferredCoverageDays, Settings.PlentyCoverageDays) } : Economics;

    /// <summary>ProcurementController.WithPortfolioTier.</summary>
    private PortfolioTier TierOf(StockExposure stock)
    {
        var line = Line(stock.ItemId);
        return
#if !V77
            IsSlow(line) ? PortfolioTier.Steady :
#endif
            PortfolioPolicy.ClassifyHolding(rules[line].PreferredStock && !rules[line].LiquidateOnly, Latest(line)?.UnitsPerDay ?? 0,
                (ulong)KnownPrice(line) * stock.Quantity / (ulong)Math.Max(1, stock.SaleSlots));
    }

    /// <summary>
    /// A margin that rises with the days of stock already held and good deals that may take all the
    /// gil are rules of later Core libraries. Asked for with one that does not have them, the run
    /// stops instead of quietly ignoring it.
    /// </summary>
    private ProcurementEconomicPolicy WithLaterRules(ProcurementEconomicPolicy policy)
    {
        var changed = policy with { };
        Set(changed, nameof(Settings.MarginPointsPerDay), Settings.MarginPointsPerDay);
        Set(changed, nameof(Settings.GoodDealRoiPercent), Settings.GoodDealRoiPercent);
        Set(changed, nameof(Settings.GoodDealGilPerDay), Settings.GoodDealGilPerDay);
        return changed;
    }

    private static void Set<T>(object rules, string rule, T value) where T : struct
    {
        if (rules.GetType().GetProperty(rule) is { } property)
            property.SetValue(rules, value);
        else if (!value.Equals(default(T)))
            throw new InvalidOperationException($"This build's Core knows no {rule}. See 'Old rules against new ones' in the README.");
    }

    // ---- what goes into a free sale slot -----------------------------------------

#if !V77
    /// <summary>
    /// The stack for the next free sale slot, or nothing: BagListingPolicy.Choose, and then
    /// AutomationController.WorthOfListing for the order. Every line first gets the whole listings
    /// its usual number allows, those that bring in most a day first. What is less than a listing
    /// goes up only while more slots than the kept ones would stay empty, and (new) so does one
    /// more listing of a line that has its usual number.
    /// </summary>
    public (int Line, uint Units) NextListing()
    {
        var usual = (Line: -1, Units: 0u);
        var filler = usual;
        var (usualWorth, fillerWorth) = (-1m, -1m);
        var mayFill = trader.FreeSaleSlots > Settings.SlotsKeptForWholeListings;
        foreach (var line in bagOrder)
        {
            var spare = Spare(line);
            if (spare == 0)
                continue;
            var up = trader.Listings.Where(x => x.Line == line).ToArray();
            var size = ListingUnits(line, KnownPrice(line));
            var pastLimit = up.Length >= UsualListings(line);
            // Each listing comes out of one bag slot. Of food and potions only whole ones are listed.
            var units = rules[line].PreferredStock ? (uint)size : ListingSizePolicy.Next(Math.Min(spare, 99), size);
            if (pastLimit ? !mayFill || spare < size || Fillers(line, up.Length, up.Sum(x => (long)x.Units), spare, size) == 0
                : spare < units || spare < size && !mayFill && !ResaleStockPolicy.ListsLeftovers(rules[line]))
                continue;
            // The first listing of a slow good goes up before anything else.
            if (IsSlow(line) && !pastLimit)
                return (line, units);
            var worth = SaleSlotPolicy.GilPerDay(KnownPrice(line), units, (ulong)up.Sum(x => (long)x.Units), OwnUnitsPerDay(line));
            if (pastLimit || spare < size)
                (filler, fillerWorth) = worth > fillerWorth ? ((line, units), worth) : (filler, fillerWorth);
            else
                (usual, usualWorth) = worth > usualWorth ? ((line, units), worth) : (usual, usualWorth);
        }
        return usual.Units > 0 ? usual : filler;
    }

    private (double At, ProcurementEconomicPolicy Policy)? shares;

    /// <summary>What our own listings of a line should sell in a day, with a share that is worked out every half hour.</summary>
    private decimal OwnUnitsPerDay(int line)
    {
        if (shares is not { } known || World.Now - known.At > 30)
            shares = known = (World.Now, Economics);
        return (Latest(line)?.UnitsPerDay ?? 0) * known.Policy.CaptureShareFor(rules[line].ItemId, World.Lines[line].HighQuality);
    }
#else
    /// <summary>v1.0.0.77 took the first stack in the bags that had a listing left.</summary>
    public (int Line, uint Units) NextListing()
    {
        foreach (var line in bagOrder)
        {
            var units = Math.Min(Spare(line), (uint)ListingUnits(line, KnownPrice(line)));
            if (units > 0 && trader.Listings.Count(x => x.Line == line) < Settings.MostListingsPerItem &&
                (!rules[line].PreferredStock || units == ListingUnits(line, KnownPrice(line))))
                return (line, units);
        }
        return (-1, 0);
    }

    private decimal OwnUnitsPerDay(int line) =>
        (Latest(line)?.UnitsPerDay ?? 0) * Economics.CaptureShareFor(rules[line].ItemId, World.Lines[line].HighQuality);
#endif
}
