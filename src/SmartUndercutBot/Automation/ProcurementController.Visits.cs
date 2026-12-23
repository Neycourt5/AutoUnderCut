using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

/// <summary>A world that trips leave out for a while.</summary>
/// <param name="Full">The game turned the character away. Otherwise its board could not be read.</param>
public sealed record WorldLeftOut(string World, DateTimeOffset Until, bool Full);

/// <summary>
/// The two ends of an ordinary visit that Lifestream leaves to others: the walk to the
/// aetheryte it starts from, and a world that takes no visitors.
/// </summary>
public sealed partial class ProcurementController
{
    // Lifestream starts a visit from where the character stands when the crystal is less
    // than eleven yalms away.
    private const float AetheryteReach = 10f;
    private const float AetheryteWalkTo = 8f;
    // From farther away a teleport is as quick, loading screen included.
    private const float AetheryteWalkFrom = 75f;
    private static readonly TimeSpan AetheryteWalkTime = TimeSpan.FromSeconds(20);
    // Failed twice in a row, something is in the way, and the rest of the trip does without.
    private const int AetheryteWalkFailures = 2;
    private DateTimeOffset? walkBeganAt;
    private DateTimeOffset nextWalkOrderAt;
    private bool walkIsOver;
    private int failedWalks;

    // Lifestream puts the list of worlds away by itself a moment after a refusal.
    private static readonly TimeSpan RefusalSettles = TimeSpan.FromSeconds(3);
    private readonly IWorldVisitRefusals? visitRefusals;
    private int refusalsBefore;
    private DateTimeOffset? refusedAt;

    /// <summary>The worlds that the next trips leave out, and until when.</summary>
    public IReadOnlyList<WorldLeftOut> WorldsLeftOut
    {
        get
        {
            var now = timeProvider.GetUtcNow();
            return avoidedWorlds.Where(x => x.Value.Until > now).OrderBy(x => x.Value.Until)
                .Select(x => new WorldLeftOut(x.Key, x.Value.Until, x.Value.Full)).ToArray();
        }
    }

    private bool IsFull(string world, DateTimeOffset now) =>
        avoidedWorlds.TryGetValue(world, out var left) && left.Full && left.Until > now;

    private void NoteWorldHasRoom(string world)
    {
        if (avoidedWorlds.TryGetValue(world, out var left) && left.Full)
            avoidedWorlds.Remove(world);
    }

    private void ResetAetheryteWalk()
    {
        walkBeganAt = null;
        walkIsOver = false;
    }

    /// <summary>
    /// Walk to the crystal when it is close by. Lifestream walks the last thirty yalms itself
    /// and pays for a teleport from anywhere farther. Limsa's market boards are forty yalms
    /// away, so every hop of a trip used to begin with a teleport across a square that takes
    /// six seconds to cross. When the walk does not work out, Lifestream teleports as before.
    /// </summary>
    /// <returns>Whether the character is still walking, so that the journey has to wait.</returns>
    private bool WalksToAetheryte(string destination)
    {
        if (walkIsOver)
            return false;
        var now = timeProvider.GetUtcNow();
        var crystal = failedWalks < AetheryteWalkFailures && StartsAtAetheryte(destination) ? market.FindWorldVisitAetheryte() : null;
        var distance = crystal is { } at ? market.DistanceTo(at) : float.MaxValue;
        if (walkBeganAt is not { } began)
        {
            if (distance is <= AetheryteReach or > AetheryteWalkFrom || !vnavmesh.IsReady)
            {
                walkIsOver = true;
                return false;
            }
            walkBeganAt = began = now;
            nextWalkOrderAt = now;
            detail = $"Walking to the aetheryte to travel to {destination}.";
        }
        if (crystal is null || distance <= AetheryteReach || now - began >= AetheryteWalkTime)
        {
            vnavmesh.Stop();
            walkIsOver = true;
            var arrived = distance <= AetheryteReach;
            failedWalks = arrived ? 0 : failedWalks + 1;
            log.Add(AutomationLogLevel.Debug, arrived
                ? $"Walked to the aetheryte in {(now - began).TotalSeconds:N0} seconds; no teleport needed."
                : $"The walk to the aetheryte did not get there in {(now - began).TotalSeconds:N0} seconds; Lifestream teleports instead.");
            return false;
        }
        if (now >= nextWalkOrderAt && !vnavmesh.IsRunning)
        {
            nextWalkOrderAt = now.AddSeconds(1);
            vnavmesh.MoveTo(crystal.Value, AetheryteWalkTo);
        }
        return true;
    }

    /// <summary>
    /// Whether the way there begins at an aetheryte. Every visit inside a region does, and so
    /// does the way to the other region from a world that is not home, because that goes home
    /// first. Any other journey logs the character out where it stands.
    /// </summary>
    private bool StartsAtAetheryte(string destination)
    {
        var current = CurrentWorldName;
        return worlds.Contains(current) && worlds.Contains(destination) &&
            (!worlds.IsCrossRegion(current, destination) ||
             !IsOnWorld(homeWorld) && !worlds.IsCrossRegion(homeWorld, current));
    }

    private void ListenForRefusal()
    {
        refusalsBefore = visitRefusals?.Count ?? 0;
        refusedAt = null;
    }

    /// <summary>
    /// The world is full, or closed to visitors for another reason. The game says so as soon
    /// as it is picked from the list. Lifestream asks again every half minute for another five
    /// minutes, but the answer stays the same until the world empties, so the trip goes on
    /// without it. Home takes its own characters back whatever happens.
    /// </summary>
    /// <returns>Whether the visit was refused, so there is nothing else to wait for.</returns>
    private bool LeavesWorldThatIsFull(string world)
    {
        if (visitRefusals is null || visitRefusals.Count == refusalsBefore || !playerState.IsLoaded ||
            IsOnWorld(world) || world.Equals(homeWorld, StringComparison.OrdinalIgnoreCase))
            return false;
        var now = timeProvider.GetUtcNow();
        if (refusedAt is not { } refused)
        {
            refusedAt = refused = now;
            detail = $"{world} takes no visitors right now. Going on without it.";
        }
        if (now - refused >= RefusalSettles)
            SkipUnreachableWorld($"{world} takes no visitors right now (game message {visitRefusals.LastMessageId}).", full: true);
        return true;
    }
}
