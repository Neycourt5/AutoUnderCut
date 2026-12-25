namespace SmartUndercutBot.Simulation;

/// <summary>Stock the trader starts with.</summary>
/// <param name="Listings">Listings up on the first day.</param>
/// <param name="UnitsEach">Units in each of them.</param>
/// <param name="InBags">Further units in the bags.</param>
/// <param name="CostShare">What it was bought for, as a share of the usual home price.</param>
public sealed record StartStock(string Line, int Listings, int UnitsEach, int InBags = 0, double CostShare = 0.74);

/// <summary>A change to some markets for a while.</summary>
/// <param name="Lines">Part of the line's name, or empty for every line.</param>
/// <param name="FromDay">Days after the trader starts.</param>
/// <param name="Price">Factor on the home price.</param>
/// <param name="Demand">Factor on how much is bought.</param>
/// <param name="Elsewhere">Whether the other worlds' prices move along.</param>
/// <param name="SlowGoods">Whether it is the slow goods this happens to, and only those.</param>
public sealed record Shock(string Lines, double FromDay, double ToDay, double Price = 1, double Demand = 1, bool Elsewhere = true, bool SlowGoods = false);

/// <summary>One made-up situation. Every number not mentioned is that of an ordinary week.</summary>
public sealed record Scenario(string Key, string Title)
{
    public double Days { get; init; } = 14;
    public long Gil { get; init; } = 5_700_000;
    public IReadOnlyList<StartStock> Stock { get; init; } = Ordinary;
    public double Demand { get; init; } = 1;
    /// <summary>How fast competitors refill the home board, against what is bought from it.</summary>
    public double Supply { get; init; } = 1;
    /// <summary>How often a competitor cuts below the cheapest listing.</summary>
    public double Undercutting { get; init; } = 1;
    /// <summary>The lowest price a competitor takes, as a share of the usual one.</summary>
    public double CompetitorFloor { get; init; } = 0.80;
    public double CheapLots { get; init; } = 1;
    public double LotLife { get; init; } = 1;
    public double Volatility { get; init; } = 1;
    public double DriftPerDay { get; init; }
    /// <summary>How much older the public price reports are than usual.</summary>
    public double ReportAge { get; init; } = 1;
    /// <summary>The chance that a world cannot be reached.</summary>
    public double TravelFailure { get; init; }
    public double BuyerSizes { get; init; } = 1;
    /// <summary>
    /// The part of the buyers of slow goods who never look at ours. How often we would win such
    /// a sale has not been measured. Single listings of other sellers won 15 to 30% of them, and
    /// with this so do ours.
    /// </summary>
    public double PassedOver { get; init; } = 0.5;
    public double LotSizes { get; init; } = 1;
    /// <summary>What the retainers' city really takes.</summary>
    public decimal SellerFeePercent { get; init; } = 3m;
    public IReadOnlyList<Shock> Shocks { get; init; } = [];
    /// <summary>Hours a day the game is running.</summary>
    public double HoursOnline { get; init; } = 24;
    /// <summary>
    /// How much Europe's 16 worlds offer against what they did in the four weeks to 23 December
    /// 2026. Zero leaves them out, as they were before a trip could go there. With them come the
    /// prices, buyers and cheap lots of that month instead of the older ones.
    /// </summary>
    public double Europe { get; init; }

    private static readonly StartStock[] Ordinary =
    [
        new("Caramel Popcorn", 9, 50, 300), new("Strength", 6, 99, 99), new("Dexterity", 5, 99, 99), new("Mind", 2, 99),
        new("Intelligence", 2, 99), new("Potage", 3, 50), new("Wide Spectrum #1", 2, 30), new("Wide Spectrum #2", 3, 5),
        new("Command Materia XI", 3, 20), new("Jet Black", 2, 1), new("Heavens' Eye Materia XII", 2, 20), new("Guile Materia XI", 2, 40),
    ];

    private static readonly StartStock[] SlowGoods =
    [
        new("Dark Purple", 6, 4, 10, .8), new("Dark Red", 6, 4, 10, .8), new("Metallic Gold", 6, 4, 10, .8), new("Metallic Silver", 6, 4, 10, .8),
        new("Quicktongue", 5, 40, 100, .8), new("Savage Might", 5, 40, 100, .8), new("Competence Materia XII", 4, 20, 20, .8),
        new("Cunning Materia XII", 4, 10, 10, .8), new("Nachos", 3, 20, 20, .8),
    ];

    private static readonly StartStock[] AllFull =
    [
        new("Caramel Popcorn", 9, 50, 900), new("Strength", 9, 99, 594), new("Dexterity", 9, 99, 495), new("Mind", 5, 99, 198),
        new("Intelligence", 4, 99, 99), new("Potage", 6, 50, 150), new("Wide Spectrum #1", 4, 30, 60), new("Wide Spectrum #2", 4, 5, 20),
        new("Command Materia XI", 4, 20, 40), new("Jet Black", 2, 1), new("Heavens' Eye Materia XII", 2, 20), new("Guile Materia XI", 2, 40),
    ];

    /// <summary>The situations the review was asked to cover, and two more the evidence suggested.</summary>
    public static IReadOnlyList<Scenario> All { get; } =
    [
        new("ordinary", "An ordinary fortnight"),
        new("quiet", "Hardly any cheap stock on other worlds, as in December 2026") { CheapLots = 0.2 },
        new("stable-high-volume", "Steady prices and strong demand") { Demand = 1.6, Volatility = 0.4, Supply = 1.1 },
        new("declining", "Prices falling 5% a day") { DriftPerDay = -0.05 },
        new("crowded", "Many competitors who undercut constantly") { Supply = 1.5, Undercutting = 3, CompetitorFloor = 0.70 },
        new("thin-supply", "Few competing listings at home") { Supply = 0.55, Undercutting = 0.6 },
        new("demand-without-stock", "Strong demand, little stock to buy") { Demand = 1.8, CheapLots = 0.35 },
        new("spikes", "Home prices jump by 80% for half a day, three times")
        {
            Shocks = [new("Gemdraught", 2, 2.5, 1.8, 1, false), new("Popcorn", 5, 5.5, 1.8, 1, false), new("Materia", 8, 8.5, 1.8, 1, false)],
        },
        new("crash", "Food and potions lose 40% on day four and stay there") { Shocks = [new("Gemdraught", 4, 99, .6), new("Popcorn", 4, 99, .6), new("Potage", 4, 99, .6)] },
        new("demand-shift", "Demand for food and potions halves on day five, dyes and materia double")
        {
            Shocks = [new("Gemdraught", 5, 99, .92, .5), new("Popcorn", 5, 99, .92, .5), new("Potage", 5, 99, .92, .5), new("Dye", 5, 99, 1, 2), new("Materia", 5, 99, 1, 2)],
        },
        new("poor-resale", "Plenty of cheap stock that hardly anyone wants")
        {
            CheapLots = 2.5, Shocks = [new("Materia", -7, 99, 1, .3), new("Dye", -7, 99, 1, .3), new("Gemdraught", -7, 99, 1, .4), new("Popcorn", -7, 99, 1, .4)],
        },
        new("little-gil", "Starting over with 1.2 million gil") { Gil = 1_200_000, Stock = [new("Caramel Popcorn", 2, 50)] },
        new("much-gil", "60 million gil to put to work") { Gil = 60_000_000 },
        new("full-retainers", "Every slot taken and bags full of spares") { Stock = AllFull },
        new("empty-retainers", "Nothing on sale, five million gil") { Gil = 5_000_000, Stock = [] },
        new("concentrated", "Most of the money in popcorn")
        {
            Gil = 1_500_000, Stock = [new("Caramel Popcorn", 9, 50, 3_500), new("Strength", 4, 99), new("Command Materia XI", 2, 20)],
        },
        new("blind", "Price reports eight times older than usual") { ReportAge = 8 },
        new("failed-trips", "Every third world cannot be reached") { TravelFailure = 0.33 },
        new("slow-goods", "The slots full of stock that hardly sells") { Gil = 2_000_000, Stock = SlowGoods },
        new("small-buyers", "Buyers want a third of the usual quantity") { BuyerSizes = 0.34 },
        new("large-lots", "Stock elsewhere only comes in large lots") { LotSizes = 4 },
        new("evenings-only", "The game runs six hours a day") { HoursOnline = 6 },
        new("slow-crash", "Slow goods lose 40% on day four and stay there") { Shocks = [new("", 4, 99, .6, SlowGoods: true)] },
        new("slow-unsold", "Nine in ten buyers of slow goods pass ours over") { PassedOver = 0.9 },
    ];
}
