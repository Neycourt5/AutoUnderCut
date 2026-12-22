using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Services;

public sealed record SavedPortfolio(
    PortfolioListingEstimate[] Listings,
    PortfolioRetainerBalance[] Retainers,
    uint PlayerGil,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    bool IsFullBellRun,
    bool IsComplete,
    int ExpectedRetainers,
    PortfolioBagStockEstimate[] BagStock);

/// <summary>
/// Last observed holdings, keyed by character rather than visited world:
/// <c>portfolio-&lt;character&gt;.json</c>. Holdings are handed over many times during a
/// retainer check; the file follows in the background, a few times a minute at most.
/// </summary>
public sealed class PortfolioCacheService
{
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(15);

    private readonly CharacterFile<SavedPortfolio> file;
    private readonly Func<ulong> characterId;
    private readonly AutomationLog log;
    private readonly Func<SavedPortfolio> read;
    private SavedPortfolio? latest;
    private long revision;

    public PortfolioCacheService(string directory, Func<ulong> characterId, AutomationLog log, TimeProvider? timeProvider = null)
    {
        this.characterId = characterId;
        this.log = log;
        file = new(directory, "portfolio", "SAVED HOLDINGS", characterId, IsStructurallyValid, log, SaveInterval, timeProvider);
        read = () => latest!;
    }

    /// <summary>Whether what is on screen belongs to the character whose file is open.</summary>
    public bool CanSave => file.Character != 0 && characterId() == file.Character;

    public bool SelectCharacter(out SavedPortfolio? saved)
    {
        saved = null;
        // Loading during DC travel is not a new character or an empty portfolio.
        if (!file.CharacterChanged)
            return false;
        Flush();
        latest = null;
        file.Load(found =>
        {
            latest = found;
            return revision;
        });
        saved = latest;
        return true;
    }

    /// <summary>Take note of the holdings. They are written the next time a save is due.</summary>
    public void Observe(SavedPortfolio holdings)
    {
        ArgumentNullException.ThrowIfNull(holdings);
        if (!CanSave || latest is { } known && IsSame(known, holdings))
            return;
        if (!IsStructurallyValid(holdings))
        {
            log.Add(AutomationLogLevel.Warning, "Could not save the holdings: they are incomplete.");
            return;
        }
        latest = holdings;
        revision++;
    }

    /// <summary>Call every frame. Writes in the background when something changed and a save is due.</summary>
    public void Update()
    {
        if (latest is not null)
            file.SaveWhenDue(revision, read);
    }

    /// <summary>Write anything unsaved now. For shutting down and changing character.</summary>
    public void Flush()
    {
        if (latest is not null)
            file.SaveNow(revision, read);
    }

    /// <summary>Take note of the holdings and write them at once.</summary>
    public void Save(SavedPortfolio holdings)
    {
        if (!CanSave)
            return;
        Observe(holdings);
        Flush();
    }

    private static bool IsSame(SavedPortfolio a, SavedPortfolio b) =>
        a.PlayerGil == b.PlayerGil && a.StartedAt == b.StartedAt && a.CompletedAt == b.CompletedAt &&
        a.IsFullBellRun == b.IsFullBellRun && a.IsComplete == b.IsComplete && a.ExpectedRetainers == b.ExpectedRetainers &&
        a.Listings.AsSpan().SequenceEqual(b.Listings) && a.Retainers.AsSpan().SequenceEqual(b.Retainers) &&
        a.BagStock.AsSpan().SequenceEqual(b.BagStock);

    private static bool IsStructurallyValid(SavedPortfolio saved) =>
        saved.Listings is not null && saved.Retainers is not null && saved.BagStock is not null &&
        saved.Listings.All(x => x is not null) && saved.Retainers.All(x => x is not null) &&
        saved.BagStock.All(x => x is not null);
}
