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

/// <summary>Own sales from before the start: what the trader has learned about its share of a market.</summary>
/// <param name="Days">Days in which a listing of the line was up.</param>
public sealed record SoldBefore(string Line, int Sales, int Units, double Days);

/// <summary>Minutes from one world's market board to the next one's.</summary>
/// <param name="Near">Inside a data center.</param>
/// <param name="Far">To another data center of the same region.</param>
/// <param name="Overseas">Between North America and Europe.</param>
public sealed record HopTimes(double Near, double Far, double Overseas)
{
    /// <summary>As timed in September 2026, when every other data center was a long trip.</summary>
    public static readonly HopTimes September = new(0.75, 136d / 60, 136d / 60);
    /// <summary>Medians of 37, 47 and 46 hops in the session logs of 22 to 24 December 2026, the walk to the board included.</summary>
    public static readonly HopTimes December = new(0.57, 0.56, 1.89);
}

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
    /// <summary>The hour it is started; without one it runs until midnight.</summary>
    public double? OnlineFrom { get; init; }
    /// <summary>The hour of the day the trader starts at.</summary>
    public double OpensAt { get; init; }
    public HopTimes Hops { get; init; } = HopTimes.September;
    /// <summary>What it sold before, for its idea of how much it can sell. Not part of any result.</summary>
    public IReadOnlyList<SoldBefore> History { get; init; } = [];
    /// <summary>Whether the retainers' own sales have already shown what their city takes.</summary>
    public bool FeeKnown { get; init; }
    /// <summary>The settings it is played with, where they are not the ones the plugin ships with.</summary>
    internal Settings Settings { get; init; } = new();
    /// <summary>
    /// How much Europe's 16 worlds offer against what they did in the fortnight to 23 December
    /// 2026. Zero leaves them out, as they were before a trip could go there. With them come the
    /// prices, buyers and cheap lots of that month instead of the older ones.
    /// </summary>
    public double Europe { get; init; }
    /// <summary>Days from the start that the market data still cover. The cheap lots keep coming as they did for so long.</summary>
    public double Covered { get; init; }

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

    // ---- December 2026, with Europe ----------------------------------------------

    /// <summary>What the player had set on 24 December 2026, where it differs from a new installation.</summary>
    private static readonly Settings Live = new() { StuckHours = 1, StuckLossPercent = 10, KeptBack = 100 };

    /// <summary>
    /// Everything owned when the game was closed on 24 December: 59 listings, and in the bags
    /// what was left over, the 100 kept back of each pinned line included. Fifteen slow goods
    /// had one listing each; others from the list of them stand in at about the same cost.
    /// </summary>
    private static readonly StartStock[] ChristmasEve =
    [
        new("Caramel Popcorn", 6, 50, 0, .81), new("Caramel Popcorn", 3, 99, 4_359, .81),
        new("Dexterity", 9, 99, 810), new("Intelligence", 9, 99, 365), new("Strength", 1, 99, 171, .76), new("Potage", 0, 0, 104, .82), new("Mind", 0, 0, 77),
        new("Nachos", 7, 23, 0, .70), new("Wide Spectrum #2", 4, 11, 0, .79), new("Competence Materia XII", 2, 50, 0, .67),
        new("Mason", 1, 27, 0, .82), new("Multifaceted", 1, 99, 0, .06), new("Cunning Materia XII", 1, 30, 0, .20),
        new("All i Pebre", 1, 39, 99), new("Majestic Polish", 1, 1), new("Aspected Aetheroconductor", 1, 1), new("The Winsome", 1, 1), new("Humble", 1, 1),
        new("Insufficien", 1, 1), new("Bull's Bite", 1, 1), new("Dhalmel Leather", 1, 5), new("Mount Token", 1, 1), new("Cloth of Legend", 1, 4),
        new("Canal Drum", 1, 1), new("Vacuum Shrimp", 1, 1), new("Blue Lightning", 1, 1), new("Inferno Horn", 1, 3), new("The Faces We Wear", 1, 1),
    ];

    /// <summary>Its own sales in the 2,765 minutes before, all of them with listings up.</summary>
    private static readonly SoldBefore[] TwoDays =
    [
        new("Caramel Popcorn", 26, 2_467, 1.92), new("Dexterity", 9, 891, 1.92), new("Intelligence", 4, 396, 1.92),
        new("Strength", 12, 1_188, 1.92), new("Potage", 16, 864, 1.92),
    ];

    private static readonly StartStock[] SlowMateria =
    [
        new("Command Materia XII", 5, 20), new("Competence Materia XI", 5, 20), new("Competence Materia XII", 5, 20), new("Cunning Materia XI", 5, 20),
        new("Grasp Materia XI", 5, 20), new("Guerdon Materia XI", 5, 20), new("Guerdon Materia XII", 5, 20), new("Guile Materia XII", 5, 20),
        new("Heavens' Eye Materia XII", 5, 20), new("Savage Aim Materia XII", 5, 20), new("Savage Might Materia XII", 5, 20), new("Quicktongue Materia XII", 5, 20),
        new("Caramel Popcorn", 0, 0, 100, .81), new("Strength", 0, 0, 100, .76), new("Dexterity", 0, 0, 100),
    ];

    /// <summary>The player's game on 24 December 2026, just before four in the afternoon.</summary>
    private static readonly Scenario Snapshot = new("snapshot", "The player's state of 24 December, today's settings")
    {
        Europe = 1, Gil = 290_607, Stock = ChristmasEve, History = TwoDays, Settings = Live, SellerFeePercent = 0, FeeKnown = true,
        OpensAt = 15.9, OnlineFrom = 8.75, HoursOnline = 14, Hops = HopTimes.December,
    };

    /// <summary>Days from the opening to the start of a date.</summary>
    private static double Until(int year, int month, int day) => (new DateTime(year, month, day) - new DateTime(2026, 12, 24, 15, 54, 0)).TotalDays;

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
        .. WithEurope,
    ];

    /// <summary>The situations of December 2026. Those above know nothing of Europe and stay as they were.</summary>
    public static IReadOnlyList<Scenario> WithEurope =>
    [
        Snapshot,
        Snapshot with
        {
            // What its own books cover: the only stretch in which every gil and every trip is known.
            Key = "books", Title = "The two days its books cover, from 22 December", Days = 1.92, Gil = 6_526_992, OpensAt = 17.8, Covered = .65, History = [],
            // Its popcorn was from September and had cost a little more than it brought. So had its Strength, but
            // that was sold at the market's price all the same.
            Stock = [new("Caramel Popcorn", 9, 50, 1_970, 1.04), new("Strength", 7, 99, 171, .76), new("Potage", 1, 50, 126, .82), new("Intelligence", 0, 0, 167), new("Dexterity", 0, 0, 117), new("Mind", 0, 0, 77)],
        },
        // In two weeks of the last six Europe sold no more popcorn than this.
        Snapshot with { Key = "lean-europe", Title = "The same, with a seventh of Europe's stock", Europe = 0.15 },
        Snapshot with { Key = "rich", Title = "The same stock with 10 million gil", Gil = 10_000_000 },
        Snapshot with
        {
            // The slots as full of slow materia as they were on 26 September. Sizes and demand are assumed.
            Key = "september", Title = "Every slot taken by materia that hardly sells, 4 million gil", Gil = 4_000_000, History = [], Stock = SlowMateria,
            Shocks = [new("Materia", -7, 99, 1, .3)],
        },
        Snapshot with
        {
            Key = "little-gil-europe", Title = "1.2 million gil, 18 open slots and empty bags", Gil = 1_200_000,
            Stock = [new("Caramel Popcorn", 9, 66, 100, .81), new("Dexterity", 9, 99, 100), new("Intelligence", 9, 99, 100), new("Strength", 8, 99, 100, .76), new("Nachos", 7, 23, 0, .70)],
        },
        Snapshot with
        {
            Key = "holiday", Title = "The same, demand doubled on 27-28 December and 3-5 January",
            Shocks = [new("", Until(2026, 12, 27), Until(2026, 12, 29), Demand: 2), new("", Until(2027, 1, 3), Until(2027, 1, 6), Demand: 2)],
        },
        // What makes a deep pile expensive, and not rare: in the eight weeks before, popcorn, potage and
        // the potions cost 20% less than the week before on 8 to 20 of 49 days.
        Snapshot with
        {
            Key = "price-fall", Title = "The same, food and potions lose 20% after a day and stay there",
            Shocks = [new("Gemdraught", 1, 99, .8), new("Popcorn", 1, 99, .8), new("Potage", 1, 99, .8), new("Nachos", 1, 99, .8)],
        },
        // The gil that no longer goes into popcorn goes into materia. Last winter that stood at 72% of its
        // price in early December by New Year.
        Snapshot with
        {
            Key = "materia-fall", Title = "The same, materia loses 28% from 26 December to New Year",
            Shocks = [.. Enumerable.Range(1, 4).Select(x => new Shock("Materia", 2 * x, 99, .92))],
        },
    ];
}
