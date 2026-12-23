namespace SmartUndercutBot.Simulation;

internal static class Simulation
{
    /// <summary>One made-up fortnight. The same arguments always give the same result.</summary>
    public static Results Run(Scenario scenario, Settings settings, ulong seed, IReadOnlyList<LineSpec>? lines = null, bool explain = false)
    {
        // The slow goods come last, so the other markets are the same with and without them.
        lines ??= settings.SteadyPercent > 0 ? [.. Lines.All, .. SlowLines.All] : Lines.All;
        var trader = new Trader(scenario, new World(scenario, lines, seed), settings, seed);
        if (explain)
            trader.Results.PassedOver = [];
        return trader.Run();
    }
}
