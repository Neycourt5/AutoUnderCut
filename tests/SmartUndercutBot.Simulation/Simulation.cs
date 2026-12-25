namespace SmartUndercutBot.Simulation;

internal static class Simulation
{
    /// <summary>One made-up fortnight. The same arguments always give the same result.</summary>
    public static Results Run(Scenario scenario, Settings settings, ulong seed, IReadOnlyList<LineSpec>? lines = null, bool explain = false)
    {
        // The slow goods come last, so the other markets are the same with and without them.
        lines ??= LinesOf(scenario, settings);
        var trader = new Trader(scenario, new World(scenario, lines, seed), settings, seed);
        if (explain)
            trader.Results.PassedOver = [];
        return trader.Run();
    }

    public static IReadOnlyList<LineSpec> LinesOf(Scenario scenario, Settings settings)
    {
        var (busy, slow) = scenario.Europe > 0 ? (December.Lines, December.Slow) : (Lines.All, SlowLines.All);
        return settings.SteadyPercent > 0 ? [.. busy, .. slow] : busy;
    }
}
