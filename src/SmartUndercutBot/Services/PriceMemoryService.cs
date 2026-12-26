using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

/// <summary>
/// Keeps <see cref="PriceMemory"/> on disk, one file per character next to the
/// portfolio cache: <c>price-memory-&lt;character&gt;.json</c> with a <c>.bak</c>. It is saved
/// at most every two minutes while something changed, and once more on dispose or a
/// character change, so a busy shopping circuit costs no frame time.
/// </summary>
public sealed class PriceMemoryService : IDisposable
{
    public static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(2);

    private readonly CharacterFile<PriceMemoryData> file;
    private readonly AutomationLog log;
    private readonly TimeProvider timeProvider;
    private DateTimeOffset lastPruneAt = DateTimeOffset.MinValue;

    public PriceMemoryService(string directory, Func<ulong> characterId, AutomationLog log, TimeProvider? timeProvider = null)
    {
        this.log = log;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        file = new(directory, "price-memory", "PRICE MEMORY", characterId, _ => true, log, SaveInterval, timeProvider);
    }

    /// <summary>The live memory. Replaced, never mutated in place, when the character changes.</summary>
    public PriceMemory Memory { get; private set; } = new();

    public ulong ActiveCharacter => file.Character;
    public DateTimeOffset? LastSavedAt => file.LastSavedAt;

    /// <summary>Cheap enough to call every frame: loads on a character change and saves when due.</summary>
    public void Update()
    {
        if (file.CharacterChanged)
        {
            Flush();
            file.Load(Open);
        }
        if (file.Character == 0)
            return;
        var now = timeProvider.GetUtcNow();
        if (now - lastPruneAt >= TimeSpan.FromHours(1))
        {
            lastPruneAt = now;
            Memory.Prune(now);
        }
        file.SaveWhenDue(Memory.Revision, Memory.ToData);
    }

    /// <summary>Write anything unsaved now, on the calling thread. Used on dispose and character change.</summary>
    public void Flush() => file.SaveNow(Memory.Revision, Memory.ToData);

    private long Open(PriceMemoryData? data)
    {
        Memory = new PriceMemory(data);
        lastPruneAt = timeProvider.GetUtcNow();
        Memory.Prune(lastPruneAt);
        if (data is not null)
            log.Add(AutomationLogLevel.Information,
                $"PRICE MEMORY: loaded {Memory.WorldSnapshotCount:N0} world reading(s), {Memory.HomeSnapshotCount:N0} home " +
                $"reading(s), {Memory.SaleCount:N0} recorded sale(s) and {Memory.Candidates.Count:N0} scan candidate(s)." +
                (Memory.LeftOutReadings > 0
                    ? $" {Memory.LeftOutReadings:N0} price reading(s) taken at market boards by an earlier version were left out, " +
                      "because offers on a board could stay hidden from it. Those boards are read again."
                    : string.Empty));
        // An outdated file is written again soon, so that this happens only once.
        return data is { Version: < PriceMemoryData.CurrentVersion } ? -1 : Memory.Revision;
    }

    public void Dispose() => Flush();
}
