using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Automation;

public interface IRetainerAutomation
{
    int? LastKnownFreeSaleSlots { get; }
    // Twenty sale slots per retainer seen on the last complete pass. Null until one
    // has run, and for doubles that do not track it.
    int? LastKnownSaleSlotCapacity => null;
    /// <summary>When the last check of every retainer ended. Null until one has.</summary>
    DateTimeOffset? LastFullCheckAt => null;
    /// <summary>Restore the unattended-recovery attempts, for a Start the user pressed.</summary>
    void ResetRecoveryBudget() { }
    IReadOnlyList<StockExposure> ListedStock { get; }
    // Home-world prices already read while repricing, so shopping need not sweep
    // the same items again. Empty by default for doubles that do not track them.
    IReadOnlyDictionary<uint, (DateTimeOffset At, IReadOnlyList<MarketListing> Listings)> ObservedHomePrices
        => new Dictionary<uint, (DateTimeOffset, IReadOnlyList<MarketListing>)>();
    bool IsActive { get; }
    /// <summary>Between two scheduled checks: idle, but still on.</summary>
    bool IsWaitingForNextCheck => false;
    bool RequiresManualRestart { get; }
    void StartNow();
    void Halt(string reason);
    /// <summary>Halt as part of the work, not because something is wrong: a trip leaves, or the player pressed Stop.</summary>
    void Pause(string reason) => Halt(reason);
}
