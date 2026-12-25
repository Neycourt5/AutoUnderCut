namespace SmartUndercutBot.Simulation;

/// <summary>
/// The trading settings. The defaults are those of 1.0.0.83, so a comparison of two versions
/// changes nothing but the code; a sweep changes one of them. "Rules=new" sets those of 1.0.0.84.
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

    /// <summary>The settings above and the days of stock, as one name: "Rules=old" is 1.0.0.83, "Rules=new" the version after it.</summary>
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
        _ => throw new ArgumentException($"There are old and new rules, but no '{name}'."),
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
