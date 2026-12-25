namespace SmartUndercutBot.Simulation;

/// <summary>One lot bought.</summary>
/// <param name="Margin">Profit expected when it was bought, in percent of its cost.</param>
/// <param name="DaysHeld">Days until what was there already would be sold, by the planner's own reckoning.</param>
internal sealed record Purchase(int Line, int World, uint Units, long Gil, double Margin, double DaysHeld)
{
    /// <summary>Whether it was bought on top of what the plan chose.</summary>
    public bool PastThePlan { get; init; }
}

/// <summary>One trip as it went.</summary>
/// <param name="Left">When it started, in minutes from the start of the markets.</param>
/// <param name="Read">Worlds whose boards were read or bought from.</param>
/// <param name="OpenSlots">Sale slots open when it left.</param>
/// <param name="Stocked">Whether it left although there was enough stock, which it does once an hour.</param>
/// <param name="GilLeft">Gil in the wallet when it was back.</param>
internal sealed record TripRecord(TripKind Kind, double Left, double Minutes, IReadOnlyCollection<int> Read,
    IReadOnlyList<Purchase> Bought, int Gone, int OpenSlots, bool Stocked, long GilLeft);

/// <summary>What one run came to.</summary>
internal sealed class Results(World world, Scenario scenario)
{
    /// <summary>The figures that are parts of a whole, shown as percentages.</summary>
    public static bool IsPart(string figure) => figure.StartsWith("Share ", StringComparison.Ordinal) || figure.StartsWith("Part ", StringComparison.Ordinal) ||
        figure.Contains(": share of", StringComparison.Ordinal) ||
        figure is "Slots in use" or "Wealth in stock" or "Most wealth in stock" or "Largest drop in wealth" or "Margin on slow goods" or "Margin expected when buying";

    private readonly double days = scenario.Days;
    private readonly double[] profitOf = new double[world.Lines.Count];
    private readonly int[] marketWhileListed = new int[world.Lines.Count];
    private readonly int[] oursWhileListed = new int[world.Lines.Count];
    private double openingWealth;
    private double revenue, netRevenue, costOfSales, losses;
    private double listedMinutes, hoursListedOfSales;
    private int sales, passes;
    private double stockCost, stockShare, peakShare;
    private double peakWealth, drawdown;
    private readonly List<TripRecord> trips = [];
    private double minutesAway;
    private double homeMinutes, fullMinutes, openSlots, openSlotMinutes, openBesideCapped, bagUnits, cappedUnits, gil;
    private long lowestGil = long.MaxValue;
    private readonly double[] unitsHeld = new double[world.Lines.Count];
    private readonly double[] unitsInBags = new double[world.Lines.Count];
    private readonly double[] mostInBags = new double[world.Lines.Count];
    private readonly double[] daysHeld = new double[world.Lines.Count];
    private readonly double[] listingMinutes = new double[world.Lines.Count];
    private double closingWealth, closingStock, closingStockValue;
    private double slowCost, slowListings, slowCostOfSales, slowHours;
    private int mostSlowListings;
    private int slowSales;

    /// <summary>The figures reported, in the order they are shown.</summary>
    public IReadOnlyDictionary<string, double> Figures { get; private set; } = new Dictionary<string, double>();

    public IReadOnlyList<TripRecord> Trips => trips;
    public string[] Names => world.Names;

    /// <summary>The most listings up at any moment, together and of one item.</summary>
    public int MostListings { get; private set; }
    public int MostOfOneItem { get; private set; }

    /// <summary>For the "why" command: the last thing that stood in the way of a lot, by lot.</summary>
    public Dictionary<long, (int Line, string Reason)>? PassedOver { get; set; }
    /// <summary>Profit a day in lots that were never bought, by line and reason.</summary>
    public Dictionary<(int Line, string Reason), double> Reasons { get; } = [];

    /// <summary>Where the money came from and what was passed over, line by line.</summary>
    public IReadOnlyList<LineResult> Lines { get; private set; } = [];

    public void Open(Trader trader) => openingWealth = peakWealth = Wealth(trader, 0);

    /// <summary>Gil plus stock at what it would fetch today after the fee.</summary>
    private double Wealth(Trader trader, long pending) => trader.Gil + pending + StockValue(trader);

    private double StockValue(Trader trader)
    {
        var keeps = 1 - (double)scenario.SellerFeePercent / 100;
        var value = 0d;
        for (var i = 0; i < trader.Positions.Length; i++)
            value += trader.Positions[i].Units * world.Fair(i) * keeps;
        return value;
    }

    private static double Middle(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    /// <summary>Sales at home while one of our listings of that line was up, and how many were ours.</summary>
    public void Seen(int line, int market, int ours)
    {
        marketWhileListed[line] += market;
        oursWhileListed[line] += ours;
    }

    public void Pass(Trader trader, long pending)
    {
        listedMinutes += trader.Listings.Count * World.StepMinutes;
        foreach (var listing in trader.Listings)
            listingMinutes[listing.Line] += World.StepMinutes;
        lowestGil = Math.Min(lowestGil, trader.Gil + pending);
        if (trader.AtHome)
        {
            openSlotMinutes += trader.FreeSaleSlots * World.StepMinutes;
            // From the first midnight on: how many slots were open at the start says nothing about the rules.
            if (world.Now >= World.Start + (24 - scenario.OpensAt) * 60)
            {
                homeMinutes += World.StepMinutes;
                fullMinutes += trader.FreeSaleSlots == 0 ? World.StepMinutes : 0;
                openSlots += trader.FreeSaleSlots * World.StepMinutes;
            }
            if (trader.FreeSaleSlots > 0 && trader.UnlistableUnits().Any(x => x.WholeListing))
                openBesideCapped += trader.FreeSaleSlots * World.StepMinutes;
        }
        // Once an hour is often enough for the slow-moving figures.
        if (passes++ % 12 != 0)
            return;
        MostListings = Math.Max(MostListings, trader.Listings.Count);
        MostOfOneItem = Math.Max(MostOfOneItem, trader.Listings.GroupBy(x => x.Line).Select(x => x.Count()).DefaultIfEmpty().Max());
        gil += trader.Gil + pending;
        cappedUnits += trader.UnlistableUnits().Sum(x => (double)x.Units);
        for (var i = 0; i < trader.Positions.Length; i++)
            if (trader.Positions[i].Units > 0)
            {
                unitsHeld[i] += trader.Positions[i].Units;
                unitsInBags[i] += trader.Positions[i].InBags;
                bagUnits += trader.Positions[i].InBags;
                mostInBags[i] = Math.Max(mostInBags[i], trader.Positions[i].InBags);
                daysHeld[i] += trader.DaysHeld(i);
            }
        var stock = StockValue(trader);
        var wealth = trader.Gil + pending + stock;
        stockCost += trader.Positions.Sum(x => x.Cost);
        slowCost += trader.Positions.Where((_, i) => world.Lines[i].Slow).Sum(x => x.Cost);
        var slow = trader.Listings.Count(x => world.Lines[x.Line].Slow);
        slowListings += slow;
        mostSlowListings = Math.Max(mostSlowListings, slow);
        stockShare += stock / wealth;
        peakShare = Math.Max(peakShare, stock / wealth);
        peakWealth = Math.Max(peakWealth, wealth);
        drawdown = Math.Max(drawdown, 1 - wealth / peakWealth);
    }

    public void Sold(OwnListing listing, HomeSale sale, long net, double cost)
    {
        profitOf[listing.Line] += net - cost;
        sales++;
        revenue += (double)sale.Price * sale.Units;
        netRevenue += net;
        costOfSales += cost;
        losses += Math.Max(0, cost - net);
        hoursListedOfSales += (sale.At - listing.ListedAt) / 60;
        if (!world.Lines[listing.Line].Slow)
            return;
        slowSales++;
        slowCostOfSales += cost;
        slowHours += (sale.At - listing.ListedAt) / 60;
    }

    public void Trip(TripRecord trip)
    {
        trips.Add(trip);
        minutesAway += trip.Minutes;
    }

    /// <summary>Read the home prices and decided against going.</summary>
    public void Stayed(double minutes) => minutesAway += minutes;

    public void Close(Trader trader)
    {
        closingWealth = Wealth(trader, 0);
        closingStock = trader.Positions.Sum(x => x.Cost);
        closingStockValue = StockValue(trader);
        var hours = Math.Max(1, (passes + 11) / 12);
        var purchases = trips.SelectMany(x => x.Bought).ToArray();
        var spent = purchases.Sum(x => (double)x.Gil);
        var buying = trips.Where(x => x.Bought.Count > 0).ToArray();
        double Part(IEnumerable<Purchase> of) => of.Sum(x => (double)x.Gil) / Math.Max(1, spent);
        double PartOfTrips(Func<TripRecord, bool> which) => trips.Count(which) / (double)Math.Max(1, trips.Count);
        var visits = trips.Sum(x => x.Read.Count);
        // Lots of one line taken from one board on one trip.
        var boards = trips.SelectMany(x => x.Bought.GroupBy(y => (y.Line, y.World)).Select(y => (y.Key.Line, Lots: y.Count()))).ToArray();
        var profit = netRevenue - costOfSales;
        double appeared = 0, taken = 0, unseen = 0;
        var perLine = world.Lines.Select(x => new LineResult(x.Name)).ToArray();
        foreach (var (line, place, offer) in world.AllOffers())
        {
            if (offer.Appears < World.Start || offer.Appears >= world.End)
                continue;
            var bought = !double.IsPositiveInfinity(offer.BoughtAt);
            if (bought)
                perLine[line].UnitsBought += offer.Units / days;
            // Against what the item sold for at home over the next day.
            var cost = offer.Price * 1.05 * offer.Units;
            var gain = world.WentFor(line, offer.Appears) * (1 - (double)scenario.SellerFeePercent / 100) * offer.Units - cost;
            if (gain < 25_000 || gain < cost * 0.25)
                continue;
            appeared += gain;
            perLine[line].Offered += gain / days;
            perLine[line].UnitsOffered += offer.Units / days;
            if (bought)
            {
                taken += gain;
                perLine[line].Bought += gain / days;
            }
            else if (!(world.LastReport(line, place, Math.Min(world.End, offer.Vanishes)) >= offer.Appears) &&
                     !trader.SawBetween(line, place, offer.Appears, offer.Vanishes))
            {
                unseen += gain;
                perLine[line].NeverSeen += gain / days;
            }
            if (!bought && PassedOver is not null)
            {
                var key = (line, PassedOver.TryGetValue(offer.Id, out var why) ? why.Reason : "not known in time");
                Reasons[key] = Reasons.GetValueOrDefault(key) + gain / days;
            }
        }
        for (var i = 0; i < perLine.Length; i++)
        {
            perLine[i].UnitsSold = trader.OwnSales[i].Sum(x => (double)x.Units) / days;
            perLine[i].Sales = trader.OwnSales[i].Count / days;
            perLine[i].Market = world.Lines[i].UnitsPerDay * scenario.Demand;
            perLine[i].Listed = trader.ListedMinutes[i] / (24 * 60) / days;
            perLine[i].UnitsLeft = trader.Positions[i].Units;
            perLine[i].Profit = profitOf[i] / days;
            perLine[i].Ours = oursWhileListed[i] / days;
            perLine[i].Everyones = marketWhileListed[i] / days;
            perLine[i].ListingDays = listingMinutes[i] / (24 * 60) / days;
            perLine[i].UnitsHeld = unitsHeld[i] / hours;
            perLine[i].UnitsInBags = unitsInBags[i] / hours;
            perLine[i].MostInBags = mostInBags[i];
            perLine[i].DaysHeld = daysHeld[i] / hours;
            perLine[i].Spent = purchases.Where(x => x.Line == i).Sum(x => (double)x.Gil) / days;
            perLine[i].BagsAtEnd = trader.Positions[i].InBags;
            perLine[i].DeepBoards = boards.Count(x => x.Line == i && x.Lots >= 5) / (double)Math.Max(1, boards.Count(x => x.Line == i));
        }
        Lines = perLine;
        Figures = new Dictionary<string, double>
        {
            ["Realized profit"] = profit,
            ["Profit a day"] = profit / days,
            ["Gain in wealth"] = closingWealth - openingWealth,
            ["Revenue"] = revenue,
            ["Profit per slot-day"] = profit / Math.Max(1, listedMinutes / (24 * 60)),
            ["Slots in use"] = listedMinutes / (trader.SaleSlots * days * 24 * 60),
            ["Sales"] = sales,
            ["Hours to sell"] = hoursListedOfSales / Math.Max(1, sales),
            ["Days to turn stock over"] = stockCost / hours / Math.Max(1, costOfSales / days),
            ["Wealth in stock"] = stockShare / hours,
            ["Most wealth in stock"] = peakShare,
            ["Largest drop in wealth"] = drawdown,
            ["Sold at a loss of"] = losses,
            ["Stock left at cost"] = closingStock,
            ["Stock left at today's price"] = closingStockValue,
            ["Spent on stock"] = spent,
            ["Trips"] = trips.Count,
            ["Trips that bought nothing"] = trips.Count - buying.Length,
            ["Hours away"] = minutesAway / 60,
            ["Worlds visited"] = visits,
            ["Lots bought"] = purchases.Length,
            ["Lots gone on arrival"] = trips.Sum(x => x.Gone),
            ["Profit offered elsewhere"] = appeared,
            ["Part of it bought"] = appeared <= 0 ? 0 : taken / appeared,
            ["Part gone before anyone reported it"] = appeared <= 0 ? 0 : unseen / appeared,
            ["Share of sales while listed"] = oursWhileListed.Sum() / (double)Math.Max(1, marketWhileListed.Sum()),
            ["Profit a day from slow goods"] = profitOf.Where((_, i) => world.Lines[i].Slow).Sum() / days,
            ["Slow goods held at cost"] = slowCost / hours,
            ["Listings of slow goods"] = slowListings / hours,
            ["Most listings of slow goods"] = mostSlowListings,
            ["Margin on slow goods"] = profitOf.Where((_, i) => world.Lines[i].Slow).Sum() / Math.Max(1, slowCostOfSales),
            ["Hours to sell slow goods"] = slowHours / Math.Max(1, slowSales),
            // How the trading goes: what it costs in time, where the gil is, what lies idle.
            ["Spent a day"] = spent / days,
            ["Income a day"] = netRevenue / days,
            ["Trips a day"] = trips.Count / days,
            ["Hours away a day"] = minutesAway / 60 / days,
            ["Minutes a trip"] = trips.Sum(x => x.Minutes) / Math.Max(1, trips.Count),
            ["Worlds a trip"] = visits / (double)Math.Max(1, trips.Count),
            ["Lots a trip"] = purchases.Length / (double)Math.Max(1, trips.Count),
            ["Lots a day"] = purchases.Length / days,
            ["Spent a trip that bought"] = spent / Math.Max(1, buying.Length),
            ["Gil left by a trip that bought"] = Middle(buying.Select(x => (double)x.GilLeft)),
            ["Share of trips that left with open slots"] = PartOfTrips(x => x.OpenSlots > 0),
            ["Share of trips that left with enough stock"] = PartOfTrips(x => x.Stocked),
            ["Share of visits in Europe"] = trips.Sum(x => x.Read.Count(World.IsEuropean)) / (double)Math.Max(1, visits),
            ["Share of lots from Europe"] = purchases.Count(x => World.IsEuropean(x.World)) / (double)Math.Max(1, purchases.Length),
            ["Share of boards bought from that gave five lots or more"] = boards.Count(x => x.Lots >= 5) / (double)Math.Max(1, boards.Length),
            ["Margin expected when buying"] = purchases.Sum(x => x.Margin / 100 * x.Gil) / Math.Max(1, spent),
            ["Share of gil spent under 25% margin with 2 days held"] = Part(purchases.Where(x => x.Margin < 25 && x.DaysHeld >= 2)),
            ["Share of gil spent under 30% margin with 2 days held"] = Part(purchases.Where(x => x.Margin < 30 && x.DaysHeld >= 2)),
            ["Share of gil spent under 22% margin"] = Part(purchases.Where(x => x.Margin < 22)),
            ["Share of gil spent with 2 days held"] = Part(purchases.Where(x => x.DaysHeld >= 2)),
            ["Share of gil spent past the plan"] = Part(purchases.Where(x => x.PastThePlan)),
            ["Lowest gil"] = lowestGil,
            ["Average gil"] = gil / hours,
            ["Units in the bags"] = bagUnits / hours,
            ["Units in the bags that may not be listed"] = cappedUnits / hours,
            ["Share of time at home with every slot in use"] = fullMinutes / Math.Max(1, homeMinutes),
            ["Open slots at home"] = openSlots / Math.Max(1, homeMinutes),
            ["Open slot hours a day"] = openSlotMinutes / 60 / days,
            ["Open slot hours a day beside capped stock"] = openBesideCapped / 60 / days,
        };
        // The lines the player watches, one by one.
        if (scenario.Europe > 0)
            foreach (var line in perLine.Where((_, i) => world.Lines[i].HighQuality))
            {
                Figures = new Dictionary<string, double>(Figures)
                {
                    [$"{line.Short}: units sold a day"] = line.UnitsSold,
                    [$"{line.Short}: sales a listing-day"] = line.Sales / Math.Max(1e-9, line.ListingDays),
                    [$"{line.Short}: listings"] = line.ListingDays,
                    [$"{line.Short}: units in the bags"] = line.UnitsInBags,
                    [$"{line.Short}: units in the bags at the end"] = line.BagsAtEnd,
                    [$"{line.Short}: days of stock"] = line.DaysHeld,
                    [$"{line.Short}: spent a day"] = line.Spent,
                    [$"{line.Short}: share of boards with five lots or more"] = line.DeepBoards,
                };
            }
    }
}

/// <summary>One line's averages a day.</summary>
internal sealed record LineResult(string Name)
{
    public string Short => Name.Replace("Grade 4 Gemdraught of ", "").Replace("Caramel ", "").Replace("Popoto ", "");
    /// <summary>Profit in the lots that appeared elsewhere at 25% or more, however many units that is.</summary>
    public double Offered { get; set; }
    public double Bought { get; set; }
    /// <summary>Gone again before a player reported them or the trader came by.</summary>
    public double NeverSeen { get; set; }
    public double UnitsOffered { get; set; }
    public double UnitsBought { get; set; }
    public double UnitsSold { get; set; }
    public double Sales { get; set; }
    public double Market { get; set; }
    public double Listed { get; set; }
    public double UnitsLeft { get; set; }
    public double Profit { get; set; }
    /// <summary>Sales at home while one of our listings was up: ours, and all of them.</summary>
    public double Ours { get; set; }
    public double Everyones { get; set; }
    /// <summary>Listings of ours that were up on average, which is how many listing-days there were in a day.</summary>
    public double ListingDays { get; set; }
    public double UnitsHeld { get; set; }
    public double UnitsInBags { get; set; }
    public double MostInBags { get; set; }
    /// <summary>Days until everything owned is sold, by the planner's own reckoning, on average.</summary>
    public double DaysHeld { get; set; }
    public double Spent { get; set; }
    public double BagsAtEnd { get; set; }
    /// <summary>Of the boards bought from, the part that gave five lots or more on one trip.</summary>
    public double DeepBoards { get; set; }
}
