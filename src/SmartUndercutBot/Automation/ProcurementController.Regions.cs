using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

/// <summary>
/// Shopping in the other region. Data center travel between North America and Europe
/// opened on 1 December 2026; those worlds are planned, priced and bought on like any
/// others. This is the part that leaves the region out while it is switched off or
/// cannot be reached, and that sees a visit there through the character screen.
/// </summary>
public sealed partial class ProcurementController
{
    // Whether the travel in progress crosses regions, for the cross-region breaker.
    private bool travelCrossesRegion;
    private int consecutiveCrossRegionFailures;
    private DateTimeOffset crossRegionBlockedUntil = DateTimeOffset.MinValue;
    // Two refusals in a row is not a congested world: travel to that region is not
    // starting at all (the service closed, a queue).
    private const int CrossRegionFailureLimit = 2;

    // A visit through the character screen takes two or three minutes. Lifestream keeps
    // trying by itself while a region is full, and this is how long it may.
    private static readonly TimeSpan TransferExpected = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan TransferPatience = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan BringHomePatience = TimeSpan.FromMinutes(10);
    // It works through one unbroken list of steps, so idle this long means it gave up.
    private static readonly TimeSpan TransferIdle = TimeSpan.FromSeconds(60);
    // It could not even begin: a login queue or a dialog is in the way.
    private static readonly TimeSpan BringHomeRefused = TimeSpan.FromMinutes(5);
    private const int BringHomeLimit = 5;
    // The journey in progress logs the character out on its way.
    private bool throughCharacterScreen;
    private bool transferOverdue;
    private bool transferStuck;
    private DateTimeOffset transferExpectedBy;
    private DateTimeOffset transferPatienceEnds;
    private DateTimeOffset? transferNextStepAt;
    private int bringHomeAttempts;

    /// <summary>The loaded Lifestream's version when the game has outgrown it, or null.</summary>
    public Version? OutdatedLifestream =>
        lifestream.InstalledVersion is { } version && !LifestreamSupport.CanVisitWorlds(version) ? version : null;

    /// <summary>The loaded Lifestream's version when only the other region has to wait for a newer one, or null.</summary>
    public Version? CrossRegionOutdatedLifestream => configuration.Current.CrossRegionShoppingEnabled &&
        lifestream.InstalledVersion is { } version && LifestreamSupport.CanVisitWorlds(version) &&
        !LifestreamSupport.CanVisitOtherRegion(version) ? version : null;

    /// <summary>What the region that is not home is called.</summary>
    public string OtherRegionName => worlds.HomeRegion(TryGetHomeWorld(out var home) ? home : homeWorld) == WorldDirectory.Europe
        ? "North America" : "Europe";

    /// <summary>
    /// Whether the other region's data centers are part of shopping right now: the
    /// setting is on, the loaded Lifestream can take the character there, and travel there
    /// has not just failed repeatedly.
    /// </summary>
    public bool CrossRegionShoppingActive => configuration.Current.CrossRegionShoppingEnabled &&
        LifestreamSupport.CanVisitOtherRegion(lifestream.InstalledVersion) &&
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
        // Being left at the character screen costs half an hour. Once is enough.
        var stuck = transferStuck;
        transferStuck = false;
        if (++consecutiveCrossRegionFailures < CrossRegionFailureLimit && !stuck)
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
            $"CROSS-REGION TRAVEL UNAVAILABLE: {(stuck ? $"a visit to {region} got stuck at the character screen" : $"{CrossRegionFailureLimit} visits to {region} in a row did not start")}. " +
            $"Leaving {region} out until {crossRegionBlockedUntil.LocalDateTime:t} and carrying on in the home region. " +
            "If this keeps happening, check that Lifestream is current and allows data center travel, and that " +
            "the game is letting this character visit that region.");
        return true;
    }

    /// <summary>Nothing sets out unless Lifestream and vnavmesh can get the character there and back.</summary>
    private bool CannotTravel()
    {
        if (TravelReadinessIssue is not { } issue)
            return false;
        HaltForRetry(issue);
        return true;
    }

    /// <summary>A new journey. Asking again for the same one does not start its count over.</summary>
    private void BeginJourney()
    {
        transferStuck = false;
        bringHomeAttempts = 0;
    }

    private void NoteTransfer(bool logsOut)
    {
        var now = timeProvider.GetUtcNow();
        throughCharacterScreen = logsOut;
        transferOverdue = false;
        transferExpectedBy = now + TransferExpected;
        transferPatienceEnds = now + TransferPatience;
        transferNextStepAt = null;
    }

    /// <summary>
    /// A visit to another region logs the character out, picks the world at the character
    /// screen and logs it in again. Lifestream does all of that, and keeps trying while the
    /// region is full. Any other visit that takes too long is cancelled and left. Here that
    /// would leave the character logged out, with nothing repriced until somebody comes by,
    /// so Lifestream may go on for half an hour. When it gives up, or that runs out, it is
    /// asked to bring the character home, a few times at most. Back in the world the journey
    /// ends like any other: home was reached, or the world was refused and the trip goes on
    /// without it.
    ///
    /// Only a journey this trip began is finished this way. A lost connection is not: who
    /// logs in again after that, and where, is not for a shopping trip to decide.
    /// </summary>
    /// <returns>Whether the character is still out of the world, so there is nothing else to do yet.</returns>
    private bool WaitsAtCharacterScreen(string destination)
    {
        if (!throughCharacterScreen || playerState.IsLoaded)
        {
            transferNextStepAt = null;
            return false;
        }
        var now = timeProvider.GetUtcNow();
        if (now >= transferExpectedBy && !transferOverdue && !transferStuck)
        {
            transferOverdue = true;
            detail = $"The journey to {destination} is waiting at the character screen. Lifestream keeps trying.";
            log.Add(AutomationLogLevel.Information,
                $"The journey to {destination} takes unusually long and the character is logged out for it. " +
                "Lifestream keeps trying, and cancelling it now would leave the character at the character screen.");
        }
        // Once the character is back in the world, the rest of the way gets the time of an
        // ordinary visit, and an idle Lifestream a moment before it counts as a refusal.
        // Only the way home may take what was left for the whole journey as well.
        var arrival = now.AddMinutes(4);
        if (deadline < arrival || State == ProcurementState.WaitingForWorld) deadline = arrival;
        if (travelAbandonedAt < now.AddSeconds(10)) travelAbandonedAt = now.AddSeconds(10);
        var busy = lifestream.IsBusy;
        if (busy && now < transferPatienceEnds)
        {
            transferNextStepAt = null;
            return true;
        }
        if (transferNextStepAt is null)
        {
            if (busy) lifestream.Abort();
            transferNextStepAt = now + TransferIdle;
        }
        if (now < transferNextStepAt)
            return true;

        transferStuck = true;
        if (++bringHomeAttempts > BringHomeLimit)
        {
            HaltForRetry($"The journey to {destination} ended at the character screen, and Lifestream could not bring the character " +
                $"back into the game. Log in to go on: the trip then goes home to {homeWorld} by itself.");
            return true;
        }
        var asked = lifestream.TryBringHome(homeWorld);
        transferNextStepAt = asked ? null : now + BringHomeRefused;
        if (asked) transferPatienceEnds = now + BringHomePatience;
        detail = $"The journey to {destination} did not work out. Bringing the character back to {homeWorld}.";
        log.Add(AutomationLogLevel.Warning,
            $"STUCK AT THE CHARACTER SCREEN on the way to {destination}. " + (asked
                ? $"Lifestream was asked to bring the character home to {homeWorld} and log in"
                : "Lifestream cannot do that from the screen that is showing, which may be a login queue") +
            $" (attempt {bringHomeAttempts} of {BringHomeLimit}).");
        return true;
    }
}
