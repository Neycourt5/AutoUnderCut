using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

/// <summary>
/// Shopping in the other region. Data center travel between North America and Europe
/// opened on 1 December 2026; those worlds are planned, priced and bought on like any
/// others. This is the part that leaves the region out while it is switched off or
/// cannot be reached.
/// </summary>
public sealed partial class ProcurementController
{
    // Whether the travel in progress crosses regions, for the cross-region breaker.
    private bool travelCrossesRegion;
    private int consecutiveCrossRegionFailures;
    private DateTimeOffset crossRegionBlockedUntil = DateTimeOffset.MinValue;
    // Two refusals in a row is not a congested world: travel to that region is not
    // starting at all (an older Lifestream, the service closed, a queue).
    private const int CrossRegionFailureLimit = 2;

    /// <summary>
    /// Whether the other region's data centers are part of shopping right now: the
    /// setting is on and travel there has not just failed repeatedly.
    /// </summary>
    public bool CrossRegionShoppingActive => configuration.Current.CrossRegionShoppingEnabled &&
        timeProvider.GetUtcNow() >= crossRegionBlockedUntil;

    /// <summary>When cross-region travel is retried after failing, or null when it is not held.</summary>
    public DateTimeOffset? CrossRegionRetryAt => configuration.Current.CrossRegionShoppingEnabled &&
        timeProvider.GetUtcNow() < crossRegionBlockedUntil ? crossRegionBlockedUntil : null;

    private IReadOnlyList<string> ShoppingWorldsFor(string home) =>
        worlds.ShoppingWorlds(home, CrossRegionShoppingActive);

    private IReadOnlyList<string> ShoppingRegionsFor(string home) =>
        worlds.ShoppingRegions(home, CrossRegionShoppingActive);

    private bool IsShoppingWorld(string world, string home) =>
        worlds.Contains(world) && (CrossRegionShoppingActive || !worlds.IsCrossRegion(home, world));

    /// <summary>
    /// A world in the other region while that region is switched off or held after
    /// failed travel. Prices read there earlier are still remembered, so every place
    /// that turns a remembered price into a plan or a journey has to ask this.
    /// </summary>
    private bool IsHeldRegionWorld(string world) =>
        !CrossRegionShoppingActive && !string.IsNullOrWhiteSpace(homeWorld) &&
        worlds.IsCrossRegion(homeWorld, world);

    /// <summary>
    /// Take what is left of a held region off the route in hand. The setting can be
    /// switched off, and the breaker can open, after a trip was planned.
    /// </summary>
    private void DropHeldRegionWorlds()
    {
        if (CrossRegionShoppingActive || string.IsNullOrWhiteSpace(homeWorld))
            return;
        if (stockHuntScanning)
        {
            var kept = stockHuntWorlds.Take(stockHuntWorldIndex)
                .Concat(stockHuntWorlds.Skip(stockHuntWorldIndex).Where(w => !IsHeldRegionWorld(w))).ToList();
            if (kept.Count == stockHuntWorlds.Count)
                return;
            log.Add(AutomationLogLevel.Warning,
                $"Left {stockHuntWorlds.Count - kept.Count} world(s) of the other region off this trip; that region is not being shopped right now.");
            stockHuntWorlds = kept;
            return;
        }
        var dropped = worldGroups.Skip(worldIndex).Where(g => IsHeldRegionWorld(g.Key)).ToArray();
        if (dropped.Length == 0)
            return;
        skippedPurchases += dropped.Sum(g => g.Count());
        worldGroups = worldGroups.Take(worldIndex)
            .Concat(worldGroups.Skip(worldIndex).Where(g => !IsHeldRegionWorld(g.Key))).ToList();
        log.Add(AutomationLogLevel.Warning,
            $"SKIPPED {dropped.Length} world(s) of the other region ({string.Join(", ", dropped.Select(g => g.Key))}); that region is not being shopped right now.");
    }

    /// <summary>Reaching the other region is the only thing that proves travel there works.</summary>
    /// <remarks>Home-region arrivals can fall between two failed visits, so they prove nothing.</remarks>
    private void NoteRegionReached(string world)
    {
        travelCrossesRegion = false;
        if (worlds.IsCrossRegion(homeWorld, world))
            consecutiveCrossRegionFailures = 0;
    }

    /// <summary>
    /// Travel to another region did not start. One failure is a busy world like any
    /// other; a second in a row drops that region from this trip and from the next
    /// few hours of trips, so the home region is not held up by it all night.
    /// </summary>
    /// <returns>Whether the world that was not reached is in the other region.</returns>
    private bool NoteCrossRegionTravelFailure(string destination)
    {
        if (!travelCrossesRegion)
            return false;
        travelCrossesRegion = false;
        if (++consecutiveCrossRegionFailures < CrossRegionFailureLimit)
            return true;
        consecutiveCrossRegionFailures = 0;
        var region = worlds.RegionOf(destination) ?? "the other region";
        var hours = Math.Max(1, configuration.Current.CrossRegionRetryHours);
        crossRegionBlockedUntil = timeProvider.GetUtcNow().AddHours(hours);
        nextTrip = null;
        bool Away(string world) => worlds.IsCrossRegion(homeWorld, world);
        // Drop what is left of that region from this trip. The saved circuit keeps
        // its order; the planner rebuilds it without the region next time.
        if (stockHuntScanning)
        {
            stockHuntWorlds = stockHuntWorlds.Take(stockHuntWorldIndex + 1)
                .Concat(stockHuntWorlds.Skip(stockHuntWorldIndex + 1).Where(w => !Away(w))).ToList();
        }
        else if (worldIndex < worldGroups.Count)
        {
            var dropped = worldGroups.Skip(worldIndex + 1).Where(g => Away(g.Key)).ToArray();
            skippedPurchases += dropped.Sum(g => g.Count());
            worldGroups = worldGroups.Take(worldIndex + 1)
                .Concat(worldGroups.Skip(worldIndex + 1).Where(g => !Away(g.Key))).ToList();
        }
        log.Add(AutomationLogLevel.Warning,
            $"CROSS-REGION TRAVEL UNAVAILABLE: {CrossRegionFailureLimit} visits to {region} in a row did not start. " +
            $"Leaving {region} out until {crossRegionBlockedUntil.LocalDateTime:t} and carrying on in the home region. " +
            "If this keeps happening, check that Lifestream is current and allows data center travel, and that " +
            "the game is letting this character visit that region.");
        return true;
    }
}
