using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using SmartUndercutBot.Simulation;

// run <file.json> [--seeds 20] [--days 14] [--only key,key] [--set name=value]...
// compare <before.json> <after.json> [--all]
// board [--seeds 8]     how fast listings sell by their place on the home board
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
var seeds = int.Parse(Option("--seeds") ?? "20");

switch (args.FirstOrDefault())
{
    case "run":
    {
        var settings = Changed();
        var only = Option("--only")?.Split(',');
        var jobs = Scenario.All.Where(x => only is null || only.Contains(x.Key))
            .Select(x => Option("--days") is { } days ? x with { Days = double.Parse(days) } : x)
            .SelectMany(x => Enumerable.Range(1, seeds).Select(seed => (Scenario: x, Seed: seed))).ToArray();
        var rows = new ConcurrentBag<Row>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 6) }, job =>
            rows.Add(new(job.Scenario.Key, job.Scenario.Title, job.Seed, Simulation.Run(job.Scenario, settings, (ulong)job.Seed).Figures.ToDictionary())));
        File.WriteAllText(args[1], JsonSerializer.Serialize(new Run(Decisions.Version, rows.OrderBy(x => Array.FindIndex(jobs, j => j.Scenario.Key == x.Scenario && j.Seed == x.Seed)).ToArray())));
        Console.WriteLine($"{Decisions.Version}: {jobs.Length} runs in {clock.Elapsed.TotalSeconds:N0} s");
        return;
    }
    case "compare":
        Compare(JsonSerializer.Deserialize<Run>(File.ReadAllText(args[1]))!, JsonSerializer.Deserialize<Run>(File.ReadAllText(args[2]))!, args.Contains("--all"));
        return;
    case "board":
        Board(seeds);
        return;
    case "why":
        Why(Option("--only") ?? "ordinary", Changed(), seeds, Option("--line"));
        return;
    case "lines":
        ByLine(Option("--only") ?? "ordinary", Changed(), seeds);
        return;
    default:
        Console.WriteLine("run <file> | compare <before> <after> | board | lines");
        return;
}

Settings Changed()
{
    var settings = new Settings();
    for (var i = 0; i + 1 < args.Length; i++)
        if (args[i] == "--set")
            settings = settings.With(args[i + 1]);
    return settings;
}

// What stood in the way of the lots that were never bought.
static void Why(string key, Settings settings, int seeds, string? only)
{
    var scenario = Scenario.All.First(x => x.Key == key);
    var runs = new Results[seeds];
    Parallel.For(0, seeds, n => runs[n] = Simulation.Run(scenario, settings, (ulong)n + 1, explain: true));
    string Name(int line) => runs[0].Lines[line].Name;
    var wanted = runs.SelectMany(x => x.Reasons).Where(x => only is null || Name(x.Key.Line).Contains(only)).ToArray();
    foreach (var reason in wanted.GroupBy(x => x.Key.Reason).OrderByDescending(x => x.Sum(y => y.Value)))
        Console.WriteLine($"{reason.Sum(x => x.Value) / seeds,10:N0} a day  {reason.Key}   " + string.Join(", ", reason.GroupBy(x => x.Key.Line)
            .OrderByDescending(x => x.Sum(y => y.Value)).Take(6).Select(x => $"{Name(x.Key).Replace("Craftsman's ", "").Replace("Grade 4 Gemdraught of ", "").Replace("General-purpose ", "")} {x.Sum(y => y.Value) / seeds / 1000:N0}k")));
}

// Where the profit of one situation comes from, and what was passed over.
static void ByLine(string key, Settings settings, int seeds)
{
    var scenario = Scenario.All.First(x => x.Key == key);
    var runs = new Results[seeds];
    Parallel.For(0, seeds, n => runs[n] = Simulation.Run(scenario, settings, (ulong)n + 1));
    double Mean(int line, Func<LineResult, double> figure) => runs.Average(x => figure(x.Lines[line]));
    Console.WriteLine($"{scenario.Title}, a day, average of {seeds} runs ({Decisions.Version})");
    Console.WriteLine($"{"",-36} {"profit",9} {"offered",9} {"bought",9} {"unseen",9} | {"units bought",12} {"offered",9} {"sold",8} {"market",8} {"share",6} | {"slots",6} {"sales",6} {"left",7} {"of sales",8}");
    foreach (var line in Enumerable.Range(0, runs[0].Lines.Count).OrderByDescending(x => Mean(x, y => y.Offered)))
        Console.WriteLine($"{runs[0].Lines[line].Name,-36} {Mean(line, x => x.Profit),9:N0} {Mean(line, x => x.Offered),9:N0} {Mean(line, x => x.Bought),9:N0} {Mean(line, x => x.NeverSeen),9:N0} | " +
            $"{Mean(line, x => x.UnitsBought),12:N1} {Mean(line, x => x.UnitsOffered),9:N1} {Mean(line, x => x.UnitsSold),8:N1} {Mean(line, x => x.Market),8:N1} {Mean(line, x => x.UnitsSold / x.Market),6:P0} | " +
            $"{Mean(line, x => x.Listed),6:N1} {Mean(line, x => x.Sales),6:N1} {Mean(line, x => x.UnitsLeft),7:N0} {Mean(line, x => x.Ours) / Math.Max(1e-9, Mean(line, x => x.Everyones)),8:P0}");
}

static void Compare(Run before, Run after, bool all)
{
    static double Mean(IEnumerable<double> x) => x.DefaultIfEmpty().Average();
    var text = new StringBuilder();
    text.AppendLine($"Synthetic markets, {before.Rows.GroupBy(x => x.Scenario).Max(x => x.Count())} random seeds each. {before.Version} against {after.Version}.").AppendLine();
    text.AppendLine("| Situation | Profit a day before | after | Change | 95% range of the change | Better in | Wealth gained before | after | Hours away before | after | Slots used before | after |");
    text.AppendLine("|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|");
    foreach (var group in before.Rows.GroupBy(x => (x.Scenario, x.Title)))
    {
        var pairs = group.Join(after.Rows.Where(x => x.Scenario == group.Key.Scenario), x => x.Seed, x => x.Seed, (a, b) => (A: a.Figures, B: b.Figures)).ToArray();
        if (pairs.Length == 0)
            continue;
        double A(string name) => Mean(pairs.Select(x => x.A[name]));
        double B(string name) => Mean(pairs.Select(x => x.B[name]));
        var difference = pairs.Select(x => x.B["Profit a day"] - x.A["Profit a day"]).ToArray();
        var mean = Mean(difference);
        var error = difference.Length < 2 ? 0 : Math.Sqrt(difference.Sum(x => (x - mean) * (x - mean)) / (difference.Length - 1) / difference.Length) * 2;
        text.AppendLine($"| {group.Key.Title} | {A("Profit a day"):N0} | {B("Profit a day"):N0} | {(A("Profit a day") > 0 ? mean / A("Profit a day") : 0):+0%;-0%} | " +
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
                var b = Mean(after.Rows.Where(x => x.Scenario == group.Key.Scenario).Select(x => x.Figures[name]));
                var format = name is "Slots in use" or "Wealth in stock" or "Most wealth in stock" or "Largest drop in wealth" or "Part of it bought" or "Part gone before anyone reported it" or "Share of sales while listed" or "Margin on slow goods" ? "P1"
                    : Math.Abs(a) < 1000 && Math.Abs(b) < 1000 ? "N1" : "N0";
                text.AppendLine($"| {name} | {a.ToString(format)} | {b.ToString(format)} |");
            }
        }
    Console.Write(text);
}

static void Board(int seeds)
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
            if (world.Now / 60 % 24 is < 14.7 or > 19.6)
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
    Parallel.For(0, seeds, n =>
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

internal sealed record Row(string Scenario, string Title, int Seed, Dictionary<string, double> Figures);

internal sealed record Run(string Version, Row[] Rows);
