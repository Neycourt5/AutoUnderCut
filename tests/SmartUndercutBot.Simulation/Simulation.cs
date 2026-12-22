namespace SmartUndercutBot.Simulation;

internal static class Simulation
{
    /// <summary>One made-up fortnight. The same arguments always give the same result.</summary>
    public static Results Run(Scenario scenario, Settings settings, ulong seed, IReadOnlyList<LineSpec>? lines = null, bool explain = false)
    {
        var trader = new Trader(scenario, new World(scenario, lines ?? Lines.All, seed), settings, seed);
        if (explain)
            trader.Results.PassedOver = [];
        return trader.Run();
    }
}
