namespace SmartUndercutBot.Simulation;

/// <summary>
/// The trading settings. The defaults are those of 1.0.0.83, so a comparison of two versions
/// changes nothing but the code; a sweep changes one of them. "Rules=new" sets those of 1.0.0.84
/// and "Rules=now" those of 1.0.0.85.
/// </summary>
internal sealed record Settings
{
    /// <summary>Twenty for every retainer.</summary>
    public int SaleSlots { get; init; } = 60;
    public decimal CoverageDays { get; init; } = 7m;
    public decimal SecondaryCoverageDays { get; init; } = 1.5m;
    public decimal FoodRoiPercent { get; init; } = 20m;
    public decimal RoiPercent { get; init; } = 25m;
    public decimal LowValueRoiPercent { get; init; } = 35m;
    /// <summary>The margin accepted on stock expected to sell within QuickSaleDays; zero for none lower.</summary>
    public decimal QuickSaleRoiPercent { get; init; }
    public decimal QuickSaleDays { get; init; } = 1m;
    public uint LotProfit { get; init; } = 25_000;
    public int MostListingsPerItem { get; init; } = 9;
    public decimal AssumedSharePercent { get; init; } = 30m;
    public uint TripMinimumProfit { get; init; } = 25_000;
    public int TripMaximumWorlds { get; init; } = 6;
    public int TripMinimumWorlds { get; init; } = 3;
    public double FullCircuitHours { get; init; } = 6;
    public double MinutesBetweenTrips { get; init; } = 10;
    public uint TripMinimumGil { get; init; } = 1_000_000;
    /// <summary>Minutes between two looks at the public price reports; v1.0.0.77 waited 30.</summary>
    public double ScanMinutes { get; init; } = Decisions.ScanMinutes;
    /// <summary>What one listing should be worth; zero lets the plugin work it out.</summary>
    public uint ListingValue { get; init; }
    public double StuckHours { get; init; } = 24;
    public decimal StuckLossPercent { get; init; } = 5m;
    public decimal RaiseCapPercent { get; init; } = 110m;
    /// <summary>Gil below the cheapest competitor; zero matches it.</summary>
    public uint Undercut { get; init; } = 1;
    /// <summary>
    /// Cheaper competing units worth this many hours of the market's sales are left to
    /// sell instead of being undercut. Zero always goes under the cheapest one.
    /// </summary>
    public double WaitHours { get; init; }
    /// <summary>The part of the gil and of the listings that slow goods may take; zero for none of them.</summary>
    public decimal SteadyPercent { get; init; } = Decisions.SteadyPercent;
    /// <summary>Kept in the bags of each pinned food and potion.</summary>
    public uint KeptBack { get; init; }
    /// <summary>Lines that are never bought, by a part of their name and with commas between. What is held of them is still sold.</summary>
    public string NotBought { get; init; } = string.Empty;

    // ---- what the version after 1.0.0.83 does differently; the values here are those of 1.0.0.83 ----

    /// <summary>Points of margin on top of the usual one that buy another day of stock; zero holds CoverageDays of it at any margin.</summary>
    public decimal MarginPointsPerDay { get; init; }
    /// <summary>There is enough stock when the bags can fill every open slot, instead of when no slot is open and three quarters are pinned lines.</summary>
    public bool EnoughFillsOpenSlots { get; init; }
    /// <summary>Minutes between two trips while there is enough stock.</summary>
    public double MinutesBetweenStockedTrips { get; init; } = 60;
    /// <summary>What a trip must promise while there is enough stock, where that is more than usual.</summary>
    public uint StockedTripProfit { get; init; }
    /// <summary>The gil that is enough for a trip while there is not enough stock, where TripMinimumGil is more; zero for no such exception.</summary>
    public uint GilToFillShelves { get; init; }
    /// <summary>The most listings of one item where a slot would stay empty; zero never goes past MostListingsPerItem.</summary>
    public int MostListingsToFillSlots { get; init; }
    /// <summary>Open slots that are not filled with less than a whole listing.</summary>
    public int SlotsKeptForWholeListings { get; init; } = 3;
    /// <summary>The margin from which a lot of other than pinned lines may take all the gil, not only their part of it; zero for none.</summary>
    public decimal GoodDealRoiPercent { get; init; }
    /// <summary>What such a lot also has to earn a day in each listing it fills; zero looks at its margin alone.</summary>
    public decimal GoodDealGilPerDay { get; init; }
    /// <summary>Those lines get all the gil only when nothing in the bags can fill the open slots, instead of when they cannot themselves.</summary>
    public bool PinnedStockFillsSlots { get; init; }

    // ---- what 1.0.0.85 does differently from 1.0.0.84; off as they stand here ----

    /// <summary>Whether pinned lines are bought past the plan on the board it was made for. The plugin always did, and the simulator only learned it now.</summary>
    public bool Sweeps { get; init; }
    /// <summary>
    /// So many listings waiting in the bags are plenty, although a slot in twenty is open that they
    /// may not fill. StockedTripProfit and the settings below go by that; zero has them go by enough stock.
    /// </summary>
    public int PlentyListings { get; init; }
    /// <summary>Days of pinned lines bought at the usual margin while plenty waits, where CoverageDays is more; zero for no other number.</summary>
    public decimal PlentyCoverageDays { get; init; }
    /// <summary>Whether a tour that only reads prices leaves while plenty waits.</summary>
    public bool ToursWithPlenty { get; init; } = true;
    /// <summary>Whether a really good deal of a line that is not pinned is bought past the listings a trip may bring home.</summary>
    public bool GoodDealsNeedNoRoom { get; init; }
    /// <summary>Days in which a slow good has to sell that goes up a second time where a slot would stay empty; zero for one listing whatever stays empty.</summary>
    public decimal SlowFillerDays { get; init; }

    /// <summary>The settings above and the days of stock, as one name: "Rules=old" is 1.0.0.83, "Rules=new" 1.0.0.84 and "Rules=now" 1.0.0.85.</summary>
    private Settings Ruled(string name) => name switch
    {
        "old" => this with
        {
            CoverageDays = 7m, MarginPointsPerDay = 0, EnoughFillsOpenSlots = false, StockedTripProfit = 0,
            MostListingsToFillSlots = 0, SlotsKeptForWholeListings = 3, GoodDealRoiPercent = 0, GoodDealGilPerDay = 0,
            GilToFillShelves = 0, PinnedStockFillsSlots = false,
        },
        "new" => this with
        {
            CoverageDays = 1.5m, MarginPointsPerDay = 10, EnoughFillsOpenSlots = true, StockedTripProfit = 100_000,
            MostListingsToFillSlots = 20, SlotsKeptForWholeListings = 0, GoodDealRoiPercent = 45, GoodDealGilPerDay = 25_000,
            GilToFillShelves = 300_000, PinnedStockFillsSlots = true,
        },
        "now" => Ruled("new") with
        {
            Sweeps = true, PlentyListings = 6, PlentyCoverageDays = 0.5m, ToursWithPlenty = false, GoodDealsNeedNoRoom = true, SlowFillerDays = 7m,
        },
        _ => throw new ArgumentException($"There are the rules old, new and now, but no '{name}'."),
    };

    /// <summary>One "name=value" change, for sweeps from the command line.</summary>
    public Settings With(string change)
    {
        var parts = change.Split('=', 2);
        if (parts[0].Equals("Rules", StringComparison.OrdinalIgnoreCase))
            return Ruled(parts[1]);
        var property = typeof(Settings).GetProperty(parts[0], System.Reflection.BindingFlags.IgnoreCase |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance) ??
            throw new ArgumentException($"No setting is called '{parts[0]}'.");
        var copy = this with { };
        property.SetValue(copy, Convert.ChangeType(parts[1], property.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
        return copy;
    }
}
