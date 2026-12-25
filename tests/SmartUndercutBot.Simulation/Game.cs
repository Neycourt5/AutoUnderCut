namespace SmartUndercutBot.Simulation;

/// <summary>
/// What the plugin really did between 17:49 on 22 December and 15:53 on 24 December 2026: 1.92
/// days, 20 trips, 146 lots, 86 sales, from its own trade ledger and session logs. Two days are
/// little, so these are for telling whether the simulator goes about it in the same way, not for
/// setting it by.
/// </summary>
internal static class Game
{
    public static IReadOnlyList<(string Figure, double Value, string Note)> Books { get; } =
    [
        ("Spent a day", 11_190_000, "6.2 million of it came out of the opening wallet"),
        ("Income a day", 7_943_000, ""),
        ("Trips a day", 10.4, ""),
        ("Hours away a day", 2.5, ""),
        ("Minutes a trip", 14.6, ""),
        ("Worlds a trip", 3.8, ""),
        ("Lots a trip", 7.3, ""),
        ("Lots a day", 76, ""),
        ("Spent a trip that bought", 1_343_000, "16 of the 20 bought something"),
        ("Gil left by a trip that bought", 100_000, "the last eight came home with 14,000 to 124,000"),
        ("Share of trips that left with open slots", 13 / 20d, ""),
        ("Share of trips that left with enough stock", 7 / 20d, ""),
        ("Share of visits in Europe", 55 / 76d, ""),
        ("Share of lots from Europe", 100 / 109d, "of the lots not sold yet"),
        ("Popcorn: share of boards with five lots or more", 7 / 10d, ""),
        ("Margin expected when buying", .386, "8.3 million gil of profit on 21.5 million spent"),
        ("Share of gil spent under 22% margin", .29, ""),
        ("Share of gil spent under 30% margin with 2 days held", .32, ""),
        ("Share of gil spent with 2 days held", .50, ""),
        ("Stock left at cost", 16_375_000, ""),
        ("Share of time at home with every slot in use", .65, "since it had 60 slots"),
        ("Open slots at home", 1.08, "since it had 60 slots"),
        ("Popcorn: units in the bags at the end", 4_359, "with the 100 kept back"),
        ("Popcorn: spent a day", 3_748_000, "a third of everything"),
        ("Dexterity: spent a day", 2_224_000, "25 lots, all on one world"),
        ("Intelligence: spent a day", 1_382_000, "15 lots, all on one world"),
        ("Strength: spent a day", 482_000, ""),
        ("Potage: spent a day", 645_000, ""),
        ("Mind: spent a day", 0, ""),
        ("Popcorn: units sold a day", 1_285, "1,940 while ours were the cheapest"),
        ("Popcorn: sales a listing-day", .72, "1.17 while ours were the cheapest"),
        ("Strength: units sold a day", 619, ""),
        ("Strength: sales a listing-day", 1.95, ""),
        ("Dexterity: units sold a day", 464, ""),
        ("Dexterity: sales a listing-day", .53, "9 sales"),
        ("Intelligence: units sold a day", 206, ""),
        ("Intelligence: sales a listing-day", .27, "4 sales"),
        ("Potage: units sold a day", 450, ""),
        ("Potage: sales a listing-day", 3.33, ""),
    ];
}
