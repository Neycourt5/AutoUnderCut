using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

public static class ShoppingScoutPolicy
{
    /// <summary>
    /// One circuit, every away world, exactly once, one data center at a time.
    ///
    /// Any world of a region is a short visit from the aetheryte; the other region is
    /// reached through character selection. Finishing one before the other pays that
    /// once on the way out and once on the way back. (Until patch 7.58 it was paid
    /// between any two data centers, which is why they are still kept together.) The
    /// character's own data center goes first, the rest of its region follow in the
    /// order the cached hints rate them, then any other region's data centers in the
    /// same order, and the worlds inside each one are ordered the same way - so a trip
    /// that ends early on bag space has still spent its stops where the value was.
    /// </summary>
    public static IReadOnlyList<string> BuildRoute(IReadOnlyList<string> worlds, string home,
        IReadOnlyDictionary<string, decimal> scores,
        IReadOnlyList<string>? revisitFirst = null,
        WorldDirectory? directory = null)
    {
        ArgumentNullException.ThrowIfNull(worlds);
        ArgumentNullException.ThrowIfNull(scores);
        directory ??= WorldDirectory.Default;
        var homeRegion = directory.HomeRegion(home);
        // Group by the data center each world really belongs to. Counting off eight
        // at a time only worked while the list was exactly North America in order;
        // a world the directory does not know keeps its neighbours from that list.
        var route = worlds
            .Select((world, index) => (World: world, Centre: directory.DataCenterOf(world)?.Name ?? $"#{index / 8}"))
            .GroupBy(x => x.Centre, StringComparer.OrdinalIgnoreCase)
            .Select(dc => (
                Home: dc.Any(x => x.World.Equals(home, StringComparison.OrdinalIgnoreCase)),
                // Another region is a longer trip that the home region never depends
                // on, so the home region is finished before it is attempted.
                SameRegion: dc.All(x => (directory.RegionOf(x.World) ?? homeRegion)
                    .Equals(homeRegion, StringComparison.OrdinalIgnoreCase)),
                Worlds: dc.Select(x => x.World).Where(w => !w.Equals(home, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(w => scores.GetValueOrDefault(w)).ToArray()))
            .OrderByDescending(dc => dc.Home)
            .ThenByDescending(dc => dc.SameRegion)
            .ThenByDescending(dc => dc.Worlds.Sum(w => scores.GetValueOrDefault(w)))
            .SelectMany(dc => dc.Worlds).ToArray();
        if (revisitFirst is not { Count: > 0 })
            return route;

        // A market that was still selling cheaply when the wallet emptied is worth
        // more than the transfer it costs to open the circuit there. Those worlds
        // move to the front in their own order; everything else keeps the data
        // centre batching behind them.
        var lead = revisitFirst
            .Where(w => !w.Equals(home, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(w => route.Contains(w, StringComparer.OrdinalIgnoreCase))
            .ToArray();
        if (lead.Length == 0)
            return route;
        var leading = lead.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return lead.Concat(route.Where(w => !leading.Contains(w))).ToArray();
    }

    /// <summary>
    /// What to price-check on one away world. The preferred food and potion block is
    /// reserved on every world before anything else is considered: it is the stock
    /// that actually turns over, so a rotation that walks past it to reach the next
    /// materia line is a wasted trip. Only the secondary lines rotate, so each of
    /// them still gets its turn without ever displacing the block.
    /// </summary>
    public static IReadOnlyList<uint> SelectWorldItems(
        IReadOnlyList<uint> preferred, IReadOnlyList<uint> secondary,
        IEnumerable<uint> resumed, IEnumerable<uint> hinted, int worldIndex, int limit)
    {
        ArgumentNullException.ThrowIfNull(preferred);
        ArgumentNullException.ThrowIfNull(secondary);
        ArgumentNullException.ThrowIfNull(resumed);
        ArgumentNullException.ThrowIfNull(hinted);
        limit = Math.Max(1, limit);
        var chosen = new List<uint>(limit);
        void Take(IEnumerable<uint> items)
        {
            foreach (var item in items)
            {
                if (chosen.Count == limit) return;
                if (!chosen.Contains(item)) chosen.Add(item);
            }
        }

        Take(resumed);
        Take(preferred);
        Take(hinted);
        // `secondary` arrives in descending average daily volume. Half of whatever
        // capacity is left goes to the busiest lines on every world, because those
        // are the ones a slot can actually be turned over on; the remainder rotates
        // so a quieter line is still checked eventually rather than never.
        Take(secondary.Take(Math.Max(0, (limit - chosen.Count + 1) / 2)));
        var offset = secondary.Count == 0
            ? 0
            : Math.Max(0, worldIndex) * Math.Max(1, limit / 2) % secondary.Count;
        Take(secondary.Skip(offset).Concat(secondary.Take(offset)));
        return chosen;
    }

    /// <summary>
    /// There is deliberately no immediate-buy path.
    ///
    /// Buying the first listing that clears some percentage return spends scarce
    /// capital and a scarce sale slot before any later world has been seen, and a
    /// percentage is exactly the wrong trigger for it: a thirty-thousand-gil dye at
    /// 300% is not an emergency, while the stack of raid food on the twentieth world
    /// that would have earned ten times as much never gets the gil. Every offer is
    /// remembered and compared at the end of the circuit instead, where the planner
    /// can weigh gil per day, absolute profit and demand coverage against each other.
    /// </summary>
    public const bool BuysBeforeComparison = false;
}
