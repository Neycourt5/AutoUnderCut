namespace SmartUndercutBot.Simulation;

/// <summary>
/// Goods that sell a few times a week to a few times a day, as the home world bought them in
/// the eight weeks before 9 December 2026: price, units a day, the sizes bought, how many
/// listings stand close together, the cheap lots sold on the other North American worlds, and
/// how the price moved. An even sample of the 188 that the plugin's own rule called steady that
/// day and that turned over 30,000 gil a day, so each of them stands for four. The three in it
/// that cost millions are left out: four of each would decide every result by themselves.
/// </summary>
internal static class SlowLines
{
    private const int Alike = 4;
    private static readonly SizeMix One = new((1, 1));

    private static LineSpec Slow(uint id, string name, double price, double unitsPerDay, SizeMix sizes, int board, double spread,
        double cheapLots, SizeMix lots, double swing, double wander, int stack = 99) =>
        new(id, name, LineKind.Steady, price, unitsPerDay, sizes, sizes, board, spread, cheapLots, lots, swing, wander, Stack: stack);

    private static readonly LineSpec[] Measured =
    [
        Slow(12615, "Grade 1 Intelligence Dissolvent", 8_000, 3.8, new((1, .44), (2, .26), (3, .30)), 10, .020, 21, new((1, .48), (3, .43), (6, .09)), .23, .06),
        Slow(36200, "Integral Lumber", 2_100, 15, new((1, .19), (2, .41), (6, .29), (24, .11)), 10, .020, 34, new((1, .23), (2, .41), (8, .21), (24, .15)), .25, .10),
        Slow(5679, "Battledance Materia I", 1_800, 19, new((1, .43), (2, .27), (7, .15), (19, .15)), 10, .020, 29, new((1, .63), (2, .24), (7, .13)), .20, .15),
        Slow(30111, "Ballroom Etiquette - Intelligent Impressions", 14_000, 2.5, One, 10, .020, 37, One, .17, .14),
        Slow(12564, "Dhalmel Leather", 6_000, 6.2, new((1, .28), (2, .58), (5, .14)), 10, .020, 43, new((1, .38), (2, .26), (4, .25), (10, .12)), .23, .07),
        Slow(20076, "Bull's Bite", 35_000, 1.1, One, 10, .020, 1.8, One, .11, .00),
        Slow(6159, "Inferno Horn", 7_000, 5.9, new((1, .67), (3, .20), (10, .13)), 10, .020, 31, new((1, .69), (2, .17), (9, .14)), .20, .15),
        Slow(36251, "Ophiotauros Leather", 2_200, 19, new((1, .21), (2, .42), (6, .27), (10, .10)), 10, .020, 12, new((1, .35), (2, .52), (18, .13)), .25, .06),
        Slow(44161, "Grade 1 Gemdraught of Mind", 10_000, 4.4, new((1, .40), (3, .60)), 10, .020, 13, new((1, .58), (3, .25), (25, .17)), .03, .15),
        Slow(27564, "Blue Lightning", 19_000, 2.6, new((4, 1)), 10, .020, 1.1, new((1, .41), (2, .09), (4, .38), (6, .12)), .21, .00),
        Slow(27433, "Misty Killifish", 60_000, 0.86, new((1, .76), (3, .24)), 10, .020, 3.1, new((1, .76), (3, .24)), .23, .00),
        Slow(36489, "Vacuum Shrimp", 50_000, 1.1, new((2, 1)), 10, .020, 0.32, new((1, .22), (2, .67), (4, .11)), .19, .00),
        Slow(43790, "Canal Drum", 14_000, 4, new((2, 1)), 10, .020, 36, new((2, .89), (3, .11)), .16, .10),
        Slow(46857, "Synthetic Dark Matter Gamma", 24_000, 2.4, One, 10, .020, 66, One, .21, .15),
        Slow(5674, "Savage Might Materia I", 1_600, 38, new((1, .60), (6, .27), (20, .13)), 6, .060, 31, new((1, .56), (3, .31), (10, .13)), .12, .15),
        Slow(44087, "Creamy Alpaca Pasta", 9_000, 8.3, new((3, 1)), 10, .020, 19, new((3, .69), (10, .15), (30, .16)), .03, .15),
        Slow(14183, "Blank Grade 3 Orchestrion Roll", 2_000, 42, new((1, .67), (4, .17), (17, .16)), 10, .020, 2.5, new((2, .42), (5, .21), (40, .20), (99, .17)), .03, .13),
        Slow(50830, "Cloth of Legend", 15_000, 5.9, new((1, .83), (3, .17)), 10, .020, 95, new((1, .81), (2, .19)), .23, .10),
        Slow(44261, "The Faces We Wear - Classic Spectacles", 100_000, 0.96, One, 10, .020, 1.1, One, .21, .15, stack: 1),
        Slow(30897, "Forgotten Fragment of Becoming", 17_000, 6, new((1, .22), (4, .66), (8, .12)), 10, .020, 8.1, new((1, .34), (4, .50), (12, .17)), .03, .15),
        Slow(5669, "Savage Aim Materia I", 3_400, 32, new((1, .62), (6, .19), (15, .19)), 10, .020, 38, new((1, .60), (3, .28), (10, .12)), .25, .12),
        Slow(39727, "Grade 8 Tincture of Strength", 1_700, 78, new((20, .19), (50, .28), (99, .53)), 3, .060, 0.79, new((10, .45), (35, .32), (95, .23)), .03, .15),
        Slow(41462, "Ballroom Etiquette - Humble Triumph", 120_000, 1.1, One, 9, .004, 2.1, One, .21, .11),
        Slow(28612, "Ballroom Etiquette - The Winsome Wallflower", 120_000, 1.2, One, 5, .015, 26, One, .15, .01),
        Slow(24219, "Eldthurs Horn", 210_000, 0.75, One, 10, .020, 3.8, One, .25, .08, stack: 1),
        Slow(48140, "Occult Table", 240_000, 0.68, One, 4, .060, 8.7, One, .03, .15, stack: 1),
        Slow(23366, "Ballroom Etiquette - Insufficient Petticoats", 170_000, 1, One, 3, .020, 5.8, One, .25, .12),
        Slow(8148, "Fieldcraft Demimateria I", 8_000, 25, new((1, .36), (2, .24), (4, .23), (10, .17)), 8, .015, 92, new((1, .68), (4, .19), (10, .13)), .25, .07),
        Slow(27986, "Titania Barding", 400_000, 0.57, One, 3, .048, 0.18, One, .09, .06, stack: 1),
        Slow(50056, "Aspected Aetheroconductor", 75_000, 3.4, One, 10, .020, 52, One, .09, .05),
        Slow(33926, "Craftsman's Cunning Materia IX", 5_000, 59, new((1, .36), (3, .23), (15, .33), (27, .08)), 29, .014, 44, new((1, .42), (2, .22), (6, .20), (20, .15)), .25, .10),
        Slow(50973, "Majestic Polish", 87_000, 3.8, One, 43, .006, 64, One, .03, .04),
        Slow(32846, "Gabriel Mark III Identification Key", 430_000, 0.82, One, 13, .035, 0.71, One, .03, .12, stack: 1),
        Slow(38570, "Ballroom Etiquette - Ample Appreciation", 210_000, 1.8, One, 10, .020, 0.29, One, .25, .15),
        Slow(37402, "Planter Set", 300_000, 1.3, One, 10, .020, 3, One, .03, .05, stack: 1),
        Slow(33684, "Deinonychus Horn", 480_000, 0.89, One, 4, .038, 3.4, One, .12, .02, stack: 1),
        Slow(37491, "Resplendent Feather", 250_000, 1.8, One, 13, .003, 7.5, new((1, .93), (2, .07)), .03, .12),
        Slow(51262, "Everkeep Monitor", 300_000, 1.8, One, 13, .035, 28, One, .21, .05, stack: 1),
        Slow(46253, "All i Pebre", 3_700, 180, new((1, .33), (30, .21), (33, .35), (99, .11)), 10, .002, 61, new((2, .24), (20, .40), (50, .13), (99, .23)), .06, .08),
        Slow(41807, "Mount Token", 47_000, 18, new((1, .43), (2, .14), (3, .34), (9, .09)), 14, .022, 4.7, new((1, .36), (2, .21), (3, .31), (6, .11)), .12, .00),
        Slow(26530, "Cryptomeria Lumber", 35_000, 29, new((9, .70), (11, .22), (77, .08)), 10, .020, 1.2, new((2, .18), (3, .48), (9, .15), (14, .18)), .10, .01),
        Slow(52440, "Modern Aesthetics - Bun and the Beautiful", 420_000, 2.6, One, 5, .060, 9.3, One, .03, .08),
        Slow(35792, "Crystal of Divine Light", 600_000, 2.2, One, 13, .030, 4.1, One, .10, .00),
        Slow(21794, "Shark-class Pressure Hull", 400_000, 4.3, One, 11, .044, 0.071, One, .03, .11, stack: 1),
        Slow(47336, "Cosmoboard", 930_000, 2.9, One, 3, .002, 3, One, .13, .00, stack: 1),
    ];

    public static IReadOnlyList<LineSpec> All { get; } = Enumerable.Range(0, Alike).SelectMany(n => Measured.Select(x => n == 0 ? x
        : x with { ItemId = x.ItemId + (uint)n * 1_000_000, Name = $"{x.Name} ({n + 1})" })).ToArray();
}
