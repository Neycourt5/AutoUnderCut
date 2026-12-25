namespace SmartUndercutBot.Simulation;

public enum LineKind { Food, Potion, Dye, Materia, Reagent, Steady }

/// <summary>One traded market.</summary>
/// <param name="Price">What buyers pay at home on an ordinary day.</param>
/// <param name="UnitsPerDay">Units sold at home by every seller together.</param>
/// <param name="Wanted">Units per purchase at home. Listings are bought whole, so these are also the sizes that sell.</param>
/// <param name="Rows">How large the listings standing on the home board are.</param>
/// <param name="Board">How many of them there usually are.</param>
/// <param name="Spread">Average step from one listing to the next dearer one.</param>
/// <param name="CheapLotsPerDay">Lots under 90% of the usual price appearing in a day, on all other worlds together.</param>
/// <param name="Swing">Day-to-day movement that comes back, as a fraction of the price.</param>
/// <param name="Wander">Day-to-day movement that stays.</param>
/// <param name="Drift">Change a day from now on that nobody can see coming.</param>
/// <param name="Stack">How many the game puts in one stack, up to what one listing holds.</param>
/// <param name="America">What North America's other worlds hold, where it was measured; without it the cheap lots above, one by one and anywhere.</param>
/// <param name="Europe">What Europe's worlds hold. Only the markets of December 2026 have it.</param>
/// <param name="AskedAtHome">
/// What sellers at home hold it to be worth, against the price. They undercut one another from
/// there, and this is set so that the front of the board ends up at the price that was measured.
/// </param>
/// <param name="Before">
/// The home price of the eight days before the trader starts against the price, newest first, where
/// enough was sold to tell. It moved this way then, and by chance only from the start on.
/// </param>
public sealed record LineSpec(
    uint ItemId, string Name, LineKind Kind, double Price, double UnitsPerDay, SizeMix Wanted, SizeMix Rows, int Board,
    double Spread, double CheapLotsPerDay, SizeMix Lots, double Swing = 0.10, double Wander = 0.05, double Drift = 0, int Stack = 99,
    Supply? America = null, Supply? Europe = null, double AskedAtHome = 1, double[]? Before = null)
{
    public bool HighQuality => Kind is LineKind.Food or LineKind.Potion;
    public bool Consumable => HighQuality;
    public bool Slow => Kind == LineKind.Steady;
}

/// <summary>
/// Lines the plugin trades, as the public market data showed them in December 2026: price,
/// units a day, sizes bought and sizes offered on the home world, and 90 days of price
/// movement. How often cheap lots appear is the one thing no single day can tell; it is
/// set between that quiet week and the September trips, and the scenarios vary it.
/// </summary>
internal static class Lines
{
    private static readonly SizeMix Stacks = new((99, 0.80), (50, 0.15), (20, 0.05));
    private static readonly SizeMix FewUnits = new((1, 0.35), (2, 0.35), (4, 0.2), (10, 0.1));
    private static readonly SizeMix SmallLots = new((1, 0.4), (2, 0.25), (5, 0.2), (15, 0.1), (40, 0.05));
    private static readonly SizeMix MateriaLots = new((2, 0.35), (6, 0.25), (20, 0.2), (50, 0.12), (99, 0.08));

    public static IReadOnlyList<LineSpec> All { get; } =
    [
        new(49240, "Caramel Popcorn", LineKind.Food, 2_200, 1_850, new((10, .1), (20, .25), (50, .3), (99, .35)), Stacks, 55, .002, 34, Stacks, .10, .05),
        new(49234, "Grade 4 Gemdraught of Strength", LineKind.Potion, 3_150, 800, new((30, .2), (50, .3), (99, .5)), Stacks, 36, .003, 22, Stacks, .08, .06, -.004),
        new(49235, "Grade 4 Gemdraught of Dexterity", LineKind.Potion, 3_700, 520, new((30, .15), (50, .3), (99, .55)), Stacks, 35, .003, 18, Stacks, .07, .06, -.004),
        new(49238, "Grade 4 Gemdraught of Mind", LineKind.Potion, 3_300, 125, new((30, .2), (50, .3), (99, .5)), Stacks, 30, .003, 9, Stacks, .06, .05, -.004),
        new(49237, "Grade 4 Gemdraught of Intelligence", LineKind.Potion, 3_550, 75, new((30, .15), (50, .3), (99, .55)), Stacks, 28, .003, 9, Stacks, .06, .05, -.003),
        new(49244, "Popoto Potage", LineKind.Food, 2_900, 110, new((20, .2), (33, .45), (99, .35)), Stacks, 38, .006, 9, Stacks, .12, .06, -.003),
        new(49239, "Nachos", LineKind.Food, 5_000, 22, new((5, .3), (15, .35), (30, .25), (99, .1)), new((8, .35), (20, .4), (50, .25)), 32, .01, 14, new((9, .3), (30, .3), (99, .4)), .13, .06),
        new(46252, "Mason's Abrasive", LineKind.Reagent, 14_700, 45, new((1, .3), (4, .35), (10, .25), (20, .1)), new((1, .4), (3, .4), (7, .2)), 11, .04, 12, SmallLots, .12, .07),
        new(27796, "Multifaceted Alchemic", LineKind.Reagent, 1_900, 21, new((99, 1)), Stacks, 39, .01, 6, new((10, .5), (99, .5)), .12, .06),
        new(52255, "Wide Spectrum #1 Dye", LineKind.Dye, 4_000, 280, new((5, .65), (15, .2), (30, .15)), new((10, .6), (30, .25), (99, .15)), 26, .008, 12, MateriaLots, .10, .05),
        new(52256, "Wide Spectrum #2 Dye", LineKind.Dye, 21_000, 94, new((2, .35), (4, .25), (10, .35), (20, .05)), new((1, .5), (5, .3), (10, .2)), 50, .006, 12, SmallLots, .13, .08),
        new(13115, "General-purpose Jet Black Dye", LineKind.Dye, 460_000, 11.2, new((1, .65), (2, .25), (5, .1)), FewUnits, 55, .008, 3, new((1, .7), (2, .3)), .04, .025, -.002),
        new(13114, "General-purpose Pure White Dye", LineKind.Dye, 400_000, 9.9, new((1, .75), (2, .2), (5, .05)), FewUnits, 55, .01, 3, new((1, .7), (2, .3)), .045, .02),
        new(13708, "General-purpose Pastel Pink Dye", LineKind.Dye, 26_500, 5, new((1, .3), (2, .6), (6, .1)), FewUnits, 55, .01, 3, FewUnits, .08, .04),
        new(13716, "General-purpose Dark Purple Dye", LineKind.Dye, 3_400, 2.6, new((1, .6), (2, .35), (6, .05)), FewUnits, 18, .05, 10, FewUnits, .2, .05),
        new(13709, "General-purpose Dark Red Dye", LineKind.Dye, 3_000, 1.9, new((1, .4), (2, .6)), FewUnits, 18, .05, 10, FewUnits, .2, .05),
        new(13117, "General-purpose Metallic Gold Dye", LineKind.Dye, 4_900, 2.9, new((1, .45), (2, .35), (6, .2)), FewUnits, 18, .08, 8, FewUnits, .2, .05),
        new(13116, "General-purpose Metallic Silver Dye", LineKind.Dye, 8_500, 3.6, new((1, .35), (2, .5), (8, .15)), FewUnits, 18, .08, 6, FewUnits, .2, .05),
        new(41767, "Craftsman's Command Materia XI", LineKind.Materia, 5_500, 68, new((1, .35), (3, .25), (15, .25), (50, .15)), new((2, .4), (5, .4), (12, .2)), 17, .05, 30, MateriaLots, .18, .08, -.003),
        new(41780, "Craftsman's Command Materia XII", LineKind.Materia, 8_500, 29, new((2, .4), (4, .3), (10, .25), (30, .05)), new((3, .4), (9, .4), (30, .2)), 17, .04, 14, MateriaLots, .14, .06),
        new(41765, "Craftsman's Competence Materia XI", LineKind.Materia, 1_700, 27, new((2, .4), (3, .3), (10, .15), (99, .15)), SmallLots, 22, .04, 16, MateriaLots, .18, .06),
        new(41778, "Craftsman's Competence Materia XII", LineKind.Materia, 6_200, 13.4, new((1, .4), (2, .3), (10, .15), (25, .15)), SmallLots, 22, .015, 12, MateriaLots, .15, .06),
        new(41766, "Craftsman's Cunning Materia XI", LineKind.Materia, 4_200, 25, new((1, .4), (2, .3), (12, .2), (30, .1)), SmallLots, 22, .05, 14, MateriaLots, .16, .06),
        new(41779, "Craftsman's Cunning Materia XII", LineKind.Materia, 13_000, 6.7, new((1, .4), (2, .35), (25, .25)), SmallLots, 27, .03, 14, MateriaLots, .14, .05),
        new(41764, "Gatherer's Grasp Materia XI", LineKind.Materia, 860, 106, new((1, .3), (4, .3), (50, .3), (99, .1)), MateriaLots, 24, .03, 20, MateriaLots, .18, .06),
        new(41762, "Gatherer's Guerdon Materia XI", LineKind.Materia, 1_000, 41, new((1, .3), (3, .35), (12, .2), (29, .15)), MateriaLots, 24, .03, 24, MateriaLots, .18, .06),
        new(41775, "Gatherer's Guerdon Materia XII", LineKind.Materia, 2_600, 20, new((1, .3), (2, .35), (25, .2), (99, .15)), MateriaLots, 22, .02, 12, MateriaLots, .18, .06),
        new(41763, "Gatherer's Guile Materia XI", LineKind.Materia, 970, 104, new((1, .3), (3, .35), (20, .2), (50, .15)), MateriaLots, 24, .03, 24, MateriaLots, .18, .06),
        new(41776, "Gatherer's Guile Materia XII", LineKind.Materia, 1_440, 21, new((1, .4), (2, .35), (50, .25)), MateriaLots, 22, .03, 10, MateriaLots, .18, .06),
        new(41758, "Heavens' Eye Materia XI", LineKind.Materia, 500, 69, new((1, .4), (2, .3), (13, .3)), MateriaLots, 24, .02, 24, MateriaLots, .18, .06),
        new(41771, "Heavens' Eye Materia XII", LineKind.Materia, 1_400, 45, new((1, .4), (2, .35), (10, .15), (20, .1)), SmallLots, 24, .02, 24, MateriaLots, .18, .06),
        new(41772, "Savage Aim Materia XII", LineKind.Materia, 690, 50, new((1, .5), (3, .3), (12, .15), (25, .05)), SmallLots, 24, .01, 18, MateriaLots, .16, .05),
        new(41773, "Savage Might Materia XII", LineKind.Materia, 600, 31, new((1, .55), (3, .3), (12, .15)), SmallLots, 24, .02, 18, MateriaLots, .16, .05),
        new(41782, "Quicktongue Materia XII", LineKind.Materia, 400, 21, new((1, .5), (3, .3), (15, .2)), SmallLots, 22, .02, 14, MateriaLots, .16, .05),
    ];
}
