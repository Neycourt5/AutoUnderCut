namespace SmartUndercutBot.Simulation;

/// <summary>What one run came to.</summary>
internal sealed class Results(World world, Scenario scenario)
{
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
    private int trips, emptyTrips, visits, lots, lotsGone;
    private double minutesAway, spent;
    private double closingWealth, closingStock, closingStockValue;
    private double slowCost, slowListings, slowCostOfSales, slowHours;
    private int mostSlowListings;
    private int slowSales;

    /// <summary>The figures reported, in the order they are shown.</summary>
    public IReadOnlyDictionary<string, double> Figures { get; private set; } = new Dictionary<string, double>();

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

    /// <summary>Sales at home while one of our listings of that line was up, and how many were ours.</summary>
    public void Seen(int line, int market, int ours)
    {
        marketWhileListed[line] += market;
        oursWhileListed[line] += ours;
    }

    public void Pass(Trader trader, long pending)
    {
        listedMinutes += trader.Listings.Count * World.StepMinutes;
        // Once an hour is often enough for the slow-moving figures.
        if (passes++ % 12 != 0)
            return;
        MostListings = Math.Max(MostListings, trader.Listings.Count);
        MostOfOneItem = Math.Max(MostOfOneItem, trader.Listings.GroupBy(x => x.Line).Select(x => x.Count()).DefaultIfEmpty().Max());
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

    public void Trip(TripKind kind, double minutes, int worlds, int bought, int gone, long gil, decimal expected)
    {
        trips++;
        minutesAway += minutes;
        visits += worlds;
        lots += bought;
        lotsGone += gone;
        spent += gil;
        if (bought == 0)
            emptyTrips++;
    }

    /// <summary>Read the home prices and decided against going.</summary>
    public void Stayed(double minutes) => minutesAway += minutes;

    public void Close(Trader trader)
    {
        closingWealth = Wealth(trader, 0);
        closingStock = trader.Positions.Sum(x => x.Cost);
        closingStockValue = StockValue(trader);
        var hours = Math.Max(1, (passes + 11) / 12);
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
            ["Trips"] = trips,
            ["Trips that bought nothing"] = emptyTrips,
            ["Hours away"] = minutesAway / 60,
            ["Worlds visited"] = visits,
            ["Lots bought"] = lots,
            ["Lots gone on arrival"] = lotsGone,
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
        };
    }
}

/// <summary>One line's averages a day.</summary>
internal sealed record LineResult(string Name)
{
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
}
