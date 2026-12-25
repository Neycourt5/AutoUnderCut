namespace SmartUndercutBot.Simulation;

internal sealed record HomeSale(double At, uint Price, uint Units, bool Ours);

/// <summary>One of our listings.</summary>
internal sealed class OwnListing(int line, uint price, uint units, double listedAt)
{
    public int Line { get; } = line;
    public uint Price { get; set; } = price;
    public uint Units { get; } = units;
    public double ListedAt { get; } = listedAt;
}

/// <summary>A cheap lot on another world, there from one moment to another.</summary>
internal sealed class Offer(long id, uint price, uint units, double appears, double vanishes)
{
    public long Id { get; } = id;
    public uint Price { get; } = price;
    public uint Units { get; } = units;
    public double Appears { get; } = appears;
    public double Vanishes { get; } = vanishes;
    public double BoughtAt { get; set; } = double.PositiveInfinity;
    public bool IsUp(double at) => at >= Appears && at < Vanishes && at < BoughtAt;
}

internal sealed class HomeRow(long id, uint price, uint units, double floor, double born, OwnListing? own)
{
    public long Id { get; } = id;
    public uint Price { get; set; } = price;
    public uint Units { get; } = units;
    /// <summary>The least this competitor accepts, as a share of the usual price.</summary>
    public double Floor { get; } = floor;
    public double Born { get; } = born;
    public OwnListing? Own { get; } = own;
}

/// <summary>
/// The markets: prices, competitors and buyers at home, cheap lots elsewhere. Nothing in
/// here knows what the trader intends; it only reacts to the listings that are up.
/// </summary>
internal sealed class World
{
    public const int StepMinutes = 5;
    public const int StepsPerDay = 24 * 60 / StepMinutes;
    public const int WarmupDays = 8;
    /// <summary>For slow goods, whose price is judged by weeks and not by days.</summary>
    private const int HistoryDays = 57;
    public const string Home = "Siren";

    /// <summary>Four data centers of eight worlds. Europe's come after them, so that nothing here moves when it is left out.</summary>
    private static readonly string[] America =
    [
        "Adamantoise", "Cactuar", "Faerie", "Gilgamesh", "Jenova", "Midgardsormr", "Sargatanas", "Siren",
        "Behemoth", "Excalibur", "Exodus", "Famfrit", "Hyperion", "Lamia", "Leviathan", "Ultros",
        "Balmung", "Brynhildr", "Coeurl", "Diabolos", "Goblin", "Malboro", "Mateus", "Zalera",
        "Cuchulainn", "Golem", "Halicarnassus", "Kraken", "Maduin", "Marilith", "Rafflesia", "Seraph",
    ];

    /// <summary>Chaos and Light.</summary>
    private static readonly string[] Europe =
    [
        "Cerberus", "Louisoix", "Moogle", "Omega", "Phantom", "Ragnarok", "Sagittarius", "Spriggan",
        "Alpha", "Lich", "Odin", "Phoenix", "Raiden", "Shiva", "Twintania", "Zodiark",
    ];

    // Share of a day's purchases made in each hour, from 90 days of sales: two fifths of
    // the gil is spent between seven and eleven in the evening.
    private static readonly double[] HourWeights = Normalise(
        [5, 3.5, 2.3, 1.4, 1, .8, .8, 1, 1.2, 1.5, 2.3, 3, 3.5, 3.8, 4, 4.2, 4.5, 5, 7, 10, 12, 12, 10, 7]);

    private readonly Scenario scenario;
    private readonly ulong seed;
    private readonly double[][] fair;
    private readonly double[][] demand;
    private readonly List<HomeRow>[] boards;
    private readonly List<HomeSale>[] sales;
    private readonly (double Gil, double Units)[][] takings;
    private readonly Offer[][] offers;
    private readonly double[][] reports;
    private readonly long[] versions;
    private readonly SizeMix[] wanted;
    // Slow goods count by themselves, so that dealing in them changes no luck on the other markets.
    private readonly long[] rowIds = [0, 1L << 40];
    private int step;

    public World(Scenario scenario, IReadOnlyList<LineSpec> lines, ulong seed)
    {
        this.scenario = scenario;
        this.seed = seed;
        Lines = lines;
        Names = scenario.Europe > 0 ? [.. America, .. Europe] : America;
        Steps = (int)((WarmupDays + scenario.Days) * StepsPerDay);
        fair = lines.Select((x, i) => Prices(x, i, everywhere: false)).ToArray();
        demand = lines.Select(DemandPath).ToArray();
        wanted = lines.Select(x => x.Wanted.Scaled(scenario.BuyerSizes)).ToArray();
        boards = lines.Select((_, i) => OpeningBoard(i)).ToArray();
        sales = lines.Select(_ => new List<HomeSale>()).ToArray();
        takings = lines.Select(_ => new (double, double)[(int)((WarmupDays + scenario.Days) * 4) + 1]).ToArray();
        versions = new long[lines.Count];
        offers = new Offer[lines.Count * Names.Length][];
        reports = new double[lines.Count * Names.Length][];
        for (var i = 0; i < lines.Count; i++)
            CheapLots(i);
    }

    public Scenario Scenario => scenario;
    public IReadOnlyList<LineSpec> Lines { get; }
    /// <summary>The worlds in reach, eight to a data center.</summary>
    public string[] Names { get; }
    public static bool IsEuropean(int world) => world >= America.Length;
    public int Steps { get; }
    /// <summary>Minutes since the markets started, a week before the trader does.</summary>
    public double Now => step * (double)StepMinutes;
    public static double Start => WarmupDays * 24 * 60;
    public double End => Steps * (double)StepMinutes;
    public Action<HomeSale, OwnListing>? Sold { get; set; }

    /// <summary>What the line goes for today; the trader never sees this.</summary>
    public double Fair(int line) => fair[line][Math.Min(step, Steps - 1)] / Lines[line].AskedAtHome;
    public double FairAt(int line, double minutes) => fair[line][Math.Clamp((int)(minutes / StepMinutes), 0, Steps - 1)] / Lines[line].AskedAtHome;
    /// <summary>What the line really sold for at home in the day from this moment on; for judging afterwards only.</summary>
    public double WentFor(int line, double minutes)
    {
        var from = Math.Clamp((int)(minutes / 360), 0, takings[line].Length - 1);
        var day = takings[line].Skip(from).Take(4).ToArray();
        return day.Sum(x => x.Units) is > 0 and var units ? day.Sum(x => x.Gil) / units : FairAt(line, minutes);
    }
    public IReadOnlyList<HomeRow> Board(int line) => boards[line];
    /// <summary>Changes whenever anything on the line's home board does.</summary>
    public long Version(int line) => versions[line];
    public IReadOnlyList<HomeSale> Sales(int line) => sales[line];

    /// <summary>The hour of the day, for a moment counted from the start of the markets.</summary>
    public double Hour(double minutes) => (minutes / 60 + scenario.OpensAt) % 24;

    /// <summary>The lots up on another world at one moment, cheapest first.</summary>
    public IEnumerable<Offer> OffersAt(int line, int world, double at) => offers[line * Names.Length + world].Where(x => x.IsUp(at));

    public IReadOnlyList<Offer> AllOffers(int line, int world) => offers[line * Names.Length + world];

    public IEnumerable<(int Line, int World, Offer Offer)> AllOffers()
    {
        for (var i = 0; i < offers.Length; i++)
            foreach (var offer in offers[i])
                yield return (i / Names.Length, i % Names.Length, offer);
    }

    /// <summary>When another player last had this board reported, or null if never.</summary>
    public double? LastReport(int line, int world, double at)
    {
        var times = reports[line * Names.Length + world];
        var found = Array.BinarySearch(times, at);
        if (found < 0)
            found = ~found - 1;
        return found < 0 ? null : times[found];
    }

    public double NextReport(int line, int world, double at)
    {
        var times = reports[line * Names.Length + world];
        var found = Array.BinarySearch(times, at);
        found = found < 0 ? ~found : found + 1;
        return found < times.Length ? times[found] : double.PositiveInfinity;
    }

    private long NextRow(int line) => ++rowIds[Lines[line].Slow ? 1 : 0];

    public void Put(OwnListing listing)
    {
        Insert(listing.Line, new(NextRow(listing.Line), listing.Price, listing.Units, 0, Now, listing));
        versions[listing.Line]++;
    }

    public void Reprice(OwnListing listing, uint price)
    {
        var board = boards[listing.Line];
        var index = board.FindIndex(x => ReferenceEquals(x.Own, listing));
        var row = board[index];
        board.RemoveAt(index);
        listing.Price = price;
        row.Price = price;
        Insert(listing.Line, row);
        versions[listing.Line]++;
    }

    /// <summary>Five minutes pass on every market.</summary>
    public void Step()
    {
        var now = Now;
        var activity = HourWeights[(int)Hour(now)] * 24;
        for (var i = 0; i < Lines.Count; i++)
        {
            Competitors(i, now, activity);
            Buyers(i, now, activity);
            if (step % StepsPerDay == 0)
                sales[i].RemoveAll(x => now - x.At > (Lines[i].Slow ? HistoryDays : 8) * 24 * 60);
        }
        step++;
    }

    // ---- the home board ----------------------------------------------------------

    private List<HomeRow> OpeningBoard(int i)
    {
        var line = Lines[i];
        var price = fair[i][0];
        var rows = new List<HomeRow>();
        for (var k = 0; k < Math.Max(3, line.Board * scenario.Supply); k++)
        {
            rows.Add(new(NextRow(i), (uint)Math.Max(1, price), (uint)line.Rows.Draw(Luck.Uniform(Luck.Key(seed, 1, i, k))),
                CompetitorFloor(Luck.Key(seed, 2, i, k)), 0, null));
            price *= 1 + Luck.Exponential(Luck.Key(seed, 3, i, k), line.Spread);
        }
        return rows;
    }

    private double CompetitorFloor(ulong key) => scenario.CompetitorFloor + 0.15 * Luck.Uniform(key);

    private void Competitors(int i, double now, double activity)
    {
        var line = Lines[i];
        var board = boards[i];
        var usual = fair[i][step];
        var target = Math.Max(3, line.Board * scenario.Supply);

        // Listings nobody wants at that price are taken down sooner or later.
        for (var k = board.Count - 1; k >= 0; k--)
            if (board[k].Own is null && (board[k].Price > usual * 1.6 || now - board[k].Born > 10 * 24 * 60 || k > target * 2) &&
                Luck.Uniform(Luck.Key(seed, 4, i, step, board[k].Id)) < 0.02)
            {
                board.RemoveAt(k);
                versions[i]++;
            }

        // New listings replace what is sold. More arrive while the price is good and the
        // board is short, fewer while it is crowded.
        var cheapest = board.Count == 0 ? usual * 1.3 : board[0].Price;
        var rate = line.UnitsPerDay * demand[i][step] * scenario.Supply / wanted[i].Mean / StepsPerDay * (0.4 + 0.6 * activity) *
                   Math.Clamp(Math.Pow(target / Math.Max(1, board.Count), 2), 0.2, 6) * Math.Clamp(Math.Pow(cheapest / usual, 2), 0.3, 3);
        var arrivals = Math.Min(8, Luck.Poisson(Luck.Key(seed, 5, i, step), rate));
        for (var n = 0; n < arrivals; n++)
        {
            var key = Luck.Key(seed, 6, i, step, n);
            var floor = CompetitorFloor(Luck.Mix(key ^ 1));
            var mood = Luck.Uniform(Luck.Mix(key ^ 2));
            var luck = Luck.Uniform(Luck.Mix(key ^ 3));
            cheapest = board.Count == 0 ? double.PositiveInfinity : board[0].Price;
            // Most cut below the cheapest listing by a gil. When that is far above what
            // the item sold for lately they price by the sales, and some just ask for more.
            var price = cheapest > usual * 1.04 ? usual * (0.97 + 0.05 * luck)
                : mood < 0.7 && cheapest - 1 >= floor * usual ? cheapest - 1
                : usual * (1 + line.Spread * 12 * luck);
            // What is sold is what was listed, so over time listings arrive in the sizes that
            // sell. The large ones stay longer, which is why a board looks full of them.
            Insert(i, new(NextRow(i), (uint)Math.Max(1, Math.Round(price)), (uint)wanted[i].Draw(Luck.Uniform(Luck.Mix(key ^ 4))), floor, now, null));
            versions[i]++;
        }

        // Sellers already on the board come back to retake the front.
        if (board.Count > 1 && Luck.Uniform(Luck.Key(seed, 7, i, step)) <
            1 - Math.Exp(-1.1 * scenario.Undercutting * (0.3 + 0.7 * activity) * StepMinutes / 60))
        {
            var k = 1 + (int)(Luck.Uniform(Luck.Key(seed, 8, i, step)) * Math.Min(10, board.Count - 1));
            var row = board[k];
            if (row.Own is null && board[0].Price - 1 >= row.Floor * usual && row.Price > board[0].Price)
            {
                board.RemoveAt(k);
                row.Price = board[0].Price - 1;
                Insert(i, row);
                versions[i]++;
            }
        }
    }

    // How buyers behave, set so that listings sell at the rates counted on the home world
    // (the "board" command makes the same count here): most take the cheapest listing of a
    // usable size, the rest something close to it, and hardly anyone pays 10% more.
    private const double FirstThatFits = 0.60;
    private const double Taste = 0.02;
    private const double TooMany = 0.9;

    private void Buyers(int i, double now, double activity)
    {
        var board = boards[i];
        if (board.Count == 0)
            return;
        var usual = fair[i][step];
        var mix = wanted[i];
        var visits = Luck.Poisson(Luck.Key(seed, 10, i, step), Lines[i].UnitsPerDay * scenario.Demand * demand[i][step] / mix.Mean *
            activity / StepsPerDay * 0.88 * Math.Clamp(usual / board[0].Price, 0.5, 1.5));
        for (var n = 0; n < visits; n++)
        {
            var key = Luck.Key(seed, 11, i, step, n);
            var want = mix.Draw(Luck.Uniform(Luck.Mix(key ^ 1)));
            var most = usual * (1.10 + 0.35 * Luck.Uniform(Luck.Mix(key ^ 2)));
            var hurried = Luck.Uniform(Luck.Mix(key ^ 3)) < FirstThatFits;
            var notOurs = Lines[i].Slow && Luck.Uniform(Luck.Mix(key ^ 4)) < scenario.PassedOver;
            for (var got = 0u; got < want && board.Count > 0;)
            {
                var need = want - got;
                HomeRow? best = null;
                var bestScore = double.PositiveInfinity;
                for (var k = 0; k < board.Count && k < 16 && board[k].Price <= most; k++)
                {
                    var row = board[k];
                    if (notOurs && row.Own is not null)
                        continue;
                    // A listing is bought whole, so units beyond what is needed are paid for all the same.
                    var over = (double)row.Units / need;
                    if (over > 4)
                        continue;
                    var score = Math.Log(row.Price / (double)board[0].Price) + TooMany * Math.Log(Math.Max(1, over)) +
                                (over < 0.25 ? 0.04 : 0);
                    if (!hurried)
                        score += Taste * -Luck.Gumbel(Luck.Mix(key ^ (ulong)(16 + row.Id)));
                    if (score >= bestScore)
                        continue;
                    best = row;
                    bestScore = score;
                }
                if (best is null)
                    break;
                board.Remove(best);
                versions[i]++;
                got += best.Units;
                var sale = new HomeSale(now, best.Price, best.Units, best.Own is not null);
                sales[i].Add(sale);
                ref var taken = ref takings[i][(int)(now / 360)];
                taken = (taken.Gil + (double)best.Price * best.Units, taken.Units + best.Units);
                if (best.Own is { } own)
                    Sold?.Invoke(sale, own);
            }
        }
    }

    private void Insert(int line, HomeRow row)
    {
        // At the same price the older listing stays in front.
        var board = boards[line];
        var at = board.Count;
        while (at > 0 && board[at - 1].Price > row.Price)
            at--;
        board.Insert(at, row);
    }

    // ---- everything the trader cannot influence ----------------------------------

    private double[] Prices(LineSpec line, int i, bool everywhere)
    {
        var path = new double[Steps];
        var slow = 0d;
        var swing = line.Swing * scenario.Volatility;
        var keep = Math.Pow(0.5, StepMinutes / (12d * 60));
        var fast = swing * Luck.Normal(Luck.Key(seed, 20, i));
        var start = WarmupDays * StepsPerDay;
        var slowAtStart = 0d;
        for (var s = 0; s < Steps; s++)
        {
            slow += line.Wander * scenario.Volatility / Math.Sqrt(StepsPerDay) * Luck.Normal(Luck.Key(seed, 21, i, s));
            fast = fast * keep + swing * Math.Sqrt(1 - keep * keep) * Luck.Normal(Luck.Key(seed, 22, i, s));
            if (s == start)
                slowAtStart = slow;
            var day = (s - start) / (double)StepsPerDay;
            path[s] = slow + (everywhere ? 0 : fast) + Math.Max(0, day) * (line.Drift + scenario.DriftPerDay);
        }
        for (var s = 0; s < Steps; s++)
            path[s] = Math.Max(1, line.Price * (everywhere ? 1 : line.AskedAtHome) *
                (line.Before is { } before && s < start ? everywhere ? 1 : Was(before, (start - s) / (double)StepsPerDay) : Math.Exp(path[s] - slowAtStart)) *
                Shocks(line, s, x => !everywhere || x.Elsewhere ? x.Price : 1));
        return path;
    }

    /// <summary>The price so many days before the start, from the middle of one day to the middle of the next.</summary>
    private static double Was(double[] before, double daysAgo)
    {
        var place = daysAgo - 0.5;
        if (place <= 0)
            return 1 + (before[0] - 1) * daysAgo * 2;
        var day = Math.Min((int)place, before.Length - 1);
        return before[day] + (before[Math.Min(day + 1, before.Length - 1)] - before[day]) * (place - day);
    }

    private double[] DemandPath(LineSpec line) => Enumerable.Range(0, Steps).Select(s => Shocks(line, s, x => x.Demand)).ToArray();

    private double Shocks(LineSpec line, int s, Func<Shock, double> factor)
    {
        var day = (s - WarmupDays * StepsPerDay) / (double)StepsPerDay;
        var all = 1d;
        foreach (var shock in scenario.Shocks)
            if (day >= shock.FromDay && day < shock.ToDay && (!shock.SlowGoods || line.Slow) && line.Name.Contains(shock.Lines, StringComparison.OrdinalIgnoreCase))
                all *= factor(shock);
        return all;
    }

    private void CheapLots(int i)
    {
        var line = Lines[i];
        var price = Prices(line, i, everywhere: true);
        if (line.Slow)
            Past(i, price[0]);
        var mix = line.Lots.Scaled(scenario.LotSizes);
        var found = Enumerable.Range(0, Names.Length).Select(_ => new List<Offer>()).ToArray();
        var home = Array.IndexOf(Names, Home);
        long number = 0;
        if (line.America is { } near)
            Stacks(i, near, region: 0, scenario.CheapLots, price, found, ref number);
        if (line.Europe is { } far && scenario.Europe > 0)
            Stacks(i, far, region: 1, scenario.CheapLots * scenario.Europe, price, found, ref number);
        var worth = Supply.StaysWhenCheap(UsualShare);
        for (var s = 0; s < Steps && line.America is null; s++)
        {
            var arrivals = Luck.Poisson(Luck.Key(seed, 30, i, s), line.CheapLotsPerDay * scenario.CheapLots / StepsPerDay);
            for (var n = 0; n < arrivals; n++)
            {
                var key = Luck.Key(seed, 31, i, s, n);
                var world = (int)(Luck.Uniform(Luck.Mix(key ^ 1)) * (America.Length - 1));
                if (world >= home) world++;
                // Nine tenths of the usual price is common, half of it is rare.
                // Slow goods are often cheaper than that elsewhere. They are kept to it all the
                // same: it gives the margin that buying them came to on real sales.
                var part = Luck.Uniform(Luck.Mix(key ^ 2));
                var share = UsualShare(part);
                var at = (s + Luck.Uniform(Luck.Mix(key ^ 3))) * StepMinutes;
                var life = Life(key) * (scenario.Europe > 0 ? Supply.Stays(part) / worth : 1);
                found[world].Add(new(((long)i << 32) + ++number, (uint)Math.Max(1, Math.Round(price[s] * share)),
                    (uint)mix.Draw(Luck.Uniform(Luck.Mix(key ^ 6))), at, at + life * scenario.LotLife));
            }
        }
        for (var world = 0; world < Names.Length; world++)
        {
            offers[i * Names.Length + world] = found[world].OrderBy(x => x.Price).ToArray();
            // Players report boards by looking at them, some hourly and some once a day.
            var every = 110 * Math.Exp(1.2 * Luck.Normal(Luck.Key(seed, 32, i, world))) * scenario.ReportAge;
            var times = new List<double>();
            for (var at = Luck.Exponential(Luck.Key(seed, 33, i, world), every); at < End; )
            {
                times.Add(at);
                at += Math.Max(10, Luck.Exponential(Luck.Key(seed, 34, i, world, times.Count), every));
            }
            reports[i * Names.Length + world] = times.ToArray();
        }
    }

    private static double UsualShare(double uniform) => 0.50 + 0.40 * Math.Pow(uniform, 1 / 2.2);

    /// <summary>Counted on 109 markets: a fifth is gone within the hour, half after six.</summary>
    private static double Life(ulong key) => Luck.Uniform(Luck.Mix(key ^ 4)) < 0.2 ? Luck.Exponential(Luck.Mix(key ^ 5), 36)
        : Luck.Exponential(Luck.Mix(key ^ 5), 11 * 60);

    // Listings one seller has up of the same thing on the same world. On Europe's boards of popcorn
    // and two potions it was often one and now and then twenty, and the Wide Spectrum dyes sold in
    // such piles too. Of the other dyes, materia and reagents eight in ten sold alone.
    private static readonly SizeMix SellersPiles = new((1, .42), (2, .15), (3, .13), (5, .15), (8, .09), (16, .06));
    private static readonly SizeMix SellersFew = new((1, .80), (2, .10), (3, .05), (5, .03), (8, .02));
    /// <summary>The chance that a lot has the size of the seller's others: 96% for popcorn, 87 and 89% for two potions.</summary>
    private const double SameSize = 0.9;
    /// <summary>
    /// How long after the one before the next lot of a pile goes, as a part of a lot's usual stay. Two to four
    /// lots mostly went within the hour, five to nine in half that stay, and twenty in twice of it.
    /// </summary>
    private const double NextOfPile = 0.06;
    /// <summary>
    /// How much more some worlds sell cheaply than others: two fifths of what sells in a day comes from one of
    /// them. In four weeks of real sales it was three in ten, but the boards of 23 December were as deep as this.
    /// </summary>
    private const double Favour = 1.5;
    /// <summary>The part of the sellers who ask what they like.</summary>
    private const double Alone = 0.1;
    /// <summary>The part of the lots that are giveaways. Those who ask what they like have them all.</summary>
    private const double Giveaways = 0.03;
    /// <summary>The chance that a world's part and its price are still the same a day later.</summary>
    private const double Lasts = 0.5;
    // How the number of cheap lots goes up and down from day to day, beside the luck of the
    // sellers: seven tenths of a good or a bad day is still there the day after.
    private const double WaveSize = 0.6;
    private const double WaveLasts = 0.7;

    /// <summary>
    /// Cheap stock as it really comes: a seller puts up several lots of one size at once, the sellers
    /// of one world ask about the same, and most of it stays on the same few worlds for days.
    /// </summary>
    private void Stacks(int i, Supply supply, int region, double often, double[] price, List<Offer>[] found, ref long number)
    {
        var mix = supply.Lots.Scaled(scenario.LotSizes);
        var worlds = Enumerable.Range(0, Names.Length).Where(x => IsEuropean(x) == (region == 1) && Names[x] != Home).ToArray();
        var parts = new double[worlds.Length];
        var waves = Waves(i, region, supply.Opening);
        var sellers = Lines[i].Consumable || Lines[i].Name.StartsWith("Wide Spectrum", StringComparison.Ordinal) ? SellersPiles : SellersFew;
        var perStep = supply.LotsPerDay * often / sellers.Mean / StepsPerDay;
        var changes = worlds.Select(x => Luck.Uniform(Luck.Key(seed, 70, i, x))).ToArray();
        // Hours is about the lots worth buying: with these a lot at each price stays as long as it should beside them.
        static double PriceAt(double[]? shares, double part) => shares is null ? UsualShare(part) : Supply.Along(shares, part);
        var hours = supply.Hours / Supply.StaysWhenCheap(x => PriceAt(supply.Shares, x));
        var hoursLately = supply.Hours / Supply.StaysWhenCheap(x => PriceAt(supply.Lately ?? supply.Shares, x));
        for (var s = 0; s < Steps; s++)
        {
            var day = s / (double)StepsPerDay;
            var from = waves[(int)day];
            // The prices of the last days before the opening go back to the usual ones world by world.
            var asBefore = Math.Pow(WaveLasts, Math.Max(0, day - WarmupDays - scenario.Covered));
            var arrivals = Luck.Poisson(Luck.Key(seed, 63, i, s, region), perStep * (from + (waves[(int)day + 1] - from) * (day - (int)day)));
            for (var n = 0; n < arrivals; n++)
            {
                var key = Luck.Key(seed, 64, i, s, n * 2 + region);
                for (var w = 0; w < worlds.Length; w++)
                    parts[w] = Math.Exp(Favour * Luck.Normal(Lasting(60, i, worlds[w], day)));
                var picked = Pick(parts, Luck.Uniform(Luck.Mix(key ^ 1)));
                var world = worlds[picked];
                var lately = changes[picked] < asBefore;
                var shares = lately ? supply.Lately ?? supply.Shares : supply.Shares;
                // Nine in ten ask what the others on that world ask. The very cheapest are among those who
                // do not: 175 piles of popcorn like that stood on 145 worlds and days, and not on a few.
                var like = Luck.Uniform(Luck.Mix(key ^ 3));
                var mood = Luck.Uniform(Luck.Mix(key ^ 2)) >= Alone ? Giveaways + (1 - Giveaways) * Luck.Uniform(Lasting(61, i, world, day))
                    : like < Giveaways / Alone ? like * Alone : Giveaways + (1 - Giveaways) * (like - Giveaways / Alone) / (1 - Giveaways / Alone);
                var asked = (uint)Math.Max(1, Math.Round(price[s] * PriceAt(shares, mood)));
                var at = (s + Luck.Uniform(Luck.Mix(key ^ 7))) * StepMinutes;
                var count = sellers.Draw(Luck.Uniform(Luck.Mix(key ^ 8)));
                var size = mix.Draw(Luck.Uniform(Luck.Mix(key ^ 9)));
                // The pile stands whole until buyers get to it and then goes lot by lot. The large ones are
                // found the sooner for it, so that a lot stays up as long as it should on average.
                var stays = (lately ? hoursLately : hours) * Supply.Stays(mood) * scenario.LotLife;
                var gone = at + Life(key) * stays / Supply.UsualHours * (1 - NextOfPile * (count - 1) / 2);
                for (var k = 0; k < count; k++, gone += NextOfPile * stays * 60)
                {
                    var own = Luck.Key(seed, 65, (long)key, k);
                    found[world].Add(new(((long)i << 32) + ++number, asked,
                        (uint)(Luck.Uniform(Luck.Mix(own ^ 5)) < SameSize ? size : mix.Draw(Luck.Uniform(Luck.Mix(own ^ 6)))), at, gone));
                }
            }
        }
    }

    /// <summary>
    /// A draw that stays the same for days on one world: every day it is drawn again with even
    /// odds, and half of those times comes back to what is usual there.
    /// </summary>
    private ulong Lasting(int stream, int line, int world, double day)
    {
        // Not every world changes at midnight.
        var last = (int)(day + Luck.Uniform(Luck.Key(seed, stream + 6, line, world)));
        for (; last > 0; last--)
        {
            var key = Luck.Key(seed, stream + 8, line, world, last);
            if (Luck.Uniform(key) >= Lasts)
                return Luck.Uniform(Luck.Mix(key ^ 1)) < 0.5 ? Luck.Mix(key ^ 2) : Luck.Key(seed, stream, line, world);
        }
        return Luck.Key(seed, stream, line, world);
    }

    /// <summary>
    /// Good and bad days for a whole region, as a factor at each midnight. The trader opens in
    /// what the last two days were like, and from there it goes back to the average.
    /// </summary>
    private double[] Waves(int line, int region, double opening)
    {
        var level = Math.Log(opening);
        return Enumerable.Range(0, Steps / StepsPerDay + 2).Select(midnight =>
        {
            var day = midnight - WarmupDays - scenario.Covered;
            var lasts = Math.Pow(WaveLasts, Math.Clamp(day, 0, 1));
            if (day > 0)
                level = level * lasts + WaveSize * Math.Sqrt(1 - lasts * lasts) * Luck.Normal(Luck.Key(seed, 62, line, region, midnight - WarmupDays));
            // Around the average, not around the middle of the logarithm.
            return Math.Exp(level - WaveSize * WaveSize / 2 * (1 - Math.Pow(WaveLasts, 2 * Math.Max(0, day))));
        }).ToArray();
    }

    private static int Pick(double[] parts, double uniform)
    {
        var left = uniform * parts.Sum();
        for (var k = 0; k < parts.Length - 1; k++)
            if ((left -= parts[k]) < 0)
                return k;
        return parts.Length - 1;
    }

    /// <summary>What sold in the weeks before the markets start, ending at this price.</summary>
    private void Past(int i, double price)
    {
        var line = Lines[i];
        for (var day = 1; day <= HistoryDays - WarmupDays; day++)
        {
            price *= Math.Exp(line.Wander * scenario.Volatility * Luck.Normal(Luck.Key(seed, 50, i, day)));
            var count = Luck.Poisson(Luck.Key(seed, 51, i, day), line.UnitsPerDay * scenario.Demand / wanted[i].Mean);
            for (var n = 0; n < count; n++)
            {
                var key = Luck.Key(seed, 52, i, day, n);
                var paid = price * Math.Exp(line.Swing * scenario.Volatility * Luck.Normal(Luck.Mix(key ^ 1)));
                sales[i].Add(new((Luck.Uniform(Luck.Mix(key ^ 2)) - day) * 24 * 60, (uint)Math.Max(1, paid),
                    (uint)wanted[i].Draw(Luck.Uniform(Luck.Mix(key ^ 3))), false));
            }
        }
        sales[i].Sort((a, b) => a.At.CompareTo(b.At));
    }

    private static double[] Normalise(double[] weights)
    {
        var total = weights.Sum();
        return weights.Select(x => x / total).ToArray();
    }
}
