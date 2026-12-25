using System.Numerics;
using Dalamud.Plugin.Services;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

public enum AutomationState
{
    Idle,
    WaitingForAvailableRetainers,
    WaitingBeforeRetainerSelection,
    WaitingForRetainerMenu,
    WaitingBeforeOpeningSellList,
    WaitingForSellList,
    WaitingForStableInterface,
    WaitingAfterAutoListing,
    ReadingListings,
    WaitingBeforeOpeningListing,
    WaitingForContextMenu,
    WaitingBeforeOpeningPriceEditor,
    WaitingForPriceEditor,
    WaitingForPriceEditorStable,
    WaitingBeforeMarketRequest,
    RequestingMarketData,
    EvaluatingPrice,
    WaitingBeforeCommit,
    CommittingPrice,
    WaitingAfterCommit,
    WaitingBeforeClosingSellList,
    WaitingForRetainerMenuAfterSellList,
    WaitingBeforeGilCollection,
    WaitingForBank,
    WaitingBeforeGilAmount,
    WaitingBeforeGilConfirmation,
    WaitingForGilVerification,
    WaitingBeforeClosingRetainer,
    WaitingForRetainerList,
    WaitingForScheduledRun,
    RecoveringRetainerInterface,
    WaitingToRetryRetainers,
    Completed,
    Halted,
    Faulted,
}

public sealed record AutomationQueueEntry(
    int Index,
    RetainerListing Listing,
    string Status,
    PriceDecision? Decision = null);

public sealed record AutomationStatus(
    AutomationState State,
    string Detail,
    int CurrentIndex,
    int TotalListings,
    int UpdatesSubmitted,
    DateTimeOffset? NextActionAt,
    int CurrentRetainer,
    int TotalRetainers);

/// <summary>One look at one listing: what the market asked, and what was done about it and why.</summary>
/// <param name="Before">The asking price when the listing was opened.</param>
/// <param name="After">The asking price it was left at.</param>
public sealed record PriceCheck(
    DateTimeOffset At, ulong RetainerId, short Slot, uint ItemId, string ItemName, bool IsHighQuality,
    uint Quantity, uint Before, uint After, uint? LowestRival, string Outcome, string Reason);

public sealed class AutomationController : IRetainerAutomation, IDisposable
{
    private const int RememberedPriceChecks = 400;
    private readonly Queue<PriceCheck> priceChecks = new();
    private static readonly TimeSpan SameItemMarketReuseWindow = TimeSpan.FromSeconds(30);
    private static readonly HashSet<string> CuratedAutoListItems = new(StringComparer.OrdinalIgnoreCase)
    {
        "Grade 4 Gemdraught of Strength",
        "Grade 4 Gemdraught of Dexterity",
        "Grade 4 Gemdraught of Intelligence",
        "Grade 4 Gemdraught of Mind",
        "Caramel Popcorn",
        // Curated everywhere else (ResaleStockPolicy.IsCuratedConsumable); without it
        // here its safe prices were never remembered and seed repair skipped it.
        "Popoto Potage",
    };
    private readonly IFramework framework;
    private readonly IRetainerListingService retainerListings;
    private readonly IMarketDataService marketData;
    private readonly IPricingStrategyService pricing;
    private readonly IPortfolioValuationService portfolioValuation;
    private readonly ConfigurationService configuration;
    private readonly ProcurementLedger procurementLedger;
    private readonly AutomationLog log;
    private readonly TimeProvider timeProvider;
    private readonly PortfolioCacheService? portfolioCache;
    private uint lastPlayerGil;
    private PortfolioBagStockEstimate[] portfolioBagStock = [];
    private DateTimeOffset nextPortfolioInventoryRead;
    private readonly RetainerRunSchedule runSchedule = new();
    private readonly List<AutomationQueueEntry> queue = [];
    private readonly HashSet<short> processedSlots = [];
    private readonly HashSet<short> freshlyRepricedAutoListingSlots = [];
    // A recovery restarts the whole pass from the bell, so a row that fails the same
    // way every time is reopened forever. Track the failures and set the row aside -
    // but only while its slot still holds the same item, and only for a while. Keyed
    // by slot alone and never expired, two passing failures parked the slot, and
    // whatever was listed in it next, until the user pressed Start again.
    private static readonly TimeSpan ProblemListingSkipDuration = TimeSpan.FromHours(1);
    private readonly Dictionary<(ulong Retainer, short Slot, uint Item), int> listingFailureCounts = [];
    // ByPosition: it failed before the open row was matched to a listing, so the slot
    // only stands for the row's place in the visible list.
    private readonly Dictionary<(ulong Retainer, short Slot), (uint Item, DateTimeOffset Until, bool ByPosition)> skippedProblemListings = [];
    private int consecutiveRecoveries;
    // Automatic recoveries from stops that used to wait for a manual Start, since
    // the last pass that finished. A completed pass or a deliberate Start clears it.
    private int unattendedRecoveries;
    private int consecutiveFillAborts;
    // After a recovered error nothing is done until this time. An error that is
    // thrown every frame would otherwise use up every attempt within a second.
    private DateTimeOffset resumeAfterFaultAt;
    private int selectionAttempts;
    private DateTimeOffset retrySelectionAt;
    private DateTimeOffset nextBellInteractionAt;
    private DateTimeOffset? readyBellSince;
    private string lastRecoveryObservation = string.Empty;
    private string? lastWriteFailure;
    private readonly Dictionary<uint, (DateTimeOffset At, IReadOnlyList<MarketListing> Listings)> observedHomePrices = [];
    private readonly List<int> retainerRows = [];
    private readonly Dictionary<(ulong RetainerId, short Slot), PortfolioListingEstimate> portfolioListings = [];
    private readonly Dictionary<ulong, PortfolioRetainerBalance> portfolioRetainers = [];
    private readonly Dictionary<ulong, int> fillListingCounts = [];
    private readonly Dictionary<(ulong RetainerId, short Slot), (uint ItemId, uint Price)> knownSafeListingPrices = [];
    private readonly Dictionary<ulong, IReadOnlyList<RetainerListing>> scannedStock = [];

    private CancellationTokenSource? sessionCancellation;
    private Task<MarketSnapshot>? marketTask;
    private MarketSnapshot? currentMarket;
    private readonly Dictionary<uint, MarketSnapshot> recentMarkets = [];
    // What the open retainer held right before the last price was submitted.
    private IReadOnlyList<RetainerListing> listingsBeforeCommit = [];
    private PriceDecision? currentDecision;
    private PendingAutoListing? pendingAutoListing;
    private Vector3 sessionPosition;
    private DateTimeOffset nextActionAt;
    private DateTimeOffset stateDeadline;
    private DateTimeOffset verificationDeadline;
    private DateTimeOffset lastMarketRequestAt;
    private int currentIndex;
    private int marketRequestAttempts;
    private bool currentRowMapped;
    private int updatesSubmitted;
    private bool updateLimitNoted;
    // Items whose listing cap was reported this pass, so the log says it once.
    private readonly HashSet<uint> listingCapNoted = [];
    private int retainerIndex;
    private int retainerCount;
    private int listingsSeenAcrossRetainers;
    private int portfolioExpectedRetainers;
    private DateTimeOffset? portfolioStartedAt;
    private DateTimeOffset? portfolioCompletedAt;
    private bool portfolioFullBellRun;
    private bool portfolioComplete;
    private bool bellSession;
    private bool handledBell;
    private bool handledSellList;
    private bool returnToAutoListingAfterCurrent;
    private bool requestedFillOnlyRun;
    private bool fillOnlyRun;
    private bool abortFillRunAtBell;
    private int autoListingProbeRowLimit;
    private readonly TradeLedgerService? tradeLedger;
    // The retainer whose current visit the ledger has already seen the start of.
    private ulong ledgerRetainer;
    private uint retainerGilBeforeWithdrawal;
    private uint pendingGilWithdrawal;
    private string abortFillReason = string.Empty;
    private string detail = "Open a summoning bell to begin.";

    public AutomationController(
        IFramework framework,
        IRetainerListingService retainerListings,
        IMarketDataService marketData,
        IPricingStrategyService pricing,
        IPortfolioValuationService portfolioValuation,
        ConfigurationService configuration,
        ProcurementLedger procurementLedger,
        AutomationLog log,
        TimeProvider? timeProvider = null,
        PortfolioCacheService? portfolioCache = null,
        TradeLedgerService? tradeLedger = null)
    {
        this.tradeLedger = tradeLedger;
        this.framework = framework;
        this.retainerListings = retainerListings;
        this.marketData = marketData;
        this.pricing = pricing;
        this.portfolioValuation = portfolioValuation;
        this.configuration = configuration;
        this.procurementLedger = procurementLedger;
        this.log = log;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.portfolioCache = portfolioCache;
        framework.Update += OnFrameworkUpdate;
    }

    public event Action? RetainerInterfaceOpened;
    /// <summary>Raised after a pass has looked at every retainer, with the number of listings up.</summary>
    public event Action<int, uint>? AllRetainersChecked;
    public Func<bool>? IsStartBlocked { get; set; }
    public Func<IReadOnlyList<PortfolioBagStockEstimate>>? ReadBagPortfolio { get; set; }
    public Func<bool>? CanRefreshPortfolioInventory { get; set; }
    public AutomationState State { get; private set; } = AutomationState.Idle;
    public int? LastKnownFreeSaleSlots { get; private set; }
    /// <summary>When the last check of every retainer ended.</summary>
    public DateTimeOffset? LastFullCheckAt => portfolioCompletedAt;
    /// <summary>
    /// Sale slots across the retainers the last complete all-retainer pass visited:
    /// twenty each, however many there are. Null until such a pass has finished.
    /// </summary>
    public int? LastKnownSaleSlotCapacity { get; private set; }
    public bool RequiresManualRestart { get; private set; }
    /// <summary>Automatic recoveries since the last completed pass, for the dashboard.</summary>
    public int UnattendedRecoveries => unattendedRecoveries;
    public string? LastWriteFailure => lastWriteFailure;

    /// <summary>
    /// Home-world prices seen while repricing. Every retainer pass reads the live
    /// board for each listing anyway, so shopping can reuse those instead of paying
    /// for a separate sweep of the same items.
    /// </summary>
    public IReadOnlyDictionary<uint, (DateTimeOffset At, IReadOnlyList<MarketListing> Listings)> ObservedHomePrices =>
        observedHomePrices;
    public IReadOnlyList<StockExposure> ListedStock { get; private set; } = [];

    /// <summary>
    /// Whether something has gone up from the bags since <see cref="ListedStock"/> was counted. It
    /// is in neither of the two then, which looks like stock that is gone. Only a check of every
    /// retainer counts again, so where they are checked one at a time it says nothing.
    /// </summary>
    public bool ListedSinceCounted { get; private set; }

    /// <summary>
    /// The sale slots of the retainers that can be opened, and how many of them hold a
    /// listing. From the last check of every retainer, or until there is one from what the
    /// last session left behind. Zero slots when neither is known.
    /// </summary>
    public (int InUse, int Total) SaleSlots
    {
        get
        {
            if (LastKnownSaleSlotCapacity is { } counted && LastKnownFreeSaleSlots is { } free)
                return (Math.Clamp(counted - free, 0, counted), counted);
            var total = LastKnownSaleSlotCapacity ?? portfolioExpectedRetainers * 20;
            return (Math.Min(portfolioListings.Count, total), total);
        }
    }
    public bool IsWaitingForNextCheck => State == AutomationState.WaitingForScheduledRun;
    public bool IsActive => State is not (AutomationState.Idle or AutomationState.Completed or AutomationState.Halted or AutomationState.Faulted or AutomationState.WaitingForScheduledRun);

    /// <summary>Every listing seen on the last pass of each retainer, with its asking price.</summary>
    public IReadOnlyList<PortfolioListingEstimate> KnownListings => portfolioListings.Values.ToArray();

    /// <summary>What the bag stock should fetch, as last worked out.</summary>
    public IReadOnlyList<PortfolioBagStockEstimate> KnownBagStock => portfolioBagStock;

    /// <summary>Names of this character's retainers seen so far, for recognising our own rows in cached data.</summary>
    public IReadOnlySet<string> KnownRetainerNames => portfolioRetainers.Values
        .Select(x => x.RetainerName).Where(x => !string.IsNullOrWhiteSpace(x))
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Delay before the early check a sale requests, so a burst of sales is handled by one pass.</summary>
    public static readonly TimeSpan EarlyCheckDelay = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Bring the next scheduled retainer check forward, for example because a sale
    /// just freed a slot. Only ever moves a waiting pass earlier: it never starts a
    /// pass while one is running, never interrupts shopping (the loop is halted
    /// then) and never overrides a stop.
    /// </summary>
    public bool RequestEarlyCheck(string reason)
    {
        if (State != AutomationState.WaitingForScheduledRun || RequiresManualRestart ||
            !configuration.Current.AutomationEnabled || !configuration.Current.RepeatBellRuns)
            return false;
        var at = timeProvider.GetUtcNow() + EarlyCheckDelay;
        if (nextActionAt <= at)
            return false;
        nextActionAt = at;
        detail = $"{reason} Next retainer check at {nextActionAt.LocalDateTime:T}.";
        log.Add(AutomationLogLevel.Information, $"{reason} Moved the next retainer check forward to {nextActionAt.LocalDateTime:T}.");
        return true;
    }

    public AutomationStatus Status => new(
        State,
        detail,
        currentIndex,
        queue.Count,
        updatesSubmitted,
        IsDelayState(State) ? nextActionAt : null,
        retainerCount == 0 ? 0 : retainerIndex + 1,
        retainerCount);

    public IReadOnlyList<AutomationQueueEntry> QueueSnapshot() => queue.ToArray();

    /// <summary>The latest price checks, newest first, for explaining why a price moved or stayed.</summary>
    public IReadOnlyList<PriceCheck> PriceChecks => priceChecks.Reverse().ToArray();

    public bool TryGetKnownSafePrice(uint itemId, out uint price)
    {
        var values = knownSafeListingPrices.Values
            .Where(x => x.ItemId == itemId)
            .Select(x => x.Price)
            .Order()
            .ToArray();
        if (values.Length == 0)
        {
            price = 0;
            return false;
        }

        var middle = values.Length / 2;
        price = values.Length % 2 == 1
            ? values[middle]
            : (uint)(((ulong)values[middle - 1] + values[middle]) / 2);
        return true;
    }

    public PortfolioValuation PortfolioSnapshot()
    {
        EnsurePortfolioCharacter();
        if (timeProvider.GetUtcNow() >= nextPortfolioInventoryRead && retainerListings.IsPlayerInventoryReady &&
            (portfolioCache is null || portfolioCache.CanSave) && !IsActive && CanRefreshPortfolioInventory?.Invoke() != false)
        {
            lastPlayerGil = retainerListings.PlayerGil;
            if (ReadBagPortfolio is not null) portfolioBagStock = ReadBagPortfolio().ToArray();
            nextPortfolioInventoryRead = timeProvider.GetUtcNow().AddSeconds(5);
            SavePortfolio();
        }
        return portfolioValuation.Calculate(
            portfolioListings.Values.ToArray(), portfolioRetainers.Values.ToArray(), lastPlayerGil,
            portfolioStartedAt, portfolioCompletedAt, portfolioFullBellRun, portfolioComplete,
            portfolioExpectedRetainers, portfolioBagStock);
    }

    private void EnsurePortfolioCharacter()
    {
        if (portfolioCache is null || !portfolioCache.SelectCharacter(out var saved)) return;
        portfolioListings.Clear();
        portfolioRetainers.Clear();
        observedHomePrices.Clear();
        knownSafeListingPrices.Clear();
        ListedStock = [];
        ListedSinceCounted = false;
        LastKnownFreeSaleSlots = null;
        LastKnownSaleSlotCapacity = null;
        if (saved is not null)
        {
            foreach (var row in saved.Listings) portfolioListings[(row.RetainerId, row.Slot)] = row;
            foreach (var row in saved.Retainers) portfolioRetainers[row.RetainerId] = row;
        }
        lastPlayerGil = saved?.PlayerGil ?? 0;
        portfolioBagStock = saved?.BagStock ?? [];
        portfolioStartedAt = saved?.StartedAt;
        portfolioCompletedAt = saved?.CompletedAt;
        portfolioFullBellRun = saved?.IsFullBellRun ?? false;
        portfolioComplete = saved?.IsComplete ?? false;
        portfolioExpectedRetainers = saved?.ExpectedRetainers ?? 0;
        nextPortfolioInventoryRead = DateTimeOffset.MinValue;
    }

    private void SavePortfolio()
    {
        portfolioCache?.Observe(new(portfolioListings.Values.ToArray(), portfolioRetainers.Values.ToArray(),
            lastPlayerGil, portfolioStartedAt, portfolioCompletedAt, portfolioFullBellRun,
            portfolioComplete, portfolioExpectedRetainers, portfolioBagStock));
    }

    public uint? LastEstimatedHomePrice(uint itemId, bool highQuality) => portfolioListings.Values
        .Where(x => x.ItemId == itemId && x.IsHighQuality == highQuality && x.HasLiveMarketEstimate &&
            MarketPriceSafety.IsSafeAutomaticUnitPrice(x.ItemName, x.EstimatedUnitPrice, x.Quantity))
        .Select(x => (uint?)x.EstimatedUnitPrice).Min()
        // Bag-only stock can have a saved home estimate even when no retainer
        // carries that item. Keep that known price across restart and travel.
        ?? portfolioBagStock.Where(x => x.ItemId == itemId && x.IsHighQuality == highQuality &&
                x.Source == BagValuationSource.HomeMarket &&
                MarketPriceSafety.IsSafeAutomaticUnitPrice(x.ItemName, x.EstimatedUnitPrice, x.Quantity))
            .Select(x => (uint?)x.EstimatedUnitPrice).Min();

    /// <summary>
    /// Give unattended recovery its full number of attempts back. For a Start the
    /// user pressed: shopping also calls <see cref="StartNow"/> after every trip,
    /// and that must not let a fault that never clears be retried for ever.
    /// </summary>
    public void ResetRecoveryBudget()
    {
        unattendedRecoveries = 0;
        consecutiveFillAborts = 0;
    }

    public void StartNow()
    {
        EnsurePortfolioCharacter();
        if (IsActive || IsStartBlocked?.Invoke() == true)
            return;
        RequiresManualRestart = false;
        requestedFillOnlyRun = false;
        ForgetProblemListings();
        if (retainerListings.IsRetainerListOpen)
            BeginBellSession();
        else if (retainerListings.IsSellListOpen)
            BeginCurrentRetainerSession();
        else
            Halt("Cannot start: open the summoning-bell retainer list or a retainer sell list first.");
    }

    public void StartBagListingNow()
    {
        EnsurePortfolioCharacter();
        if (IsActive || IsStartBlocked?.Invoke() == true)
            return;
        RequiresManualRestart = false;
        requestedFillOnlyRun = true;
        // Only a deliberate Start forgets problem rows. Automatic fills run every few
        // minutes while a slot is free; clearing the set-aside rows on each of them
        // reopened a row that always fails, and paid a menu recovery for it every time.
        if (retainerListings.IsRetainerListOpen)
            BeginBellSession();
        else
            Halt("Cannot start bag filling: open the main summoning-bell retainer list first.");
    }

    public void Halt(string reason = "Stopped by user.")
        => HaltWith(AutomationLogLevel.Warning, $"Automation halted: {reason}", reason);

    public void Pause(string reason) => HaltWith(AutomationLogLevel.Information, reason, reason);

    private void HaltWith(AutomationLogLevel level, string line, string reason)
    {
        RequiresManualRestart = true;
        sessionCancellation?.Cancel();
        marketTask = null;
        currentMarket = null;
        currentDecision = null;
        retainerListings.CloseComparePrices();
        retainerListings.CloseContextMenu();
        if (retainerListings.IsPriceEditorOpen)
            retainerListings.CancelPriceEditor();
        retainerListings.CancelBankDialog();
        State = AutomationState.Halted;
        detail = reason;
        log.Add(level, line);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (resumeAfterFaultAt != default)
        {
            var paused = State is not (AutomationState.Halted or AutomationState.Faulted) &&
                timeProvider.GetUtcNow() < resumeAfterFaultAt;
            if (paused)
                return;
            resumeAfterFaultAt = default;
        }
        try
        {
            portfolioCache?.Update();
            Tick();
        }
        catch (Exception ex)
        {
            log.Add(AutomationLogLevel.Error, $"Automation faulted: {ex}");
            try
            {
                // One bad frame used to end the night. A fresh pass re-reads every
                // listing, price and gil balance from the game, so nothing a failed
                // step left half-done is assumed; it is simply looked at again.
                // Only a run in progress is resumed. A fault while idle or after a
                // stop has nothing to return to and still waits for the user.
                var inRun = State is not (AutomationState.Idle or AutomationState.Completed or
                    AutomationState.Halted or AutomationState.Faulted);
                if (inRun && !RequiresManualRestart &&
                    TryRecoverUnattended($"The retainer pass hit an error ({ex.Message})."))
                {
                    // 4, 8, 16, 32, then 60 seconds: time for a window that was not
                    // ready to become ready before the next attempt is spent.
                    var pause = TimeSpan.FromSeconds(Math.Min(60, 2 << Math.Min(5, unattendedRecoveries)));
                    resumeAfterFaultAt = timeProvider.GetUtcNow() + pause;
                    stateDeadline += pause;
                    return;
                }
            }
            catch (Exception recovery)
            {
                log.Add(AutomationLogLevel.Error, $"Automatic recovery failed: {recovery.Message}");
            }
            RequiresManualRestart = true;
            sessionCancellation?.Cancel();
            try { retainerListings.CancelBankDialog(); }
            catch (Exception) { /* the window state is unknown after a fault */ }
            State = AutomationState.Faulted;
            detail = ex.Message;
        }
    }

    /// <summary>
    /// Whether a stop may be recovered from without the user: the setting is on, the
    /// loop is the repeating bell run, and the same recovery has not already failed
    /// too many times since a pass last finished.
    /// </summary>
    private bool UnattendedRecoveryAvailable =>
        configuration.Current.UnattendedRecoveryEnabled && bellSession &&
        configuration.Current.AutomationEnabled && configuration.Current.RepeatBellRuns &&
        unattendedRecoveries < Math.Max(1, configuration.Current.UnattendedRecoveryAttempts);

    /// <summary>
    /// Return to the bell and run a fresh pass instead of stopping until someone
    /// presses Start. Safe because a fresh pass trusts nothing: it re-reads each
    /// retainer's listings, prices and gil, and bag stock is counted from the bags.
    /// A price or gil request whose answer was lost is therefore either seen done
    /// or made again, and a listing is never created from stock that has left the
    /// bags. Bounded, so a fault that never clears still ends in a stop.
    /// </summary>
    private bool TryRecoverUnattended(string reason)
    {
        if (!UnattendedRecoveryAvailable)
            return false;
        unattendedRecoveries++;
        consecutiveRecoveries = Math.Min(30, consecutiveRecoveries + 1);
        sessionCancellation?.Cancel();
        marketTask = null;
        currentMarket = null;
        currentDecision = null;
        if (pendingAutoListing is { } unconfirmed)
            WriteOffUnconfirmedListing(unconfirmed);
        pendingAutoListing = null;
        returnToAutoListingAfterCurrent = false;
        abortFillRunAtBell = false;
        requestedFillOnlyRun = false;
        fillOnlyRun = false;
        // Whatever the bag refill queued is re-planned from the bags next time.
        procurementLedger.ClearBagStockQueue();
        LastKnownFreeSaleSlots = null;
        nextActionAt = timeProvider.GetUtcNow();
        readyBellSince = null;
        nextBellInteractionAt = nextActionAt;
        lastRecoveryObservation = string.Empty;
        var attempts = Math.Max(1, configuration.Current.UnattendedRecoveryAttempts);
        WaitFor(AutomationState.RecoveringRetainerInterface,
            $"{reason} Recovering automatically (attempt {unattendedRecoveries} of {attempts}); returning to the bell.", 60);
        log.Add(AutomationLogLevel.Warning, $"UNATTENDED RECOVERY: {detail} {RetainerInterfaceSummary()}");
        return true;
    }

    private void Tick()
    {
        EnsurePortfolioCharacter();
        if (IsStartBlocked?.Invoke() == true)
            return;
        TrackInterfaceLifecycle();

        if (State is AutomationState.Idle or AutomationState.Completed or AutomationState.Halted or AutomationState.Faulted)
        {
            TryAutoStart();
            return;
        }

        var safety = retainerListings.CheckSafety(sessionPosition);
        if (!safety.IsSafe)
        {
            Halt(safety.Reason);
            return;
        }

        if (retainerListings.IsTalkOpen && State is AutomationState.WaitingForRetainerMenu or AutomationState.WaitingForRetainerList)
        {
            if (timeProvider.GetUtcNow() >= stateDeadline)
                RecoverInterface("Retainer dialogue did not finish before the timeout.");
            else if (DelayElapsed())
            {
                retainerListings.AdvanceTalk();
                nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(500);
            }
            return;
        }

        switch (State)
        {
            case AutomationState.WaitingForAvailableRetainers:
                if (retainerListings.IsRetainerListReady)
                    BeginBellSession();
                else
                    CheckTimeout("Retainer data did not become ready. The available-retainer check will retry.");
                break;
            case AutomationState.RecoveringRetainerInterface:
                PollInterfaceRecovery();
                break;
            case AutomationState.WaitingToRetryRetainers:
                if (!configuration.Current.AutomationEnabled || !configuration.Current.RepeatBellRuns)
                    Complete("Automatic retainer retries were disabled.");
                else if (DelayElapsed() && retainerListings.IsRetainerListReady && !HasRetainerChildWindow)
                    BeginBellSession();
                else if (DelayElapsed())
                    RecoverInterface("The retainer list is not ready for the scheduled retry.");
                break;
            case AutomationState.WaitingBeforeRetainerSelection:
                if (DelayElapsed()) PollRetainerSelection();
                break;
            case AutomationState.WaitingForRetainerMenu:
                if (retainerListings.IsRetainerMenuOpen)
                    Schedule(AutomationState.WaitingBeforeOpeningSellList, $"Opening {retainerListings.ActiveRetainerName}'s market listings.");
                else
                    PollSelectedRetainer();
                break;
            case AutomationState.WaitingBeforeOpeningSellList:
                if (DelayElapsed()) OpenSellList();
                break;
            case AutomationState.WaitingForSellList:
                if (retainerListings.IsSellListInventoryReady)
                    Schedule(AutomationState.WaitingForStableInterface, $"Waiting for {retainerListings.ActiveRetainerName}'s listings to stabilize.");
                else
                    CheckTimeout("Timed out waiting for the retainer sell list.");
                break;
            case AutomationState.WaitingForStableInterface:
                if (DelayElapsed()) Transition(AutomationState.ReadingListings, "Reading current retainer listings.");
                break;
            case AutomationState.WaitingAfterAutoListing:
                if (DelayElapsed()) VerifyAutoListing();
                break;
            case AutomationState.ReadingListings:
                ReadListings();
                break;
            case AutomationState.WaitingBeforeOpeningListing:
                if (DelayElapsed()) OpenCurrentListing();
                break;
            case AutomationState.WaitingForContextMenu:
                if (retainerListings.IsContextMenuOpen)
                    Schedule(AutomationState.WaitingBeforeOpeningPriceEditor, $"Opening Adjust Price for {queue[currentIndex].Listing.ItemName}.");
                else
                    CheckTimeout("Timed out waiting for the listing context menu.");
                break;
            case AutomationState.WaitingBeforeOpeningPriceEditor:
                if (DelayElapsed()) OpenPriceEditor();
                break;
            case AutomationState.WaitingForPriceEditor:
                if (retainerListings.IsPriceEditorOpen)
                    Schedule(AutomationState.WaitingForPriceEditorStable,
                        $"Waiting for the Adjust Price fields for {queue[currentIndex].Listing.ItemName}.");
                else
                    CheckTimeout("Timed out waiting for the Adjust Price window.");
                break;
            case AutomationState.WaitingForPriceEditorStable:
                if (DelayElapsed()) PrepareCurrentMarket();
                break;
            case AutomationState.WaitingBeforeMarketRequest:
                if (DelayElapsed()) RequestCurrentMarket();
                break;
            case AutomationState.RequestingMarketData:
                PollMarketRequest();
                break;
            case AutomationState.EvaluatingPrice:
                EvaluateCurrentListing();
                break;
            case AutomationState.WaitingBeforeCommit:
                if (DelayElapsed()) CommitOrDisarm();
                break;
            case AutomationState.WaitingAfterCommit:
                if (DelayElapsed()) VerifyCommitAndMoveNext();
                break;
            case AutomationState.WaitingBeforeClosingSellList:
                if (DelayElapsed()) CloseCurrentSellList();
                break;
            case AutomationState.WaitingForRetainerMenuAfterSellList:
                if (retainerListings.IsRetainerMenuOpen)
                {
                    if (configuration.Current.AutomaticallyCollectRetainerGil && retainerListings.ActiveRetainerGil > 0)
                        Schedule(AutomationState.WaitingBeforeGilCollection,
                            $"Collecting gil from {retainerListings.ActiveRetainerName}.");
                    else
                        Schedule(AutomationState.WaitingBeforeClosingRetainer,
                            $"Dismissing {retainerListings.ActiveRetainerName}.");
                }
                else
                    CheckTimeout("Timed out returning to the retainer menu.");
                break;
            case AutomationState.WaitingBeforeGilCollection:
                if (DelayElapsed()) StartGilCollection();
                break;
            case AutomationState.WaitingForBank:
                if (retainerListings.IsBankOpen)
                    Schedule(AutomationState.WaitingBeforeGilAmount, "Preparing the retainer gil withdrawal amount.");
                else if (timeProvider.GetUtcNow() >= stateDeadline)
                    SkipGilCollection("Timed out opening the retainer gil window.");
                break;
            case AutomationState.WaitingBeforeGilAmount:
                if (DelayElapsed()) PrepareGilWithdrawal();
                break;
            case AutomationState.WaitingBeforeGilConfirmation:
                if (DelayElapsed()) ConfirmGilWithdrawal();
                break;
            case AutomationState.WaitingForGilVerification:
                PollGilWithdrawal();
                break;
            case AutomationState.WaitingBeforeClosingRetainer:
                if (DelayElapsed()) CloseCurrentRetainer();
                break;
            case AutomationState.WaitingForRetainerList:
                if (retainerListings.IsRetainerListOpen)
                    ContinueWithNextRetainer();
                else
                    CheckTimeout("Timed out returning to the summoning-bell retainer list.");
                break;
            case AutomationState.WaitingForScheduledRun:
                if (!configuration.Current.RepeatBellRuns)
                    Complete("Repeated retainer runs were disabled.");
                else if (!retainerListings.IsRetainerListOpen)
                {
                    // Nothing was in flight: reopen the bell we are standing at and
                    // carry on, rather than ending scheduled runs for the night.
                    if (!TryRecoverUnattended("The summoning-bell list closed while waiting for the next retainer check."))
                        Halt("The summoning-bell list closed; scheduled runs were cancelled.");
                }
                else if (DelayElapsed())
                    BeginBellSession();
                break;
        }
    }

    private void TrackInterfaceLifecycle()
    {
        if (State is not (AutomationState.Idle or AutomationState.Completed or AutomationState.Halted or AutomationState.Faulted))
            return;
        if (!retainerListings.IsRetainerListOpen)
            handledBell = false;
        if (!retainerListings.IsSellListOpen)
            handledSellList = false;

        if (!RequiresManualRestart && (State is AutomationState.Halted or AutomationState.Faulted) &&
            !retainerListings.IsRetainerListOpen && !retainerListings.IsRetainerMenuOpen &&
            !retainerListings.IsSellListOpen && !retainerListings.IsPriceEditorOpen &&
            !retainerListings.IsBankOpen)
        {
            State = AutomationState.Idle;
            detail = "Open a summoning bell to begin.";
        }
    }

    private void TryAutoStart()
    {
        if (RequiresManualRestart)
            return;
        if (State is AutomationState.Halted or AutomationState.Faulted)
            return;
        if (!configuration.Current.AutomationEnabled)
            return;

        if (retainerListings.IsRetainerListOpen && !handledBell)
        {
            BeginBellSession();
            return;
        }

        if (retainerListings.IsSellListOpen && !handledSellList && !retainerListings.IsRetainerListOpen)
            BeginCurrentRetainerSession();
    }

    private void BeginBellSession()
    {
        ResetSession();
        bellSession = true;
        retainerRows.Clear();
        retainerRows.AddRange(retainerListings.AvailableRetainerIndices);
        if (!configuration.Current.ProcessAllRetainers && retainerRows.Count > 1)
            retainerRows.RemoveRange(1, retainerRows.Count - 1);
        retainerCount = retainerRows.Count;
        handledBell = true;
        RetainerInterfaceOpened?.Invoke();
        if (retainerCount <= 0 || !retainerListings.IsRetainerListReady)
        {
            LastKnownFreeSaleSlots = null;
            WaitFor(AutomationState.WaitingForAvailableRetainers,
                "Waiting for the game to load the available retainer list.", 30);
            return;
        }

        BeginPortfolioRefresh();

        Schedule(AutomationState.WaitingBeforeRetainerSelection,
            configuration.Current.ProcessAllRetainers
                ? $"Starting automatic run across all {retainerCount} retainers."
                : "Starting a single-retainer run.");
        LogSessionStart();
    }

    private void BeginCurrentRetainerSession()
    {
        ResetSession();
        bellSession = false;
        retainerCount = 1;
        BeginPortfolioRefresh();
        handledSellList = true;
        RetainerInterfaceOpened?.Invoke();
        Schedule(AutomationState.WaitingForStableInterface, $"Starting with {retainerListings.ActiveRetainerName}.");
        LogSessionStart();
    }

    private void ResetSession()
    {
        scannedStock.Clear();
        sessionCancellation?.Cancel();
        sessionCancellation?.Dispose();
        sessionCancellation = new CancellationTokenSource();
        queue.Clear();
        processedSlots.Clear();
        freshlyRepricedAutoListingSlots.Clear();
        listingCapNoted.Clear();
        retainerRows.Clear();
        currentIndex = 0;
        updatesSubmitted = 0;
        retainerIndex = 0;
        retainerCount = 0;
        currentMarket = null;
        recentMarkets.Clear();
        listingsBeforeCommit = [];
        updateLimitNoted = false;
        currentDecision = null;
        pendingAutoListing = null;
        returnToAutoListingAfterCurrent = false;
        fillOnlyRun = requestedFillOnlyRun;
        abortFillRunAtBell = false;
        autoListingProbeRowLimit = 0;
        retainerGilBeforeWithdrawal = 0;
        pendingGilWithdrawal = 0;
        abortFillReason = string.Empty;
        marketTask = null;
        selectionAttempts = 0;
        readyBellSince = null;
        lastMarketRequestAt = DateTimeOffset.MinValue;
        listingsSeenAcrossRetainers = 0;
        ledgerRetainer = 0;
        fillListingCounts.Clear();
        sessionPosition = retainerListings.GetPlayerPosition() ?? Vector3.Zero;
    }

    private void BeginPortfolioRefresh()
    {
        // A new pass refreshes each observed retainer in place. Previous coverage
        // remains useful while this pass is incomplete, interrupted, or fill-only.
        portfolioStartedAt ??= timeProvider.GetUtcNow();
        portfolioExpectedRetainers = Math.Max(portfolioExpectedRetainers, retainerCount);
        SavePortfolio();
    }

    /// <summary>
    /// A pass that has seen every retainer on the bell also shows which ones are gone:
    /// dismissed, or locked because the service that paid for them has ended. Their stacks
    /// would otherwise count towards the most an item may hold, and towards the wealth and
    /// the sale slots shown, for good.
    /// </summary>
    private void ForgetDismissedRetainers()
    {
        if (!configuration.Current.ProcessAllRetainers || scannedStock.Count < retainerCount || scannedStock.ContainsKey(0))
            return;
        // One the game will not open keeps its stock as long as the game shows it selling.
        var owned = retainerListings.OwnedRetainerIds;
        var locked = retainerListings.LockedRetainerIds;
        bool IsGone(ulong id) => !scannedStock.ContainsKey(id) && (!owned.Contains(id) || locked.Contains(id));
        var gone = portfolioRetainers.Keys.Where(IsGone).ToArray();
        foreach (var id in gone)
            portfolioRetainers.Remove(id);
        var stacks = portfolioListings.Keys.Where(x => IsGone(x.RetainerId)).ToArray();
        foreach (var key in stacks)
            portfolioListings.Remove(key);
        if (gone.Length > 0)
            log.Add(AutomationLogLevel.Information,
                $"RETAINERS: {gone.Length} that can no longer be opened, with {stacks.Length} old listing(s), " +
                "stopped counting towards the sale slots, the listings and the stock shown.");
        portfolioExpectedRetainers = Math.Max(retainerCount, portfolioRetainers.Count);
    }

    private void LogSessionStart() => log.Add(AutomationLogLevel.Information,
        configuration.Current.AllowAutomaticWrites
            ? "Automation started with server-confirmed price writes armed."
            : "Automation started in dry-run mode; no prices will be submitted.");

    private void SelectCurrentRetainer()
    {
        selectionAttempts++;
        readyBellSince = null;
        if (retainerIndex >= retainerRows.Count || !retainerListings.SelectRetainer(retainerRows[retainerIndex]))
        {
            RecoverInterface($"Could not select retainer {retainerIndex + 1}.");
            return;
        }
        retrySelectionAt = timeProvider.GetUtcNow().AddSeconds(5);
        WaitFor(AutomationState.WaitingForRetainerMenu, $"Waiting for retainer {retainerIndex + 1} of {retainerCount}.", 20);
    }

    private bool HasRetainerChildWindow => retainerListings.IsPriceEditorOpen || retainerListings.IsContextMenuOpen ||
        retainerListings.IsBankOpen || retainerListings.IsSellListOpen || retainerListings.IsTalkOpen || retainerListings.IsRetainerMenuOpen;

    private void PollRetainerSelection()
    {
        if (!retainerListings.IsRetainerListReady || HasRetainerChildWindow)
        {
            readyBellSince = null;
            RecoverInterface("The retainer list is not ready to accept a selection.");
            return;
        }
        if (readyBellSince is null) { readyBellSince = timeProvider.GetUtcNow(); return; }
        if (timeProvider.GetUtcNow() - readyBellSince < TimeSpan.FromSeconds(1)) return;
        selectionAttempts = 0;
        SelectCurrentRetainer();
    }

    private void PollSelectedRetainer()
    {
        // A callback can be dropped while a freshly opened list is initialising.
        // Retry only if the list is still ready and no child window has opened.
        if (selectionAttempts < 2 && timeProvider.GetUtcNow() >= retrySelectionAt &&
            retainerListings.IsRetainerListReady && !HasRetainerChildWindow)
        {
            log.Add(AutomationLogLevel.Warning, $"Retainer {retainerIndex + 1} selection did not open a menu; retrying the visible list once. {RetainerInterfaceSummary()}");
            SelectCurrentRetainer();
            return;
        }
        CheckTimeout("Timed out waiting for the selected retainer.");
    }

    private void OpenSellList()
    {
        if (!retainerListings.SelectSellItems())
        {
            RecoverInterface("Could not select the retainer's market-listings menu entry.");
            return;
        }
        WaitFor(AutomationState.WaitingForSellList, "Waiting for the retainer sell list.");
    }

    private void ReadListings()
    {
        if (!retainerListings.IsSellListInventoryReady)
        {
            WaitFor(AutomationState.WaitingForSellList, "Waiting for retainer inventory to load.");
            return;
        }
        // Before anything is listed: a refilled slot hides that its last stack sold.
        ObserveForLedger();
        if (fillOnlyRun)
        {
            var currentListings = retainerListings.ReadCurrentListings();
            CapturePortfolioListings(currentListings);
            RememberSafePrices(currentListings);
            var countKey = retainerListings.ActiveRetainerId != 0
                ? retainerListings.ActiveRetainerId
                : (ulong)(retainerIndex + 1);
            fillListingCounts[countKey] = currentListings.Count;
            // Skipping slots already attempted this run is what stops the fill pass
            // reopening the same unresolved listing forever: its price is unchanged,
            // so without this it matches again on every pass.
            var unresolvedSeed = currentListings.FirstOrDefault(x =>
                IsUnresolvedCuratedPrice(x) &&
                !freshlyRepricedAutoListingSlots.Contains(x.Slot) &&
                !IsSkippedProblemListing(x) &&
                CuratedAutoListItems.Contains(x.ItemName));
            if (unresolvedSeed is not null)
            {
                log.Add(AutomationLogLevel.Warning,
                    $"{retainerListings.ActiveRetainerName}: repairing existing safety-seeded {unresolvedSeed.ItemName} before placing more stock.");
                BeginSafetySeedPricing(unresolvedSeed, currentListings.Count);
                return;
            }

            if (configuration.Current.AllowAutomaticListing &&
                retainerListings.TryAutoListPurchase(procurementLedger, WorthOfListing, out var fillListing) && fillListing is not null)
            {
                pendingAutoListing = fillListing;
                verificationDeadline = timeProvider.GetUtcNow().AddSeconds(10);
                Schedule(AutomationState.WaitingAfterAutoListing,
                    $"Listing {fillListing.ItemName} x{fillListing.Quantity} on {retainerListings.ActiveRetainerName}.");
                return;
            }

            log.Add(AutomationLogLevel.Information,
                currentListings.Count >= 20
                    ? $"{retainerListings.ActiveRetainerName}: already has 20/20 listings; skipped."
                    : $"{retainerListings.ActiveRetainerName}: no additional eligible stack could be placed; skipped existing-price scan.");
            FinishCurrentRetainer();
            return;
        }

        if (configuration.Current.AllowAutomaticListing &&
            retainerListings.TryAutoListPurchase(procurementLedger, WorthOfListing, out var autoListing) && autoListing is not null)
        {
            pendingAutoListing = autoListing;
            verificationDeadline = timeProvider.GetUtcNow().AddSeconds(10);
            Schedule(AutomationState.WaitingAfterAutoListing,
                $"Listing purchased {autoListing.ItemName} x{autoListing.Quantity} on {retainerListings.ActiveRetainerName}.");
            return;
        }

        var listings = retainerListings.ReadCurrentListings();
        RememberSafePrices(listings);
        CapturePortfolioListings(listings);
        queue.Clear();
        processedSlots.Clear();
        // One entry per visible row, stacks listed a moment ago included. The game sorts
        // the visible list its own way, so which row shows which slot is only known once
        // it is open: leaving a slot out here left out some other row instead, and older
        // stacks kept a beaten price for another round.
        queue.AddRange(listings.Select((listing, index) => (listing, index))
            .Where(x => !IsSkipped(x.listing, byPosition: true))
            .Select(x => new AutomationQueueEntry(x.index, x.listing, "Queued")));
        listingsSeenAcrossRetainers += listings.Count;
        currentIndex = 0;
        handledSellList = true;
        log.Add(AutomationLogLevel.Information,
            $"{retainerListings.ActiveRetainerName}: queued {queue.Count} market listing(s).");
        if (queue.Count == 0)
        {
            FinishCurrentRetainer();
            return;
        }
        BeginCurrentListing();
    }

    /// <summary>
    /// Expected gil a day from putting this stack up now, or null when the item may not
    /// be listed again. The most productive stack gets the next free slot.
    ///
    /// Listings are counted across every retainer: the one open now from its live sell list,
    /// the others from what their last visit recorded. One item has a usual limit, because a
    /// deep holding once filled 28 of 51 slots and everything else waited behind it. Only the
    /// visit that brings all of the bags along may go past it, for slots that nothing else fills.
    /// </summary>
    private ListingWorth? WorthOfListing(ProcurementLedgerEntry entry, uint quantity)
    {
        var rule = configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == entry.ItemId);
        var limit = ResaleStockPolicy.UsualListings(rule, configuration.Current.ProcurementEmergencyMaximumSlotsPerItem);
        var here = retainerListings.ReadCurrentListings();
        var activeId = retainerListings.ActiveRetainerId != 0
            ? retainerListings.ActiveRetainerId
            : here.FirstOrDefault()?.RetainerId ?? 0;
        var elsewhere = portfolioListings.Values.Where(x => x.RetainerId != activeId && x.ItemId == entry.ItemId).ToArray();
        var listings = here.Count(x => x.ItemId == entry.ItemId) + elsewhere.Length;
        var pastLimit = listings >= limit;
        if (pastLimit && !(fillOnlyRun && entry.MayPassLimit && listings < BagListingPolicy.MostListingsToFillSlots))
        {
            if (listingCapNoted.Add(entry.ItemId))
                log.Add(AutomationLogLevel.Information,
                    $"LISTING CAP {entry.ItemName}: {listings} listing(s) are on sale" + (listings >= BagListingPolicy.MostListingsToFillSlots
                        ? ", as many as it may have."
                        : $" and {limit} is its usual limit. More of it only goes up where a slot would stay empty."));
            return null;
        }
        var units = here.Where(x => x.ItemId == entry.ItemId && x.IsHighQuality == entry.IsHighQuality).Sum(x => (long)x.Quantity) +
            elsewhere.Where(x => x.IsHighQuality == entry.IsHighQuality).Sum(x => (long)x.Quantity);
        // One piece of a slow line earns more than another listing of a busy one, and only a slot
        // that would stay empty gets a second. The limit on how many such lines there are is kept when buying.
        if (rule?.Steady == true && !pastLimit)
            return units == 0 ? new(decimal.MaxValue) : null;
        return new(SaleSlotPolicy.GilPerDay(entry.TargetSalePrice, quantity, (ulong)units, entry.OwnUnitsPerDay), pastLimit);
    }

    private void CapturePortfolioListings(IReadOnlyList<RetainerListing> listings)
    {
        var retainerId = retainerListings.ActiveRetainerId;
        if (retainerId == 0 && listings.Count > 0)
            retainerId = listings[0].RetainerId;
        var retainerName = retainerListings.ActiveRetainerName;
        const decimal fallbackSellerFee = 5m;

        if (retainerId == 0 || !retainerListings.IsSellListInventoryReady) return;
        var previous = portfolioListings.Where(x => x.Key.RetainerId == retainerId)
            .ToDictionary(x => x.Key, x => x.Value);
        foreach (var key in previous.Keys) portfolioListings.Remove(key);

        portfolioRetainers[retainerId] = new PortfolioRetainerBalance(
            retainerId, retainerName, retainerListings.ActiveRetainerGil,
            portfolioRetainers.GetValueOrDefault(retainerId)?.SellerFeePercent ?? fallbackSellerFee);
        foreach (var listing in listings)
        {
            previous.TryGetValue((listing.RetainerId, listing.Slot), out var old);
            var sameItem = old is not null && old.ItemId == listing.ItemId && old.IsHighQuality == listing.IsHighQuality;
            portfolioListings[(listing.RetainerId, listing.Slot)] = new PortfolioListingEstimate(
                listing.RetainerId,
                listing.RetainerName,
                listing.Slot,
                listing.ItemId,
                listing.ItemName,
                listing.Quantity,
                listing.CurrentPrice,
                sameItem ? Math.Min(listing.CurrentPrice, old!.EstimatedUnitPrice) : listing.CurrentPrice,
                sameItem && old!.HasLiveMarketEstimate,
                sameItem ? old!.SellerFeePercent : fallbackSellerFee,
                listing.IsHighQuality);
        }
        lastPlayerGil = retainerListings.PlayerGil;
        nextPortfolioInventoryRead = DateTimeOffset.MinValue;
        SavePortfolio();
    }

    /// <summary>
    /// Show the open retainer to the trade ledger, which books the sales its gil proves
    /// and learns the seller fee from them.
    /// </summary>
    private void ObserveForLedger()
    {
        if (tradeLedger is null || !retainerListings.IsSellListInventoryReady)
            return;
        var retainerId = retainerListings.ActiveRetainerId;
        tradeLedger.ObserveRetainer(retainerListings, retainerListings.ReadCurrentListings(), retainerId != ledgerRetainer);
        ledgerRetainer = retainerId;
        ApplySellerFees();
    }

    /// <summary>
    /// Use the seller fees the game has proven. Purchases are planned with the highest one
    /// among the retainers in use, so a sale through any of them still makes its margin.
    /// </summary>
    public void ApplySellerFees()
    {
        if (tradeLedger is null)
            return;
        var now = timeProvider.GetUtcNow();
        foreach (var (retainerId, balance) in portfolioRetainers.ToArray())
        {
            if (tradeLedger.Books.SellerFee(retainerId, now) is not { } fee || fee == balance.SellerFeePercent)
                continue;
            portfolioRetainers[retainerId] = balance with { SellerFeePercent = fee };
            foreach (var key in portfolioListings.Keys.Where(x => x.RetainerId == retainerId).ToArray())
                portfolioListings[key] = portfolioListings[key] with { SellerFeePercent = fee };
        }
        SetPlanningFee(tradeLedger.PlanningFeePercent);
    }

    private void SetPlanningFee(decimal feePercent)
    {
        if (feePercent is < 0m or >= 100m || configuration.Current.ObservedMarketTaxPercent == feePercent)
            return;
        var before = configuration.Current.ObservedMarketTaxPercent;
        configuration.Current.ObservedMarketTaxPercent = feePercent;
        configuration.Save();
        log.Add(AutomationLogLevel.Information,
            $"SELLER FEE: {before:0.##}% -> {feePercent:0.##}%. Margins, price ceilings and resale floors now use this rate" +
            (tradeLedger is null ? ", as shown in the retainer sell window."
                : ", the highest one your retainers' own sales have shown (5% where nothing recent does)."));
    }

    private void VerifyAutoListing()
    {
        if (pendingAutoListing is null)
        {
            Transition(AutomationState.ReadingListings, "Reading current retainer listings.");
            return;
        }
        if (!retainerListings.VerifyAutoListing(pendingAutoListing))
        {
            if (timeProvider.GetUtcNow() < verificationDeadline)
            {
                nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(250);
                return;
            }
            log.Add(AutomationLogLevel.Error,
                $"AUTO-LIST OUTCOME UNKNOWN {pendingAutoListing.ItemName} x{pendingAutoListing.Quantity}; stopping further listing attempts.");
            var unconfirmed = pendingAutoListing;
            pendingAutoListing = null;
            if (fillOnlyRun)
            {
                AbortFreshAutoListing("The game did not verify the newly created retainer listing.");
                if (!RequiresManualRestart)
                    WriteOffUnconfirmedListing(unconfirmed);
                return;
            }
            if (UnattendedRecoveryAvailable)
                WriteOffUnconfirmedListing(unconfirmed);
            if (!TryRecoverUnattended("The game did not confirm a new retainer listing."))
                Halt("Automatic listing outcome is unknown; stopped to prevent listing the same queued stock twice.");
            return;
        }

        var verified = pendingAutoListing;
        pendingAutoListing = null;
        if (!MarketPriceSafety.IsSafeAutomaticUnitPrice(verified.ItemName, verified.UnitPrice, verified.Quantity))
        {
            AbortFreshAutoListing(
                $"Rejected unsafe automatic listing price {verified.UnitPrice:N0} for {verified.ItemName}.");
            return;
        }
        procurementLedger.MarkListed(verified.ItemId, verified.IsHighQuality, verified.Quantity);
        ListedSinceCounted = configuration.Current.ProcessAllRetainers;
        RememberSafePrice(
            verified.ItemId,
            verified.UnitPrice,
            verified.Quantity,
            retainerListings.ActiveRetainerId,
            verified.MarketSlot);
        log.Add(AutomationLogLevel.Information,
            $"AUTO-LISTED {verified.ItemName} x{verified.Quantity} at validated {verified.UnitPrice:N0} gil on {retainerListings.ActiveRetainerName}.");
        consecutiveFillAborts = 0;
        freshlyRepricedAutoListingSlots.Add(verified.MarketSlot);
        Transition(AutomationState.ReadingListings,
            "Validated listing created; looking for the next eligible stack.");
    }

    /// <summary>
    /// Count a listing nobody confirmed as made. If it did reach the retainer, a
    /// run that carries on would otherwise put the same quantity up again out of
    /// whatever else of that item is in the bags, including stock that was never
    /// bought for resale. If it did not, the stack simply stays in the bags.
    /// </summary>
    private void WriteOffUnconfirmedListing(PendingAutoListing unconfirmed)
    {
        procurementLedger.MarkListed(unconfirmed.ItemId, unconfirmed.IsHighQuality, unconfirmed.Quantity);
        log.Add(AutomationLogLevel.Warning,
            $"{unconfirmed.ItemName} x{unconfirmed.Quantity} is counted as listed so it cannot go up twice. " +
            "If it is still in the bags it was not listed; list it by hand.");
    }

    private void BeginSafetySeedPricing(RetainerListing listing, int visibleRowCount)
    {
        queue.Clear();
        processedSlots.Clear();
        queue.Add(new AutomationQueueEntry(0, listing, "Probing visible rows for the exact safety seed"));
        currentIndex = 0;
        autoListingProbeRowLimit = visibleRowCount;
        returnToAutoListingAfterCurrent = true;
        BeginCurrentListing();
    }

    private void BeginCurrentListing()
    {
        if (currentIndex >= queue.Count)
        {
            FinishCurrentRetainer();
            return;
        }
        marketRequestAttempts = 0;
        currentRowMapped = false;
        ReplaceCurrent(queue[currentIndex] with { Status = "Opening listing" });
        Schedule(AutomationState.WaitingBeforeOpeningListing, $"Opening {queue[currentIndex].Listing.ItemName}.");
    }

    private void OpenCurrentListing()
    {
        if (!retainerListings.OpenListingContextMenu(queue[currentIndex].Index))
        {
            if (returnToAutoListingAfterCurrent)
            {
                AbortFreshAutoListing(
                    $"Could not open visible row {queue[currentIndex].Index + 1} while locating the safety seed.");
                return;
            }
            RecoverInterface($"Could not open listing {queue[currentIndex].Index + 1}.");
            return;
        }
        WaitFor(AutomationState.WaitingForContextMenu, "Waiting for the listing menu.");
    }

    private void OpenPriceEditor()
    {
        if (!retainerListings.SelectAdjustPrice())
        {
            if (returnToAutoListingAfterCurrent)
            {
                AbortFreshAutoListing("Could not open Adjust Price while locating the new safety seed.");
                return;
            }
            RecoverInterface("Could not select Adjust Price.");
            return;
        }
        WaitFor(AutomationState.WaitingForPriceEditor, "Waiting for the Adjust Price window.");
    }

    private void PrepareCurrentMarket()
    {
        CaptureSellerFee();
        currentMarket = null;
        currentDecision = null;
        marketTask = null;

        if (returnToAutoListingAfterCurrent)
        {
            var seedEntry = queue[currentIndex];
            if (!retainerListings.IsOpenPriceEditorFor(seedEntry.Listing, requirePriceMatch: true))
            {
                retainerListings.CancelPriceEditor();
                var nextRow = seedEntry.Index + 1;
                if (nextRow >= autoListingProbeRowLimit)
                {
                    AbortFreshAutoListing(
                        $"Could not find the exact safety-seeded {seedEntry.Listing.ItemName} row after checking {autoListingProbeRowLimit} visible listing(s).");
                    return;
                }

                queue[currentIndex] = seedEntry with
                {
                    Index = nextRow,
                    Status = $"Row {seedEntry.Index + 1} was a different item; probing row {nextRow + 1}",
                };
                Schedule(AutomationState.WaitingBeforeOpeningListing,
                    $"The opened row was not the new {seedEntry.Listing.ItemName}; trying visible row {nextRow + 1}.");
                return;
            }

            currentRowMapped = true;
            processedSlots.Add(seedEntry.Listing.Slot);
            log.Add(AutomationLogLevel.Debug,
                $"Validated visible row {seedEntry.Index + 1} as exact safety-seeded {seedEntry.Listing.ItemName}, market slot {seedEntry.Listing.Slot}.");
        }

        // Mapping immediately when the addon first appears was too early, but after
        // the stabilization delay it normally succeeds. Doing it before market I/O
        // keeps duplicate stacks aligned even if the price request later times out.
        TryMapCurrentPriceEditor(0);
        if (LeaveProblemListing())
            return;
        var entry = queue[currentIndex];

        if (TryReuseCurrentMarket(entry))
            return;

        var earliestRequestAt = lastMarketRequestAt + CurrentMarketCooldown();
        if (timeProvider.GetUtcNow() < earliestRequestAt)
        {
            ReplaceCurrent(queue[currentIndex] with { Status = "Waiting for market cooldown" });
            nextActionAt = earliestRequestAt;
            Transition(AutomationState.WaitingBeforeMarketRequest,
                $"Waiting before requesting live prices for {entry.Listing.ItemName}.");
            return;
        }

        RequestCurrentMarket();
    }

    private TimeSpan CurrentMarketCooldown() =>
        TimeSpan.FromMilliseconds(configuration.Current.MarketRequestCooldownMs);

    private void CaptureSellerFee()
    {
        if (!retainerListings.TryReadSellerFeePercent(out var feePercent))
            return;

        // What the window says selling through this retainer costs. Every margin, price
        // ceiling and resale floor is computed from it instead of the assumed 5%, unless
        // a real sale has already proven the rate.
        var retainerId = retainerListings.ActiveRetainerId;
        if (tradeLedger is null)
            SetPlanningFee(feePercent);
        else
        {
            tradeLedger.FeeShown(retainerId, feePercent);
            feePercent = tradeLedger.Books.SellerFee(retainerId, timeProvider.GetUtcNow()) ?? feePercent;
            SetPlanningFee(tradeLedger.PlanningFeePercent);
        }

        if (portfolioRetainers.TryGetValue(retainerId, out var balance))
            portfolioRetainers[retainerId] = balance with { SellerFeePercent = feePercent };

        foreach (var key in portfolioListings.Keys.Where(x => x.RetainerId == retainerId).ToArray())
            portfolioListings[key] = portfolioListings[key] with { SellerFeePercent = feePercent };
        SavePortfolio();
    }

    private void RequestCurrentMarket()
    {
        var entry = queue[currentIndex];
        if (!retainerListings.IsPriceEditorOpen)
        {
            if (returnToAutoListingAfterCurrent)
            {
                AbortFreshAutoListing("The Adjust Price window closed before the guarded live request could run.");
                return;
            }
            RecoverInterface("The Adjust Price window closed before the market cooldown elapsed.");
            return;
        }
        ReplaceCurrent(entry with { Status = "Reading live market" });
        marketRequestAttempts++;
        // Visible order can differ from RetainerMarket inventory order. Until the
        // editor is mapped, let the actual Compare Prices reply identify the item.
        Func<MarketListing, bool>? isRival = null;
        if (currentRowMapped)
        {
            // Asked on another thread, so with copies.
            var rule = configuration.Current.GetEffectiveRule(entry.Listing.ItemId);
            var own = retainerListings.OwnedRetainerIds.ToHashSet();
            isRival = row => PricingStrategyService.IsRival(row, entry.Listing, rule, own);
        }
        marketTask = marketData.GetSnapshotAsync(currentRowMapped ? entry.Listing.ItemId : 0, isRival, sessionCancellation!.Token);
        if (!retainerListings.RequestComparePrices())
        {
            if (returnToAutoListingAfterCurrent)
            {
                AbortFreshAutoListing("Could not request live prices for the safety-seeded listing.");
                return;
            }
            RecoverInterface("Could not click Compare Prices.");
            return;
        }
        lastMarketRequestAt = timeProvider.GetUtcNow();
        Transition(AutomationState.RequestingMarketData, $"Reading live prices for visible row {currentIndex + 1}.");
    }

    private void PollMarketRequest()
    {
        if (marketTask is null || !marketTask.IsCompleted)
            return;

        retainerListings.CloseComparePrices();
        if (marketTask.IsCanceled || marketTask.IsFaulted)
        {
            var message = marketTask.Exception?.GetBaseException().Message ?? "Live market request timed out.";
            var failedEntry = queue[currentIndex];
            if (!marketData.LastRequestSawAnyPacket)
                // The board answers an over-eager request with nothing at all. That is
                // not proof the item has no market: the very same items return full
                // listings a row or two later. Retry instead of writing the item off.
                log.Add(AutomationLogLevel.Debug,
                    $"The board returned nothing for {failedEntry.Listing.ItemName}; " +
                    "treating that as asked-too-soon and retrying.");
            if (marketRequestAttempts <= configuration.Current.MarketRequestRetryCount &&
                retainerListings.IsPriceEditorOpen)
            {
                TryMapCurrentPriceEditor(0);
                var totalAttempts = configuration.Current.MarketRequestRetryCount + 1;
                var retryDelay = configuration.Current.MarketRetryBackoffMs * marketRequestAttempts;
                var cooldownAt = lastMarketRequestAt + CurrentMarketCooldown();
                nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(retryDelay);
                if (cooldownAt > nextActionAt)
                    nextActionAt = cooldownAt;
                marketData.ClearCache();
                marketTask = null;
                currentMarket = null;
                ReplaceCurrent(failedEntry with
                {
                    Status = $"Retrying market data ({marketRequestAttempts + 1}/{totalAttempts})",
                });
                log.Add(AutomationLogLevel.Warning,
                    $"{failedEntry.Listing.ItemName}: market prices did not load on attempt " +
                    $"{marketRequestAttempts}/{totalAttempts}; retrying this row in " +
                    $"{Math.Ceiling((nextActionAt - timeProvider.GetUtcNow()).TotalSeconds):N0}s. {message} " +
                    $"[{marketData.LastRequestSummary}]");
                Transition(AutomationState.WaitingBeforeMarketRequest,
                    $"Waiting to retry live prices for {failedEntry.Listing.ItemName}.");
                return;
            }

            TryMapCurrentPriceEditor(0);
            failedEntry = queue[currentIndex];
            ReplaceCurrent(failedEntry with { Status = "Market data failed" });
            log.Add(AutomationLogLevel.Error,
                $"{failedEntry.Listing.ItemName}: market prices failed after {marketRequestAttempts} attempt(s); " +
                $"skipped. {message} [{marketData.LastRequestSummary}]");
            retainerListings.CancelPriceEditor();
            if (returnToAutoListingAfterCurrent)
            {
                AbortFreshAutoListing(
                    $"Live prices failed for safety-seeded {failedEntry.Listing.ItemName}; it was left at the protected placeholder.");
                return;
            }
            Schedule(AutomationState.WaitingAfterCommit,
                "Market data failed after retries; moving to the next listing.");
            return;
        }

        currentMarket = marketTask.Result;
        if (currentMarket.ItemId != 0 && currentMarket.Listings.Count > 0)
            observedHomePrices[currentMarket.ItemId] = (timeProvider.GetUtcNow(), currentMarket.Listings);
        var entry = queue[currentIndex];
        if (currentRowMapped && currentMarket.ItemId != 0 && currentMarket.ItemId != entry.Listing.ItemId)
        {
            ReplaceCurrent(entry with { Status = "Ignored stale market packet" });
            log.Add(AutomationLogLevel.Error,
                $"{entry.Listing.ItemName}: ignored stale market packet for item #{currentMarket.ItemId}; expected #{entry.Listing.ItemId}.");
            retainerListings.CancelPriceEditor();
            if (returnToAutoListingAfterCurrent)
            {
                AbortFreshAutoListing("A stale or mismatched market packet was received for the safety seed.");
                return;
            }
            Schedule(AutomationState.WaitingAfterCommit, "Stale market data was rejected; continuing safely.");
            return;
        }

        // RetainerSell's item fields are not consistently populated when the editor
        // first becomes visible. They are stable after Compare Prices has returned,
        // so map the visible row to its backing market slot here instead.
        if (!TryMapCurrentPriceEditor(currentMarket.ItemId))
        {
            ReplaceCurrent(entry with { Status = "Could not map visible row" });
            log.Add(AutomationLogLevel.Error,
                $"Visible row {currentIndex + 1}: live item #{currentMarket.ItemId} could not be mapped to an " +
                $"unused retainer market slot; skipped. Queue row says {entry.Listing.ItemName} " +
                $"(#{entry.Listing.ItemId}) x{entry.Listing.Quantity} at {entry.Listing.CurrentPrice:N0} in slot " +
                $"{entry.Listing.Slot}; {processedSlots.Count} slot(s) already claimed for this retainer.");
            retainerListings.CancelPriceEditor();
            if (returnToAutoListingAfterCurrent)
            {
                AbortFreshAutoListing("The open Adjust Price item could not be proven to be the safety-seeded listing.");
                return;
            }
            Schedule(AutomationState.WaitingAfterCommit, "Could not map this row; continuing to the next listing.");
            return;
        }

        var resolved = queue[currentIndex].Listing;
        if (currentMarket.ItemId != 0)
            recentMarkets[currentMarket.ItemId] = currentMarket;
        if (LeaveProblemListing())
            return;
        queue[currentIndex] = queue[currentIndex] with { Status = "Matched visible row" };
        log.Add(AutomationLogLevel.Debug,
            $"Matched visible row {currentIndex + 1}, live item #{currentMarket.ItemId}, to {resolved.ItemName}, " +
            $"market slot {resolved.Slot}; aggregated {currentMarket.Listings.Count} live listing(s).");
        Transition(AutomationState.EvaluatingPrice, $"Evaluating {queue[currentIndex].Listing.ItemName}.");
    }

    // A listing whose price the game keeps refusing is only recognised once its row is open.
    private bool LeaveProblemListing()
    {
        if (returnToAutoListingAfterCurrent || !currentRowMapped || !IsSkipped(queue[currentIndex].Listing, byPosition: false))
            return false;
        ReplaceCurrent(queue[currentIndex] with { Status = "Set aside after repeated failures" });
        retainerListings.CancelPriceEditor();
        Schedule(AutomationState.WaitingAfterCommit, $"{queue[currentIndex].Listing.ItemName} is set aside; moving to the next listing.");
        return true;
    }

    private bool TryReuseCurrentMarket(AutomationQueueEntry entry)
    {
        if (!recentMarkets.TryGetValue(entry.Listing.ItemId, out var candidate) ||
            timeProvider.GetUtcNow() - candidate.CapturedAt > SameItemMarketReuseWindow)
            return false;

        // If the stable editor still could not be mapped, fall back to a normal Compare
        // Prices request; never skip a row merely because the fast path was unavailable.
        if (!currentRowMapped)
            return false;

        var resolved = queue[currentIndex].Listing;
        var cachedMarket = candidate with { IsFromCache = true };
        currentMarket = cachedMarket;
        queue[currentIndex] = entry with { Listing = resolved, Status = "Reused same-item market data" };
        log.Add(AutomationLogLevel.Debug,
            $"Matched visible row {currentIndex + 1} to {resolved.ItemName}, market slot {resolved.Slot}; " +
            $"reused {cachedMarket.Listings.Count} listing(s) from the recent same-item search.");
        Transition(AutomationState.EvaluatingPrice,
            $"Reusing recent live prices for {resolved.ItemName}.");
        return true;
    }

    private bool TryMapCurrentPriceEditor(uint itemId)
    {
        if (currentRowMapped)
        {
            if (itemId == 0 || queue[currentIndex].Listing.ItemId == itemId)
                return true;
            // The first mapping runs before the live item id is known and matches on
            // name, quantity and price, so it can claim the wrong backing slot when a
            // retainer holds similar listings. Give that slot back and map again now
            // that the id is known, rather than refusing a perfectly valid row.
            log.Add(AutomationLogLevel.Debug,
                $"Visible row {currentIndex + 1} was provisionally mapped to " +
                $"{queue[currentIndex].Listing.ItemName} (slot {queue[currentIndex].Listing.Slot}); " +
                $"live item #{itemId} says otherwise, so remapping.");
            processedSlots.Remove(queue[currentIndex].Listing.Slot);
            currentRowMapped = false;
        }
        if (!retainerListings.TryResolveOpenPriceEditor(itemId, processedSlots, out var resolved) || resolved is null)
            return false;

        queue[currentIndex] = queue[currentIndex] with { Listing = resolved, Status = "Mapped visible row" };
        processedSlots.Add(resolved.Slot);
        currentRowMapped = true;
        return true;
    }

    private void EvaluateCurrentListing()
    {
        var entry = queue[currentIndex];
        var rule = configuration.Current.GetEffectiveRule(entry.Listing.ItemId);
        // A freshly created placeholder must never remain at the game's maximum price
        // just because the price-war guard fired. Use the guard's protected historical
        // floor for that first live pricing pass; the configured cost floor still wins.
        if (returnToAutoListingAfterCurrent && rule.PriceWarAction == PriceWarAction.LeaveUnchanged)
            rule.PriceWarAction = PriceWarAction.MatchProtectedFloor;
        var config = configuration.Current;
        var now = timeProvider.GetUtcNow();
        currentDecision = pricing.Evaluate(new PricingContext(
            entry.Listing,
            currentMarket!,
            rule,
            retainerListings.OwnedRetainerIds,
            Fees: config.Fees,
            StuckStock: config.StuckStockPolicyFor(entry.Listing.ItemId),
            BelowCostSince: config.BelowCostSinceFor(entry.Listing.ItemId, entry.Listing.IsHighQuality),
            Now: now,
            Raise: config.CurrentRaisePolicy(),
            TakeTheLoss: config.IsTakingTheLoss(entry.Listing.ItemId, entry.Listing.IsHighQuality)));
        TrackBelowCost(entry.Listing, currentDecision, now);

        if (IsUnresolvedCuratedPrice(entry.Listing) &&
            (!currentDecision.ShouldUpdate || currentDecision.TargetPrice is not { } proposed ||
             !MarketPriceSafety.IsSafeAutomaticUnitPrice(entry.Listing.ItemName, proposed, entry.Listing.Quantity)))
        {
            var repairTarget = ResolveSafetyRepairTarget(entry.Listing, currentDecision, currentMarket!);
            if (repairTarget.HasValue)
            {
                currentDecision = new PriceDecision(
                    PriceDecisionKind.Update,
                    entry.Listing.CurrentPrice,
                    repairTarget.Value,
                    currentDecision.LowestMarketPrice,
                    currentDecision.EffectiveFloor,
                    "Repaired an old automatic-listing placeholder using a validated same-item or historical price.");
            }
            else
            {
                ReplaceCurrent(entry with { Status = "Unsafe placeholder needs market data", Decision = currentDecision });
                log.Add(AutomationLogLevel.Error,
                    $"UNRESOLVED UNSAFE PRICE {entry.Listing.ItemName} at {entry.Listing.CurrentPrice:N0} gil: no validated repair price was available. The listing was not treated as a legitimate asking price.");
                retainerListings.CancelPriceEditor();
                Schedule(AutomationState.WaitingAfterCommit,
                    "Unsafe placeholder could not be repaired without trustworthy price data; continuing.");
                return;
            }
        }

        if (returnToAutoListingAfterCurrent && currentDecision.Kind == PriceDecisionKind.BelowFloor &&
            entry.Listing.CurrentPrice != currentDecision.EffectiveFloor)
        {
            currentDecision = new PriceDecision(
                PriceDecisionKind.Update,
                entry.Listing.CurrentPrice,
                currentDecision.EffectiveFloor,
                currentDecision.LowestMarketPrice,
                currentDecision.EffectiveFloor,
                "The live competitive target was below the saved purchase-cost floor; using the floor instead.");
        }
        UpdatePortfolioMarketEstimate(entry.Listing, currentDecision, currentMarket!);
        ReplaceCurrent(entry with { Status = currentDecision.Kind.ToString(), Decision = currentDecision });

        if (!currentDecision.ShouldUpdate)
        {
            log.Add(AutomationLogLevel.Information,
                $"{entry.Listing.ItemName}: kept {entry.Listing.CurrentPrice:N0} gil; live lowest " +
                $"{FormatPrice(currentDecision.LowestMarketPrice)}. {currentDecision.Reason}");
            retainerListings.CancelPriceEditor();
            Schedule(AutomationState.WaitingAfterCommit, "No safe adjustment; moving to the next listing.");
            return;
        }

        log.Add(AutomationLogLevel.Information,
            $"{entry.Listing.ItemName}: {entry.Listing.CurrentPrice:N0} -> {currentDecision.TargetPrice:N0} gil; live lowest " +
            $"{FormatPrice(currentDecision.LowestMarketPrice)}. {currentDecision.Reason}");

        if (!configuration.Current.AllowAutomaticWrites)
        {
            ReplaceCurrent(queue[currentIndex] with { Status = "Dry-run update" });
            retainerListings.CancelPriceEditor();
            Schedule(AutomationState.WaitingAfterCommit, "Dry-run decision recorded.");
            return;
        }

        if (updatesSubmitted >= configuration.Current.MaximumUpdatesPerSession)
        {
            // The limit is on writing. Ending the session here also ended gil collection,
            // refills and every later check, until Start was pressed again.
            if (!updateLimitNoted)
                log.Add(AutomationLogLevel.Warning,
                    $"Reached the limit of {updatesSubmitted} price update(s) for one check; the other listings are only read. The next check starts a new count.");
            updateLimitNoted = true;
            ReplaceCurrent(queue[currentIndex] with { Status = "Update limit reached" });
            retainerListings.CancelPriceEditor();
            Schedule(AutomationState.WaitingAfterCommit, "The price update limit for this check is reached; reading on.");
            return;
        }

        Schedule(AutomationState.WaitingBeforeCommit,
            $"Waiting before updating {entry.Listing.ItemName} to {currentDecision.TargetPrice:N0} gil.");
    }

    /// <summary>
    /// Keep the clock behind the stuck-stock relaxation. It starts the first time a
    /// live read puts the market under this stock's cost and stops as soon as one
    /// shows it back above; a read that said nothing about the market leaves it be.
    /// </summary>
    private void TrackBelowCost(RetainerListing listing, PriceDecision decision, DateTimeOffset now)
    {
        if (decision.Kind is PriceDecisionKind.InvalidData or PriceDecisionKind.NoMarketData)
            return;
        var config = configuration.Current;
        var key = Configuration.QualityKey(listing.ItemId, listing.IsHighQuality);
        if (decision.MarketBelowCost)
        {
            if (!config.BelowCostSince.TryAdd(key, now))
                return;
            log.Add(AutomationLogLevel.Information,
                $"BELOW COST {listing.ItemName}: the market is under this stock's cost" +
                (config.ListStuckStockAtBreakEven
                    ? $", so it is listed at break-even; after {config.StuckStockPolicyFor(listing.ItemId)!.RelaxAfter.TotalHours:N0} h it may follow the " +
                      $"market to at most {config.StuckStockMaximumLossPercent:N0}% under cost."
                    : "; stuck-stock pricing is off, so the old ask is held."));
        }
        else if (config.BelowCostSince.Remove(key))
            log.Add(AutomationLogLevel.Information,
                $"BACK ABOVE COST {listing.ItemName}: the market again pays more than this stock cost.");
        else
            return;
        configuration.Save();
    }

    // Nothing of it is on sale, so nothing of it is stuck. Food and potions never sell out for
    // the books, because some are kept back: their next purchase inherited a clock that had run
    // for days, and could have been sold at a loss at once.
    private void StopClocksOfWhatIsNotOnSale()
    {
        var config = configuration.Current;
        var onSale = ListedStock.Select(x => Configuration.QualityKey(x.ItemId, x.IsHighQuality)).ToHashSet();
        var gone = config.BelowCostSince.Keys.Where(x => !onSale.Contains(x)).ToArray();
        foreach (var key in gone)
            config.BelowCostSince.Remove(key);
        if (gone.Length > 0)
            configuration.Save();
    }

    private void UpdatePortfolioMarketEstimate(
        RetainerListing listing,
        PriceDecision decision,
        MarketSnapshot market)
    {
        var key = (listing.RetainerId, listing.Slot);
        if (!portfolioListings.TryGetValue(key, out var estimate))
            return;

        uint estimatedPrice;
        if (decision.Kind == PriceDecisionKind.PriceWar && market.HistoricalMedianPrice is { } median)
        {
            var rule = configuration.Current.GetEffectiveRule(listing.ItemId);
            var protectedPrice = (uint)Math.Max(1m,
                decimal.Floor(median * (1m - (rule.PriceWarDropPercent / 100m))));
            estimatedPrice = Math.Min(listing.CurrentPrice, Math.Max(decision.EffectiveFloor, protectedPrice));
        }
        else if (decision.TargetPrice is { } target)
            estimatedPrice = RealisticPrice(target, decision);
        else if (decision.LowestMarketPrice is { } lowest)
            estimatedPrice = Math.Min(listing.CurrentPrice, lowest);
        else
            estimatedPrice = listing.CurrentPrice;

        portfolioListings[key] = estimate with
        {
            EstimatedUnitPrice = estimatedPrice,
            HasLiveMarketEstimate = decision.LowestMarketPrice.HasValue,
        };
        SavePortfolio();
    }

    // Stock held at break-even above the market will not fetch what it asks.
    private static uint RealisticPrice(uint target, PriceDecision? decision) =>
        decision?.LowestMarketPrice is { } lowest ? Math.Min(target, lowest) : target;

    private void CommitOrDisarm()
    {
        if (!configuration.Current.AllowAutomaticWrites)
        {
            retainerListings.CancelPriceEditor();
            ReplaceCurrent(queue[currentIndex] with { Status = "Disarmed before commit" });
            Schedule(AutomationState.WaitingAfterCommit, "Write disarmed; moving to the next listing.");
            return;
        }
        CommitCurrentPrice();
    }

    private void CommitCurrentPrice()
    {
        Transition(AutomationState.CommittingPrice, $"Submitting price for {queue[currentIndex].Listing.ItemName}.");
        var entry = queue[currentIndex];
        var target = currentDecision!.TargetPrice!.Value;
        listingsBeforeCommit = retainerListings.ReadCurrentListings();
        var result = retainerListings.CommitPrice(entry.Listing, target);
        if (!result.Succeeded)
        {
            ReplaceCurrent(entry with { Status = "Commit rejected" });
            log.Add(AutomationLogLevel.Error,
                $"{entry.Listing.ItemName}: update was skipped because the Adjust Price commit failed. {result.Message}");
            NoteListingWriteFailure(entry.Listing, result.Message);
            if (retainerListings.IsPriceEditorOpen)
                retainerListings.CancelPriceEditor();
            if (returnToAutoListingAfterCurrent)
            {
                AbortFreshAutoListing(
                    $"The live price write for safety-seeded {entry.Listing.ItemName} was rejected: {result.Message}");
                return;
            }
            Schedule(AutomationState.WaitingAfterCommit, "Commit failed; continuing to the next listing.");
            return;
        }

        updatesSubmitted++;
        verificationDeadline = timeProvider.GetUtcNow().AddSeconds(10);
        ReplaceCurrent(entry with { Status = $"Submitted {target:N0} gil" });
        log.Add(AutomationLogLevel.Information,
            $"SUBMITTED {entry.Listing.ItemName} ({entry.Listing.RetainerName}, slot {entry.Listing.Slot}): " +
            $"{entry.Listing.CurrentPrice:N0} -> {target:N0} gil. {result.Message}");
        Schedule(AutomationState.WaitingAfterCommit, "Waiting for the server-confirmed listing update.");
    }

    private void VerifyCommitAndMoveNext()
    {
        var entry = queue[currentIndex];
        if (currentDecision?.ShouldUpdate == true && entry.Status.StartsWith("Submitted", StringComparison.Ordinal))
        {
            var target = currentDecision.TargetPrice!.Value;
            if (SlotThatTookThePrice(entry.Listing, target) is not { } slot)
            {
                if (timeProvider.GetUtcNow() < verificationDeadline)
                {
                    nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(250);
                    return;
                }
                ReplaceCurrent(entry with { Status = "Server verification failed" });
                log.Add(AutomationLogLevel.Error,
                    $"{entry.Listing.ItemName}: server verification did not reach {target:N0} gil; skipped and continuing.");
                if (retainerListings.IsPriceEditorOpen)
                    retainerListings.CancelPriceEditor();
                if (returnToAutoListingAfterCurrent)
                {
                    AbortFreshAutoListing(
                        $"Server verification failed for safety-seeded {entry.Listing.ItemName}; no more stock will be listed.");
                    return;
                }
                MoveToNextListing();
                return;
            }
            if (slot != entry.Listing.Slot)
            {
                // The open row was this stack's twin. Leave the slot it was matched to for its own row.
                processedSlots.Remove(entry.Listing.Slot);
                processedSlots.Add(slot);
                entry = entry with { Listing = entry.Listing with { Slot = slot } };
            }
            ReplaceCurrent(entry with { Status = $"Verified {target:N0} gil" });
            RememberSafePrice(
                entry.Listing.ItemId,
                target,
                entry.Listing.Quantity,
                entry.Listing.RetainerId,
                entry.Listing.Slot);
            var key = (entry.Listing.RetainerId, entry.Listing.Slot);
            if (portfolioListings.TryGetValue(key, out var estimate))
            {
                portfolioListings[key] = estimate with
                {
                    AskingUnitPrice = target,
                    EstimatedUnitPrice = RealisticPrice(target, entry.Decision),
                    HasLiveMarketEstimate = true,
                };
            }
            log.Add(AutomationLogLevel.Information,
                $"VERIFIED {entry.Listing.ItemName} at {target:N0} gil on {entry.Listing.RetainerName}.");
            SavePortfolio();
            // The visit may break off before its closing look. A sale at a price the books have
            // not seen could then not be told from any other gil.
            ObserveForLedger();
        }

        MoveToNextListing();
    }

    // The price editor shows item, quantity and price, never the slot, so of two identical
    // stacks the one that was open may not be the one it was matched to. The write has
    // arrived when either carries the new price.
    private short? SlotThatTookThePrice(RetainerListing listing, uint target)
    {
        bool Took(short slot) => retainerListings.TryReadListing(slot, out var now) && now is not null &&
            now.RetainerId == listing.RetainerId && now.ItemId == listing.ItemId && now.CurrentPrice == target;
        if (Took(listing.Slot))
            return listing.Slot;
        foreach (var twin in listingsBeforeCommit)
            if (twin.Slot != listing.Slot && twin.ItemId == listing.ItemId && twin.IsHighQuality == listing.IsHighQuality &&
                twin.Quantity == listing.Quantity && twin.CurrentPrice == listing.CurrentPrice && Took(twin.Slot))
                return twin.Slot;
        return null;
    }

    private void NotePriceCheck(AutomationQueueEntry entry)
    {
        var listing = entry.Listing;
        var decision = entry.Decision;
        var changed = entry.Status.StartsWith("Verified", StringComparison.Ordinal) && decision?.TargetPrice is not null;
        priceChecks.Enqueue(new(timeProvider.GetUtcNow(), listing.RetainerId, listing.Slot, listing.ItemId, listing.ItemName,
            listing.IsHighQuality, listing.Quantity, listing.CurrentPrice, changed ? decision!.TargetPrice!.Value : listing.CurrentPrice,
            decision?.LowestMarketPrice, changed ? returnToAutoListingAfterCurrent ? "Listed" : "Changed" : decision is null || decision.ShouldUpdate ? entry.Status : decision.Kind switch
            {
                PriceDecisionKind.NoChange or PriceDecisionKind.WithinTolerance => "Kept",
                PriceDecisionKind.BelowFloor => "Held at its limit",
                PriceDecisionKind.PriceWar => "Held, price collapse",
                PriceDecisionKind.NoMarketData => "No rival",
                _ => "No usable prices",
            }, decision?.Reason ?? "The listing could not be checked this time; the next pass tries again."));
        while (priceChecks.Count > RememberedPriceChecks)
            priceChecks.Dequeue();
    }

    private void MoveToNextListing()
    {
        if (currentIndex < queue.Count)
            NotePriceCheck(queue[currentIndex]);
        if (returnToAutoListingAfterCurrent)
        {
            var entry = queue[currentIndex];
            var settled = entry.Status.StartsWith("Verified", StringComparison.Ordinal) ||
                (currentDecision?.Kind is PriceDecisionKind.NoChange or PriceDecisionKind.WithinTolerance &&
                 entry.Listing.CurrentPrice < PricingStrategyService.MaximumListingPrice);
            // Record the attempt whichever way it went. Every other outcome - no safe
            // adjustment, a disarmed or failed write, stale market data - used to
            // leave the slot unmarked, so the pass reopened that one listing and
            // re-read its price indefinitely without ever changing anything.
            freshlyRepricedAutoListingSlots.Add(entry.Listing.Slot);
            if (!settled)
                log.Add(AutomationLogLevel.Warning,
                    $"{entry.Listing.ItemName}: could not settle its safety-seeded price this pass " +
                    $"({entry.Status}). Leaving it for the next run instead of reopening it.");
            returnToAutoListingAfterCurrent = false;
            marketTask = null;
            currentMarket = null;
            currentDecision = null;
            Transition(AutomationState.ReadingListings, "Live price committed; looking for the next eligible stack.");
            return;
        }
        currentIndex++;
        marketTask = null;
        currentMarket = null;
        currentDecision = null;
        BeginCurrentListing();
    }

    private void AbortFreshAutoListing(string reason)
    {
        // The stack this run just put up is either at a price that passed the
        // safety checks or still at its safety seed, which nothing buys and the next
        // full pass reprices. So an aborted fill can be followed by a later full
        // check instead of stopping everything until a manual Start.
        // Counted apart from other recoveries and cleared only by a listing that went
        // up at a validated price: full checks finishing in between must not let a
        // fill that always fails repeat without end.
        consecutiveFillAborts++;
        var mayContinue = configuration.Current.UnattendedRecoveryEnabled && bellSession &&
            configuration.Current.AutomationEnabled && configuration.Current.RepeatBellRuns &&
            consecutiveFillAborts <= Math.Max(1, configuration.Current.UnattendedRecoveryAttempts);
        if (!mayContinue)
            RequiresManualRestart = true;
        // No new fill starts until a full check has counted the sale slots again.
        LastKnownFreeSaleSlots = null;
        retainerListings.CloseComparePrices();
        if (retainerListings.IsPriceEditorOpen)
            retainerListings.CancelPriceEditor();
        procurementLedger.ClearBagStockQueue();
        pendingAutoListing = null;
        returnToAutoListingAfterCurrent = false;
        requestedFillOnlyRun = false;
        abortFillRunAtBell = true;
        abortFillReason = reason;
        log.Add(AutomationLogLevel.Error,
            $"AUTO-LIST ABORTED: {reason} Returning to the main summoning-bell list. No additional bag stock will be submitted this run.");
        Schedule(AutomationState.WaitingBeforeClosingSellList,
            "Stopping bag filling and returning safely to the main summoning-bell list.");
    }

    private void FinishCurrentRetainer()
    {
        // Real progress: the recovery budget only guards against never advancing.
        consecutiveRecoveries = 0;
        scannedStock[retainerListings.ActiveRetainerId] = retainerListings.ReadCurrentListings();
        // Remember the listings as this visit leaves them, new stacks and prices included.
        ObserveForLedger();
        ledgerRetainer = 0;
        log.Add(AutomationLogLevel.Information,
            $"Finished {retainerListings.ActiveRetainerName}: processed {queue.Count} listing(s).");
        if (!bellSession)
        {
            portfolioComplete = true;
            portfolioCompletedAt = timeProvider.GetUtcNow();
            SavePortfolio();
            Complete($"Processed {queue.Count} listing(s); submitted {updatesSubmitted} update(s).");
            return;
        }
        Schedule(AutomationState.WaitingBeforeClosingSellList, "Returning to the retainer menu.");
    }

    private void CloseCurrentSellList()
    {
        if (!retainerListings.CloseSellList())
        {
            RecoverInterface("Could not close the retainer sell list.");
            return;
        }
        WaitFor(AutomationState.WaitingForRetainerMenuAfterSellList, "Waiting for the retainer menu.");
    }

    private void CloseCurrentRetainer()
    {
        if (!retainerListings.CloseRetainerMenu())
        {
            RecoverInterface("Could not dismiss the active retainer.");
            return;
        }
        WaitFor(AutomationState.WaitingForRetainerList, "Waiting for the summoning-bell retainer list.", 15);
    }

    private void StartGilCollection()
    {
        if (!configuration.Current.AutomaticallyCollectRetainerGil)
        {
            SkipGilCollection("Automatic gil collection was disabled.");
            return;
        }
        retainerGilBeforeWithdrawal = retainerListings.ActiveRetainerGil;
        pendingGilWithdrawal = 0;
        if (retainerGilBeforeWithdrawal == 0)
        {
            Schedule(AutomationState.WaitingBeforeClosingRetainer,
                $"No gil to collect from {retainerListings.ActiveRetainerName}; dismissing retainer.");
            return;
        }
        if (!retainerListings.SelectEntrustGil(out var selectionMessage))
        {
            SkipGilCollection(selectionMessage);
            return;
        }
        WaitFor(AutomationState.WaitingForBank, $"{selectionMessage} Waiting for the retainer gil window.");
    }

    private void PrepareGilWithdrawal()
    {
        retainerGilBeforeWithdrawal = retainerListings.ActiveRetainerGil;
        if (!retainerListings.SetWithdrawAllRetainerGil(out pendingGilWithdrawal, out var message))
        {
            retainerListings.CancelBankDialog();
            SkipGilCollection(message);
            return;
        }
        Schedule(AutomationState.WaitingBeforeGilConfirmation, message);
    }

    private void ConfirmGilWithdrawal()
    {
        if (!configuration.Current.AutomaticallyCollectRetainerGil)
        {
            SkipGilCollection("Automatic gil collection was disabled before confirmation.");
            return;
        }
        if (!retainerListings.ConfirmGilWithdrawal())
        {
            SkipGilCollection("The retainer gil withdrawal confirmation was unavailable.");
            return;
        }
        WaitFor(AutomationState.WaitingForGilVerification,
            $"Waiting for the server to confirm {pendingGilWithdrawal:N0} gil collected.");
    }

    private void PollGilWithdrawal()
    {
        var expectedRemaining = retainerGilBeforeWithdrawal > pendingGilWithdrawal
            ? retainerGilBeforeWithdrawal - pendingGilWithdrawal
            : 0;
        var current = retainerListings.ActiveRetainerGil;
        if (current <= expectedRemaining)
        {
            var collected = retainerGilBeforeWithdrawal - current;
            var retainerId = retainerListings.ActiveRetainerId;
            if (portfolioRetainers.TryGetValue(retainerId, out var balance))
                portfolioRetainers[retainerId] = balance with { Gil = current };
            tradeLedger?.Collected(retainerId, collected);
            lastPlayerGil = retainerListings.PlayerGil;
            SavePortfolio();
            log.Add(AutomationLogLevel.Information,
                $"COLLECTED {collected:N0} gil from {retainerListings.ActiveRetainerName}; {current:N0} gil remains on the retainer.");
            Schedule(AutomationState.WaitingBeforeClosingRetainer,
                $"Gil collected; dismissing {retainerListings.ActiveRetainerName}.");
            return;
        }
        if (timeProvider.GetUtcNow() >= stateDeadline)
            SkipGilCollection($"Server verification did not confirm the {pendingGilWithdrawal:N0} gil withdrawal.");
    }

    private void SkipGilCollection(string reason)
    {
        retainerListings.CancelBankDialog();
        log.Add(AutomationLogLevel.Warning,
            $"GIL COLLECTION SKIPPED for {retainerListings.ActiveRetainerName}: {reason}");
        pendingGilWithdrawal = 0;
        Schedule(AutomationState.WaitingBeforeClosingRetainer,
            $"Gil collection skipped; dismissing {retainerListings.ActiveRetainerName}.");
    }

    private void ContinueWithNextRetainer()
    {
        if (abortFillRunAtBell)
        {
            var message = $"Bag filling stopped safely: {abortFillReason} Returned to the main summoning-bell list.";
            abortFillRunAtBell = false;
            fillOnlyRun = false;
            requestedFillOnlyRun = false;
            if (!RequiresManualRestart && configuration.Current.AutomationEnabled && configuration.Current.RepeatBellRuns)
            {
                // Wait longer after each abort in a row, then run a full check.
                var minutes = Math.Min(30, 5 * Math.Max(1, consecutiveFillAborts));
                nextActionAt = timeProvider.GetUtcNow().AddMinutes(minutes);
                Transition(AutomationState.WaitingForScheduledRun,
                    $"{message} A full retainer check follows at {nextActionAt.LocalDateTime:t}.");
                log.Add(AutomationLogLevel.Warning, detail);
                return;
            }
            Complete(message);
            return;
        }

        retainerIndex++;
        queue.Clear();
        freshlyRepricedAutoListingSlots.Clear();
        returnToAutoListingAfterCurrent = false;
        currentIndex = 0;
        if (retainerIndex >= retainerCount)
        {
            portfolioComplete = true;
            portfolioCompletedAt = timeProvider.GetUtcNow();
            portfolioFullBellRun |= configuration.Current.ProcessAllRetainers && !fillOnlyRun;
            ForgetDismissedRetainers();
            SavePortfolio();
            var finalListingCount = fillOnlyRun ? fillListingCounts.Values.Sum() : listingsSeenAcrossRetainers;
            LastKnownFreeSaleSlots = Math.Max(0, retainerCount * 20 - finalListingCount);
            // A pass that reached the end is proof the loop works again.
            unattendedRecoveries = 0;
            if (configuration.Current.ProcessAllRetainers)
                LastKnownSaleSlotCapacity = retainerCount * 20;
            if (configuration.Current.ProcessAllRetainers)
            {
                ListedStock = scannedStock.Values.SelectMany(x => x)
                    .GroupBy(x => (x.ItemId, x.IsHighQuality))
                    .Select(x => new StockExposure(x.Key.ItemId, x.Key.IsHighQuality,
                        (uint)Math.Min(uint.MaxValue, x.Sum(y => (long)y.Quantity)), x.Count())).ToArray();
                ListedSinceCounted = false;
                StopClocksOfWhatIsNotOnSale();
                AllRetainersChecked?.Invoke(finalListingCount, retainerListings.PlayerGil);
            }
            procurementLedger.ClearCompleted();
            var completedFillOnly = fillOnlyRun;
            var message = $"Finished {retainerCount} retainer(s); submitted {updatesSubmitted} update(s)." +
                (updateLimitNoted ? " That is the session limit, so the other prices wait for the next check." : string.Empty);
            if (fillOnlyRun)
            {
                fillOnlyRun = false;
                requestedFillOnlyRun = false;
            }
            if (configuration.Current.RepeatBellRuns)
                ScheduleNextBellRun(message, completedFillOnly);
            else
                Complete(message);
            return;
        }
        Schedule(AutomationState.WaitingBeforeRetainerSelection,
            $"Continuing with retainer {retainerIndex + 1} of {retainerCount}.");
    }

    private void Complete(string message)
    {
        State = AutomationState.Completed;
        detail = message;
        log.Add(AutomationLogLevel.Information, message);
    }

    private void ScheduleNextBellRun(string completedMessage, bool completedFillOnly)
    {
        var minimumMinutes = configuration.Current.RepeatMinimumMinutes;
        var maximumMinutes = configuration.Current.RepeatMaximumMinutes;
        var minutes = Random.Shared.Next(minimumMinutes, maximumMinutes + 1);
        nextActionAt = runSchedule.CompletePass(timeProvider.GetUtcNow(), TimeSpan.FromMinutes(minutes), completedFillOnly);
        Transition(AutomationState.WaitingForScheduledRun,
            $"{completedMessage} Next full retainer check at {nextActionAt.LocalDateTime:t}.");
        log.Add(AutomationLogLevel.Information,
            $"{completedMessage} Scheduled the next bell run for {nextActionAt.LocalDateTime:t}.");
    }

    private void Schedule(AutomationState state, string message)
    {
        var config = configuration.Current;
        var delay = Random.Shared.Next(config.MinimumDelayMs, config.MaximumDelayMs + 1);
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(delay);
        Transition(state, message);
    }

    private void RememberSafePrices(IEnumerable<RetainerListing> listings)
    {
        foreach (var listing in listings.Where(x => CuratedAutoListItems.Contains(x.ItemName)))
            RememberSafePrice(
                listing.ItemId,
                listing.CurrentPrice,
                listing.Quantity,
                listing.RetainerId,
                listing.Slot);
    }

    private void RememberSafePrice(
        uint itemId,
        uint price,
        uint quantity,
        ulong retainerId,
        short slot)
    {
        if (!MarketPriceSafety.IsSafeCuratedUnitPrice(price, quantity))
            return;
        knownSafeListingPrices[(retainerId, slot)] = (itemId, price);
    }

    // The 1,000,000 gil ceiling describes the curated consumables, which trade for
    // thousands. Applied to every listing, it sent a rare dye priced above it down
    // the placeholder-repair path, where it could be rewritten to an unrelated
    // remembered price or a history median, or never be undercut at all.
    private static bool IsUnresolvedCuratedPrice(RetainerListing listing) =>
        MarketPriceSafety.IsSafetySeedRepresentation(listing.CurrentPrice, listing.Quantity) ||
        (ResaleStockPolicy.IsCuratedConsumable(listing.ItemName) &&
         listing.CurrentPrice > MarketPriceSafety.MaximumCuratedUnitPrice);

    private uint? ResolveSafetyRepairTarget(
        RetainerListing listing,
        PriceDecision decision,
        MarketSnapshot market)
    {
        bool Safe(uint price) => MarketPriceSafety.IsSafeAutomaticUnitPrice(listing.ItemName, price, listing.Quantity);
        uint? candidate = null;
        if (TryGetKnownSafePrice(listing.ItemId, out var known))
            candidate = known;
        else if (market.HistoricalMedianPrice is { } median && Safe(median))
            candidate = median;
        else if (decision.EffectiveFloor > 1 && Safe(decision.EffectiveFloor))
            candidate = decision.EffectiveFloor;

        if (!candidate.HasValue)
            return null;
        var target = Math.Max(candidate.Value, decision.EffectiveFloor);
        return Safe(target) ? target : null;
    }

    private void WaitFor(AutomationState state, string message, int seconds = 10)
    {
        stateDeadline = timeProvider.GetUtcNow().AddSeconds(seconds);
        Transition(state, message);
    }

    private void CheckTimeout(string message)
    {
        if (timeProvider.GetUtcNow() >= stateDeadline)
        {
            if (returnToAutoListingAfterCurrent)
                AbortFreshAutoListing(message);
            else
                RecoverInterface(message);
        }
    }

    // Only call for menu/read failures, never an unverified write. Unwind owned
    // retainer windows, then retry a full pass with fresh listings after a backoff.
    private void RecoverInterface(string reason)
    {
        if (pendingAutoListing is not null || State is AutomationState.CommittingPrice or AutomationState.WaitingForGilVerification ||
            (currentIndex < queue.Count && queue[currentIndex].Status.StartsWith("Submitted", StringComparison.Ordinal)))
        {
            if (TryRecoverUnattended($"A request went unanswered. {reason}"))
                return;
            Halt($"An action still needs server verification. Check the last listing or gil transfer before restarting. {reason}");
            return;
        }
        if (returnToAutoListingAfterCurrent)
        {
            AbortFreshAutoListing(reason);
            return;
        }
        NoteRecoveryFailure(reason);
        if (!bellSession || !configuration.Current.AutomationEnabled || !configuration.Current.RepeatBellRuns)
        {
            Halt(reason);
            return;
        }
        sessionCancellation?.Cancel();
        marketTask = null;
        LastKnownFreeSaleSlots = null;
        requestedFillOnlyRun = false;
        fillOnlyRun = false;
        nextActionAt = timeProvider.GetUtcNow();
        readyBellSince = null;
        nextBellInteractionAt = nextActionAt;
        lastRecoveryObservation = string.Empty;
        WaitFor(AutomationState.RecoveringRetainerInterface, $"{reason} Returning to the bell to retry.", 60);
        log.Add(AutomationLogLevel.Warning, $"{detail} {RetainerInterfaceSummary()}");
    }

    private string RetainerInterfaceSummary() =>
        $"Retainer UI: list={retainerListings.IsRetainerListOpen}, ready={retainerListings.IsRetainerListReady}, " +
        $"menu={retainerListings.IsRetainerMenuOpen}, sell={retainerListings.IsSellListOpen}, " +
        $"editor={retainerListings.IsPriceEditorOpen}, context={retainerListings.IsContextMenuOpen}, " +
        $"talk={retainerListings.IsTalkOpen}, bank={retainerListings.IsBankOpen}, " +
        $"available={retainerListings.AvailableRetainerIndices.Count}, active={retainerListings.ActiveRetainerId}.";

    private void ScheduleRetainerRetry(string reason)
    {
        var seconds = Math.Min(300, 15 * (1 << Math.Clamp(consecutiveRecoveries - 1, 0, 5)));
        nextActionAt = timeProvider.GetUtcNow().AddSeconds(seconds);
        Transition(AutomationState.WaitingToRetryRetainers,
            $"{reason} Retainer check retries automatically at {nextActionAt.LocalDateTime:T}. Shopping waits for a complete check.");
        log.Add(AutomationLogLevel.Warning, detail);
    }

    // A deliberate Start forgets bad rows at once; otherwise a skip lapses on its
    // own. Interface recovery replays the pass through the same session reset, so
    // clearing this there would wipe the very record that stops the failing listing
    // being reopened again.
    private void ForgetProblemListings()
    {
        listingFailureCounts.Clear();
        skippedProblemListings.Clear();
        consecutiveRecoveries = 0;
        lastWriteFailure = null;
    }

    // Recovery returns to the bell and replays the pass, so without this a listing
    // that always fails the same step is reopened and re-read indefinitely. Set the
    // row aside after a second failure and let the rest of the run continue.
    private void NoteRecoveryFailure(string reason)
    {
        consecutiveRecoveries = Math.Min(30, consecutiveRecoveries + 1);
        if (queue.Count == 0 || currentIndex >= queue.Count)
            return;
        var listing = queue[currentIndex].Listing;
        var failures = CountListingFailure(listing);
        if (failures < 2 || !SkipProblemListing(listing, byPosition: !currentRowMapped))
            return;
        log.Add(AutomationLogLevel.Error,
            $"SKIPPING {listing.ItemName} on {listing.RetainerName}: {reason} It failed {failures} times; " +
            $"it is left alone for {ProblemListingSkipDuration.TotalMinutes:N0} minutes while the run continues without it.");
    }

    // A rejected write leaves the price unchanged, so the next pass evaluates the
    // same listing and is rejected identically - reopening the price page forever
    // without ever updating it. Set the row aside after a second rejection and say so.
    private void NoteListingWriteFailure(RetainerListing listing, string reason)
    {
        var failures = CountListingFailure(listing);
        if (failures < 2 || !SkipProblemListing(listing, byPosition: false))
            return;
        lastWriteFailure = $"{listing.ItemName} on {listing.RetainerName}: {reason}";
        log.Add(AutomationLogLevel.Error,
            $"SKIPPING {listing.ItemName} on {listing.RetainerName} for {ProblemListingSkipDuration.TotalMinutes:N0} " +
            $"minutes: the Adjust Price write was rejected {failures} times. {reason}");
    }

    private int CountListingFailure(RetainerListing listing)
    {
        var key = (listing.RetainerId, listing.Slot, listing.ItemId);
        var failures = listingFailureCounts.GetValueOrDefault(key) + 1;
        listingFailureCounts[key] = failures;
        return failures;
    }

    private bool IsSkippedProblemListing(RetainerListing listing) =>
        skippedProblemListings.TryGetValue((listing.RetainerId, listing.Slot), out var skip) &&
        skip.Item == listing.ItemId && timeProvider.GetUtcNow() < skip.Until;

    private bool IsSkipped(RetainerListing listing, bool byPosition) => IsSkippedProblemListing(listing) &&
        skippedProblemListings[(listing.RetainerId, listing.Slot)].ByPosition == byPosition;

    // Sets a failing row aside; false when it already is. Its failure count starts
    // over, so once the skip lapses a single passing failure does not park it again.
    private bool SkipProblemListing(RetainerListing listing, bool byPosition)
    {
        if (IsSkippedProblemListing(listing))
            return false;
        skippedProblemListings[(listing.RetainerId, listing.Slot)] =
            (listing.ItemId, timeProvider.GetUtcNow() + ProblemListingSkipDuration, byPosition);
        listingFailureCounts.Remove((listing.RetainerId, listing.Slot, listing.ItemId));
        return true;
    }

    private void PollInterfaceRecovery()
    {
        if (!configuration.Current.AutomationEnabled || !configuration.Current.RepeatBellRuns)
        {
            Complete("Automatic retainer recovery was disabled.");
            return;
        }
        if (retainerListings.IsRetainerListReady && !HasRetainerChildWindow)
        {
            ScheduleRetainerRetry("Back at the bell.");
            return;
        }
        if (timeProvider.GetUtcNow() >= stateDeadline)
        {
            // No submitted write enters this state. A missing/stale menu can be
            // retried after backoff instead of permanently disabling the loop.
            if (retainerListings.IsRetainerListOpen && !HasRetainerChildWindow)
                retainerListings.CloseRetainerList();
            ScheduleRetainerRetry($"Retainer menus did not recover in 60 seconds. {RetainerInterfaceSummary()}");
            return;
        }
        if (!DelayElapsed())
            return;
        nextActionAt = timeProvider.GetUtcNow().AddSeconds(1);
        var observed = RetainerInterfaceSummary();
        if (observed != lastRecoveryObservation)
        {
            lastRecoveryObservation = observed;
            log.Add(AutomationLogLevel.Debug, $"Recovering: {observed}");
        }
        if (retainerListings.IsPriceEditorOpen)
        {
            retainerListings.CloseComparePrices();
            retainerListings.CancelPriceEditor();
        }
        else if (retainerListings.IsContextMenuOpen) retainerListings.CloseContextMenu();
        else if (retainerListings.IsBankOpen) retainerListings.CancelBankDialog();
        else if (retainerListings.IsSellListOpen) retainerListings.CloseSellList();
        else if (retainerListings.IsTalkOpen) retainerListings.AdvanceTalk();
        else if (retainerListings.IsRetainerMenuOpen) retainerListings.CloseRetainerMenu();
        else if (!retainerListings.IsRetainerListOpen && timeProvider.GetUtcNow() >= nextBellInteractionAt)
        {
            nextBellInteractionAt = timeProvider.GetUtcNow().AddSeconds(5);
            if (retainerListings.TryReopenRetainerList())
                log.Add(AutomationLogLevel.Information, "Reopening the nearby summoning bell after a menu failure; waiting for its retainer list.");
        }
    }

    private bool DelayElapsed() => timeProvider.GetUtcNow() >= nextActionAt;

    private void Transition(AutomationState state, string message)
    {
        State = state;
        detail = message;
    }

    private void ReplaceCurrent(AutomationQueueEntry entry) => queue[currentIndex] = entry;

    private static string FormatPrice(uint? price) => price.HasValue ? $"{price.Value:N0} gil" : "none";

    private static bool IsDelayState(AutomationState state) => state is
        AutomationState.WaitingBeforeRetainerSelection or
        AutomationState.WaitingBeforeOpeningSellList or
        AutomationState.WaitingForStableInterface or
        AutomationState.WaitingAfterAutoListing or
        AutomationState.WaitingBeforeOpeningListing or
        AutomationState.WaitingBeforeOpeningPriceEditor or
        AutomationState.WaitingForPriceEditorStable or
        AutomationState.WaitingBeforeMarketRequest or
        AutomationState.WaitingBeforeCommit or
        AutomationState.WaitingAfterCommit or
        AutomationState.WaitingBeforeClosingSellList or
        AutomationState.WaitingBeforeGilCollection or
        AutomationState.WaitingBeforeGilAmount or
        AutomationState.WaitingBeforeGilConfirmation or
        AutomationState.WaitingBeforeClosingRetainer or
        AutomationState.WaitingForScheduledRun or
        AutomationState.WaitingToRetryRetainers;

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        SavePortfolio();
        portfolioCache?.Flush();
        sessionCancellation?.Cancel();
        sessionCancellation?.Dispose();
    }
}
