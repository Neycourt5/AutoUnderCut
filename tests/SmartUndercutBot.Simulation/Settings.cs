namespace SmartUndercutBot.Simulation;

/// <summary>
/// The trading settings. The defaults are the ones the plugin ships with, so a comparison
/// of two versions changes nothing but the code; a sweep changes one of them.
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

    /// <summary>One "name=value" change, for sweeps from the command line.</summary>
    public Settings With(string change)
    {
        var parts = change.Split('=', 2);
        var property = typeof(Settings).GetProperty(parts[0], System.Reflection.BindingFlags.IgnoreCase |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance) ??
            throw new ArgumentException($"No setting is called '{parts[0]}'.");
        var copy = this with { };
        property.SetValue(copy, Convert.ChangeType(parts[1], property.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
        return copy;
    }
}
