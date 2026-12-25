using System.Globalization;
using System.Text;
using System.Text.Json;
using SmartUndercutBot.Simulation;

// run <file.json> [--seeds 20] [--days 14] [--only key,key] [--set name=value]... [--seconds 50] [--threads 1]
// versus <name> [--before name=value]... [--after name=value]...   both with the same luck, and their comparison (options as above)
// compare <before.json> <after.json> [--all]
// game [--seeds 8]      the two days its books cover, beside what comes out here
// supply [--seeds 8]    what the other worlds hold, line by line, beside what was measured
// board [--seeds 8]     how fast listings sell by their place on the home board
// why, lines, trips [--only key] [--seeds n]     what was passed over, where the money comes from, and every trip of the last seed
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
// The game may be running beside this. It gets out of the way, and uses one core unless told otherwise.
System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.Idle;
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
var seeds = int.Parse(Option("--seeds") ?? "20");
var threads = new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Option("--threads") ?? "1") };
// Runs that were not started by then wait for the same command to be given again.
var until = DateTime.UtcNow.AddSeconds(double.Parse(Option("--seconds") ?? "50"));

switch (args.FirstOrDefault())
{
    case "run":
        Play([(args[1], ["--set"])]);
        return;
    case "versus":
    {
        var (before, after) = ($"{args[1]}.before.json", $"{args[1]}.after.json");
        if (Play([(before, ["--set", "--before"]), (after, ["--set", "--after"])]))
            Compare(Load(before)!, Load(after)!, args.Contains("--all"));
        return;
    }
    case "compare":
        Compare(Load(args[1])!, Load(args[2])!, args.Contains("--all"));
        return;
    case "game":
        AgainstTheGame(Few("books"));
        return;
    case "supply":
        Offered(seeds);
        return;
    case "board":
        Board(seeds, threads);
        return;
    case "why":
        Why(Few("ordinary", explain: true), Option("--line"));
        return;
    case "lines":
        ByLine(Few("ordinary"));
        return;
    case "trips":
        Trips(Few("snapshot"));
        return;
    default:
        Console.WriteLine("run <file> | versus <name> | compare <before> <after> | game | supply | board | why | lines | trips");
        return;
}

Settings Changed(Scenario scenario, params string[] by)
{
    var settings = scenario.Settings;
    for (var i = 0; i + 1 < args.Length; i++)
        if (by.Contains(args[i]))
            settings = settings.With(args[i + 1]);
    return settings;
}

Scenario[] Asked(string? usual) => Scenario.All.Where(x => (Option("--only") ?? usual) is not { } only || only.Split(',').Any(y =>
        y == x.Key || y == "europe" && x.Europe > 0 || y == "old" && x.Europe == 0))
    .Select(x => Option("--days") is { } days ? x with { Days = double.Parse(days) } : x).ToArray();

static Run? Load(string file) => File.Exists(file) ? JsonSerializer.Deserialize<Run>(File.ReadAllText(file)) : null;

// Plays every situation with every seed, one file for each side. What a file holds already is
// kept, so a long comparison can be made a minute at a time.
bool Play((string File, string[] Changes)[] sides)
{
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var jobs = Enumerable.Range(1, seeds).SelectMany(seed => Asked(null).SelectMany(x => sides.Select(side => (side.File, side.Changes, Scenario: x, Seed: seed)))).ToArray();
    var asked = sides.ToDictionary(x => x.File, x => string.Join(" ", Enumerable.Range(0, args.Length - 1)
        .Where(i => x.Changes.Contains(args[i]) || args[i] == "--days").Select(i => args[i] == "--days" ? $"{args[i + 1]} days" : args[i + 1])));
    var rows = sides.ToDictionary(x => x.File, x => Load(x.File) is { } old && old.Version == Decisions.Version && old.Changed == asked[x.File] ? old.Rows.ToList() : []);
    var left = jobs.Where(x => !rows[x.File].Any(y => y.Scenario == x.Scenario.Key && y.Seed == x.Seed)).ToArray();
    var done = 0;
    Parallel.ForEach(left, threads, job =>
    {
        if (DateTime.UtcNow > until)
            return;
        var figures = Simulation.Run(job.Scenario, Changed(job.Scenario, job.Changes), (ulong)job.Seed).Figures.ToDictionary();
        lock (rows)
        {
            done++;
            rows[job.File].Add(new(job.Scenario.Key, job.Scenario.Title, job.Seed, figures));
            var order = rows[job.File].OrderBy(x => Scenario.All.ToList().FindIndex(y => y.Key == x.Scenario)).ThenBy(x => x.Seed);
            File.WriteAllText(job.File, JsonSerializer.Serialize(new Run(Decisions.Version, order.ToArray(), asked[job.File])));
        }
    });
    Console.WriteLine($"{Decisions.Version}: {done} runs in {clock.Elapsed.TotalSeconds:N0} s" + (done < left.Length ? $", {left.Length - done} to go: give the same command again" : ""));
    return done == left.Length;
}

(Scenario Scenario, Results[] Runs) Few(string usual, bool explain = false)
{
    var scenario = Asked(usual)[0];
    var runs = new Results[seeds];
    Parallel.For(0, seeds, threads, n => runs[n] = Simulation.Run(scenario, Changed(scenario, "--set"), (ulong)n + 1, explain: explain));
    return (scenario, runs);
}

// One run as a log would show it.
static void Trips((Scenario Scenario, Results[] Runs) played)
{
    var run = played.Runs[^1];
    Console.WriteLine($"{played.Scenario.Title}, seed {played.Runs.Length} ({Decisions.Version}): hour, minutes, worlds read, open slots, gil left; lots of a line on a world with their margins");
    foreach (var trip in run.Trips)
        Console.WriteLine($"{(trip.Left - World.Start) / 60,6:N1} h {trip.Minutes,3:N0} min {trip.Read.Count,2} worlds {trip.OpenSlots,2} open{(trip.Stocked ? ", stocked" : "")} {trip.GilLeft,10:N0} left; " +
            string.Join("; ", trip.Bought.GroupBy(x => (x.Line, x.World)).Select(x => $"{x.Count()} {run.Lines[x.Key.Line].Short} {run.Names[x.Key.World]} {x.Min(y => y.Margin):N0}-{x.Max(y => y.Margin):N0}%")));
}

// What stood in the way of the lots that were never bought.
static void Why((Scenario Scenario, Results[] Runs) played, string? only)
{
    var (runs, seeds) = (played.Runs, played.Runs.Length);
    string Name(int line) => runs[0].Lines[line].Name;
    var wanted = runs.SelectMany(x => x.Reasons).Where(x => only is null || Name(x.Key.Line).Contains(only)).ToArray();
    foreach (var reason in wanted.GroupBy(x => x.Key.Reason).OrderByDescending(x => x.Sum(y => y.Value)))
        Console.WriteLine($"{reason.Sum(x => x.Value) / seeds,10:N0} a day  {reason.Key}   " + string.Join(", ", reason.GroupBy(x => x.Key.Line)
            .OrderByDescending(x => x.Sum(y => y.Value)).Take(6).Select(x => $"{Name(x.Key).Replace("Craftsman's ", "").Replace("Grade 4 Gemdraught of ", "").Replace("General-purpose ", "")} {x.Sum(y => y.Value) / seeds / 1000:N0}k")));
}

// Where the profit of one situation comes from, and what was passed over.
static void ByLine((Scenario Scenario, Results[] Runs) played)
{
    var runs = played.Runs;
    double Mean(int line, Func<LineResult, double> figure) => runs.Average(x => figure(x.Lines[line]));
    Console.WriteLine($"{played.Scenario.Title}, a day, average of {runs.Length} runs ({Decisions.Version})");
    Console.WriteLine($"{"",-36} {"profit",9} {"offered",9} {"bought",9} {"unseen",9} | {"units bought",12} {"offered",9} {"sold",8} {"market",8} {"share",6} | {"slots",6} {"sales",6} {"left",7} {"of sales",8}");
    foreach (var line in Enumerable.Range(0, runs[0].Lines.Count).OrderByDescending(x => Mean(x, y => y.Offered)))
        Console.WriteLine($"{runs[0].Lines[line].Name,-36} {Mean(line, x => x.Profit),9:N0} {Mean(line, x => x.Offered),9:N0} {Mean(line, x => x.Bought),9:N0} {Mean(line, x => x.NeverSeen),9:N0} | " +
            $"{Mean(line, x => x.UnitsBought),12:N1} {Mean(line, x => x.UnitsOffered),9:N1} {Mean(line, x => x.UnitsSold),8:N1} {Mean(line, x => x.Market),8:N1} {Mean(line, x => x.UnitsSold / x.Market),6:P0} | " +
            $"{Mean(line, x => x.Listed),6:N1} {Mean(line, x => x.Sales),6:N1} {Mean(line, x => x.UnitsLeft),7:N0} {Mean(line, x => x.Ours) / Math.Max(1e-9, Mean(line, x => x.Everyones)),8:P0}");
}

static void Compare(Run before, Run after, bool all)
{
    static double Mean(IEnumerable<double> x) => x.DefaultIfEmpty().Average();
    static string Side(Run run) => run.Changed is { Length: > 0 } changed ? $"{run.Version} ({changed})" : run.Version;
    var text = new StringBuilder();
    text.AppendLine($"Synthetic markets, {before.Rows.GroupBy(x => x.Scenario).Max(x => x.Count())} random seeds each. {Side(before)} against {Side(after)}.").AppendLine();
    text.AppendLine("| Situation | Profit a day before | after | Change | 95% range of the change | Better in | Wealth gained before | after | Hours away before | after | Slots used before | after |");
    text.AppendLine("|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|");
    foreach (var group in before.Rows.GroupBy(x => (x.Scenario, x.Title)))
    {
        var pairs = group.Join(after.Rows.Where(x => x.Scenario == group.Key.Scenario), x => x.Seed, x => x.Seed, (a, b) => (A: a.Figures, B: b.Figures)).ToArray();
        if (pairs.Length == 0)
            continue;
        double A(string name) => Mean(pairs.Select(x => x.A.GetValueOrDefault(name)));
        double B(string name) => Mean(pairs.Select(x => x.B.GetValueOrDefault(name)));
        var difference = pairs.Select(x => x.B["Profit a day"] - x.A["Profit a day"]).ToArray();
        var mean = Mean(difference);
        var error = difference.Length < 2 ? 0 : Math.Sqrt(difference.Sum(x => (x - mean) * (x - mean)) / (difference.Length - 1) / difference.Length) * 2;
        text.AppendLine($"| {group.Key.Title} | {A("Profit a day"):N0} | {B("Profit a day"):N0} | {(A("Profit a day") > 0 ? mean / A("Profit a day") : 0):+0%;-0%;0%} | " +
            $"{mean - error:+#,0;-#,0} to {mean + error:+#,0;-#,0} | {pairs.Count(x => x.B["Profit a day"] > x.A["Profit a day"])} of {pairs.Length} | " +
            $"{A("Gain in wealth"):N0} | {B("Gain in wealth"):N0} | {A("Hours away"):N0} | {B("Hours away"):N0} | {A("Slots in use"):P0} | {B("Slots in use"):P0} |");
    }
    if (all)
        foreach (var group in before.Rows.GroupBy(x => (x.Scenario, x.Title)))
        {
            text.AppendLine().AppendLine($"### {group.Key.Title}").AppendLine().AppendLine("| | Before | After |").AppendLine("|---|--:|--:|");
            foreach (var name in group.First().Figures.Keys)
            {
                var a = Mean(group.Select(x => x.Figures[name]));
                var b = Mean(after.Rows.Where(x => x.Scenario == group.Key.Scenario).Select(x => x.Figures.GetValueOrDefault(name)));
                var format = Results.IsPart(name) ? "P1" : Math.Abs(a) < 10 && Math.Abs(b) < 10 ? "N2" : Math.Abs(a) < 1000 && Math.Abs(b) < 1000 ? "N1" : "N0";
                text.AppendLine($"| {name} | {a.ToString(format)} | {b.ToString(format)} |");
            }
        }
    Console.Write(text);
}

static void Board(int seeds, ParallelOptions threads)
{
    // The same count as was made on the real home world one afternoon, for the same lines
    // and hours: how many listing-days each place on the board gets, and how many sales.
    // Real: place 1 1.69, places 2-5 0.38, 6-11 0.18, further 0.05 (23 sales); over all
    // 109 markets watched (137 sales) 1.34, 0.52, 0.29 and 0.05.
    string[] watched = ["Popcorn", "Gemdraught", "Potage", "Nachos", "Mason", "Multifaceted", "Spectrum", "Jet Black", "Pure White", "Pastel Pink", "Command", "Cunning Materia XII"];
    var time = new double[12];
    var sold = new double[12];
    var priceTime = new double[5];
    var priceSold = new double[5];
    static int Place(int k) => Math.Min(k, 11);
    static int Dear(double over) => over <= 0 ? 0 : over < .01 ? 1 : over < .03 ? 2 : over < .10 ? 3 : 4;
    for (var seed = 1; seed <= seeds; seed++)
    {
        var world = new World(new("board", "") { Days = 3 }, Lines.All.Where(x => watched.Any(x.Name.Contains)).ToArray(), (ulong)seed);
        while (world.Now < world.End)
        {
            if (world.Hour(world.Now) is < 14.7 or > 19.6)
            {
                world.Step();
                continue;
            }
            // Sales between two looks, matched to the listings seen at the first one.
            var before = world.Lines.Select((_, i) => world.Board(i).Take(60).ToArray()).ToArray();
            var from = world.Now;
            for (var n = 0; n < 3 && world.Now < world.End; n++)
                world.Step();
            for (var i = 0; i < before.Length; i++)
            {
                var gone = world.Sales(i).Where(x => x.At >= from).Select(x => (x.Price, x.Units)).ToList();
                for (var k = 0; k < before[i].Length; k++)
                {
                    var row = before[i][k];
                    var over = row.Price / (double)before[i][0].Price - 1;
                    time[Place(k)] += 15d / 1440;
                    priceTime[Dear(over)] += 15d / 1440;
                    if (!gone.Remove((row.Price, row.Units)))
                        continue;
                    sold[Place(k)]++;
                    priceSold[Dear(over)]++;
                }
            }
        }
    }
    // What everybody sells in a day, against the figure each line was given.
    var worlds = new World[seeds];
    Parallel.For(0, seeds, threads, n =>
    {
        worlds[n] = new World(new("board", "") { Days = 13 }, Lines.All, (ulong)n + 1);
        while (worlds[n].Now < worlds[n].End)
            worlds[n].Step();
    });
    double given = 0, made = 0;
    foreach (var (spec, i) in Lines.All.Select((x, i) => (x, i)))
    {
        HomeSale[] Week(World world) => world.Sales(i).Where(x => world.Now - x.At < 7 * 1440).ToArray();
        var units = worlds.Average(x => Week(x).Sum(y => y.Units) / 7d);
        given += spec.UnitsPerDay * spec.Price;
        made += units * spec.Price;
        Console.WriteLine($"{spec.Name,-40} units a day {units,8:N1} of {spec.UnitsPerDay,8:N1} ({units / spec.UnitsPerDay - 1,5:+0%;-0%;0%})   sales {worlds.Average(x => Week(x).Length / 7d),6:N1}   " +
            $"cheapest/usual {worlds.Average(x => x.Board(i)[0].Price / x.Fair(i)):0.00}   listings {worlds.Average(x => x.Board(i).Count),5:N1}   of 99 {worlds.Average(x => x.Board(i).Count(y => y.Units == 99)),5:N1}");
    }
    Console.WriteLine($"all lines together by value: {made / given - 1:+0%;-0%;0%}");
    Console.WriteLine("sales a listing-day by place:   " + string.Join("  ", time.Select((x, i) => $"{(i == 11 ? "12+" : (i + 1).ToString())}: {sold[i] / x:0.00}")));
    Console.WriteLine("by price over the cheapest:     " + string.Join("  ", priceTime.Select((x, i) => $"{new[] { "same", "<1%", "<3%", "<10%", "more" }[i]}: {priceSold[i] / Math.Max(1e-9, x):0.00}")));
}

static void AgainstTheGame((Scenario Scenario, Results[] Runs) played)
{
    Console.WriteLine($"{played.Scenario.Title}, {played.Runs.Length} seeds ({Decisions.Version})");
    Console.WriteLine($"{"",-56} {"game",12} {"simulator",12}   lowest to highest");
    foreach (var (figure, value, note) in Game.Books)
    {
        var made = played.Runs.Select(x => x.Figures.GetValueOrDefault(figure)).ToArray();
        string Shown(double x) => x.ToString(Results.IsPart(figure) ? "P0" : value is > 0 and < 100 ? "N2" : "N0");
        Console.WriteLine($"{figure,-56} {Shown(value),12} {Shown(made.Average()),12}   {Shown(made.Min())} to {Shown(made.Max())}{(note.Length > 0 ? $"   ({note})" : "")}");
    }
}

// What stands on the other worlds when the trader starts and what comes up in a day, at the most a
// food or potion may cost: 20% margin after the 5% buyer's tax, on what the plugin would expect to
// get at home. "Measured" is what the market database gives for the last two days.
static void Offered(int seeds)
{
    var scenario = Scenario.All.First(x => x.Key == "snapshot") with { Days = 4 };
    var worlds = Enumerable.Range(1, seeds).Select(x => new World(scenario, December.Lines, (ulong)x)).ToArray();
    foreach (var world in worlds)
        while (world.Now < World.Start)
            world.Step();
    Console.WriteLine($"{"",-32} {"region",-8} {"measured",8} {"units a day",11} {"lots",5} | {"standing",8} {"units",6} {"worlds",6} {"deepest",7} {"cheapest at",11} | {"largest world",13} {"at 45%+",7} | home price against the measured one");
    for (var i = 0; i < December.Lines.Count; i++)
        foreach (var europe in new[] { false, true })
        {
            var rows = worlds.Select(w =>
            {
                var sold = w.Sales(i).Select(x => (double)x.Price).Order().ToArray();
                var home = Math.Min(sold.Length == 0 ? double.MaxValue : sold[sold.Length / 2], w.Board(i)[0].Price);
                var bar = home / 1.26;
                var lots = Enumerable.Range(0, w.Names.Length).Where(x => World.IsEuropean(x) == europe).SelectMany(x => w.AllOffers(i, x).Select(y => (World: x, Offer: y))).ToArray();
                var day = lots.Where(x => x.Offer.Appears >= World.Start && x.Offer.Appears < World.Start + 1440).ToArray();
                var up = lots.Where(x => x.Offer.IsUp(World.Start) && x.Offer.Price <= bar).ToArray();
                // Of the lots that sold in one day, those on the world with the most of them, over all the days there are.
                var days = lots.Where(x => x.Offer.Price <= bar && x.Offer.Vanishes < World.Start + scenario.Days * 1440)
                    .GroupBy(x => (int)(x.Offer.Vanishes / 1440)).Where(x => x.Count() >= 5).ToArray();
                return (Lots: day.Count(x => x.Offer.Price <= bar), Units: day.Where(x => x.Offer.Price <= bar).Sum(x => x.Offer.Units),
                    Up: up.Length, UpUnits: up.Sum(x => x.Offer.Units), Worlds: up.Select(x => x.World).Distinct().Count(),
                    Deepest: up.GroupBy(x => x.World).Select(x => x.Count()).DefaultIfEmpty().Max(),
                    Largest: days.Sum(x => x.GroupBy(y => y.World).Max(y => y.Count())) / (double)Math.Max(1, days.Sum(x => x.Count())),
                    Deals: day.Count(x => x.Offer.Price <= home / 1.05 / 1.45), Share: up.Select(x => x.Offer.Price / home).DefaultIfEmpty(1).Min(), Home: home / December.Lines[i].Price);
            }).ToArray();
            var measured = (europe ? December.Lines[i].Europe : December.Lines[i].America)?.UnitsUnder(1 / 1.26) ?? 0;
            Console.WriteLine($"{(europe ? "" : December.Lines[i].Name.Replace("Grade 4 Gemdraught of ", "")),-32} {(europe ? "Europe" : "America"),-8} {measured,8:N0} {rows.Average(x => x.Units),11:N0} {rows.Average(x => x.Lots),5:N0} | " +
                $"{rows.Average(x => x.Up),8:N0} {rows.Average(x => x.UpUnits),6:N0} {rows.Average(x => x.Worlds),6:N1} {rows.Average(x => x.Deepest),7:N1} {rows.Average(x => x.Share),11:P0} | {rows.Average(x => x.Largest),13:P0} {rows.Average(x => x.Deals),7:N1} | " +
                $"{rows.Average(x => x.Home),6:P1} ({rows.Select(x => x.Home).Order().ElementAt(seeds / 10):P0} to {rows.Select(x => x.Home).OrderDescending().ElementAt(seeds / 10):P0})");
        }
}

internal sealed record Row(string Scenario, string Title, int Seed, Dictionary<string, double> Figures);

/// <param name="Changed">The settings changed for it, and how long it ran when that was asked for.</param>
internal sealed record Run(string Version, Row[] Rows, string? Changed = null);
