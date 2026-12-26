using Dalamud.Plugin.Services;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Automation;

public enum ProcurementState
{
    Idle,
    ScanningUniversalis,
    PlanReady,
    WaitingBeforeWorldTravel,
    WaitingForWorld,
    WaitingAfterWorldArrival,
    WaitingForMarketBoardTravel,
    FindingMarketBoard,
    MovingToMarketBoard,
    WaitingForMarketBoard,
    WaitingAfterMarketBoardOpen,
    WaitingForStockHuntListings,
    AwaitingManualReview,
    WaitingForListings,
    WaitingForPurchase,
    WaitingBeforeHomeTravel,
    WaitingForHomeWorld,
    WaitingAfterHomeArrival,
    WaitingForSummoningBellTravel,
    FindingSummoningBell,
    MovingToSummoningBell,
    WaitingForSummoningBell,
    Completed,
    Halted,
    Faulted,
}

public enum ProcurementRunMode
{
    None,
    AutomaticPurchase,
    GuidedReview,
}

public sealed record ProcurementStatus(
    ProcurementState State,
    string Detail,
    int CurrentOrder,
    int TotalOrders,
    uint GilSpent,
    DateTimeOffset? NextAutomaticScan);

public sealed partial class ProcurementController : IDisposable
{
    // Which worlds exist and how they group into data centers and regions. Built
    // from the game's world sheet by the plugin; the built-in table otherwise.
    private readonly WorldDirectory worlds;

    private readonly IFramework framework;
    private readonly IPlayerState playerState;
    private readonly ICommandManager commandManager;
    private readonly IRetainerListingService retainerListings;
    private readonly IUniversalisService universalis;
    private readonly IProcurementPlannerService planner;
    private readonly IMarketPurchaseService market;
    private readonly IVnavmeshService vnavmesh;
    private readonly ILifestreamService lifestream;
    private readonly ITaskbarAttentionService taskbarAttention;
    private readonly ProcurementLedger ledger;
    private readonly IRetainerAutomation repricing;
    private readonly ConfigurationService configuration;
    private readonly AutomationLog log;
    private readonly TimeProvider timeProvider;

    private CancellationTokenSource? cancellation;
    private Task<IReadOnlyList<ProcurementMarketItem>>? scanTask;
    private List<IGrouping<string, ProcurementOrder>> worldGroups = [];
    private List<string> stockHuntWorlds = [];
    private List<ProcurementRule> stockHuntRules = [];
    private readonly List<ProcurementMarketListing> stockHuntListings = [];
    private ProcurementOrder? currentOrder;
    private LivePurchaseListing? currentLiveListing;
    private ProcurementRule? currentStockHuntRule;
    private DateTimeOffset deadline;
    private DateTimeOffset nextActionAt;
    private DateTimeOffset nextAutomaticScan;
    private DateTimeOffset lastDealHuntAt;
    private DateTimeOffset resumeStoppedRouteAt = DateTimeOffset.MaxValue;
    private int worldIndex;
    private int orderIndex;
    private int unconfirmedPurchasesThisTrip;
    private int unresolvedPurchasesSinceConfirmed;
    private int lastScannedFreeSaleSlots = -1;
    private uint lastScannedBudget;
    private ProcurementRunMode runAfterScan;
    private ProcurementRunMode activeRunMode;
    private string homeWorld = string.Empty;
    private string planningHomeWorld = string.Empty;
    private bool retryReturnHome;
    private bool goingHomeOnly;
    private bool ownsRetainerPause;
    private string detail = "Not shopping.";
    private uint gilSpent;
    private int localTravelAttempts;
    private int stockHuntWorldIndex;
    private int stockHuntRuleIndex;
    private bool stockHuntScanning;
    private bool localTravelObservedBusy;
    private int listingRequestAttempts;
    private int successfulLiveScans;
    private int failedLiveScans;
    private int confirmedPurchases;
    private int purchaseConfirmations;
    private int skippedPurchases;
    private string routeOutcome = string.Empty;
    private int consecutiveFailedWorlds;
    private int consecutiveUnreachableWorlds;
    private const int MaximumOpenAttempts = 4;
    // On 2026-12-23 the game ignored all three clicks on a board from 4.1 yalms and answered all
    // five from 3.3 or less. They came in the middle of the walk, which was stopped for them.
    private const float ClickFrom = 3.5f;
    private const float ClickReach = 4.5f;
    private int openAttempts;
    private DateTimeOffset openAgainAt;
    private bool homeRefreshRetried;
    private DateTimeOffset travelAbandonedAt = DateTimeOffset.MaxValue;
    private int homeTravelAttempts;
    // Failures in a row while the character was away from home, for spacing the retries.
    private int stopsAwayFromHome;
    // Item searches in a row this world's board has left unanswered.
    private int unansweredSearches;
    private const int DeadBoardLimit = 2;
    // Listings of the market being swept that the server refused to sell us.
    private int refusedListings;
    // Worlds this circuit could not travel to. Each is queued once behind the rest
    // of the circuit, so a world that was busy earlier is still priced later on.
    private readonly HashSet<string> deferredWorlds = new(StringComparer.OrdinalIgnoreCase);
    private int worldSuccessfulScans;
    private readonly Dictionary<uint, int> purchasedSlotsByItem = [];
    private readonly HashSet<(string World, uint Item, bool Hq)> finishedBargainSweeps = [];
    // Listings taken off a board on this trip: bought by us, or refused by the server.
    private readonly HashSet<(string World, ulong Listing)> goneListingIds = [];
    // Listing IDs already bought, or proven unusable, on the world being shopped.
    // Passed to selection so a consumed row that the client still shows cannot keep
    // winning and starving the next eligible stack.
    private readonly HashSet<ulong> excludedListingIds = [];
    // Same-item batching. A confirmed purchase hands straight back to the existing
    // per-purchase validation using the listings already in hand, instead of
    // retyping the item name and waiting for a whole new search.
    // Markets bought from on this trip, and why buying stopped. Anything still here
    // when the trip ends was cut short rather than swept clean, so the next circuit
    // opens there instead of rediscovering it twenty stops later.
    private readonly Dictionary<(string World, uint Item, bool Hq), BargainMemory> tripBargains = [];
    // Markets with nothing left to buy at our price, as opposed to ones we simply
    // could not afford. Only these are forgotten: a sweep also "completes" when the
    // wallet empties, and that is precisely the market worth coming back to.
    private readonly HashSet<(string World, uint Item, bool Hq)> sweptCleanMarkets = [];
    private BargainStopReason tripStopReason = BargainStopReason.TripEnded;
    private bool reusingListingSession;
    // Whether the order being validated right now came from loaded results rather
    // than a fresh search, so a failed selection can buy one refresh before skipping.
    private bool currentOrderReusedSession;
    private int sessionPurchases;
    private DateTimeOffset? lastConfirmedPurchaseAt;
    // The response may be reused only this long after it was observed on the
    // network, and only this many times, before a full validated refresh.
    private static readonly TimeSpan ListingSessionMaximumAge = TimeSpan.FromSeconds(90);
    private const int MaximumSessionPurchases = 25;
    private IReadOnlyList<PortfolioDecision> portfolioDecisions = [];
    private readonly MarketDiscoveryService? discovery;
    // The durable price memory. Optional, so the controller still runs (and its
    // tests still pass) without one; when present, live reads are recorded in it
    // and a reload does not forget what the last circuit saw.
    private readonly Func<PriceMemory>? priceMemory;
    private PortfolioAllocationSummary? portfolioSummary;
    private DateTimeOffset portfolioSummaryAt;
    // Tracked position costs belong to one character's stock.
    private readonly Func<ulong>? characterId;
    // Whose trip, plan and queued purchases these are. Zero until somebody has logged in.
    private ulong playing;
    // The last purchase handed to the game whose outcome is still open. It survives
    // a stop, a disconnect and a plugin reload, so a stack that arrives afterwards is
    // recorded at its real cost, and nothing new starts until it is settled.
    private PendingPurchase? pendingPurchase;
    // Its request was already reported as not gone through; only a late answer is still news.
    private bool pendingPurchaseReported;
    private DateTimeOffset pendingPurchaseExpiresAt = DateTimeOffset.MaxValue;
    // How long to keep looking for it once nothing is waiting on it any more.
    private static readonly TimeSpan PendingPurchaseWatch = TimeSpan.FromMinutes(2);
    // After a reload longer than this, bag and gil counts no longer say anything.
    private static readonly TimeSpan PendingPurchaseMaximumAge = TimeSpan.FromMinutes(15);

    public ProcurementController(
        IFramework framework,
        IPlayerState playerState,
        ICommandManager commandManager,
        IRetainerListingService retainerListings,
        IUniversalisService universalis,
        IProcurementPlannerService planner,
        IMarketPurchaseService market,
        IVnavmeshService vnavmesh,
        ILifestreamService lifestream,
        ITaskbarAttentionService taskbarAttention,
        ProcurementLedger ledger,
        IRetainerAutomation repricing,
        ConfigurationService configuration,
        AutomationLog log,
        TimeProvider? timeProvider = null,
        MarketDiscoveryService? discovery = null,
        Func<PriceMemory>? priceMemory = null,
        Func<ulong>? characterId = null,
        TradeLedgerService? tradeLedger = null,
        WorldDirectory? worlds = null,
        IWorldVisitRefusals? visitRefusals = null)
    {
        this.visitRefusals = visitRefusals;
        this.characterId = characterId;
        this.tradeLedger = tradeLedger;
        this.worlds = worlds ?? WorldDirectory.Default;
        this.discovery = discovery;
        this.priceMemory = priceMemory;
        this.framework = framework;
        this.playerState = playerState;
        this.commandManager = commandManager;
        this.retainerListings = retainerListings;
        this.universalis = universalis;
        this.planner = planner;
        this.market = market;
        this.vnavmesh = vnavmesh;
        this.lifestream = lifestream;
        this.taskbarAttention = taskbarAttention;
        this.ledger = ledger;
        this.repricing = repricing;
        this.configuration = configuration;
        this.log = log;
        this.timeProvider = timeProvider ?? TimeProvider.System;
        nextAutomaticScan = this.timeProvider.GetUtcNow().AddMinutes(configuration.Current.ProcurementIntervalMinutes);
        lastDealHuntAt = startedAt = this.timeProvider.GetUtcNow();
        ResumePendingPurchase();
        framework.Update += OnFrameworkUpdate;
    }

    public ProcurementState State { get; private set; } = ProcurementState.Idle;
    public ProcurementPlan Plan { get; private set; } = ProcurementPlan.Empty;
    public event Action? GuidedReviewRequested;
    public Func<bool>? IsStartBlocked { get; set; }
    public bool RequiresManualRestart => (State is ProcurementState.Halted or ProcurementState.Faulted) &&
        resumeStoppedRouteAt == DateTimeOffset.MaxValue;
    public bool IsWaitingToReturnHome => retryReturnHome && !RequiresManualRestart;
    /// <summary>
    /// Stock in the bags that can follow whatever sells, counted in the listings it makes. Slow
    /// goods are no part of it: they only ever follow their own one listing.
    /// </summary>
    public IReadOnlyList<StockExposure> SpareStock => CollectBagStock().Where(x => !IsSteady(x.ItemId)).ToArray();
    public int ResaleBagSlots => SpareStock.Sum(x => x.WholeListings);
    /// <summary>
    /// How many open sale slots the stock in the bags could fill now, as the bag lister would:
    /// every item up to its usual listings, and past them where a slot would stay empty.
    /// </summary>
    public int ListableBagSlots => ListableSlots(CollectBagStock());

    private int ListableSlots(IEnumerable<StockExposure> bags)
    {
        var config = configuration.Current;
        var listed = repricing.ListedStock.ToLookup(x => x.ItemId);
        var slots = 0;
        foreach (var stock in bags.GroupBy(x => x.ItemId))
        {
            var rule = config.ProcurementRules.FirstOrDefault(x => x.ItemId == stock.Key);
            var up = listed[stock.Key].Sum(x => x.SaleSlots);
            var usual = Math.Min(stock.Sum(x => x.WholeListings),
                Math.Max(0, ResaleStockPolicy.UsualListings(rule, config.ProcurementEmergencyMaximumSlotsPerItem) - up));
            slots += usual;
            if (rule is null || stock.MaxBy(x => x.Quantity) is not { } most)
                continue;
            var size = ListingUnits(rule, most.ItemId, most.IsHighQuality, rule.ItemName, KnownUnitPrice(most.ItemId, most.IsHighQuality));
            var taken = (ulong)usual * (ulong)size;
            slots += BagListingPolicy.FillersFor(up + usual,
                listed[stock.Key].Where(x => x.IsHighQuality == most.IsHighQuality).Aggregate(taken, (sum, x) => sum + x.Quantity),
                most.Quantity > taken ? most.Quantity - taken : 0, size,
                SoldAtHomePerDay(most.ItemId, most.IsHighQuality) * CaptureShareFor(most.ItemId, most.IsHighQuality),
                ResaleStockPolicy.FillerDays(rule));
        }
        return slots;
    }

    private bool IsSteady(uint itemId) => configuration.Current.ProcurementRules.Any(x => x.Steady && x.ItemId == itemId);

    public int MarketableBagSlots => retainerListings.ReadBagListingCandidates().Count;
    public int ComfortableStockTarget => ResaleStockPolicy.ComfortableBagTarget(
        (repricing.LastKnownFreeSaleSlots ?? 0) + repricing.ListedStock.Sum(x => x.SaleSlots));
    public int PurchaseCapacity => AvailablePurchaseSlots();
    public uint ShoppingBudget => SpendableGil(newTrip: true);
    // Continuous trading uses stock levels to choose its cadence. Only the
    // optional fixed-buffer mode requires a minimum batch of vacancies.
    public int FreeSaleSlots => repricing.LastKnownFreeSaleSlots ?? 0;
    public bool HoldingForSaleSlots => !configuration.Current.ContinueShoppingWhenStocked &&
        repricing.LastKnownFreeSaleSlots is not null &&
        FreeSaleSlots < configuration.Current.ShoppingTripMinimumFreeSaleSlots;

    private int PreferredStackSize(uint itemId) => Math.Max(1,
        configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == itemId)?.TargetStackSize ?? 99);

    /// <summary>
    /// Whether the bags can fill every open sale slot and have enough left for the next sales.
    /// Shopping then only looks for better offers than usual, and less often. That a slot is
    /// open says nothing by itself: one stayed open for days beside four thousand popcorn that
    /// had its nine listings, and every million of gil went into more of it.
    /// </summary>
    public bool HasAmpleResaleStock => configuration.Current.ContinueShoppingWhenStocked && BagsKeepSlotsFull;

    private bool BagsKeepSlotsFull => repricing.LastKnownFreeSaleSlots is not null && BagCover is var (fillable, waiting) &&
        fillable >= Math.Min(FreeSaleSlots, TargetSaleSlots) && waiting >= EnoughWaiting;

    private int EnoughWaiting => Math.Max(1, (ComfortableStockTarget + 1) / 2);

    /// <summary>
    /// Whether so much waits in the bags that a trip has to be a good one, and more of a preferred
    /// line takes a better margin than usual. One slot in twenty may stay open for that, because
    /// nothing in the bags may fill it: for a single one, with fifty-six listings waiting, the first
    /// trip of 25 December took fourteen stacks of a potion along at a thin margin. A trip keeps
    /// to what was true when it left.
    /// </summary>
    public bool PlentyWaits => TripStartedAt is not null ? leftWithPlenty
        : configuration.Current.ContinueShoppingWhenStocked && repricing.LastKnownFreeSaleSlots is not null &&
          BagCover is var (fillable, waiting) && waiting >= EnoughWaiting &&
          Math.Min(FreeSaleSlots, TargetSaleSlots) - fillable <= TargetSaleSlots / 20;

    private bool leftWithPlenty;

    private (int Fillable, int Waiting) bagCover;
    private DateTimeOffset bagCoverAt = DateTimeOffset.MinValue;

    /// <summary>
    /// <see cref="ListableBagSlots"/> and <see cref="ResaleBagSlots"/>, counted at most every two
    /// seconds: the scheduler and the window ask on every frame.
    /// </summary>
    private (int Fillable, int Waiting) BagCover
    {
        get
        {
            var now = timeProvider.GetUtcNow();
            if (now - bagCoverAt < TimeSpan.FromSeconds(2))
                return bagCover;
            bagCoverAt = now;
            var bags = CollectBagStock();
            return bagCover = (ListableSlots(bags), bags.Where(x => !IsSteady(x.ItemId)).Sum(x => x.WholeListings));
        }
    }

    public int StockedDealHuntIntervalMinutes => Math.Max(60, configuration.Current.ProcurementIntervalMinutes * 6);
    private readonly DateTimeOffset startedAt;
    // The hour counts from the last trip, also when the game was started since. Every start cost another one.
    private DateTimeOffset NextStockedDealHunt => (lastDealHuntAt == startedAt && tradeLedger?.Books.LastTripAt is { } last && last < startedAt
        ? last : lastDealHuntAt).AddMinutes(StockedDealHuntIntervalMinutes);
    /// <summary>When deals are looked for again, while the bags can fill the shelves by themselves. Null when nothing is held.</summary>
    public DateTimeOffset? StockedHuntAt => HoldingForResaleStock ? NextStockedDealHunt : null;
    public bool HoldingForResaleStock => HasAmpleResaleStock && timeProvider.GetUtcNow() < NextStockedDealHunt;

    /// <summary>
    /// Travelling with pocket change spends the trip to buy one cheap stack, so the
    /// route waits for a war chest. Measured on what the trip could actually spend,
    /// not the raw wallet, so the travel reserve and buffer cap still apply.
    /// </summary>
    public bool HoldingForGil => ShoppingBudget < TripMinimumGil;

    /// <summary>What is enough for a trip while the bags cannot keep the shelves full: two or three lots.</summary>
    private const uint GilToFillShelves = 300_000;

    /// <summary>
    /// The least gil the next trip leaves with. What the player asks for is saved up for good deals,
    /// and those can wait while the bags keep the shelves full. Empty shelves cannot: with nothing
    /// left to sell the gil would never come together.
    /// </summary>
    public uint TripMinimumGil => configuration.Current.ShoppingTripMinimumGil is var chosen &&
        (chosen <= GilToFillShelves || BagsKeepSlotsFull) ? chosen : GilToFillShelves;

    public string? ShoppingWaitReason => WaitReason(byHand: false);

    /// <param name="byHand">A trip the player asked for does not wait for more gil or more room.</param>
    private string? WaitReason(bool byHand) => configuration.SaveProblem is not null
        ? "waiting until the settings file can be written, because every purchase is noted there first"
        : !lifestream.IsAvailable ? "waiting for Lifestream, which is not running"
        : OutdatedLifestream is { } version
            ? $"waiting for a Lifestream update; {version} is too old for the current game"
        // Without it the character reaches a world but not its market board, and at home
        // stands a few steps from the bell for the rest of the night.
        : !vnavmesh.IsReady ? "waiting for vnavmesh, which is not ready"
        : repricing.LastKnownFreeSaleSlots is null ? "waiting for a complete retainer check"
        : market.FreeInventorySlots <= configuration.Current.ProcurementInventoryReserve ? "waiting for free bag space"
        : !byHand && HoldingForSaleSlots
            ? $"holding for {configuration.Current.ShoppingTripMinimumFreeSaleSlots} free sale slots " +
              $"({FreeSaleSlots} open); undercutting continues until stock sells"
        : !byHand && HoldingForGil
            ? $"saving up: {ShoppingBudget:N0} of the {TripMinimumGil:N0} gil a trip needs" +
              (BagsKeepSlotsFull ? ", while your bags keep the sale slots full" : " to fill the sale slots")
        // Asked on every frame while gil is at hand, so the bags are only counted where it matters.
        : !configuration.Current.ContinueShoppingWhenStocked && AvailablePurchaseSlots() == 0
            ? "the fixed spare-stock target is reached"
        : ShoppingBudget == 0 ? "waiting for sale income or room in the buffer budget" : null;
    public string? TravelReadinessIssue => !lifestream.IsAvailable
        ? "Enable Lifestream to travel and return home."
        : OutdatedLifestream is { } version
        ? $"Update Lifestream in the plugin installer: version {version} cannot visit other worlds since patch 7.58."
        : lifestream.IsBusy ? "Wait for the current Lifestream journey to finish."
        : !vnavmesh.IsReady ? "Enable vnavmesh and wait for its navigation mesh to load." : null;

    public void ResumeAutomatic()
    {
        if (IsActive)
            return;
        resumeStoppedRouteAt = DateTimeOffset.MaxValue;
        retryReturnHome = false;
        ownsRetainerPause = false;
        tripsWithoutPurchase = 0;
        unresolvedPurchasesSinceConfirmed = 0;
        nextAutomaticScan = timeProvider.GetUtcNow();
        lastScannedFreeSaleSlots = -1;
        lastScannedBudget = 0;
        Plan = ProcurementPlan.Empty;
        State = ProcurementState.Idle;
        detail = "Waiting for the retainer check and bag refill before shopping.";
    }
    /// <summary>A purchase whose outcome is unknown. Nothing new starts until it is settled.</summary>
    public PendingPurchase? UnconfirmedPurchase => State == ProcurementState.WaitingForPurchase ? null : pendingPurchase;
    public bool IsActive => State is not (ProcurementState.Idle or ProcurementState.PlanReady or ProcurementState.Completed or ProcurementState.Halted or ProcurementState.Faulted);
    public bool IsGuidedReviewPending => State == ProcurementState.AwaitingManualReview;
    public string CurrentGuidedWorld => IsGuidedReviewPending ? WorldName : string.Empty;
    public int CurrentGuidedWorldNumber => IsGuidedReviewPending ? worldIndex + 1 : 0;
    public int GuidedWorldCount => worldGroups.Count;
    public IReadOnlyList<ProcurementOrder> CurrentGuidedWorldOrders =>
        IsGuidedReviewPending && worldIndex < worldGroups.Count ? worldGroups[worldIndex].ToArray() : [];
    public ProcurementStatus Status => new(
        State, detail, confirmedPurchases, Plan.Orders.Count, gilSpent,
        configuration.Current.AutomaticProcurementEnabled && !RequiresManualRestart
            ? State is ProcurementState.Halted or ProcurementState.Faulted ? resumeStoppedRouteAt
                : NextScheduledScan : null);

    private DateTimeOffset NextScheduledScan
    {
        get
        {
            return HasAmpleResaleStock && NextStockedDealHunt > nextAutomaticScan ? NextStockedDealHunt : nextAutomaticScan;
        }
    }

    public void ScanNow() => StartScan(ProcurementRunMode.None);

    public void RunNow()
    {
        if (IsActive || IsStartBlocked?.Invoke() == true)
            return;
        manualTripRequested = true;
        tripsWithoutPurchase = 0;
        if (configuration.Current.PriorityShoppingEnabled)
        {
            StartScan(ProcurementRunMode.AutomaticPurchase);
            return;
        }
        if (State != ProcurementState.PlanReady || Plan.Orders.Count == 0 ||
            timeProvider.GetUtcNow() - Plan.CreatedAt > TimeSpan.FromMinutes(5))
            StartScan(ProcurementRunMode.AutomaticPurchase);
        else
            BeginExecution(ProcurementRunMode.AutomaticPurchase);
    }

    public void RunGuidedNow() => StartScan(ProcurementRunMode.GuidedReview);

    /// <summary>
    /// The world the character was left on by a stop, or by the plugin closing during a
    /// trip; null while it is at home or on its way.
    /// </summary>
    public string? StrandedOn => !IsActive && !IsWaitingToReturnHome && TryGetHomeWorld(out var home) && !IsOnWorld(home)
        ? CurrentWorldName : null;

    /// <summary>
    /// Travel home and open the summoning bell, buying nothing. Only the player starts
    /// this: a stopped trip is never resumed on its own.
    /// </summary>
    public bool ReturnHomeNow()
    {
        if (StrandedOn is null || IsStartBlocked?.Invoke() == true || lifestream.IsBusy || !TryGetHomeWorld(out homeWorld))
            return false;
        resumeStoppedRouteAt = DateTimeOffset.MaxValue;
        stopsAwayFromHome = 0;
        manualTripRequested = true;
        goingHomeOnly = true;
        routeOutcome = "Went home on request.";
        activeRunMode = ProcurementRunMode.AutomaticPurchase;
        log.Add(AutomationLogLevel.Information, $"GOING HOME from {CurrentWorldName} to {homeWorld} on request; nothing will be bought on the way.");
        ReturnHome();
        return true;
    }

    public void RunLiveStockHuntNow() => StartLiveStockHunt();

    public void CompleteGuidedWorldReview()
    {
        if (State != ProcurementState.AwaitingManualReview)
            return;
        taskbarAttention.StopFlashing();
        market.CloseMarketBoard();
        worldIndex++;
        orderIndex = 0;
        TravelToCurrentWorld();
    }

    public void Halt(string reason = "Procurement stopped by user.")
        => StopRoute(reason, DateTimeOffset.MaxValue);

    /// <summary>The player pressed Stop: the same halt, without a warning about it.</summary>
    public void StopForPlayer(string reason) => StopRoute(reason, DateTimeOffset.MaxValue, AutomationLogLevel.Information);

    // A stop that only reflects a passing condition - no capacity yet, Lifestream
    // still busy, a scan that failed - must not disable unattended procurement for
    // the rest of the session. Those schedule a retry; a user stop and an
    // unverified purchase stay latched until the user looks at them.
    private void HaltForRetry(string reason) => StopRoute(reason, timeProvider.GetUtcNow() + RetryDelay());

    // Away from the bell every minute stopped is a minute nothing is repriced, and all
    // that is left to do is go home. Try that again soon, then less and less often.
    private TimeSpan RetryDelay()
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, configuration.Current.ProcurementIntervalMinutes));
        if (!IsStrandedByStopping)
            return interval;
        var wait = TimeSpan.FromSeconds(30) * Math.Pow(2, Math.Min(10, stopsAwayFromHome++));
        return wait < interval ? wait : interval;
    }

    private bool IsStrandedByStopping => activeRunMode != ProcurementRunMode.None &&
        !string.IsNullOrWhiteSpace(homeWorld) && !retainerListings.IsRetainerListOpen;

    private void StopRoute(string reason, DateTimeOffset resumeAt, AutomationLogLevel level = AutomationLogLevel.Warning)
    {
        if (resumeAt == DateTimeOffset.MaxValue)
            ownsRetainerPause = goingHomeOnly = false;
        retryReturnHome = resumeAt != DateTimeOffset.MaxValue && IsStrandedByStopping;
        cancellation?.Cancel();
        scanTask = null;
        vnavmesh.Stop();
        if (activeRunMode != ProcurementRunMode.None)
            lifestream.Abort();
        taskbarAttention.StopFlashing();
        stockHuntScanning = false;
        activeRunMode = ProcurementRunMode.None;
        resumeStoppedRouteAt = resumeAt;
        State = ProcurementState.Halted;
        detail = reason;
        log.Add(level, reason);
        // What the trip learned about its markets outlives the trip, however it ended.
        SaveRememberedBargains();
        EndTripRecord(reason);
    }

    private void StartScan(ProcurementRunMode mode)
    {
        if (IsActive || IsStartBlocked?.Invoke() == true || WaitsForPendingPurchase())
            return;
        stockHuntScanning = goingHomeOnly = false;
        priorityShopping = mode == ProcurementRunMode.AutomaticPurchase && configuration.Current.PriorityShoppingEnabled;
        // Retire cost information for stock that has since sold, before anything is
        // planned against it.
        ReconcilePositionCosts();
        // Optional, cached, and never blocking: discovery may add candidates for
        // the next scan, but a failure leaves the curated rules to do their job.
        discovery?.ApplyPendingDiscoveries();
        discovery?.RefreshIfDue();
        var dataCenter = ProcurementTravelPolicy.ShoppingScope(
            universalis.ResolveDataCenter(configuration.Current.ProcurementDataCenter));
        if (string.IsNullOrWhiteSpace(dataCenter))
        {
            HaltForRetry("There is no data center to search. Set one under Settings > Trips, \"Where guided routes look\".");
            return;
        }
        // Sell-only stock is never bought, so asking Universalis about it only makes
        // the request enormous. Hundreds of seeded dye and materia rules are what
        // turned this scan into a 504.
        var buyRules = configuration.Current.ProcurementRules
            .Where(MayBuy)
            .DistinctBy(x => x.ItemId)
            .ToArray();
        if (buyRules.Length == 0)
        {
            HaltForRetry("No item is set to be bought. Choose at least one under Settings > Items.");
            return;
        }
        if (!TryGetHomeWorld(out planningHomeWorld))
        {
            HaltForRetry("Wait for the character's home world to load before searching for resale stock.");
            return;
        }

        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = new CancellationTokenSource();
        runAfterScan = mode;
        scanTask = priorityShopping
            ? ScanPriorityRegionAsync(buyRules, planningHomeWorld, cancellation.Token)
            : ScanWithHomeResaleAsync(buyRules, dataCenter, planningHomeWorld, cancellation.Token);
        // Room for three attempts per batch with backoff before giving up.
        deadline = timeProvider.GetUtcNow().AddSeconds(150);
        Plan = ProcurementPlan.Empty;
        confirmedPurchases = 0;
        purchaseConfirmations = 0;
        skippedPurchases = 0;
        unconfirmedPurchasesThisTrip = 0;
        gilSpent = 0;
        State = ProcurementState.ScanningUniversalis;
        detail = priorityShopping
            ? $"Comparing {buyRules.Length} flips across {string.Join(" and ", ShoppingRegionsFor(planningHomeWorld))} against home sales to shortlist quick visits."
            : $"Scanning {buyRules.Length} item(s) on {dataCenter} via Universalis.";
        log.Add(AutomationLogLevel.Information, detail);
    }

    private async Task<IReadOnlyList<ProcurementMarketItem>> ScanWithHomeResaleAsync(
        IReadOnlyList<ProcurementRule> rules, string scope, string resaleWorld, CancellationToken token)
    {
        var regional = universalis.ScanAsync(rules, scope, token);
        var local = string.Equals(scope, resaleWorld, StringComparison.OrdinalIgnoreCase)
            ? regional : universalis.ScanAsync(rules, resaleWorld, token);
        await Task.WhenAll(regional, local).ConfigureAwait(false);
        var homeMarkets = local.Result.ToDictionary(x => x.ItemId);
        return regional.Result.Select(market =>
        {
            homeMarkets.TryGetValue(market.ItemId, out var home);
            return market with
            {
                RecentSales = home?.RecentSales ?? [],
                NqSalesPerDay = home?.NqSalesPerDay,
                HqSalesPerDay = home?.HqSalesPerDay,
                Listings = market.Listings
                    .Where(x => !string.Equals(x.WorldName, resaleWorld, StringComparison.OrdinalIgnoreCase))
                    .Concat(home?.Listings ?? []).Distinct().ToArray(),
            };
        }).ToArray();
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            // Never restart buying after an exception while a submitted purchase
            // is awaiting confirmation. Its outcome must be checked by the user.
            if (State == ProcurementState.WaitingForPurchase)
            {
                LeaveUnresolvedPurchase($"PURCHASE OUTCOME UNKNOWN: {ex.Message}.");
                return;
            }
            retryReturnHome = IsStrandedByStopping;
            var retry = RetryDelay();
            cancellation?.Cancel();
            scanTask = null;
            if (activeRunMode != ProcurementRunMode.None)
                lifestream.Abort();
            activeRunMode = ProcurementRunMode.None;
            stockHuntScanning = false;
            resumeStoppedRouteAt = timeProvider.GetUtcNow() + retry;
            State = ProcurementState.Faulted;
            detail = ex.Message;
            vnavmesh.Stop();
            taskbarAttention.StopFlashing();
            log.Add(AutomationLogLevel.Error, $"Procurement faulted: {ex}");
            EndTripRecord($"Stopped by an error: {ex.Message}");
        }
    }

    private void Tick()
    {
        NoticeAnotherCharacter();
        KeepWhatWasAlreadyHeld();
        if (pendingPurchase is not null && State != ProcurementState.WaitingForPurchase)
            WatchPendingPurchase();

        if (State == ProcurementState.ScanningUniversalis)
        {
            PollScan();
            return;
        }

        if (State is ProcurementState.Idle or ProcurementState.Completed or ProcurementState.PlanReady)
        {
            TryAutomaticStart();
            return;
        }
        if (State is ProcurementState.Faulted or ProcurementState.Halted)
        {
            TryResumeAfterStop();
            return;
        }

        // Travel to another region intentionally passes through character selection.
        // Other steps must wait for a loaded character before touching game UI.
        if (!playerState.IsLoaded && State is not (ProcurementState.WaitingForWorld or ProcurementState.WaitingForHomeWorld))
        {
            // A connection lost between the request and the item arriving proves
            // nothing either way, so it must not end in a stop that retries itself.
            if (State == ProcurementState.WaitingForPurchase && timeProvider.GetUtcNow() >= deadline)
                Halt($"PURCHASE OUTCOME UNKNOWN for {currentOrder?.ItemName ?? "the last order"}: the character disconnected " +
                     "before it could be confirmed. Procurement stopped to prevent a duplicate buy; check your bags, then press Start.");
            else
                CheckTimeout("The character did not finish loading before the route timed out.");
            return;
        }

        switch (State)
        {
            case ProcurementState.WaitingBeforeWorldTravel:
                PollWorldTravel(false);
                break;
            case ProcurementState.WaitingBeforeHomeTravel:
                PollWorldTravel(true);
                break;
            case ProcurementState.WaitingForWorld:
                if (IsOnWorld(WorldName) && !lifestream.IsBusy)
                {
                    NoteWorldReached(WorldName);
                    NoteRegionReached(WorldName);
                    Delay(ProcurementState.WaitingAfterWorldArrival, "Destination world loaded; allowing the character to settle.", 8_000);
                }
                else if (WaitsAtCharacterScreen(WorldName) || LeavesWorldThatIsFull(WorldName))
                    break;
                else if (playerState.IsLoaded && !lifestream.IsBusy && timeProvider.GetUtcNow() >= travelAbandonedAt)
                    // Lifestream has stopped and we are still standing on the world
                    // we left. A refused visit - a congested or full destination -
                    // looks exactly like this, and waiting out the ten-minute travel
                    // deadline for each one is what ate the circuit.
                    SkipUnreachableWorld($"{WorldName} could not be visited; world travel ended without leaving " +
                        $"{CurrentWorldName}. The world is most likely congested; skipping it.");
                else if (timeProvider.GetUtcNow() >= deadline)
                    SkipUnreachableWorld($"LIVE TOUR timed out travelling to {WorldName}; skipping that world.");
                break;
            case ProcurementState.WaitingAfterWorldArrival:
                if (DelayElapsed() && !lifestream.IsBusy) BeginLocalTravel(false);
                else CheckTimeout("Lifestream did not settle after world arrival.");
                break;
            case ProcurementState.WaitingForMarketBoardTravel:
                PollLocalTravel("Market Board", ProcurementState.FindingMarketBoard, false);
                break;
            case ProcurementState.FindingMarketBoard:
                FindAndApproach("Market Board", ProcurementState.MovingToMarketBoard, ProcurementState.WaitingForMarketBoard);
                break;
            case ProcurementState.MovingToMarketBoard:
                PollApproach("Market Board", ProcurementState.WaitingForMarketBoard);
                break;
            case ProcurementState.WaitingForMarketBoard:
                if (market.IsMarketBoardOpen)
                {
                    vnavmesh.Stop();
                    Delay(ProcurementState.WaitingAfterMarketBoardOpen,
                        "Market Board opened; allowing item-search services to settle.", 3_000);
                    break;
                }
                OpenAgainWhenDue("Market Board");
                if (stockHuntScanning && timeProvider.GetUtcNow() >= deadline)
                    SkipStockHuntWorld($"LIVE TOUR could not open {WorldName}'s Market Board; skipping that world.");
                else
                    CheckTimeout("Timed out opening the Market Board.");
                break;
            case ProcurementState.WaitingAfterMarketBoardOpen:
                if (!market.IsMarketBoardOpen)
                {
                    if (stockHuntScanning)
                        SkipStockHuntWorld($"LIVE TOUR: {WorldName}'s Market Board closed before item search became ready; skipping that world.");
                    else
                        FinishShopping("The Market Board closed before its item-search services became ready.");
                    break;
                }
                if (!DelayElapsed())
                    break;
                if (stockHuntScanning)
                    BeginStockHuntRuleScan();
                else if (activeRunMode == ProcurementRunMode.GuidedReview)
                    BeginGuidedReview();
                else
                    BeginCurrentOrder();
                break;
            case ProcurementState.WaitingForStockHuntListings:
                PollStockHuntListings();
                break;
            case ProcurementState.AwaitingManualReview:
                break;
            case ProcurementState.WaitingForListings:
                PollListings();
                break;
            case ProcurementState.WaitingForPurchase:
                PollPurchase();
                break;
            case ProcurementState.WaitingForHomeWorld:
                if (IsOnWorld(homeWorld) && !lifestream.IsBusy)
                    Delay(ProcurementState.WaitingAfterHomeArrival, "Home world loaded; allowing the character to settle.", 8_000);
                else if (WaitsAtCharacterScreen(homeWorld))
                    break;
                else if (timeProvider.GetUtcNow() >= deadline)
                    CheckTimeout($"Timed out returning to {homeWorld}.");
                else if (playerState.IsLoaded && !lifestream.IsBusy && timeProvider.GetUtcNow() >= travelAbandonedAt)
                    // The transfer home was refused or never began. Nothing else can
                    // happen until we are back, so ask again rather than wait it out.
                    AskAgainToGoHome();
                break;
            case ProcurementState.WaitingAfterHomeArrival:
                if (DelayElapsed() && !lifestream.IsBusy) BeginLocalTravel(true);
                else CheckTimeout("Lifestream did not settle after returning home.");
                break;
            case ProcurementState.WaitingForSummoningBellTravel:
                PollLocalTravel("Summoning Bell", ProcurementState.FindingSummoningBell, true);
                break;
            case ProcurementState.FindingSummoningBell:
                FindAndApproach("Summoning Bell", ProcurementState.MovingToSummoningBell, ProcurementState.WaitingForSummoningBell);
                break;
            case ProcurementState.MovingToSummoningBell:
                PollApproach("Summoning Bell", ProcurementState.WaitingForSummoningBell);
                break;
            case ProcurementState.WaitingForSummoningBell:
                if (retainerListings.IsRetainerListOpen)
                {
                    var message = activeRunMode == ProcurementRunMode.GuidedReview
                        ? "Guided route finished and returned home; starting the normal retainer pass. Manually purchased bag items remain under your control."
                        : !string.IsNullOrEmpty(routeOutcome)
                            ? $"{routeOutcome} Returned home to the summoning bell."
                            : $"Shopping finished: {confirmedPurchases} confirmed purchase(s), {skippedPurchases} skipped order(s), {gilSpent:N0} gil spent. Returned home to the summoning bell.";
                    // After a stop the player asked only for the way home, not for a check.
                    var startCheck = !goingHomeOnly || configuration.Current.AutomationEnabled;
                    Complete(message);
                    // AutomationController observes the bell first in the framework
                    // update order and may already have started this pass.
                    if (startCheck && !repricing.IsActive)
                        repricing.StartNow();
                }
                else
                {
                    OpenAgainWhenDue("Summoning Bell");
                    CheckTimeout("Timed out opening the summoning-bell retainer list.");
                }
                break;
        }
    }

    private void PollScan()
    {
        if (scanTask is null || !scanTask.IsCompleted)
        {
            CheckTimeout("Universalis did not answer within 150 seconds; the scan was cancelled and will retry.");
            return;
        }
        if (scanTask.IsCanceled || scanTask.IsFaulted)
        {
            HaltForRetry(scanTask.Exception?.GetBaseException().Message ?? "Universalis scan was cancelled.");
            return;
        }
        var config = configuration.Current;
        if (priorityShopping)
        {
            var markets = scanTask.Result;
            lastDealHuntAt = timeProvider.GetUtcNow();
            scanTask = null;
            lastScannedFreeSaleSlots = AvailablePurchaseSlots();
            lastScannedBudget = ShoppingBudget;
            nextAutomaticScan = timeProvider.GetUtcNow().AddMinutes(config.ProcurementIntervalMinutes);
            State = ProcurementState.PlanReady;
            BeginPriorityShopping(markets);
            return;
        }
        var hasHomeResaleData = scanTask.Result.Any(x => x.RecentSales.Count > 0 &&
            x.Listings.Any(y => string.Equals(y.WorldName, planningHomeWorld, StringComparison.OrdinalIgnoreCase) &&
                                y.PricePerUnit > 0 && y.Quantity > 0 &&
                                !retainerListings.OwnedRetainerIds.Contains(y.RetainerId)));
        // These markets already carry home-world sales history and velocity, so the
        // portfolio can tier owned stock on real demand rather than assuming the
        // worst about everything that is not pinned.
        priorityDemand = scanTask.Result;
        var freeSaleSlots = repricing.LastKnownFreeSaleSlots ?? TargetSaleSlots;
        var plannedSaleSlots = PlannedSaleSlots(freeSaleSlots);
        var freeInventorySlots = Math.Max(0, (int)market.FreeInventorySlots - config.ProcurementInventoryReserve);
        Plan = planner.BuildPlan(new(
            ShoppingMarkets(scanTask.Result),
            ShoppingRules(config.ProcurementRules),
            SpendableGil(),
            plannedSaleSlots,
            freeInventorySlots,
            config.ProcurementMinimumRoiPercent,
            config.ProcurementMinimumProfitPerUnit,
            HomeWorld: planningHomeWorld,
            OwnedRetainerIds: retainerListings.OwnedRetainerIds,
            OwnedStock: CollectOwnedStock(),
            MaximumWeeklySalesSharePercent: config.ProcurementWeeklySalesSharePercent,
            HighQualityOnly: config.BuyHighQualityOnly,
            Portfolio: config.PortfolioGates,
            PortfolioCapacitySlots: PortfolioCapacitySlots(),
            MarketTaxPercent: config.Fees.MarketTaxPercent,
            Economics: Economics,
            NonPreferredGilBudget: NonPreferredSpendableGil(),
            NonPreferredSaleSlots: OrdinaryPurchaseSlots(),
            GoodDealsNeedNoRoom: config.ContinueShoppingWhenStocked));
        LogPortfolioDecisions("DEAL SEARCH", Plan);
        lastScannedFreeSaleSlots = plannedSaleSlots;
        lastScannedBudget = ShoppingBudget;
        scanTask = null;
        if (runAfterScan == ProcurementRunMode.AutomaticPurchase)
            lastDealHuntAt = timeProvider.GetUtcNow();
        nextAutomaticScan = timeProvider.GetUtcNow().AddMinutes(config.ProcurementIntervalMinutes);
        State = ProcurementState.PlanReady;
        detail = Plan.Orders.Count == 0
            ? !hasHomeResaleData
                ? $"No usable sale history and competing prices were found for {planningHomeWorld}. Waiting for home-world resale data before buying."
                : ShoppingWaitReason is { } reason
                    ? $"Deal search finished; buying is {reason}. Searches and retainer checks will repeat."
                    : "No deals passed the volume, margin, budget, bag-slot, and sale-slot guards. The next search will retry."
            : $"Plan ready: {Plan.Orders.Count} stack(s), {Plan.TotalCost:N0} gil, about {Plan.ExpectedProfit:N0} gil expected profit.";
        log.Add(AutomationLogLevel.Information, detail);
        if (runAfterScan != ProcurementRunMode.None && Plan.Orders.Count > 0)
            BeginExecution(runAfterScan);
    }

    private void StartLiveStockHunt()
    {
        if (IsActive || IsStartBlocked?.Invoke() == true || WaitsForPendingPurchase())
            return;
        priorityShopping = false;
        if (!configuration.Current.AllowAutomaticPurchases)
        {
            State = ProcurementState.Halted;
            detail = "Arm automatic market-board purchases before starting the live all-world stock hunt.";
            log.Add(AutomationLogLevel.Warning, detail);
            return;
        }
        if (!playerState.IsLoaded)
        {
            HaltForRetry("The character is not fully loaded.");
            return;
        }
        if (CannotTravel())
            return;
        if (repricing.LastKnownFreeSaleSlots is null)
        {
            HaltForRetry("The live all-world stock hunt needs a completed all-retainer bell pass first.");
            return;
        }
        if ((!configuration.Current.ContinueShoppingWhenStocked && AvailablePurchaseSlots() == 0) ||
            market.FreeInventorySlots <= configuration.Current.ProcurementInventoryReserve || ShoppingBudget == 0)
        {
            HaltForRetry("No shopping capacity: list pending stock first and keep bag space and gil available.");
            return;
        }

        if (!TryGetHomeWorld(out homeWorld))
        {
            HaltForRetry("Could not determine the character's home world.");
            return;
        }
        stockHuntRules = ResaleStockPolicy.SelectTourRules(
            configuration.Current.ProcurementRules, ShouldScoutRule,
            configuration.Current.LiveWorldStockHuntMaximumItems).ToList();
        if (stockHuntRules.Count == 0)
        {
            State = ProcurementState.Completed;
            detail = $"No configured item is below the live-tour threshold of {configuration.Current.LiveWorldStockThresholdPerItem:N0}.";
            log.Add(AutomationLogLevel.Information, detail);
            return;
        }

        ledger.ClearBagStockQueue();
        repricing.Pause("Paused while the live all-world stock hunt runs.");
        ownsRetainerPause = true;
        market.CloseRetainerList();
        activeRunMode = ProcurementRunMode.AutomaticPurchase;
        runAfterScan = ProcurementRunMode.None;
        Plan = ProcurementPlan.Empty;
        gilSpent = 0;
        confirmedPurchases = 0;
        purchaseConfirmations = 0;
        skippedPurchases = 0;
        unconfirmedPurchasesThisTrip = 0;
        successfulLiveScans = 0;
        failedLiveScans = 0;
        routeOutcome = string.Empty;
        consecutiveFailedWorlds = 0;
        consecutiveUnreachableWorlds = 0;
        deferredWorlds.Clear();
        worldSuccessfulScans = 0;
        purchasedSlotsByItem.Clear();
        stockHuntListings.Clear();
        // Scan the home world last. Its prices are the resale anchor for every
        // prospective deal, so they should be the freshest data in the tour
        // when the guarded purchase plan is built.
        stockHuntWorlds = ShoppingWorldsFor(homeWorld)
            .Where(x => !string.Equals(x, homeWorld, StringComparison.OrdinalIgnoreCase))
            .Append(homeWorld)
            .Where(ProcurementTravelPolicy.CanShopOnWorld)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        stockHuntWorldIndex = 0;
        stockHuntRuleIndex = 0;
        currentStockHuntRule = null;
        stockHuntScanning = true;
        lastDealHuntAt = timeProvider.GetUtcNow();
        detail = $"Starting live stock hunt for {stockHuntRules.Count} configured item(s) (maximum 8) across {stockHuntWorlds.Count} worlds.";
        log.Add(AutomationLogLevel.Information, detail);
        BeginTripRecord(TripKind.LiveHunt, stockHuntWorlds.SkipLast(1), 0m);
        TravelToCurrentWorld();
    }

    private void BeginExecution(ProcurementRunMode mode, bool preserveTrip = false)
    {
        // Mid-trip the character is standing on another world, so a plan that cannot be
        // carried out any more means going home, not stopping where it stands.
        void GiveUp(string reason)
        {
            if (preserveTrip) FinishShopping(reason);
            else HaltForRetry(reason);
        }

        if (WaitsForPendingPurchase())
        {
            if (preserveTrip) FinishShopping(detail);
            return;
        }
        // The live tour reaches this after its scan, so returning silently would
        // leave the route dangling mid-state. Stop explicitly and retry later.
        if (IsStartBlocked?.Invoke() == true)
        {
            GiveUp("Another automation pass started first; the procurement route was not begun.");
            return;
        }
        if (preserveTrip && !configuration.Current.AllowAutomaticPurchases)
        {
            FinishShopping("Automatic purchases were disarmed during the trip; returning home without buying.");
            return;
        }
        if (mode == ProcurementRunMode.AutomaticPurchase && !configuration.Current.AllowAutomaticPurchases)
        {
            State = ProcurementState.PlanReady;
            detail = "Purchase writes are disarmed; review the plan and arm them before running.";
            return;
        }
        if (mode == ProcurementRunMode.AutomaticPurchase &&
            (AvailablePurchaseSlots() == 0 || market.FreeInventorySlots <= configuration.Current.ProcurementInventoryReserve))
        {
            GiveUp("The plan no longer has free retainer or inventory capacity. List pending stock before buying more.");
            return;
        }
        if (Plan.Orders.Count == 0 || ShoppingBudget < Plan.TotalCost)
        {
            GiveUp("The procurement plan is empty or no longer fits the available gil balance.");
            return;
        }
        if (!TryGetHomeWorld(out var home))
        {
            GiveUp("Could not determine the character's home world.");
            return;
        }
        homeWorld = home;
        // A trip under way waits for Lifestream before its next hop anyway. Dropping the
        // compared plan because it was still settling threw the whole trip away.
        if (!preserveTrip && CannotTravel())
            return;

        // Purchased stock owns its landed-cost ledger entries. Drop an older bag-refill
        // queue first so the two sources cannot merge under the same item key.
        ledger.ClearBagStockQueue();
        repricing.Pause("Paused while procurement runs.");
        ownsRetainerPause = true;
        activeRunMode = mode;
        runAfterScan = ProcurementRunMode.None;
        market.CloseRetainerList();
        var chosen = Plan.Orders.Where(x => ProcurementTravelPolicy.CanShopOnWorld(x.WorldName))
            .GroupBy(x => x.WorldName, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(x => x.Sum(y => (long)y.ExpectedProfit))
            .Take(mode == ProcurementRunMode.GuidedReview ? configuration.Current.GuidedTourMaximumWorlds : int.MaxValue)
            .ToDictionary(x => x.Key, StringComparer.OrdinalIgnoreCase);
        worldGroups = TripPlanner.BuyingOrder(
                chosen.ToDictionary(x => x.Key, x => x.Value.Sum(y => (decimal)y.ExpectedProfit), StringComparer.OrdinalIgnoreCase),
                CurrentWorldName, homeWorld, worlds)
            .Select(x => chosen[x]).ToList();
        // A world that was busy while scouting may well have room again by now.
        deferredWorlds.Clear();
        consecutiveUnreachableWorlds = 0;
        worldIndex = 0;
        orderIndex = 0;
        if (!preserveTrip)
        {
            gilSpent = 0;
            confirmedPurchases = 0;
            purchaseConfirmations = 0;
            skippedPurchases = 0;
            unconfirmedPurchasesThisTrip = 0;
            purchasedSlotsByItem.Clear();
            BeginTripRecord(TripKind.Planned, worldGroups.Select(x => x.Key), Plan.ExpectedProfit);
        }
        finishedBargainSweeps.Clear();
        goneListingIds.Clear();
        excludedListingIds.Clear();
        EndListingSession();
        routeOutcome = string.Empty;
        TravelToCurrentWorld();
    }

    private void BeginGuidedReview()
    {
        if (worldIndex >= worldGroups.Count)
        {
            ReturnHome();
            return;
        }

        State = ProcurementState.AwaitingManualReview;
        detail = $"Reviewing {worldGroups[worldIndex].Count()} expected deal(s) on {WorldName}; waiting for Done / Next.";
        taskbarAttention.FlashUntilForeground();
        GuidedReviewRequested?.Invoke();
        log.Add(AutomationLogLevel.Information,
            $"GUIDED ROUTE READY on {WorldName}: {worldGroups[worldIndex].Count()} expected listing(s). " +
            "Review the live board, then choose Done here / Next world.");
    }

    private string CurrentWorldName
    {
        get
        {
            try { return playerState.IsLoaded ? playerState.CurrentWorld.Value.Name.ToString() : string.Empty; }
            catch (InvalidOperationException) { return string.Empty; }
        }
    }

    private string WorldName => stockHuntScanning
        ? stockHuntWorldIndex < stockHuntWorlds.Count ? stockHuntWorlds[stockHuntWorldIndex] : string.Empty
        : worldIndex < worldGroups.Count ? worldGroups[worldIndex].Key : string.Empty;

    private void TravelToCurrentWorld()
    {
        market.CloseMarketBoard();
        DropHeldRegionWorlds();
        if (stockHuntScanning && stockHuntWorldIndex >= stockHuntWorlds.Count)
        {
            CompleteStockHuntScan();
            return;
        }
        // Going to a world where nothing can be bought any more is time wasted.
        if (IsBuyingComparedDeals && worldIndex < worldGroups.Count && WhyBuyingIsOver() is { } over)
        {
            FinishShopping(over);
            return;
        }
        SkipWorldsNoLongerWanted();
        if (!stockHuntScanning && worldIndex >= worldGroups.Count)
        {
            ReturnHome();
            return;
        }
        unansweredSearches = 0;
        if (IsOnWorld(WorldName))
        {
            NoteWorldReached(WorldName);
            Delay(ProcurementState.WaitingAfterWorldArrival, $"Preparing to visit {WorldName}'s market board.", 3_000);
            return;
        }
        ResetAetheryteWalk();
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
        Wait(ProcurementState.WaitingBeforeWorldTravel, $"Closing market windows before travelling to {WorldName}.", 60);
    }

    /// <summary>The second half of a trip: every order was picked by comparing all the worlds seen.</summary>
    private bool IsBuyingComparedDeals => priorityShopping && !stockHuntScanning && TripStartedAt is not null;

    // The same two limits the market board stops at, once nothing at all fits them. Only
    // asked while the bags and the wallet can be read: between worlds both look empty.
    private string? WhyBuyingIsOver() => !retainerListings.IsPlayerInventoryReady ? null
        : market.FreeInventorySlots <= configuration.Current.ProcurementInventoryReserve
            ? "Resale capacity or the inventory reserve was reached; returning home to list stock."
        : SpendableGil() == 0 ? "Out of spendable gil. Returning home to collect retainer sales before shopping again."
        : null;

    private void SkipWorldsNoLongerWanted()
    {
        if (!IsBuyingComparedDeals || worldIndex >= worldGroups.Count)
            return;
        var owned = CollectOwnedStock();
        for (; worldIndex < worldGroups.Count; worldIndex++, orderIndex = 0)
        {
            var orders = worldGroups[worldIndex].ToArray();
            var reasons = orders.Select(x => (x.ItemName, Reason: NoLongerWanted(x, owned))).Distinct().ToArray();
            if (reasons.Any(x => x.Reason is null))
                return;
            log.Add(AutomationLogLevel.Warning,
                $"SKIPPED WORLD {WorldName}: none of its {orders.Length} planned purchase(s) can still be made. " +
                string.Join(" ", reasons.Select(x => $"{x.ItemName}: {x.Reason}")));
            skippedPurchases += orders.Length;
        }
    }

    private void PollWorldTravel(bool returningHome)
    {
        if (!DelayElapsed() || lifestream.IsBusy)
        {
            CheckTimeout("Lifestream did not become idle before the next world transfer.");
            return;
        }
        if (!lifestream.IsAvailable)
        {
            HaltForRetry("Lifestream is unavailable; the route cannot continue.");
            return;
        }
        var destination = returningHome ? homeWorld : WorldName;
        // Judged from home, not from where the character stands: a home-region world that
        // will not load while visiting Europe says nothing about Europe.
        travelCrossesRegion = !returningHome && worlds.IsCrossRegion(homeWorld, destination);
        BeginJourney();
        if (!returningHome && !ProcurementTravelPolicy.CanShopOnWorld(destination))
        {
            if (stockHuntScanning)
            {
                SkipUnreachableWorld($"Shopping on {destination} is excluded; skipping that world.");
                return;
            }
            FinishShopping($"Shopping on {destination} is excluded; returning home.");
            return;
        }
        if (WalksToAetheryte(destination))
            return;
        if (!SendWorldTravel(destination, out var viaLimsa))
        {
            if (returningHome) FailDestination("The /li world-travel command was not accepted.");
            else SkipUnreachableWorld($"Lifestream could not visit {WorldName}; skipping that world.");
            return;
        }
        homeTravelAttempts = 1;
        // A visit takes about 45 seconds from the aetheryte and two and a quarter minutes
        // through the character screen. Well past that it is not coming, and only going
        // home is worth waiting longer for.
        Wait(returningHome ? ProcurementState.WaitingForHomeWorld : ProcurementState.WaitingForWorld,
            $"Travelling to {destination} with Lifestream{(viaLimsa ? " via Limsa" : string.Empty)}" +
            (travelCrossesRegion ? $" ({worlds.RegionOf(destination)} data center travel)." : "."),
            returningHome || travelCrossesRegion || throughCharacterScreen ? 600 : 240);
    }

    private bool SendWorldTravel(string destination, out bool viaLimsa)
    {
        // The public Lifestream IPC can acknowledge a world change without
        // beginning travel on some versions. The literal chat command is the
        // same path the user has confirmed works reliably.
        //
        // Since patch 7.58 every world of a region is visited from the aetheryte, and only
        // another region goes out through the character screen. Lifestream has to be told
        // which: asked for a transfer inside the region it logs out for something the game
        // no longer offers. Its chat command only knows the home region's worlds, but the
        // gateway call takes any world and finds its data center in the lobby's own list.
        var currentWorld = CurrentWorldName;
        var known = worlds.Contains(currentWorld) && worlds.Contains(destination);
        ListenForRefusal();
        NoteTransfer(!known || worlds.IsCrossRegion(currentWorld, destination));
        viaLimsa = known && lifestream.TryChangeWorldViaLimsa(destination, throughCharacterScreen);
        // Travel is under way. Give it a minute to actually begin before an idle
        // Lifestream counts as a refusal; a visit through the character screen runs as one
        // busy task, so it never trips this.
        travelAbandonedAt = timeProvider.GetUtcNow().AddSeconds(60);
        return viaLimsa || commandManager.ProcessCommand($"/li {destination}");
    }

    private void AskAgainToGoHome()
    {
        homeTravelAttempts++;
        log.Add(AutomationLogLevel.Warning,
            $"The transfer to {homeWorld} did not begin; asking again (attempt {homeTravelAttempts}).");
        if (!SendWorldTravel(homeWorld, out _))
            detail = $"Lifestream did not accept the way back to {homeWorld}; asking again in a minute.";
    }

    private void BeginLocalTravel(bool returningHome)
    {
        var objectName = returningHome ? "Summoning Bell" : "Market Board";
        // A loaded nearby object can be walked to without paying for a teleport.
        if (!lifestream.IsBusy && market.FindNearest(objectName) is { } nearby && market.DistanceTo(nearby) <= 120f)
        {
            nextActionAt = timeProvider.GetUtcNow();
            Wait(returningHome ? ProcurementState.FindingSummoningBell : ProcurementState.FindingMarketBoard,
                $"Walking to the nearby {objectName}; no local teleport needed.", 60);
            return;
        }
        localTravelAttempts = 0;
        localTravelObservedBusy = false;
        nextActionAt = timeProvider.GetUtcNow();
        Wait(
            returningHome ? ProcurementState.WaitingForSummoningBellTravel : ProcurementState.WaitingForMarketBoardTravel,
            returningHome
                ? "Waiting for Lifestream to take us to the home market area."
                : $"Waiting for Lifestream to take us to {WorldName}'s market area.",
            75);
    }

    private void BeginStockHuntRuleScan()
    {
        if (!stockHuntScanning)
            return;
        while (priorityShopping && stockHuntRuleIndex < stockHuntRules.Count &&
            (stockHuntWorldIndex > 0
                ? !ShouldScoutItem(stockHuntRules[stockHuntRuleIndex].ItemId)
                : !priorityRefreshingHome && homeLegItems.Count > 0 &&
                  !homeLegItems.Contains(stockHuntRules[stockHuntRuleIndex].ItemId))) stockHuntRuleIndex++;
        if (stockHuntRuleIndex >= stockHuntRules.Count)
        {
            FinishStockHuntWorld();
            return;
        }
        if (PriorityTripShouldReturn()) return;

        // On the home world, an item whose price was already read - by an earlier
        // sweep or, far more often, by the retainer pass repricing it - does not
        // need reading again. That is what made the home leg take so long.
        if (priorityShopping && stockHuntWorldIndex == 0 &&
            HomePriceIsFresh(stockHuntRules[stockHuntRuleIndex].ItemId))
        {
            worldSuccessfulScans++; // Reused evidence is not a failed server read.
            stockHuntRuleIndex++;
            nextActionAt = timeProvider.GetUtcNow();
            State = ProcurementState.WaitingForStockHuntListings;
            detail = "Reusing a home price already read this cycle.";
            return;
        }

        currentStockHuntRule = stockHuntRules[stockHuntRuleIndex];
        listingRequestAttempts = 1;
        if (!market.RequestListings(currentStockHuntRule.ItemId))
        {
            nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
            Wait(ProcurementState.WaitingForStockHuntListings,
                $"Waiting to scan {currentStockHuntRule.ItemName} on {WorldName}.", ListingSearchSeconds);
            return;
        }
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
        Wait(ProcurementState.WaitingForStockHuntListings,
            $"Reading live {currentStockHuntRule.ItemName} listings on {WorldName}.", ListingSearchSeconds);
    }

    // Typing the name, the game's own name search (4-5 s on its own), opening the
    // row and the server's answer all fit inside one attempt. The old 6 s budget
    // expired just after the row opened, so every item was searched twice.
    private const int ListingSearchSeconds = 15;

    // Once the row is open the server is answering; give it this long from the
    // request itself, however long the name search took to get there.
    private static readonly TimeSpan ListingResponseGrace = TimeSpan.FromSeconds(10);

    private bool ListingWaitExpired(uint itemId) =>
        timeProvider.GetUtcNow() >= deadline &&
        !(market.ListingRequestAge(itemId) is { } age && age < ListingResponseGrace);

    private void PollStockHuntListings()
    {
        if (!IsOnWorld(WorldName) || !market.IsMarketBoardOpen || lifestream.IsBusy)
        {
            SkipStockHuntWorld("Live scan lost its destination world or Market Board; discarding this world's data.");
            return;
        }
        if (currentStockHuntRule is null)
        {
            if (DelayElapsed())
                BeginStockHuntRuleScan();
            return;
        }

        if (!market.AreListingsReady(currentStockHuntRule.ItemId))
        {
            if (market.SearchStatus is { } searchStatus) detail = searchStatus;
            if (ListingWaitExpired(currentStockHuntRule.ItemId))
            {
                if (RetryListingRequest(currentStockHuntRule.ItemName))
                    return;
                failedLiveScans++;
                market.ResetListingRequest();
                log.Add(AutomationLogLevel.Warning,
                    $"LIVE TOUR SKIPPED {currentStockHuntRule.ItemName} on {WorldName}: market request timed out.");
                if (++unansweredSearches >= DeadBoardLimit && worldSuccessfulScans == 0)
                {
                    // Three tries each for two items, and not one answer. The rest of the
                    // list would spend a minute apiece finding out the same thing.
                    log.Add(AutomationLogLevel.Warning,
                        $"{WorldName}'s Market Board has answered nothing for {unansweredSearches} items; leaving the rest of this world.");
                    stockHuntRuleIndex = stockHuntRules.Count;
                    FinishStockHuntWorld();
                    return;
                }
                AdvanceStockHuntRule();
                return;
            }
            if (DelayElapsed())
            {
                market.RequestListings(currentStockHuntRule.ItemId);
                nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
            }
            return;
        }

        var board = market.ReadLiveListings(currentStockHuntRule.ItemId);
        var live = board
            .Where(x => ResaleStockPolicy.BuyableQuality(
                currentStockHuntRule, x.IsHighQuality, configuration.Current.BuyHighQualityOnly))
            .ToArray();
        successfulLiveScans++;
        worldSuccessfulScans++;
        unansweredSearches = 0;
        if (priorityShopping)
        {
            ObservePriorityItem(live, boardEmpty: board.Count == 0);
            return;
        }
        foreach (var listing in live)
        {
            stockHuntListings.Add(new(
                listing.ItemId,
                listing.ListingId,
                listing.RetainerId,
                WorldName,
                0,
                listing.PricePerUnit,
                listing.Quantity,
                listing.IsHighQuality));
        }
        log.Add(AutomationLogLevel.Information,
            $"LIVE TOUR {WorldName}: {currentStockHuntRule.ItemName} returned {live.Length} eligible listing(s).");
        AdvanceStockHuntRule();
    }

    private void AdvanceStockHuntRule()
    {
        market.ResetListingRequest();
        stockHuntRuleIndex++;
        currentStockHuntRule = null;
        nextActionAt = timeProvider.GetUtcNow();
        State = ProcurementState.WaitingForStockHuntListings;
        detail = $"Waiting before the next live scan on {WorldName}.";
    }

    private void FinishStockHuntWorld()
    {
        if (priorityShopping && priorityRefreshingHome)
        {
            if (worldSuccessfulScans == 0 && unansweredSearches > 0 && !homeRefreshRetried)
            {
                SkipStockHuntWorld($"{homeWorld}'s Market Board opened but answered nothing.");
                return;
            }
            priorityRefreshingHome = false;
            currentStockHuntRule = null;
            market.CloseMarketBoard();
            FinishPriorityScouting(priorityComparisonReason + " Home resale refresh completed.");
            return;
        }
        var completedWorld = WorldName;
        if (priorityShopping && stockHuntWorldIndex == 0 && homePrices.Values.All(x => x.Length == 0))
        {
            FinishShopping("No confirmed home prices arrived. Retainer checks continue; shopping will retry.");
            return;
        }
        if (worldSuccessfulScans == 0) AvoidForNow(completedWorld);
        consecutiveFailedWorlds = worldSuccessfulScans == 0 ? consecutiveFailedWorlds + 1 : 0;
        consecutiveUnreachableWorlds = 0;
        worldSuccessfulScans = 0;
        market.CloseMarketBoard();
        stockHuntWorldIndex++;
        stockHuntRuleIndex = 0;
        currentStockHuntRule = null;
        if (priorityShopping)
        {
            if (stockHuntWorldIndex == 1)
            {
                if (!StillWorthLeaving()) return;
                priorityDepartedAt = timeProvider.GetUtcNow();
                var resumeItem = aimedTrip ? -1
                    : stockHuntRules.FindIndex(x => x.ItemId == configuration.Current.PriorityNextItem);
                if (resumeItem >= 0) stockHuntRuleIndex = resumeItem;
            }
            else priorityWorldsCompleted++;
            SavePriorityCursor();
        }
        // The cursor moves past this world before the tour is allowed to stop.
        // Otherwise a world that cannot be read becomes a wall: the next trip
        // resumed onto it, failed there again, and the circuit never advanced.
        if (StopUnproductiveTour())
            return;
        if (priorityShopping)
        {
            if (stockHuntWorldIndex >= stockHuntWorlds.Count)
            {
                CompleteStockHuntScan();
                return;
            }
            if (PriorityTripShouldReturn()) return;
        }
        log.Add(AutomationLogLevel.Information,
            $"LIVE TOUR finished {completedWorld} ({stockHuntWorldIndex}/{stockHuntWorlds.Count}).");
        TravelToCurrentWorld();
    }

    private void SkipStockHuntWorld(string reason)
    {
        if (priorityShopping && priorityRefreshingHome)
        {
            // Everything the trip found hangs on this one board, so it gets a second visit.
            if (!homeRefreshRetried)
            {
                homeRefreshRetried = true;
                log.Add(AutomationLogLevel.Warning,
                    $"{reason} Without it nothing found on the trip can be bought, so {homeWorld}'s board is tried once more.");
                lifestream.Abort();
                vnavmesh.Stop();
                market.CloseMarketBoard();
                market.ResetListingRequest();
                stockHuntRuleIndex = worldSuccessfulScans = unansweredSearches = 0;
                currentStockHuntRule = null;
                Delay(ProcurementState.WaitingAfterWorldArrival, $"Trying {homeWorld}'s Market Board once more.", 5_000);
                return;
            }
            FinishShopping("Home resale refresh failed; no purchases authorized. " + reason);
            return;
        }
        log.Add(AutomationLogLevel.Warning, reason);
        lifestream.Abort();
        vnavmesh.Stop();
        market.CloseMarketBoard();
        stockHuntListings.RemoveAll(x => string.Equals(x.WorldName, WorldName, StringComparison.OrdinalIgnoreCase));
        AvoidForNow(WorldName);
        consecutiveFailedWorlds++;
        consecutiveUnreachableWorlds = 0;
        worldSuccessfulScans = 0;
        stockHuntWorldIndex++;
        stockHuntRuleIndex = 0;
        currentStockHuntRule = null;
        SavePriorityCursor();
        if (StopUnproductiveTour())
            return;
        TravelToCurrentWorld();
    }

    /// <summary>
    /// A world the character could not travel to at all. Congestion, a full world
    /// and a refused visit all land here, and none of them mean anything is wrong
    /// with this plugin, so they never count toward <see cref="StopUnproductiveTour"/>:
    /// the circuit skips the world and carries on to the next one. A visit that failed
    /// without a word may have been bad luck, so the world is queued once behind the rest
    /// of the circuit and gets a second attempt there. One the game turned down does not:
    /// a full world is still full a few minutes later, and trips leave it out for a while.
    /// </summary>
    private void SkipUnreachableWorld(string reason, bool full = false)
    {
        if (!stockHuntScanning)
        {
            // Its deals were read on this very trip, so they are worth one more try, but
            // not on the spot.
            SkipBuyingWorld(reason, mayTryAgain: !full || worldIndex + 1 < worldGroups.Count, full);
            return;
        }
        if (priorityShopping && priorityRefreshingHome)
        {
            FinishShopping("Could not reach home to refresh resale prices; no purchases authorized. " + reason);
            return;
        }
        var world = WorldName;
        log.Add(AutomationLogLevel.Warning, full
            ? $"WORLD FULL: {reason} Skipping it; trips leave it out until {AvoidedUntil.LocalDateTime:t}." : reason);
        AbandonVisit();
        stockHuntListings.RemoveAll(x => string.Equals(x.WorldName, world, StringComparison.OrdinalIgnoreCase));
        // An answer about this one world says that travel itself works.
        if (full)
        {
            travelCrossesRegion = false;
            consecutiveUnreachableWorlds = 0;
        }
        // A region that will not be travelled to is one fault, not sixteen busy
        // worlds: it must not use up the limit that ends the whole trip.
        else if (!NoteCrossRegionTravelFailure(world))
            consecutiveUnreachableWorlds++;
        worldSuccessfulScans = 0;
        stockHuntWorldIndex++;
        stockHuntRuleIndex = 0;
        currentStockHuntRule = null;
        SavePriorityCursor();
        if (full)
        {
            MoveToCircuitsEnd(world);
            AvoidForNow(world, full);
        }
        else if (priorityShopping && IsShoppingWorld(world, homeWorld) && deferredWorlds.Add(world))
        {
            stockHuntWorlds.Add(world);
            MoveToCircuitsEnd(world);
            log.Add(AutomationLogLevel.Information,
                $"{world} moves to the end of the circuit for a second attempt once the other worlds are done.");
        }
        else AvoidForNow(world);
        if (consecutiveUnreachableWorlds >= UnreachableWorldLimit)
        {
            var stop = $"{consecutiveUnreachableWorlds} worlds in a row could not be travelled to. That is world " +
                "travel being unavailable rather than a busy evening; check Lifestream and whether the character " +
                "may visit other worlds.";
            // Whatever the circuit did read is still worth acting on, so the trip
            // ends the way a normal checkpoint does rather than throwing it away.
            if (priorityShopping)
            {
                log.Add(AutomationLogLevel.Warning, stop);
                FinishPriorityScouting("Stopped early: world travel is unavailable.");
            }
            else FinishShopping(stop);
            return;
        }
        TravelToCurrentWorld();
    }

    // Leave whatever a visit that did not come off is in the middle of.
    private void AbandonVisit()
    {
        lifestream.Abort();
        vnavmesh.Stop();
        market.CloseMarketBoard();
        market.CloseWorldList();
    }

    // A full circuit may take several trips. The last of them gets to this world again.
    private void MoveToCircuitsEnd(string world)
    {
        var route = configuration.Current.PriorityScoutRoute;
        if (!priorityShopping || aimedTrip || route.RemoveAll(x => x.Equals(world, StringComparison.OrdinalIgnoreCase)) == 0)
            return;
        route.Add(world);
        configuration.Save();
    }

    private DateTimeOffset AvoidedUntil => timeProvider.GetUtcNow() + AvoidUnreadableWorld;

    // Leave a world that could not be reached or read out of the next forecasts for a
    // while. Its remembered prices would only send the character back to the same wall.
    private void AvoidForNow(string world, bool full = false)
    {
        if (!string.IsNullOrEmpty(world) && !world.Equals(homeWorld, StringComparison.OrdinalIgnoreCase))
            avoidedWorlds[world] = (AvoidedUntil, full);
    }

    /// <summary>
    /// Give up on one world of the buying leg and carry on with the others. A visit that
    /// was refused is tried once more behind the rest: busy worlds free up.
    /// </summary>
    private void SkipBuyingWorld(string reason, bool mayTryAgain = false, bool full = false)
    {
        var world = WorldName;
        AbandonVisit();
        currentOrder = null;
        currentLiveListing = null;
        if (full) travelCrossesRegion = false;
        else NoteCrossRegionTravelFailure(world);
        if (worldIndex < worldGroups.Count)
        {
            var orders = worldGroups[worldIndex];
            var again = mayTryAgain && IsShoppingWorld(world, homeWorld) && deferredWorlds.Add(world);
            // The trip may end before it gets back there, and the next one should know.
            if (full || !again) AvoidForNow(world, full);
            if (again)
            {
                worldGroups.RemoveAt(worldIndex);
                worldGroups.Add(orders);
                log.Add(AutomationLogLevel.Warning, $"{reason} It is tried once more after the other worlds.");
            }
            else
            {
                skippedPurchases += Math.Max(0, orders.Count() - orderIndex);
                worldIndex++;
                log.Add(AutomationLogLevel.Warning, $"SKIPPED WORLD {world}: {reason}");
            }
        }
        orderIndex = 0;
        TravelToCurrentWorld();
    }

    private void CompleteStockHuntScan()
    {
        if (priorityShopping && aimedTrip)
        {
            FinishPriorityScouting(surveyTrip ? "Survey compared." : "Targeted trip compared.");
            return;
        }
        if (priorityShopping)
        {
            configuration.Current.PriorityNextWorld = string.Empty;
            configuration.Current.PriorityNextItem = 0;
            configuration.Current.PriorityScoutRoute.Clear();
            configuration.Save();
            FinishPriorityScouting("Priority circuit compared. The next circuit starts from the top of the route.");
            return;
        }
        stockHuntScanning = false;
        market.CloseMarketBoard();
        var markets = stockHuntRules.Select(rule => new ProcurementMarketItem(
            rule.ItemId,
            rule.ItemName,
            stockHuntListings
                .Where(x => x.ItemId == rule.ItemId)
                .DistinctBy(x => (x.WorldName, x.ListingId, x.RetainerId))
                .ToArray(),
            [])).ToArray();
        var config = configuration.Current;
        var freeSaleSlots = repricing.LastKnownFreeSaleSlots ?? 0;
        Plan = planner.BuildLiveMarketPlan(new(
            ShoppingMarkets(markets),
            ShoppingRules(stockHuntRules),
            homeWorld,
            retainerListings.OwnedRetainerIds,
            SpendableGil(),
            PlannedSaleSlots(freeSaleSlots),
            Math.Max(0, (int)market.FreeInventorySlots - config.ProcurementInventoryReserve),
            config.ProcurementMinimumRoiPercent,
            config.ProcurementMinimumProfitPerUnit,
            OwnedStock: CollectOwnedStock(),
            HighQualityOnly: config.BuyHighQualityOnly,
            Portfolio: config.PortfolioGates,
            PortfolioCapacitySlots: PortfolioCapacitySlots(),
            MarketTaxPercent: config.Fees.MarketTaxPercent,
            Economics: Economics,
            NonPreferredGilBudget: NonPreferredSpendableGil(),
            NonPreferredSaleSlots: OrdinaryPurchaseSlots(),
            GoodDealsNeedNoRoom: config.ContinueShoppingWhenStocked));
        LogPortfolioDecisions("LIVE TOUR", Plan);
        detail = Plan.Orders.Count == 0
            ? $"Live tour checked {stockHuntWorlds.Count} worlds; no listing beat the live {homeWorld} resale floor and safety guards."
            : $"Live tour found {Plan.Orders.Count} guarded buy(s), costing {Plan.TotalCost:N0} gil with about {Plan.ExpectedProfit:N0} gil expected profit.";
        log.Add(AutomationLogLevel.Information, detail);
        if (Plan.Orders.Count == 0)
        {
            var homeItems = stockHuntListings
                .Where(x => string.Equals(x.WorldName, homeWorld, StringComparison.OrdinalIgnoreCase) &&
                            x.Quantity > 0 && x.PricePerUnit > 0 &&
                            !retainerListings.OwnedRetainerIds.Contains(x.RetainerId))
                .Select(x => x.ItemId).Distinct().Count();
            routeOutcome = successfulLiveScans == 0
                ? "No purchases: every live item search failed; no usable market data was received."
                : homeItems == 0
                    ? $"No purchases: no usable resale prices were received from {homeWorld}. The purchase plan could not be built."
                    : $"No purchases: no listing passed the resale, profit, budget, and capacity guards. {successfulLiveScans} item search(es) completed; {failedLiveScans} timed out.";
            log.Add(AutomationLogLevel.Warning, routeOutcome);
            ReturnHome();
            return;
        }
        BeginExecution(ProcurementRunMode.AutomaticPurchase);
    }

    private void BeginCurrentOrder()
    {
        if (worldIndex >= worldGroups.Count)
        {
            ReturnHome();
            return;
        }
        var orders = worldGroups[worldIndex].ToArray();
        if (orderIndex >= orders.Length)
        {
            worldIndex++;
            orderIndex = 0;
            TravelToCurrentWorld();
            return;
        }
        while (orderIndex < orders.Length && finishedBargainSweeps.Contains(
                   (WorldName, orders[orderIndex].ItemId, orders[orderIndex].IsHighQuality)))
            orderIndex++;
        if (orderIndex >= orders.Length)
        {
            worldIndex++;
            orderIndex = 0;
            TravelToCurrentWorld();
            return;
        }
        currentOrder = orders[orderIndex];
        if (HasNoRoomFor(currentOrder))
        {
            FinishShopping("Shopping stopped: all available retainer slots are reserved for purchased stock.");
            return;
        }
        if (AwaitsAnswerToLastRequest())
            return;
        // A validated same-item continuation keeps the loaded results. Anything else
        // starts a genuinely new search, so the exclusion set is rebuilt from what is
        // known to be consumed on this world.
        var reuse = reusingListingSession &&
                    market.IsListingSessionReusable(currentOrder.ItemId, ListingSessionMaximumAge);
        reusingListingSession = false;
        currentOrderReusedSession = reuse;
        if (!reuse)
        {
            excludedListingIds.Clear();
            foreach (var (world, listingId) in goneListingIds)
                if (string.Equals(world, WorldName, StringComparison.OrdinalIgnoreCase))
                    excludedListingIds.Add(listingId);
        }
        listingRequestAttempts = 1;
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(reuse ? 250 : 1_200);
        // RequestListings is idempotent for the item already loaded: it keeps the
        // existing session rather than retyping the name and reopening the results.
        if (!market.RequestListings(currentOrder.ItemId))
        {
            nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
            Wait(ProcurementState.WaitingForListings, $"Waiting to request {currentOrder.ItemName}.", ListingSearchSeconds);
            return;
        }
        Wait(ProcurementState.WaitingForListings, reuse
            ? $"Reusing the loaded {currentOrder.ItemName} listings for the next stack."
            : $"Revalidating live prices for {currentOrder.ItemName}.", ListingSearchSeconds);
    }

    private void PollListings()
    {
        if (priorityShopping && !DelayElapsed()) return;
        if (priorityShopping && !stockHuntScanning && comparisonBuyingStarted is { } started &&
            timeProvider.GetUtcNow() - started >= TimeSpan.FromMinutes(20))
        {
            FinishShopping("Compared buying made no purchase progress for 20 minutes; returning to list stock and collect sales.");
            return;
        }
        if (currentOrder is { } planned && RuledOut(planned) is { } reason)
        {
            SkipCurrentOrder($"SKIPPED BUY {planned.ItemName}: {reason}");
            return;
        }
        if (!configuration.Current.AllowAutomaticPurchases)
        {
            FinishShopping("Automatic purchases were disarmed; the route stopped before submitting another purchase.");
            return;
        }
        if (!IsOnWorld(WorldName) || !market.IsMarketBoardOpen || lifestream.IsBusy)
        {
            SkipBuyingWorld("the world or its Market Board changed before the purchase could be checked.");
            return;
        }
        if (currentOrder is null)
        {
            if (!DelayElapsed())
                return;
            BeginCurrentOrder();
            return;
        }
        // RuledOut has just made sure there is one.
        var rule = RuleFor(currentOrder)!;
        currentOrder = currentOrder with
        {
            MaximumAcceptableUnitPrice = rule.MaximumUnitPrice > 0
                ? Math.Min(currentOrder.MaximumAcceptableUnitPrice, rule.MaximumUnitPrice)
                : currentOrder.MaximumAcceptableUnitPrice,
            Quantity = Math.Min(currentOrder.Quantity, (uint)Math.Max(1, rule.TargetStackSize)),
        };
        if (!market.AreListingsReady(currentOrder.ItemId))
        {
            if (market.SearchStatus is { } searchStatus) detail = searchStatus;
            if (ListingWaitExpired(currentOrder.ItemId))
            {
                if (RetryListingRequest(currentOrder.ItemName))
                    return;
                market.ResetListingRequest();
                if (priorityShopping)
                {
                    scoutObservedAt.Remove((WorldName, currentOrder.ItemId));
                    scoutListings.RemoveAll(x => x.WorldName == WorldName && x.ItemId == currentOrder.ItemId);
                }
                if (++unansweredSearches >= DeadBoardLimit)
                {
                    SkipBuyingWorld($"its Market Board has not answered for {unansweredSearches} searches in a row.");
                    return;
                }
                SkipCurrentOrder($"SKIPPED BUY {currentOrder.ItemName}: the live market request timed out.");
                return;
            }
            if (DelayElapsed())
            {
                market.RequestListings(currentOrder.ItemId);
                nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
            }
            return;
        }
        unansweredSearches = 0;
        if (priorityShopping && !stockHuntScanning)
        {
            // Refresh remembered offers on a buying revisit too. A sold or repriced
            // winner must not keep winning the next trip from yesterday's cache, and nor
            // must a stack we just bought that the client still shows.
            scoutListings.RemoveAll(x => x.WorldName == WorldName && x.ItemId == currentOrder.ItemId);
            var revisited = market.ReadLiveListings(currentOrder.ItemId)
                .Where(x => !goneListingIds.Contains((WorldName, x.ListingId)) && !excludedListingIds.Contains(x.ListingId))
                .Select(x => new ProcurementMarketListing(
                    x.ItemId, x.ListingId, x.RetainerId, WorldName, 0, x.PricePerUnit, x.Quantity, x.IsHighQuality)).ToArray();
            scoutListings.AddRange(revisited);
            // Stamp when the response was actually observed on the network. Reading
            // the same cached rows again during a batch must not make them look
            // freshly scouted and suppress a real revisit later.
            var seenAt = market.ListingsObservedAt(currentOrder.ItemId) ?? timeProvider.GetUtcNow();
            scoutObservedAt[(WorldName, currentOrder.ItemId)] = seenAt;
            RememberLiveRead(currentOrder.ItemId, revisited, atHome: false, boardEmpty: revisited.Length == 0, seenAt);
        }
        if (CanSweepBargains(currentOrder) && !RefreshBargainOrder(rule))
            return;
        if (!market.TrySelectLiveListing(currentOrder, retainerListings.OwnedRetainerIds, excludedListingIds,
                out var live) || live is null)
        {
            // Reused listings may simply be out of date - a stack can sell to someone
            // else between stacks. Pay for one validated refresh before concluding
            // that nothing qualifies, but only one: this must not become a loop.
            if (currentOrderReusedSession)
            {
                currentOrderReusedSession = false;
                market.ResetListingRequest();
                nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
                deadline = nextActionAt.AddSeconds(ListingSearchSeconds);
                detail = $"Refreshing {currentOrder.ItemName} listings once: the loaded results no longer hold a qualifying stack.";
                log.Add(AutomationLogLevel.Information, $"MARKET BATCH REFRESH on {WorldName}: {detail}");
                EndListingSession();
                return;
            }
            // This is the most common skip, so say what the board actually held
            // rather than only that nothing qualified.
            var shown = market.ReadLiveListings(currentOrder.ItemId)
                .Where(x => x.IsHighQuality == currentOrder.IsHighQuality).ToArray();
            // Those bought, refused or passed over before are named in lines of their own.
            var seen = shown.Where(x => !excludedListingIds.Contains(x.ListingId)).OrderBy(x => x.PricePerUnit).ToArray();
            var other = seen.Length < shown.Length ? "other " : string.Empty;
            var cheapest = seen.FirstOrDefault();
            SkipCurrentOrder(
                $"SKIPPED BUY {currentOrder.ItemName}: no {other}live listing matched the plan. " +
                $"Wanted up to {currentOrder.MaximumAcceptableUnitPrice:N0} gil each for at most " +
                $"{currentOrder.Quantity} unit(s); the board showed {seen.Length} {other}matching-quality listing(s)" +
                (cheapest is null
                    ? "."
                    : $", cheapest {cheapest.PricePerUnit:N0} gil x{cheapest.Quantity}."));
            return;
        }

        var totalCost = GetPurchaseCost(live);
        // Validate the returned candidate independently of the UI adapter.
        if (live.ItemId != currentOrder.ItemId || live.IsHighQuality != currentOrder.IsHighQuality ||
            live.Quantity == 0 || live.Quantity > currentOrder.Quantity || live.PricePerUnit == 0 ||
            live.PricePerUnit > currentOrder.MaximumAcceptableUnitPrice || retainerListings.OwnedRetainerIds.Contains(live.RetainerId) ||
            goneListingIds.Contains((WorldName, live.ListingId)))
        {
            SkipCurrentOrder($"SKIPPED BUY {currentOrder.ItemName}: the selected live listing failed validation.");
            return;
        }
        var ownedUnits = (ulong)CollectOwnedStock().Where(x => x.ItemId == live.ItemId &&
            x.IsHighQuality == live.IsHighQuality).Sum(x => (long)x.Quantity);
        var expectedNetProceeds = (decimal)configuration.Current.Fees.NetProceeds(currentOrder.TargetSalePrice, live.Quantity);
        var margin = FeeModel.NetRoiPercent((ulong)expectedNetProceeds, totalCost);
        // A lot in place of the planned one may take weeks to sell. Without paying for itself long before,
        // or while some of the item is left, it is not bought, and the next one on the board is looked at.
        var leastProfit = configuration.Current.ProcurementMinimumProfitPerSaleSlot;
        var policy = PolicyFor(currentOrder);
        var longLot = PortfolioPolicy.LongLotOf(policy, rule, currentOrder, live.Quantity, totalCost, expectedNetProceeds, leastProfit);
        if (longLot is { } tooLong && !tooLong.MayBeBought(ownedUnits, policy.AllStockKnown))
        {
            PassOver(currentOrder, live, $"it {tooLong.WhyNot(ownedUnits, policy.AllStockKnown)}");
            return;
        }
        if (WhyNoMore(currentOrder, live.Quantity, margin, ownedUnits) is { } full)
        {
            SkipCurrentOrder($"SKIPPED BUY {currentOrder.ItemName}: {full}");
            return;
        }
        if (expectedNetProceeds < totalCost * (1m + RequiredPurchaseRoi(currentOrder) / 100m) ||
            expectedNetProceeds - totalCost < (decimal)configuration.Current.ProcurementMinimumProfitPerUnit * live.Quantity)
        {
            SkipCurrentOrder($"SKIPPED BUY {currentOrder.ItemName}: the live buyer tax no longer meets the profit guards.");
            return;
        }
        // The planned lot may be gone and a smaller one in its place. It still takes a trip to
        // the retainer and a sale of its own, so it is held to the same least profit. The next
        // one on the board may be as good as what was planned.
        if (expectedNetProceeds - totalCost < leastProfit)
        {
            PassOver(currentOrder, live,
                $"it would earn {Math.Max(0, expectedNetProceeds - totalCost):N0} gil, and a lot has to earn {leastProfit:N0}");
            return;
        }
        if (HasNoRoomFor(currentOrder) ||
            market.FreeInventorySlots <= configuration.Current.ProcurementInventoryReserve)
        {
            FinishShopping("Resale capacity or the inventory reserve was reached; returning home to list stock.");
            return;
        }
        if (totalCost > SpendableGil() || totalCost > market.Gil)
        {
            // Out of money mid-route: no later world is affordable either, and the
            // only way to get more gil is the retainer pass at the home bell. Go
            // home and collect sale proceeds instead of touring broke.
            if (SpendableGil() == 0)
            {
                FinishShopping(
                    "Out of spendable gil. Returning home to collect retainer sales before shopping again.");
                return;
            }
            SkipCurrentOrder($"SKIPPED BUY {currentOrder.ItemName}: budget or gil balance changed.");
            return;
        }
        // The comparison held all its purchases to this allowance at once, at the prices they
        // are bought at. Asking again would count what a sweep has bought in the meantime
        // against purchases that were chosen before it.
        var gilPerDay = PortfolioPolicy.MarginalGilPerDay((uint)Math.Clamp(expectedNetProceeds - totalCost, 0m, uint.MaxValue),
            ownedUnits, live.Quantity, currentOrder.OwnSalesPerDay) / ListingSizePolicy.Count(live.Quantity,
            ResaleStockPolicy.ListingQuantity(rule, currentOrder.ItemName, currentOrder.TargetSalePrice));
        // A lot that takes weeks may come along as a really good deal. Another one that stands in its place has
        // to be one by itself, or to find room like any other. The equal one may stand right behind it.
        var isGoodLongLot = longLot is { } slow && policy.IsGoodDeal(slow);
        var standsIn = !rule.Steady && PortfolioPolicy.LongLotOf(policy, rule, currentOrder, currentOrder.Quantity,
            currentOrder.CapitalAtRisk, currentOrder.ExpectedNetProceeds, leastProfit) is { } plannedLot && policy.IsGoodDeal(plannedLot);
        if ((!IsBuyingComparedDeals || standsIn) && !IsPreferredStock(currentOrder.ItemId) &&
            !Economics.IsGoodDeal(margin, isGoodLongLot ? decimal.MaxValue : gilPerDay) &&
            (OrdinaryPurchaseSlots() <= 0 ? ProcurementPlannerService.NoListingForOtherGoods(0)
                : totalCost > NonPreferredSpendableGil() ? ProcurementPlannerService.NoGilForOtherGoods : null) is { } limit)
        {
            if (standsIn)
                PassOver(currentOrder, live, limit);
            else
                SkipCurrentOrder($"SKIPPED BUY {currentOrder.ItemName}: {limit}.");
            return;
        }
        if (AwaitsAnswerToLastRequest())
            return;
        TrackPurchase(new()
        {
            ItemId = live.ItemId,
            ItemName = currentOrder.ItemName,
            IsHighQuality = live.IsHighQuality,
            Quantity = live.Quantity,
            UnitPrice = live.PricePerUnit,
            BuyerTax = live.TotalTax,
            World = WorldName,
            ListingId = live.ListingId,
            RetainerId = live.RetainerId,
            TargetSalePrice = currentOrder.TargetSalePrice,
            SalesPerDay = currentOrder.SalesPerDay,
            CaptureShare = currentOrder.CaptureShare,
            Tier = currentOrder.Tier,
            UnitsBefore = market.GetInventoryCount(live.ItemId, live.IsHighQuality),
            GilBefore = market.Gil,
            PositionUnitsBefore = (ulong)HeldUnits(live.ItemId),
            SubmittedAt = timeProvider.GetUtcNow(),
            TripId = tripId,
            CharacterId = characterId?.Invoke() ?? 0,
        });
        pendingPurchaseExpiresAt = DateTimeOffset.MaxValue;
        currentLiveListing = live;
        // Once submission begins, an exception cannot prove that the game did
        // not receive the request. Enter verification before crossing that boundary.
        purchaseConfirmations = 0;
        Wait(ProcurementState.WaitingForPurchase, $"Waiting for {currentOrder.ItemName} to arrive in inventory.", 30);
        if (!market.SubmitPurchase(live))
        {
            TrackPurchase(null);
            SkipCurrentOrder($"SKIPPED BUY {currentOrder.ItemName}: the live purchase request was rejected.");
            return;
        }
    }

    /// <summary>Leave this lot where it is and look at the next one on the board.</summary>
    private void PassOver(ProcurementOrder order, LivePurchaseListing live, string why)
    {
        log.Add(AutomationLogLevel.Information, $"PASSED OVER {order.ItemName} x{live.Quantity} on {WorldName}: {why}.");
        // Kept for the next lot too, whose search starts with a new list.
        goneListingIds.Add((WorldName, live.ListingId));
        excludedListingIds.Add(live.ListingId);
    }

    private void PollPurchase()
    {
        if (currentOrder is null || currentLiveListing is null || pendingPurchase is not { } submitted)
        {
            LeaveUnresolvedPurchase("PURCHASE OUTCOME UNKNOWN: purchase state was lost.");
            return;
        }
        var count = market.GetInventoryCount(submitted.ItemId, submitted.IsHighQuality);
        if (!submitted.HasArrived(count))
        {
            if (market.PurchaseError is > 0 and var error)
            {
                TrackPurchase(null);
                TakeAnotherListing(submitted, error);
                return;
            }
            if (purchaseConfirmations == 0 && market.TryConfirmPurchase(currentOrder.ItemName))
            {
                purchaseConfirmations++;
                deadline = timeProvider.GetUtcNow().AddSeconds(30);
                return;
            }
            if (timeProvider.GetUtcNow() < deadline)
                return;
            ResolveUnconfirmedPurchase(submitted, count);
            return;
        }

        TrackPurchase(null, save: false);
        var actual = RecordConfirmedPurchase(currentOrder, submitted);
        var purchaseCost = submitted.Cost;
        var landedCostPerUnit = (purchaseCost + actual.Quantity - 1) / actual.Quantity;
        var sweep = CanSweepBargains(actual);
        gilSpent += (uint)Math.Min(purchaseCost, uint.MaxValue - gilSpent);
        confirmedPurchases++;
        // Bulk part-stack buys can legitimately take longer than 20 minutes. The
        // watchdog measures stalled progress; home-quote freshness still applies.
        if (priorityShopping) comparisonBuyingStarted = timeProvider.GetUtcNow();
        goneListingIds.Add((WorldName, actual.ListingId));
        // Exclude the consumed row before anything selects again, so a client that
        // keeps showing it cannot resell it to us.
        excludedListingIds.Add(actual.ListingId);
        if (priorityShopping && stockHuntScanning && stockHuntWorldIndex == 0 && homePrices.TryGetValue(actual.ItemId, out var home))
            homePrices[actual.ItemId] = home.Where(x => x.ListingId != actual.ListingId).ToArray();
        scoutListings.RemoveAll(x => x.WorldName == actual.WorldName && x.ListingId == actual.ListingId);
        priceMemory?.Invoke().ForgetListing(WorldName, actual.ItemId, actual.IsHighQuality, actual.ListingId);
        purchasedSlotsByItem[actual.ItemId] = purchasedSlotsByItem.GetValueOrDefault(actual.ItemId) + 1;
        RememberProductiveMarket(actual);

        var now = timeProvider.GetUtcNow();
        var sinceLast = lastConfirmedPurchaseAt is { } previous ? now - previous : (TimeSpan?)null;
        lastConfirmedPurchaseAt = now;
        var reuse = CanReuseListingSession(actual, sweep);
        sessionPurchases++;
        log.Add(AutomationLogLevel.Information,
            $"PURCHASED {actual.ItemName} x{actual.Quantity} on {actual.WorldName} at {actual.PricePerUnit:N0} gil each; " +
            $"buyer tax {currentLiveListing.TotalTax:N0} gil, tracked landed cost {landedCostPerUnit:N0} gil each. " +
            $"Stack {sessionPurchases} of this search" +
            (sinceLast is { } gap ? $", {gap.TotalSeconds:N1}s after the previous one" : string.Empty) +
            (reuse ? "; continuing from the loaded listings." : "; a fresh market request follows."));
        if (!reuse && sessionPurchases > 1)
            EndListingSession(ListingSessionEndReason(actual, sweep));
        AdvanceOrder(repeatBargain: sweep, reuseSession: reuse);
    }

    /// <summary>
    /// Everything that has to be remembered about stock that is now ours, whichever
    /// way it was confirmed: what it cost, the floor that protects that cost, and the
    /// queue that lists it. Uses the buyer tax from the exact listing bought.
    /// </summary>
    private ProcurementOrder RecordConfirmedPurchase(ProcurementOrder order, PendingPurchase bought)
    {
        var config = configuration.Current;
        var buyRule = config.ProcurementRules.FirstOrDefault(x => x.ItemId == bought.ItemId);
        // Only the cost is the item's own. Pricing keeps following the general rule unless
        // the player gave this item one.
        if (!config.PerItemRules.TryGetValue(bought.ItemId, out var position))
            config.PerItemRules[bought.ItemId] = position = new PricingRule { FollowsGeneralRule = true };
        ClaimPositionCosts();
        // Preserve manual floors. The automatic floor is recomputed independently.
        // Unknown old quantities cannot safely justify lowering a legacy basis.
        PositionCostPolicy.RecordPurchase(position, bought.PositionUnitsBefore,
            bought.Quantity, bought.Cost, repricing.LastKnownFreeSaleSlots.HasValue && OwnsPositionCosts, config.Fees);
        var actual = order with
        {
            ListingId = bought.ListingId,
            RetainerId = bought.RetainerId,
            PricePerUnit = bought.UnitPrice,
            Quantity = bought.Quantity,
            LandedCost = bought.Cost,
            ExpectedProfit = (uint)Math.Clamp((decimal)config.Fees.NetProceeds(order.TargetSalePrice, bought.Quantity)
                - bought.Cost, 0m, uint.MaxValue),
            TargetSalePrice = Math.Max(order.TargetSalePrice,
                PositionCostPolicy.MinimumListingPrice(config.GetEffectiveRule(bought.ItemId), config.Fees)),
        };
        // Listed in the size its buyers take, not the size it was bought in.
        var stackSize = buyRule is null ? 99
            : ListingUnits(buyRule, actual.ItemId, actual.IsHighQuality, buyRule.ItemName, actual.TargetSalePrice);
        // Up to the amount to keep, what was in the bags before stays the player's.
        var before = bought.UnitsBefore - (ledger.TryGetPending(bought.ItemId, bought.IsHighQuality, out var waiting) ? waiting!.PendingQuantity : 0L);
        ledger.RecordPurchase(actual, stackSize, buyRule is { Steady: true }
            ? Math.Max(0, buyRule.MaximumSaleSlots - repricing.ListedStock.Where(x => x.ItemId == bought.ItemId).Sum(x => x.SaleSlots)) : null,
            (uint)Math.Clamp(before, 0L, ResaleStockPolicy.BagReserve(buyRule, bought.ItemName, (uint)config.BagListingReservePerItem)));
        unresolvedPurchasesSinceConfirmed = 0;
        // Owned stock just changed, so the next cap check must not use the cache.
        portfolioSummary = null;
        bagCoverAt = DateTimeOffset.MinValue;
        configuration.Save();
        tradeLedger?.Purchased(bought, actual.ExpectedProfit, ExpectedDaysToSell(bought), bought.TripId);
        return actual;
    }

    /// <summary>
    /// A purchase that the bags never confirmed. The wallet settles it: a market
    /// purchase always takes gil, so a wallet and a bag count that both stand exactly
    /// where they stood before the request mean nothing was bought, and the route
    /// carries on without that listing. Anything else is left unresolved.
    ///
    /// Either way its record stays open for two more minutes, so an answer that comes
    /// very late still brings the stack in at what it cost.
    /// </summary>
    private void ResolveUnconfirmedPurchase(PendingPurchase submitted, int inventoryNow)
    {
        var gilNow = market.Gil;
        var waited = $"{purchaseConfirmations} confirmation prompt(s) answered";
        if (configuration.Current.UnattendedRecoveryEnabled &&
            gilNow == submitted.GilBefore && inventoryNow == submitted.UnitsBefore)
        {
            unconfirmedPurchasesThisTrip++;
            unresolvedPurchasesSinceConfirmed++;
            pendingPurchaseReported = true;
            // Never offered again on this trip, whatever the board keeps showing. The
            // per-search exclusions are rebuilt from this set, so it has to go in both.
            goneListingIds.Add((WorldName, submitted.ListingId));
            excludedListingIds.Add(submitted.ListingId);
            var message = $"PURCHASE NOT COMPLETED for {submitted.ItemName} on {WorldName}: no gil left the wallet " +
                $"and nothing reached the bags before the timeout ({waited}), so the request did not go through.";
            EndListingSession("a purchase request went unanswered");
            // Twice on one trip is the purchase window failing, not one listing.
            if (unconfirmedPurchasesThisTrip >= 2)
                FinishShopping($"{message} That is the second one this trip; returning home instead of buying more.");
            else
                SkipCurrentOrder($"{message} Skipping that listing.");
            return;
        }
        var spent = submitted.GilBefore >= gilNow ? submitted.GilBefore - gilNow : 0;
        LeaveUnresolvedPurchase(
            $"PURCHASE OUTCOME UNKNOWN for {submitted.ItemName}: a request was submitted, but inventory did not confirm " +
            $"it before the timeout ({waited}; wallet down {spent:N0} gil, expected {submitted.Cost:N0}).");
    }

    /// <summary>
    /// Stop buying after a purchase whose result cannot be told. Unattended, the
    /// trip ends and the character goes home: nothing more is bought on it, and the
    /// next trip plans from the bags and the wallet as they then are, so the stack
    /// in doubt is counted if it arrived. Otherwise shopping stays stopped until the
    /// user has looked.
    /// </summary>
    private void LeaveUnresolvedPurchase(string reason)
    {
        // Counted towards the limit that TryAutomaticStart enforces once home. The
        // stop is made there, at the bell, where the retainers keep being repriced.
        unresolvedPurchasesSinceConfirmed++;
        if (!configuration.Current.UnattendedRecoveryEnabled || activeRunMode == ProcurementRunMode.None ||
            string.IsNullOrWhiteSpace(homeWorld))
        {
            Halt($"{reason} Procurement stopped to prevent a duplicate buy. Check inventory before restarting.");
            return;
        }
        try
        {
            portfolioSummary = null;
            FinishShopping($"{reason} No more is bought on this trip; returning home. " +
                "The bags and the wallet are counted again before the next one.");
        }
        catch (Exception ex)
        {
            Halt($"{reason} Returning home failed ({ex.Message}). Check inventory before restarting.");
        }
    }

    /// <summary>
    /// Whether an unanswered purchase holds up the next request on this world. Two open ones
    /// could not be told apart in the bags: the late stack of the first would pass for the
    /// second, and the second would then arrive with nobody expecting it, uncounted.
    /// <see cref="WatchPendingPurchase"/> settles it, after two minutes at most; another
    /// world settles it too. If its gil has gone after all, the trip ends.
    /// </summary>
    private bool AwaitsAnswerToLastRequest()
    {
        if (pendingPurchase is not { } open)
            return false;
        if (open.MayBePaid(market.Gil) || open.HasArrived(market.GetInventoryCount(open.ItemId, open.IsHighQuality)))
        {
            LeaveUnresolvedPurchase($"PURCHASE OUTCOME UNKNOWN for {open.ItemName} x{open.Quantity} on {open.World}: " +
                "it went unanswered, and the bags or the wallet have changed since.");
            return true;
        }
        // The order is begun afresh afterwards, so it is judged by the board as it is then.
        currentOrder = null;
        currentLiveListing = null;
        reusingListingSession = false;
        nextActionAt = timeProvider.GetUtcNow().AddSeconds(2);
        State = ProcurementState.WaitingForListings;
        detail = $"Giving the last request ({open.ItemName} x{open.Quantity}) two minutes to be answered before buying more here.";
        return true;
    }

    /// <summary>
    /// Keep looking for a purchase whose answer had not come when the route moved on or
    /// stopped.
    ///
    /// Only ever confirms: the request is never repeated and the route is never
    /// restarted from here. If it does not show up while the character is loaded, it
    /// is reported and dropped, because an old count proves less with every minute.
    /// Once the character stands on another world no answer can come any more, so an
    /// untouched wallet and unchanged bags settle it there and then.
    /// </summary>
    private void WatchPendingPurchase()
    {
        if (pendingPurchase is not { } pending || !playerState.IsLoaded || !retainerListings.IsPlayerInventoryReady)
            return;
        var now = timeProvider.GetUtcNow();
        // Another character's bags and gil say nothing about it, whatever they hold.
        var someoneElse = IsAnotherCharacters(pending);
        if (someoneElse && now - pending.SubmittedAt <= PendingPurchaseMaximumAge)
            return;
        if (pendingPurchaseExpiresAt == DateTimeOffset.MaxValue)
            pendingPurchaseExpiresAt = someoneElse ? now : now + PendingPurchaseWatch;
        var units = market.GetInventoryCount(pending.ItemId, pending.IsHighQuality);
        if (!someoneElse && pending.IsProvenBy(units, market.Gil))
        {
            TrackPurchase(null, save: false);
            // Still on the trip that sent it: it counts against what the trip may spend.
            if (TripStartedAt is not null && pending.TripId == tripId)
            {
                gilSpent += (uint)Math.Min(pending.Cost, uint.MaxValue - gilSpent);
                confirmedPurchases++;
            }
            RecordConfirmedPurchase(new(pending.ItemId, pending.ItemName, pending.ListingId, pending.RetainerId,
                pending.World, 0, pending.UnitPrice, pending.Quantity, pending.IsHighQuality, pending.TargetSalePrice,
                pending.UnitPrice, 0, 1, pending.SalesPerDay, Tier: pending.Tier, CaptureShare: pending.CaptureShare), pending);
            log.Add(AutomationLogLevel.Information,
                $"PURCHASED {pending.ItemName} x{pending.Quantity} on {pending.World} at {pending.UnitPrice:N0} gil each; " +
                "confirmed late. Its cost is tracked, and nothing was bought twice.");
            if (State is ProcurementState.Halted && detail.StartsWith("PURCHASE OUTCOME UNKNOWN", StringComparison.Ordinal))
                detail = $"The {pending.ItemName} purchase did arrive and its cost is recorded. Press Start to resume.";
            return;
        }
        var untouched = !pending.MayBePaid(market.Gil) && !pending.HasArrived(units);
        var elsewhere = pending.World.Length > 0 && CurrentWorldName is { Length: > 0 } at &&
            !at.Equals(pending.World, StringComparison.OrdinalIgnoreCase);
        if (now < pendingPurchaseExpiresAt && !(elsewhere && untouched))
            return;
        // Already reported as not bought, and nothing has shown up since.
        var known = pendingPurchaseReported && untouched;
        TrackPurchase(null);
        if (known)
            return;
        log.Add(AutomationLogLevel.Warning,
            $"PURCHASE NOT CONFIRMED: {pending.ItemName} x{pending.Quantity} for {pending.Cost:N0} gil on {pending.World} never " +
            "showed up. If you do find it in your bags, its cost is not tracked, so check its price before listing it.");
    }

    private bool WaitsForPendingPurchase()
    {
        if (pendingPurchase is not { } pending)
            return false;
        detail = IsAnotherCharacters(pending)
            ? "Another character's last purchase was never answered. Shopping with this one can begin at " +
              $"{(pending.SubmittedAt + PendingPurchaseMaximumAge).LocalDateTime:t}."
            : $"Checking whether the last purchase ({pending.ItemName} x{pending.Quantity}) arrived before shopping again.";
        return true;
    }

    private bool IsAnotherCharacters(PendingPurchase purchase) =>
        purchase.CharacterId != 0 && characterId?.Invoke() is > 0 and var current && current != purchase.CharacterId;

    /// <summary>
    /// The open purchase is in the settings file before its request goes out and until it is
    /// settled. Written only on unloading, it was lost when the game crashed while waiting,
    /// and the stack sat in the bags with nobody knowing what it cost.
    /// </summary>
    /// <param name="save">Off where the very next step writes the settings anyway.</param>
    private void TrackPurchase(PendingPurchase? purchase, bool save = true)
    {
        configuration.Current.UnconfirmedPurchase = pendingPurchase = purchase;
        pendingPurchaseReported = false;
        if (!save || configuration.Save() || purchase is null)
            return;
        // Its request has not been sent and now will not be, so there is nothing to look for.
        configuration.Current.UnconfirmedPurchase = pendingPurchase = null;
        throw new IOException("The settings file cannot be written, and without it a purchase would not be on record. Nothing was bought.");
    }

    /// <summary>Pick up a purchase that was still open when the plugin or the game last closed.</summary>
    private void ResumePendingPurchase()
    {
        if (configuration.Current.UnconfirmedPurchase is not { } saved)
            return;
        if (timeProvider.GetUtcNow() - saved.SubmittedAt <= PendingPurchaseMaximumAge)
        {
            pendingPurchase = saved;
            return;
        }
        TrackPurchase(null);
        log.Add(AutomationLogLevel.Warning,
            $"PURCHASE NOT CONFIRMED: {saved.ItemName} x{saved.Quantity} for {saved.Cost:N0} gil was still open when the " +
            "plugin closed. If it is in your bags, its cost is not tracked, so check its price before listing it.");
    }

    /// <summary>
    /// Note that this world sold us stock at this price. Units accumulate across the
    /// visit so the value of the market, not just the last stack, decides how hard
    /// the next circuit should try to get back here.
    /// </summary>
    private void RememberProductiveMarket(ProcurementOrder actual)
    {
        var key = (WorldName, actual.ItemId, actual.IsHighQuality);
        if (tripBargains.TryGetValue(key, out var existing))
        {
            existing.UnitsBought += actual.Quantity;
            existing.UnitPrice = Math.Max(existing.UnitPrice, actual.PricePerUnit);
            existing.ObservedAt = timeProvider.GetUtcNow();
            return;
        }
        tripBargains[key] = new()
        {
            WorldName = WorldName,
            ItemId = actual.ItemId,
            ItemName = actual.ItemName,
            IsHighQuality = actual.IsHighQuality,
            UnitPrice = actual.PricePerUnit,
            UnitsBought = actual.Quantity,
            ObservedAt = timeProvider.GetUtcNow(),
        };
    }

    /// <summary>Record which limit stopped buying from a specific market.</summary>
    private void MarkBargainStop(uint itemId, bool highQuality, BargainStopReason reason)
    {
        if (tripBargains.TryGetValue((WorldName, itemId, highQuality), out var entry))
            entry.StopReason = reason;
    }

    /// <summary>
    /// Fold this trip's productive markets into the saved memory. A market that was
    /// swept clean is dropped: its listings are gone, and sending the next trip back
    /// would waste the first stop.
    /// </summary>
    private void SaveRememberedBargains()
    {
        var config = configuration.Current;
        if (tripBargains.Count == 0 && config.RememberedBargains.Count == 0)
            return;
        foreach (var entry in tripBargains.Values)
            // A market that already knows why it stopped keeps that reason; the
            // trip-wide one is only a fallback for the rest.
            if (entry.StopReason == BargainStopReason.TripEnded)
                entry.StopReason = tripStopReason;
        var merged = BargainMemoryPolicy.Merge(config.RememberedBargains, tripBargains.Values,
            sweptCleanMarkets.Select(x => (x.World, x.Item, x.Hq)), timeProvider.GetUtcNow(),
            TimeSpan.FromHours(Math.Clamp(config.ScoutKnowledgeMaxAgeHours, 1, 168)));
        var changed = merged.Count != config.RememberedBargains.Count ||
                      merged.Zip(config.RememberedBargains).Any(p =>
                          p.First.WorldName != p.Second.WorldName || p.First.ItemId != p.Second.ItemId ||
                          p.First.UnitsBought != p.Second.UnitsBought);
        config.RememberedBargains = merged;
        tripBargains.Clear();
        sweptCleanMarkets.Clear();
        tripStopReason = BargainStopReason.TripEnded;
        if (!changed)
            return;
        configuration.Save();
        if (merged.Count > 0)
            log.Add(AutomationLogLevel.Information,
                "REMEMBERED for the next trip: " + string.Join("; ", merged.Select(x =>
                    $"{x.ItemName} on {x.WorldName} at {x.UnitPrice:N0} gil ({x.UnitsBought:N0} bought, " +
                    $"stopped on {x.StopReason})")));
    }

    /// <summary>Why a batch stopped reusing its listings, for the log.</summary>
    private string ListingSessionEndReason(ProcurementOrder purchased, bool sweep)
    {
        if (!configuration.Current.AllowAutomaticPurchases) return "Automatic purchases were disarmed.";
        if (!market.IsMarketBoardOpen) return "The market board closed.";
        if (!IsOnWorld(WorldName) || lifestream.IsBusy) return "The world changed.";
        if (sessionPurchases >= MaximumSessionPurchases)
            return $"Reached the {MaximumSessionPurchases}-stack refresh bound for one response.";
        if (!market.IsListingSessionReusable(purchased.ItemId, ListingSessionMaximumAge))
            return "The loaded listings expired or were superseded.";
        return sweep ? "The sweep finished." : "The next order is a different item.";
    }

    /// <summary>
    /// The server refused this listing, nearly always because someone else took it first.
    /// That says nothing about the rest of the board. A sweep used to end here with
    /// dozens of cheap stacks left; now the lost listing is ruled out and the search is
    /// run again for the others, a few times at most.
    /// </summary>
    private void TakeAnotherListing(PendingPurchase refused, uint error)
    {
        var order = currentOrder!;
        goneListingIds.Add((WorldName, refused.ListingId));
        excludedListingIds.Add(refused.ListingId);
        scoutListings.RemoveAll(x => x.WorldName == WorldName && x.ListingId == refused.ListingId);
        priceMemory?.Invoke().ForgetListing(WorldName, refused.ItemId, refused.IsHighQuality, refused.ListingId);
        if (!CanSweepBargains(order) || ++refusedListings > 3)
        {
            SkipCurrentOrder($"SKIPPED BUY {order.ItemName}: server rejected the purchase (error {error}).");
            return;
        }
        log.Add(AutomationLogLevel.Warning,
            $"LISTING LOST {order.ItemName} x{refused.Quantity} on {WorldName}: the server refused it (error {error}). " +
            "Looking for the next one.");
        AdvanceOrder(repeatBargain: true);
    }

    private void SkipCurrentOrder(string message)
    {
        skippedPurchases++;
        log.Add(AutomationLogLevel.Warning, message);
        AdvanceOrder();
    }

    /// <summary>
    /// The resale margin this purchase pins onto the item's pricing rule. It has to
    /// be the same bar the deal was bought against - buying popcorn at a 10% margin
    /// and then refusing to list it under 20% over cost would just park the stack.
    /// </summary>
    private decimal RequiredPurchaseRoi(ProcurementOrder order)
    {
        // The bar the order was planned against is kept as a floor, so a plan built
        // before the settings changed can never buy under a laxer rule than the one
        // now in force.
        var policy = PolicyFor(order);
        var usual = UsualRoiPercent(policy, order);
        // The thinner margin for quick sales is judged on what is held now, not on what was
        // held when the trip was planned.
        if (policy.QuickSaleRoiPercent > 0)
            usual = PortfolioPolicy.RoiPercentFor(policy, usual, PortfolioPolicy.MarginalDaysToClear(
                (ulong)CollectOwnedStock().Where(x => x.ItemId == order.ItemId && x.IsHighQuality == order.IsHighQuality)
                    .Sum(x => (long)x.Quantity), order.Quantity, order.OwnSalesPerDay));
        return Math.Max(order.RequiredRoiPercent, usual);
    }

    /// <summary>
    /// The policy an order is checked under. A fill order was planned under the relaxed bar,
    /// so it is checked under that same bar: the full one would reject at the board exactly
    /// what the planner just approved.
    /// </summary>
    private ProcurementEconomicPolicy PolicyFor(ProcurementOrder order) => order.IsFillOrder
        ? Economics.RelaxedTo(configuration.Current.ProcurementFillRoiPercent) : Economics;

    /// <summary>
    /// The planner's own measure, so a lot cannot land in a different margin band here than
    /// it did during planning.
    /// </summary>
    private decimal UsualRoiPercent(ProcurementEconomicPolicy policy, ProcurementOrder order) =>
        configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == order.ItemId) is { } rule
            ? PortfolioPolicy.UsualRoiPercent(policy, rule, order.SalesPerDay, order.TargetSalePrice, order.Quantity)
            : PortfolioPolicy.RequiredRoiPercent(policy, false, order.SalesPerDay, (ulong)order.TargetSalePrice * Math.Max(1, order.Quantity));

    private bool RetryListingRequest(string itemName)
    {
        if (listingRequestAttempts >= 3)
            return false;
        listingRequestAttempts++;
        market.ResetListingRequest();
        nextActionAt = timeProvider.GetUtcNow().AddSeconds(listingRequestAttempts - 1);
        deadline = nextActionAt.AddSeconds(ListingSearchSeconds);
        detail = $"Retrying the live search for {itemName} on {WorldName} (attempt {listingRequestAttempts}/3). No purchase has been submitted for this order.";
        log.Add(AutomationLogLevel.Warning, detail);
        return true;
    }

    private void AdvanceOrder(bool repeatBargain = false, bool reuseSession = false)
    {
        if (priorityShopping && stockHuntScanning)
        {
            currentOrder = null;
            currentLiveListing = null;
            AdvanceStockHuntRule();
            return;
        }
        if (!reuseSession)
        {
            // The server can leave the just-purchased row in the current proxy until
            // a fresh request. Outside a validated same-item continuation, never
            // submit against a stale listing snapshot.
            market.ResetListingRequest();
            EndListingSession();
        }
        if (!repeatBargain)
        {
            orderIndex++;
            refusedListings = 0;
        }
        currentOrder = null;
        currentLiveListing = null;
        reusingListingSession = reuseSession;
        // A validated same-item continuation has its results in hand already; only
        // a fresh search has to pay the inter-search delay.
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(reuseSession ? 250 : 1_200);
        detail = reuseSession
            ? "Buying the next qualifying stack from the listings already loaded."
            : repeatBargain
                ? "Refreshing this bargain market before buying more qualifying listings."
                : "Waiting before the next live market request.";
        // Reuse the listings state as a throttled handoff; it will call BeginCurrentOrder.
        State = ProcurementState.WaitingForListings;
    }

    /// <summary>
    /// Whether the next purchase may run against the listings already loaded.
    ///
    /// This is an execution-speed decision only. Every buying rule is still applied
    /// per stack by <see cref="PollListings"/>; all this decides is whether the item
    /// name has to be retyped and the whole search repeated in between.
    /// </summary>
    private bool CanReuseListingSession(ProcurementOrder purchased, bool sweep)
    {
        if (stockHuntScanning || !configuration.Current.AllowAutomaticPurchases)
            return false;
        if (!market.IsMarketBoardOpen || !IsOnWorld(WorldName) || lifestream.IsBusy)
            return false;
        // Bounded: a long batch takes a fresh, fully validated response periodically
        // rather than trusting one response indefinitely.
        if (sessionPurchases >= MaximumSessionPurchases)
            return false;
        if (!market.IsListingSessionReusable(purchased.ItemId, ListingSessionMaximumAge))
            return false;
        // A sweep keeps buying the same item; otherwise the next planned order has to
        // be the same item and quality, or its listings are not the ones in hand.
        return sweep || NextOrderMatches(purchased);
    }

    private bool NextOrderMatches(ProcurementOrder purchased)
    {
        if (worldIndex >= worldGroups.Count)
            return false;
        var orders = worldGroups[worldIndex].ToArray();
        var next = orderIndex + 1;
        while (next < orders.Length &&
               finishedBargainSweeps.Contains((WorldName, orders[next].ItemId, orders[next].IsHighQuality)))
            next++;
        return next < orders.Length && orders[next].ItemId == purchased.ItemId &&
               orders[next].IsHighQuality == purchased.IsHighQuality;
    }

    /// <summary>Closes out batch bookkeeping when the loaded listings stop being reused.</summary>
    private void EndListingSession(string? reason = null)
    {
        if (sessionPurchases > 1 && reason is { Length: > 0 })
            log.Add(AutomationLogLevel.Information,
                $"MARKET BATCH END on {WorldName}: {sessionPurchases} stack(s) bought from one search. {reason}");
        sessionPurchases = 0;
        reusingListingSession = false;
        lastConfirmedPurchaseAt = null;
    }

    private static ulong GetPurchaseCost(LivePurchaseListing listing) =>
        (ulong)listing.PricePerUnit * listing.Quantity + listing.TotalTax;

    private void ReturnHome()
    {
        // The single funnel for every way a circuit ends, so the productive markets
        // this trip found are recorded exactly once whatever stopped it.
        SaveRememberedBargains();
        market.CloseMarketBoard();
        if (IsOnWorld(homeWorld))
        {
            Delay(ProcurementState.WaitingAfterHomeArrival, "Preparing to return to the summoning bell.", 3_000);
            return;
        }
        ResetAetheryteWalk();
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
        Wait(ProcurementState.WaitingBeforeHomeTravel, $"Closing market windows before returning to {homeWorld}.", 60);
    }

    private void PollLocalTravel(string objectName, ProcurementState foundState, bool returningHome)
    {
        if (lifestream.IsBusy)
        {
            localTravelObservedBusy = true;
            detail = returningHome
                ? "Lifestream is moving to the home market area."
                : $"Lifestream is moving to {WorldName}'s market area.";
            if (stockHuntScanning && timeProvider.GetUtcNow() >= deadline)
                SkipStockHuntWorld($"LIVE TOUR timed out reaching {WorldName}'s {objectName}; skipping that world.");
            else
                CheckTimeout($"Lifestream did not finish travelling to the market area near {objectName}.");
            return;
        }

        // Always ask Lifestream to perform its complete `/li mb` route first.
        // A Market Board can already be present in the object table while the
        // character is still across the city; treating that as arrival was the
        // reason the route sometimes stopped in Limsa and fell through to vnav.
        if (localTravelAttempts == 0 && timeProvider.GetUtcNow() >= nextActionAt)
        {
            SubmitMarketTravelAttempt(objectName, returningHome);
            return;
        }

        // Give Lifestream time to consume the chat command. Without this grace
        // period the next framework frame could see an already-loaded board in
        // the object table and start vnav before `/li mb` began moving us.
        if (!localTravelObservedBusy && timeProvider.GetUtcNow() < nextActionAt)
        {
            CheckTimeout($"Waiting for '{configuration.Current.MarketBoardTravelCommand}' to begin.");
            return;
        }

        if (market.FindNearest(objectName).HasValue)
        {
            State = foundState;
            detail = $"Found {objectName}; preparing to approach it.";
            deadline = timeProvider.GetUtcNow().AddSeconds(60);
            return;
        }

        if (timeProvider.GetUtcNow() < nextActionAt)
        {
            CheckTimeout($"Could not find {objectName} after travelling to the market area.");
            return;
        }

        if (localTravelAttempts >= 3)
        {
            if (stockHuntScanning)
            {
                SkipStockHuntWorld($"LIVE TOUR could not reach {WorldName}'s {objectName} after 3 attempts; skipping that world.");
                return;
            }
            FailDestination($"Could not reach a {objectName} after 3 Lifestream market-area attempts. " +
                 $"Check that '{configuration.Current.MarketBoardTravelCommand}' works in chat and that Lifestream is enabled.");
            return;
        }

        SubmitMarketTravelAttempt(objectName, returningHome);
    }

    private void SubmitMarketTravelAttempt(string objectName, bool returningHome)
    {
        localTravelObservedBusy = false;
        localTravelAttempts++;
        if (!TryExecuteMarketTravel(returningHome))
        {
            nextActionAt = timeProvider.GetUtcNow().AddSeconds(4);
            detail = $"Lifestream did not accept '{configuration.Current.MarketBoardTravelCommand}' " +
                     $"attempt {localTravelAttempts}/3; waiting to retry.";
            log.Add(AutomationLogLevel.Warning, detail);
            return;
        }

        nextActionAt = timeProvider.GetUtcNow().AddSeconds(12);
        detail = $"Sent '{configuration.Current.MarketBoardTravelCommand}' " +
                 $"(attempt {localTravelAttempts}/3); waiting for {objectName} to load.";
        log.Add(AutomationLogLevel.Information, detail);
    }

    private bool TryExecuteMarketTravel(bool returningHome)
    {
        // The summoning-bell leg can be pointed somewhere quieter than the market
        // hub. Empty keeps the original behaviour of reusing the market command.
        var bell = configuration.Current.SummoningBellTravelCommand.Trim();
        var command = returningHome && !string.IsNullOrWhiteSpace(bell)
            ? bell
            : configuration.Current.MarketBoardTravelCommand.Trim();
        if (string.IsNullOrWhiteSpace(command))
            return false;

        // Send the configured chat command literally. In particular, `/li mb`
        // performs Lifestream's complete local market-board route; invoking its
        // internal ExecuteCommand IPC did not consistently start that route.
        return commandManager.ProcessCommand(command);
    }

    private void FindAndApproach(string objectName, ProcurementState movingState, ProcurementState openedState)
    {
        if (ApproachExpired(objectName) || !DelayElapsed())
            return;
        if (openedState == ProcurementState.WaitingForMarketBoard && market.IsMarketBoardOpen)
        {
            Wait(openedState, "Market Board is already open.", 15);
            return;
        }
        if (openedState == ProcurementState.WaitingForSummoningBell && market.IsMarketBoardOpen)
        {
            market.CloseMarketBoard();
            nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_200);
            return;
        }
        var position = market.FindNearest(objectName);
        if (!position.HasValue)
        {
            if (stockHuntScanning && timeProvider.GetUtcNow() >= deadline)
                SkipStockHuntWorld($"LIVE TOUR could not find {WorldName}'s {objectName}; skipping that world.");
            else
                CheckTimeout($"Could not find a {objectName} before the timeout.");
            return;
        }
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_000);
        var distance = market.DistanceTo(position.Value);
        if (distance <= ClickFrom)
        {
            OpenNearby(objectName, openedState);
            return;
        }
        if (!vnavmesh.IsReady || !vnavmesh.MoveTo(position.Value, 3f))
        {
            if (distance <= ClickReach)
                OpenNearby(objectName, openedState);
            else if (stockHuntScanning && timeProvider.GetUtcNow() >= deadline)
                SkipStockHuntWorld($"LIVE TOUR could not path to {WorldName}'s {objectName}; skipping that world.");
            else
                CheckTimeout("vnavmesh was unavailable or could not create a path.");
            return;
        }
        State = movingState;
        detail = $"Walking to {objectName} with vnavmesh.";
    }

    private void PollApproach(string objectName, ProcurementState openedState)
    {
        if (ApproachExpired(objectName) || !DelayElapsed())
            return;
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(1_000);
        var position = market.FindNearest(objectName);
        // A walk is only cut short close by. Where it has ended by itself no way leads closer.
        if (position.HasValue && market.DistanceTo(position.Value) <= (vnavmesh.IsRunning ? ClickFrom : ClickReach))
        {
            vnavmesh.Stop();
            OpenNearby(objectName, openedState);
            return;
        }
        if (!vnavmesh.IsRunning && position.HasValue)
            vnavmesh.MoveTo(position.Value, 3f);
        if (stockHuntScanning && timeProvider.GetUtcNow() >= deadline)
            SkipStockHuntWorld($"LIVE TOUR timed out walking to {WorldName}'s {objectName}; skipping that world.");
        else
            CheckTimeout($"Timed out walking to {objectName}.");
    }

    private void OpenNearby(string objectName, ProcurementState openedState)
    {
        if (!market.InteractNearest(objectName))
            return;
        openAttempts = 1;
        openAgainAt = timeProvider.GetUtcNow().AddSeconds(4);
        Wait(openedState, $"Opening {objectName}.", 20);
    }

    /// <summary>
    /// The game can take a click on a board or a bell and then do nothing with it. One such click
    /// used to cost a world, and at home every find of the trip. So step closer and click again
    /// before giving up.
    /// </summary>
    private void OpenAgainWhenDue(string objectName)
    {
        var now = timeProvider.GetUtcNow();
        if (now < openAgainAt || now >= deadline || openAttempts >= MaximumOpenAttempts)
            return;
        openAttempts++;
        openAgainAt = now.AddSeconds(4);
        log.Add(AutomationLogLevel.Information, $"The {objectName} has not opened yet; trying again ({openAttempts}/{MaximumOpenAttempts}).");
        if (openAttempts == 2 && market.FindNearest(objectName) is { } position && market.DistanceTo(position) > 3f &&
            vnavmesh.IsReady && vnavmesh.MoveTo(position, 2f))
            return;
        vnavmesh.Stop();
        market.InteractNearest(objectName);
    }

    private void TryAutomaticStart()
    {
        if (IsStartBlocked?.Invoke() == true || !configuration.Current.AllowAutomaticPurchases ||
            !configuration.Current.AutomaticProcurementEnabled || !retainerListings.IsRetainerListOpen ||
            repricing.IsActive || repricing.RequiresManualRestart || !playerState.IsLoaded ||
            WaitsForPendingPurchase())
            return;

        // Purchase after purchase went unconfirmed with none succeeding in between.
        // Another trip will not fix that; stop shopping here, at home, and leave the
        // retainer checks running.
        if (unresolvedPurchasesSinceConfirmed > Math.Max(1, configuration.Current.UnattendedRecoveryAttempts))
        {
            Halt($"SHOPPING STOPPED: {unresolvedPurchasesSinceConfirmed} purchases in a row were never confirmed " +
                 "and none went through in between. Retainer checks carry on. Check the Market Board purchase " +
                 "window in game, then press Start.");
            return;
        }

        // Never buy against the fallback UI target before an actual retainer pass has
        // reported real capacity - but a completed pass reporting zero free slots is
        // still real. AvailablePurchaseSlots decides from there, and it allows a bag
        // buffer, so full retainers keep stocking up for the next sale.
        if (repricing.LastKnownFreeSaleSlots is null ||
            ResaleStockPolicy.SpendableGil(market.Gil, configuration.Current.ProcurementTravelReserve, true, 0) == 0)
            return;
        // Nothing in memory is worth a trip and a full circuit is not due: the scan
        // itself would only conclude that, so it is not spent. A sale, new gil or
        // the next regional scan changes what memory knows.
        var hold = ShoppingWaitReason ?? TargetedTripWaitReason;
        NoteHold(hold ?? (HoldingForResaleStock
            ? $"plenty waits in your bags. Next search for deals at {NextStockedDealHunt.LocalDateTime:t}" : null));
        if (hold is not null)
            return;

        // A stocked portfolio slows hunts rather than disabling them. Keep this
        // ahead of income/capacity triggers so routine collections cannot bypass
        // the cooldown. Open shelves or thin preferred stock lift it immediately.
        if (HoldingForResaleStock)
            return;

        // A completed retainer pass gives us an authoritative free-slot count. Scan
        // immediately when that capacity changes (a listing sold), otherwise use the
        // configured periodic interval while the character remains idle at the bell.
        var slots = PlannedSaleSlots(repricing.LastKnownFreeSaleSlots.Value);
        var newlyAvailableCapacity = slots > lastScannedFreeSaleSlots;
        // Room that has since been filled does not count as already looked at, or the
        // next sale would have to climb back over it before it is noticed.
        lastScannedFreeSaleSlots = Math.Min(lastScannedFreeSaleSlots, slots);
        var incomeArrived = ShoppingBudget > lastScannedBudget;
        // Neither shortcut applies after a trip that bought nothing: more room or more
        // gil does not put anything new on the boards.
        if ((tripsWithoutPurchase > 0 || !newlyAvailableCapacity && !incomeArrived) &&
            timeProvider.GetUtcNow() < nextAutomaticScan)
            return;
        // Holding for shelf space or gil means no trip can result from this scan, so
        // do not spend a regional Universalis pass to reach that conclusion. The
        // capacity and income triggers above still wake it the moment a hold lifts.
        nextAutomaticScan = timeProvider.GetUtcNow() + ShoppingInterval;
        manualTripRequested = false;
        StartScan(ProcurementRunMode.AutomaticPurchase);
    }

    // Why the last look for a trip ended without one, for the session log. The reasons carry
    // figures that move with every sale, so only a different reason gets a new line.
    private string? notedHold;
    private string notedHoldKind = string.Empty;

    private void NoteHold(string? hold)
    {
        if (hold == notedHold)
            return;
        notedHold = hold;
        var kind = string.Concat((hold ?? string.Empty).Where(char.IsLetter));
        if (kind == notedHoldKind)
            return;
        notedHoldKind = kind;
        if (hold is not null)
            log.Add(AutomationLogLevel.Information, $"NO TRIP YET: {hold.TrimEnd('.')}.");
    }

    private bool ShouldScoutRule(ProcurementRule rule) =>
        configuration.Current.ContinueShoppingWhenStocked || IsBelowStockThreshold(rule);

    // Count only the qualities a rule actually trades, so a normal-quality food or
    // potion is not judged by an HQ stock level it will never have.
    private bool IsBelowStockThreshold(ProcurementRule rule)
    {
        var held = 0;
        foreach (var quality in new[] { false, true })
            if (ResaleStockPolicy.BuyableQuality(rule, quality, configuration.Current.BuyHighQualityOnly))
                held += market.GetInventoryCount(rule.ItemId, quality);
        return held < configuration.Current.LiveWorldStockThresholdPerItem;
    }

    private bool IsOnWorld(string world)
    {
        if (!playerState.IsLoaded || string.IsNullOrWhiteSpace(world))
            return false;

        try
        {
            return string.Equals(playerState.CurrentWorld.Value.Name.ToString(), world,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            // RowRef.Value is temporarily unavailable while cross-DC travel is
            // loading. Treat that as "not arrived yet" and keep polling.
            return false;
        }
    }

    private bool TryGetHomeWorld(out string world)
    {
        world = string.Empty;
        if (!playerState.IsLoaded)
            return false;

        try
        {
            world = playerState.HomeWorld.Value.Name.ToString();
            return !string.IsNullOrWhiteSpace(world);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void Complete(string message)
    {
        ownsRetainerPause = goingHomeOnly = false;
        activeRunMode = ProcurementRunMode.None;
        taskbarAttention.StopFlashing();
        State = ProcurementState.Completed;
        detail = message;
        stopsAwayFromHome = 0;
        lastDealHuntAt = timeProvider.GetUtcNow();
        log.Add(AutomationLogLevel.Information, message);
        EndTripRecord(message);
        nextAutomaticScan = timeProvider.GetUtcNow() + ShoppingInterval;
    }

    private void Wait(ProcurementState state, string message, int seconds)
    {
        State = state;
        detail = message;
        deadline = timeProvider.GetUtcNow().AddSeconds(seconds);
    }

    private void Delay(ProcurementState state, string message, int milliseconds)
    {
        State = state;
        detail = message;
        nextActionAt = timeProvider.GetUtcNow().AddMilliseconds(milliseconds);
        deadline = nextActionAt.AddSeconds(60);
    }

    private bool ApproachExpired(string objectName)
    {
        if (timeProvider.GetUtcNow() < deadline)
            return false;
        if (stockHuntScanning)
            SkipStockHuntWorld($"LIVE TOUR timed out approaching or interacting with {WorldName}'s {objectName}.");
        else
            FailDestination($"Timed out approaching or interacting with {objectName}.");
        return true;
    }

    private void CheckTimeout(string message)
    {
        if (timeProvider.GetUtcNow() >= deadline)
            FailDestination(message);
    }

    private int AvailablePurchaseSlots() => PlannedSaleSlots(repricing.LastKnownFreeSaleSlots ?? 0);

    // A comparison has already held its purchases to the listings of the trip, and let really good
    // deals past them. Asked again at the board, those were turned down.
    private bool HasNoRoomFor(ProcurementOrder order) =>
        !IsBuyingComparedDeals && !CanSweepBargains(order) && AvailablePurchaseSlots() == 0;

    // With reinvestment on, the wallet itself is the budget - the point is to
    // compound sales into the next trip - and the per-trip cap only applies when
    // the user turns reinvestment off. The travel reserve is always withheld so a
    // purchase cannot strand the character without teleport fare. What a comparison chose
    // is already held to the share of ordinary goods, which really good deals may pass.
    private uint SpendableGil(bool newTrip = false) => IsBuyingComparedDeals || configuration.Current.ProcurementRules.Any(x =>
        x.Enabled && x.ItemId != 0 && x.PreferredStock && !x.LiquidateOnly)
        ? ResaleStockPolicy.SpendableGil(market.Gil, configuration.Current.ProcurementTravelReserve,
            configuration.Current.ReinvestAvailableGil, configuration.Current.ProcurementBudget, newTrip ? 0 : gilSpent)
        : NonPreferredSpendableGil(newTrip);

    /// <summary>
    /// The most steady goods may take on the next trip. A trip waits for a set amount of gil, so
    /// having less than that right now says nothing about it.
    /// </summary>
    public decimal SteadyGilForATrip => SteadyGoodsPolicy.GilLeft(
        Math.Max(SpendableGil(newTrip: true), TripMinimumGil), configuration.Current.PortfolioGates);

    private uint NonPreferredSpendableGil(bool newTrip = false)
    {
        var config = configuration.Current;
        var available = ResaleStockPolicy.SpendableGil(market.Gil, config.ProcurementTravelReserve,
            config.ReinvestAvailableGil, config.ProcurementBudget, newTrip ? 0 : gilSpent);
        // Empty shelves come first. Whatever is in the bags may fill them, food and potions included.
        if (Math.Min(FreeSaleSlots, TargetSaleSlots) > ListableBagSlots)
            return available;

        // The cap exists to stop a bag full of low-value stock being re-bought trip after trip.
        // Preferred food and potions are the portfolio rather than the hoard, and slow goods are
        // paid out of an allowance of their own.
        var wallet = ResaleStockPolicy.SpendableGil(market.Gil, config.ProcurementTravelReserve, true, 0);
        var bufferCost = CollectBagStock().Where(x => !IsPreferredStock(x.ItemId) && !IsSteady(x.ItemId)).Aggregate(0UL, (cost, item) => cost +
            (ulong)item.Quantity * config.GetEffectiveRule(item.ItemId).CostBasis);
        return Math.Min(available, ResaleStockPolicy.BufferSpendableGil(wallet, bufferCost, config.ProcurementBufferGilPercent));
    }

    /// <summary>
    /// The curated food and potions, plus anything discovery pinned alongside them.
    /// This is the stock the portfolio is built on, so it leads every scan, is
    /// re-read on every world and is exempt from the buffer spending cap.
    /// </summary>
    private bool IsPreferredStock(uint itemId) => configuration.Current.ProcurementRules
        .Any(x => x.ItemId == itemId && x.Enabled && x.PreferredStock && !x.LiquidateOnly);

    /// <summary>
    /// Priced on every world of the circuit: the preferred stock plus anything
    /// flagged for sniping, such as the rare dyes. This only decides what gets
    /// looked at - tiering and the spending cap still follow PreferredStock alone.
    /// </summary>
    private bool IsAlwaysScouted(uint itemId) => configuration.Current.ProcurementRules
        .Any(x => x.ItemId == itemId && (x.PreferredStock || x.AlwaysScout) && !x.LiquidateOnly);

    // Stock the planner must count against its per-item limits: stacks already
    // listed on the retainers plus everything held in the bags. Without this a
    // cheap item is re-bought every trip until it crowds out everything else.
    // Each holding also carries its portfolio tier, so what is already listed
    // counts toward the preferred target and against the opportunistic cap.
    private IReadOnlyList<StockExposure> CollectOwnedStock() =>
        repricing.ListedStock.Concat(CollectBagStock()).Select(WithPortfolioTier).ToArray();

    /// <summary>
    /// Bring tracked position costs back in line with what is actually held.
    ///
    /// The cost basis exists to stop the bot underselling capital it has already
    /// committed. Once that capital has left - the stack sold, or was removed - the
    /// basis is protecting nothing, and leaving it in place is exactly the ratchet
    /// that strands a healthy line at an unsellable floor. Units that are no longer
    /// held are retired from the basis, and a position that has emptied clears it
    /// entirely so the next purchase rebases the item.
    ///
    /// Only run against a complete, verified picture of the retainers: a partial
    /// pass would look like stock that had sold and would drop a live floor.
    /// </summary>
    private void ReconcilePositionCosts(bool slowGoodsOnly = false)
    {
        var config = configuration.Current;
        // Bags that have not loaded, or another character's, look like sold stock.
        if (!repricing.LastKnownFreeSaleSlots.HasValue || !config.ProcessAllRetainers ||
            !retainerListings.IsPlayerInventoryReady || !OwnsPositionCosts)
            return;
        ClaimPositionCosts();
        var held = CollectHeldUnits();
        var changed = false;
        foreach (var (itemId, rule) in config.PerItemRules)
        {
            var tracked = rule.CostBasisUnits;
            if (tracked == 0 || slowGoodsOnly && !config.ProcurementRules.Any(x => x.ItemId == itemId && x.Steady))
                continue;
            var units = (ulong)held.GetValueOrDefault(itemId);
            if (units >= tracked)
                continue;
            PositionCostPolicy.RecordSale(rule, (uint)(tracked - units));
            changed = true;
            if (rule.CostBasisUnits == 0)
            {
                // The stuck-stock clock belonged to the stock that just left.
                config.BelowCostSince.Remove(Configuration.QualityKey(itemId, true));
                config.BelowCostSince.Remove(Configuration.QualityKey(itemId, false));
                log.Add(AutomationLogLevel.Information,
                    $"COST BASIS CLEARED for item {itemId}: the position sold out, so the next purchase " +
                    "sets a fresh basis instead of inheriting the old one.");
            }
        }
        foreach (var key in config.TakingTheLoss.Keys.Where(x => held.GetValueOrDefault(Configuration.ItemOf(x)) == 0).ToArray())
        {
            config.TakingTheLoss.Remove(key);
            changed = true;
            log.Add(AutomationLogLevel.Information,
                $"LOSS TAKEN on item {Configuration.ItemOf(key)}: none of it is left, so it may be bought again when it pays.");
        }
        if (changed)
            configuration.Save();
    }

    // Of steady goods only what was bought is ever sold. That cannot be told for another character
    // than the one whose purchases are on record, nor without knowing what every retainer has listed.
    private bool TellsBoughtFromFound => OwnsPositionCosts && configuration.Current.ProcessAllRetainers;

    private bool MayBuy(ProcurementRule rule) => configuration.Current.MayBuy(rule, timeProvider.GetUtcNow()) &&
        (!rule.Steady || TellsBoughtFromFound);

    /// <summary>Whether any of an item is listed, waits to be, or was bought and is not known to be gone.</summary>
    public bool Holds(uint itemId) =>
        configuration.Current.PerItemRules.TryGetValue(itemId, out var rule) && rule?.CostBasisUnits > 0 ||
        repricing.ListedStock.Any(x => x.ItemId == itemId) ||
        ledger.Snapshot().Any(x => x.ItemId == itemId && x.PendingQuantity > 0);

    /// <summary>
    /// Units of an item the plugin bought that are in the bags. What the player came by on
    /// another way is theirs, and another character's costs say nothing about these bags.
    /// </summary>
    internal uint BoughtUnitsNotListed(uint itemId)
    {
        if (!TellsBoughtFromFound || !configuration.Current.PerItemRules.TryGetValue(itemId, out var rule) || rule is null)
            return 0;
        var line = configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == itemId);
        var listed = repricing.ListedStock.Where(x => x.ItemId == itemId && IsOfTheLine(line, x.IsHighQuality)).Sum(x => (long)x.Quantity);
        return (uint)Math.Max(0L, rule.CostBasisUnits - listed);
    }

    /// <summary>
    /// Units of every item held for trade, listed or in the bags, whatever its rule
    /// says now. <see cref="CollectOwnedStock"/> leaves out lines that are switched
    /// off or being sold off, and judging cost by it forgot what that stock had cost
    /// the moment its rule was unticked. Personal reserves are not for sale and stay
    /// out of the traded cost, as they always have.
    /// </summary>
    private Dictionary<uint, long> CollectHeldUnits()
    {
        var config = configuration.Current;
        ProcurementRule? Line(uint itemId) => config.ProcurementRules.FirstOrDefault(x => x.ItemId == itemId);
        var bags = retainerListings.ReadBagListingCandidates()
            .GroupBy(x => (x.ItemId, x.IsHighQuality))
            .Where(x => IsOfTheLine(Line(x.Key.ItemId), x.Key.IsHighQuality))
            .Select(x => (x.Key.ItemId, Quantity: Math.Max(0L, x.Sum(y => (long)y.Quantity) - ResaleStockPolicy.BagReserve(
                Line(x.Key.ItemId), x.First().ItemName, (uint)Math.Max(0, config.BagListingReservePerItem)))));
        return repricing.ListedStock.Where(x => IsOfTheLine(Line(x.ItemId), x.IsHighQuality))
            .Select(x => (x.ItemId, Quantity: (long)x.Quantity)).Concat(bags)
            .GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => x.Sum(y => y.Quantity));
    }

    private long HeldUnits(uint itemId) => CollectHeldUnits().GetValueOrDefault(itemId);

    // The tracked costs are one set for the whole settings file. Another character's
    // empty bags must neither clear them nor pull their average down.
    internal bool OwnsPositionCosts => configuration.Current.PositionCostCharacter == 0 ||
        characterId?.Invoke() is null or 0 || configuration.Current.PositionCostCharacter == characterId();

    /// <summary>
    /// After a lost connection or a logout somebody else may log in. The trip was planned with
    /// the gil, bags and home world of the one before, so it ends there and waits for Start.
    /// What was bought on it is in the other one's bags, and must not be listed out of these.
    /// </summary>
    private void NoticeAnotherCharacter()
    {
        // Zero is a loading screen, and a visit to another data center keeps the number.
        if (characterId?.Invoke() is not (> 0 and var current) || current == playing)
            return;
        var another = playing != 0;
        playing = current;
        if (!another)
            return;
        ledger.Clear();
        Plan = ProcurementPlan.Empty;
        portfolioSummary = null;
        homePrices.Clear();
        homePriceTimes.Clear();
        (priorityDemand, priorityDemandAt) = ([], default);
        // The trip stays open in the books of the one who made it, and is closed there when
        // they are next opened. This one's gil says nothing about what it cost.
        (nextTrip, tripId) = (null, 0);
        if (IsActive || IsWaitingToReturnHome)
            Halt("Another character logged in during the trip, so shopping stopped. Press Start to shop with this one.");
        else if (State == ProcurementState.PlanReady)
            State = ProcurementState.Idle;
    }

    private void ClaimPositionCosts()
    {
        if (configuration.Current.PositionCostCharacter == 0 && characterId?.Invoke() is > 0 and var id)
            configuration.Current.PositionCostCharacter = id;
    }

    /// <summary>
    /// Tier a holding we already own. Profit is sunk on owned stock, so only the
    /// pinned flag, the observed sales rate and the value of the occupied slot
    /// decide. An item with no known market data counts as opportunistic, which is
    /// what makes a retainer full of listed dye block buying more of it.
    /// </summary>
    private StockExposure WithPortfolioTier(StockExposure stock)
    {
        var rule = configuration.Current.ProcurementRules
            .FirstOrDefault(x => x.ItemId == stock.ItemId && x.ItemId != 0);
        // These have listings of their own. Counted by how fast they sell they would use up the
        // few meant for other slow stock, and never their own.
        if (rule?.Steady == true)
            return stock with { Tier = PortfolioTier.Steady };
        var slots = Math.Max(1, stock.SaleSlots);
        var unitPrice = homePrices.TryGetValue(stock.ItemId, out var listings)
            ? HomePriceReference.Summarize(stock.ItemId, string.Empty, stock.IsHighQuality, listings).Reference
            : configuration.Current.GetEffectiveRule(stock.ItemId).CostBasis;
        return stock with
        {
            Tier = PortfolioPolicy.ClassifyHolding(
                rule?.PreferredStock == true && rule.LiquidateOnly != true,
                HomeSalesPerDay(stock.ItemId, stock.IsHighQuality),
                (ulong)unitPrice * stock.Quantity / (ulong)slots),
        };
    }

    /// <summary>
    /// How many sale slots shopping aims to keep filled. With "match my retainers"
    /// on, that is what the last full retainer check counted - twenty a retainer,
    /// however many there are - so a fourth retainer is stocked like the first three
    /// without touching a setting. Until a check has run, or with it off, the fixed
    /// number applies.
    /// </summary>
    public int TargetSaleSlots => configuration.Current.MatchSaleSlotsToRetainers &&
        repricing.LastKnownSaleSlotCapacity is > 0 and var observed
            ? observed
            : configuration.Current.ProcurementTargetSaleSlots;

    /// <summary>
    /// The denominator for the portfolio percentages: the whole trading position,
    /// not one shopping run. Without this a single trip with three free slots would
    /// treat one dye as a third of the portfolio.
    /// </summary>
    private int PortfolioCapacitySlots() => Math.Max(
        TargetSaleSlots,
        (repricing.LastKnownFreeSaleSlots ?? 0) + repricing.ListedStock.Sum(x => x.SaleSlots));

    /// <summary>
    /// What the current portfolio looks like against its targets. Computing this
    /// reads the bags and prices every holding, so it is cached: the dashboard draws
    /// every frame and the purchase guard runs every tick, and neither needs a fresh
    /// bag scan at that rate.
    /// </summary>
    public PortfolioAllocationSummary PortfolioSummary
    {
        get
        {
            var now = timeProvider.GetUtcNow();
            if (portfolioSummary is { } cached && now - portfolioSummaryAt < TimeSpan.FromSeconds(2))
                return cached;
            var owned = PortfolioPolicy.ListingsByTier(CollectOwnedStock());
            portfolioSummaryAt = now;
            return portfolioSummary = PortfolioPolicy.Summarize(
                owned, 0, PortfolioCapacitySlots(), configuration.Current.PortfolioGates);
        }
    }

    /// <summary>The last plan's reasoning, newest first, for the dashboard.</summary>
    public IReadOnlyList<PortfolioDecision> PortfolioDecisions => portfolioDecisions;

    // Explain the allocation in the session log.
    private void LogPortfolioDecisions(string prefix, ProcurementPlan plan)
    {
        var rows = PortfolioDecision.PerItem(plan.DecisionLog);
        portfolioDecisions = rows;
        if (rows.Length == 0)
            return;
        log.Add(AutomationLogLevel.Information, $"{prefix} PORTFOLIO: {plan.Summary}");
        foreach (var row in rows.Take(40))
            log.Add(AutomationLogLevel.Information, $"{prefix} {row}");
    }

    private IReadOnlyList<StockExposure> CollectBagStock()
    {
        var config = configuration.Current;
        // Sale-only dyes, materia and ethers can produce hundreds of small future
        // listings. They occupy real inventory slots but are not the trading
        // buffer and must not reserve every investment opportunity.
        // A steady line that is only sold off any more still takes its listing.
        var rules = config.ProcurementRules.Where(x => x.Enabled && x.ItemId != 0 && (!x.LiquidateOnly || x.Steady))
            .DistinctBy(x => x.ItemId).ToDictionary(x => x.ItemId);
        var pending = ledger.Snapshot().Where(x => x.PendingQuantity > 0 &&
            (rules.ContainsKey(x.ItemId) || (!x.IsBagStock && !config.ProcurementRules.Any(r => r.ItemId == x.ItemId && r.LiquidateOnly))))
            .ToDictionary(x => (x.ItemId, x.IsHighQuality));
        // Scan the four bags once, instead of searching the whole inventory for
        // every seeded dye/materia rule on every controller tick.
        var holdings = retainerListings.ReadBagListingCandidates()
            .Where(x => rules.TryGetValue(x.ItemId, out var rule) &&
                ResaleStockPolicy.BuyableQuality(rule, x.IsHighQuality, config.BuyHighQualityOnly))
            .GroupBy(x => (x.ItemId, x.IsHighQuality))
            .ToDictionary(x => x.Key, x => x.Sum(y => (long)y.Quantity));
        var keys = holdings.Keys.Concat(pending.Keys).Distinct();
        var stock = new List<StockExposure>();
        foreach (var key in keys)
        {
            rules.TryGetValue(key.ItemId, out var rule);
            pending.TryGetValue(key, out var entry);
            var reserve = ResaleStockPolicy.BagReserve(rule, rule?.ItemName ?? entry?.ItemName ?? string.Empty,
                (uint)config.BagListingReservePerItem);
            var held = (uint)Math.Clamp(holdings.GetValueOrDefault(key) - reserve, 0L, uint.MaxValue);
            if (rule?.Steady == true)
                held = Math.Min(held, BoughtUnitsNotListed(key.ItemId));
            // The ledger describes the same inventory, not another pile of stock.
            var quantity = Math.Max(held, entry?.PendingQuantity ?? 0);
            // Counted in retainer listings, which is what this stock can refill, at the
            // size it will really be listed in: twenty units a listing for materia that
            // must reach the least listing value, not the four its buyers take.
            var size = rule is not null
                ? ListingUnits(rule, key.ItemId, key.IsHighQuality, rule.ItemName, KnownUnitPrice(key.ItemId, key.IsHighQuality))
                : Math.Max(1, entry?.TargetStackSize ?? 99);
            var slots = ListingSizePolicy.Count(quantity, size);
            // Cap by what this item may actually occupy on the retainers. A pile of
            // 999 materia is not 50 stacks of trading buffer when its rule allows one
            // sale slot; counting the raw quantity made a full-looking buffer out of
            // a few deep stacks and stopped shopping entirely.
            if (rule is not null && !rule.PreferredStock && rule.MaximumSaleSlots > 0)
                slots = Math.Min(slots, Math.Min(config.ProcurementEmergencyMaximumSlotsPerItem,
                    Math.Max(rule.MaximumSaleSlots, InventoryCoveragePolicy.DemandJustifiedSlots(
                        HomeSalesPerDay(key.ItemId, key.IsHighQuality) *
                        CaptureShareFor(key.ItemId, key.IsHighQuality),
                        SpareStockDays, size, config.ProcurementEmergencyMaximumSlotsPerItem))));
            if (entry is not null && rule?.PreferredStock != true)
                slots = Math.Max(slots, (int)Math.Min(entry.PendingQuantity, (long)entry.MaximumListingSlots - entry.ListingsCreated));
            if (quantity == 0)
                continue;
            var onlyWhole = ResaleStockPolicy.ListsWholeOnly(rule, rule?.ItemName ?? entry?.ItemName ?? string.Empty);
            stock.Add(new(key.ItemId, key.IsHighQuality, quantity, slots) { WholeListings = onlyWhole ? (int)Math.Min(slots, quantity / size) : slots });
        }
        return stock;
    }

    // A pile that lasts longer than a week is not that much spare stock.
    private const decimal SpareStockDays = 7m;

    // Every capacity decision - planning, the pre-purchase guard, and the
    // scheduler's "capacity changed" trigger - must agree on this number.
    // Comparing two different definitions is what made the scheduler rescan
    // Universalis continuously whenever any purchased stock was still unlisted.
    // Beyond the free retainer slots, keep buying a small buffer of stacks that sit
    // in the bags ready to list the moment something sells. Without it, full
    // retainers stop shopping entirely and every sale waits a whole trip to refill.
    private int PlannedSaleSlots(int freeSaleSlots) => Math.Min(
        Math.Max(OrdinaryPurchaseSlots(freeSaleSlots), PreferredDealSlots),
        Math.Max(0, (int)market.FreeInventorySlots - configuration.Current.ProcurementInventoryReserve));

    // Give preferred deals room to reach the planner even when the small general
    // buffer is covered. Existing listed/bag units still count against demand and
    // concentration limits there and at purchase time. Ordinary stock keeps its
    // separate capacity and spending caps; physical bag space remains mandatory.
    private int PreferredDealSlots => configuration.Current.ContinueShoppingWhenStocked &&
        configuration.Current.ProcessAllRetainers && repricing.LastKnownFreeSaleSlots is not null &&
        FreeSaleSlots + repricing.ListedStock.Sum(x => x.SaleSlots) > 0 &&
        configuration.Current.ProcurementRules.Any(x => (x.PreferredStock || x.Steady) && MayBuy(x))
            ? ComfortableStockTarget : 0;

    private int OrdinaryPurchaseSlots(int? freeSaleSlots = null)
    {
        // A slow line usually has one listing up and keeps the rest for after that one. It takes the
        // open slots it goes into, and is no spare stock for any other.
        var stock = CollectBagStock().ToLookup(x => IsSteady(x.ItemId));
        var bags = stock[false].ToArray();
        var free = Math.Max(0, Math.Min(freeSaleSlots ?? FreeSaleSlots, TargetSaleSlots) - ListableSlots(stock[true]));
        // Fill real vacancies first. Buffer shopping gets a separate, smaller
        // budget once bags can cover those vacancies. A deep pile of one item that is
        // already on its most listings covers none of them.
        var ready = ListableSlots(bags);
        if (free > ready)
            return free - ready;
        var held = bags.Sum(x => x.WholeListings);
        if (configuration.Current.ContinueShoppingWhenStocked)
            return Math.Min(Math.Max(0, free + ComfortableStockTarget - held),
                Math.Max(0, (int)market.FreeInventorySlots - configuration.Current.ProcurementInventoryReserve));
        return Math.Max(0, free + configuration.Current.ProcurementBagBufferStacks - held);
    }

    private static IReadOnlyList<ProcurementMarketItem> ShoppingMarkets(IReadOnlyList<ProcurementMarketItem> items) =>
        items.Select(x => x with { Listings = x.Listings.Where(y => ProcurementTravelPolicy.CanShopOnWorld(y.WorldName)).ToArray() }).ToArray();

    // Congestion clusters - a whole data center can be busy at prime time - so a run
    // of unreachable worlds is normal and the circuit keeps going. Six in a row is
    // not a busy evening: world travel itself is unavailable, and nothing later in
    // the circuit will fare any better.
    private const int UnreachableWorldLimit = 6;

    /// <summary>
    /// Stops a tour that keeps arriving somewhere and reading nothing, which means
    /// the market-search path is broken rather than a destination being busy. A
    /// world that could not be reached at all goes through
    /// <see cref="SkipUnreachableWorld"/> and never reaches this counter.
    /// </summary>
    private bool StopUnproductiveTour()
    {
        if (consecutiveFailedWorlds < 2)
            return false;
        const string stop = "Live tour stopped: two consecutive worlds were reached but returned no completed item searches. Check the market-search log before restarting.";
        // Whatever the circuit already priced on other worlds is still worth acting
        // on. Going straight home threw away up to an hour and a half of live
        // observations; end the way a checkpoint does instead, as the
        // unreachable-world limit already did.
        if (priorityShopping && stockHuntScanning && !priorityRefreshingHome &&
            scoutListings.Any(x => !x.WorldName.Equals(homeWorld, StringComparison.OrdinalIgnoreCase)))
        {
            log.Add(AutomationLogLevel.Warning, stop);
            FinishPriorityScouting(
                $"Stopped early after two unreadable worlds; comparing the {scoutListings.Count} listing(s) already observed.");
            return true;
        }
        FinishShopping(stop);
        return true;
    }

    private void FinishShopping(string reason)
    {
        log.Add(AutomationLogLevel.Warning, reason);
        routeOutcome = reason;
        // Why buying stopped decides how hard the next trip tries to come back. An
        // empty wallet or a full bag leaves the cheap listings sitting there.
        if (reason.Contains("spendable gil", StringComparison.OrdinalIgnoreCase))
            tripStopReason = BargainStopReason.OutOfGil;
        else if (reason.Contains("capacity", StringComparison.OrdinalIgnoreCase) ||
                 reason.Contains("inventory reserve", StringComparison.OrdinalIgnoreCase))
            tripStopReason = BargainStopReason.OutOfSpace;
        stockHuntScanning = false;
        lifestream.Abort();
        vnavmesh.Stop();
        currentOrder = null;
        currentLiveListing = null;
        ReturnHome();
    }

    private void FailDestination(string reason)
    {
        if (stockHuntScanning)
        {
            SkipStockHuntWorld(reason);
            return;
        }
        if (activeRunMode != ProcurementRunMode.None && State is
            ProcurementState.WaitingBeforeWorldTravel or ProcurementState.WaitingForWorld or
            ProcurementState.WaitingAfterWorldArrival or ProcurementState.WaitingForMarketBoardTravel or
            ProcurementState.FindingMarketBoard or ProcurementState.MovingToMarketBoard or ProcurementState.WaitingForMarketBoard)
        {
            SkipBuyingWorld(reason);
            return;
        }
        HaltForRetry(reason);
    }

    // A stopped route otherwise stays stopped for the rest of the session, so a
    // single passing failure silently ends unattended shopping. Once the retry
    // delay has passed and the character is parked at a summoning bell again,
    // return to Idle and let the scheduler decide whether to run.
    private void TryResumeAfterStop()
    {
        if (timeProvider.GetUtcNow() < resumeStoppedRouteAt || lifestream.IsBusy ||
            !playerState.IsLoaded)
            return;
        // Finishing the way home completes a trip that was already under way, whether
        // the scheduler or the user sent it. A stop pressed by the user never gets here.
        if (retryReturnHome && (configuration.Current.AutomaticProcurementEnabled || manualTripRequested))
        {
            if (IsStartBlocked?.Invoke() == true)
                return;
            retryReturnHome = false;
            resumeStoppedRouteAt = DateTimeOffset.MaxValue;
            activeRunMode = ProcurementRunMode.AutomaticPurchase;
            ReturnHome();
            return;
        }
        if (!retainerListings.IsRetainerListOpen)
            return;
        if (IsStartBlocked?.Invoke() == true)
            return;
        resumeStoppedRouteAt = DateTimeOffset.MaxValue;
        State = ProcurementState.Idle;
        detail = "Ready to retry procurement after the previous stop.";
        log.Add(AutomationLogLevel.Information, detail);
        if (ownsRetainerPause && configuration.Current.AutomationEnabled && configuration.Current.AutomaticProcurementEnabled)
        {
            ownsRetainerPause = false;
            repricing.StartNow();
        }
    }

    private bool DelayElapsed() => timeProvider.GetUtcNow() >= nextActionAt;

    public void Dispose()
    {
        framework.Update -= OnFrameworkUpdate;
        // An open purchase is in the settings already; the next start looks for it.
        cancellation?.Cancel();
        cancellation?.Dispose();
        cancellation = null;
        if (activeRunMode != ProcurementRunMode.None)
            lifestream.Abort();
        vnavmesh.Stop();
        taskbarAttention.StopFlashing();
        SaveRememberedBargains();
        EndTripRecord("Cut off: the plugin was closed during the trip.");
    }
}
