using System.Runtime.Serialization;
using Dalamud.Configuration;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 50;

    /// <summary>What the last update of the settings changed that the player may notice, for the log. Not saved.</summary>
    internal List<string> UpgradeNotes { get; } = [];

    public bool AutomationEnabled { get; set; }
    public bool ProcessAllRetainers { get; set; } = true;
    public bool RepeatBellRuns { get; set; }
    // Two minutes between retainer passes: an undercut pass about every 4.5 minutes.
    public int RepeatMinimumMinutes { get; set; } = 2;
    public int RepeatMaximumMinutes { get; set; } = 2;
    public bool AllowAutomaticWrites { get; set; }
    public bool OpenDashboardOnRetainer { get; set; } = true;
    public int MinimumDelayMs { get; set; } = 250;
    public int MaximumDelayMs { get; set; } = 450;
    public int MarketRequestTimeoutSeconds { get; set; } = 6;
    public int MarketRequestCooldownMs { get; set; } = 3000;
    public int MarketRequestRetryCount { get; set; } = 2;
    public int MarketRetryBackoffMs { get; set; } = 1200;
    public int MaximumUpdatesPerSession { get; set; } = 200;
    public bool AutomaticallyCollectRetainerGil { get; set; } = true;
    public bool AutomaticProcurementEnabled { get; set; }
    public bool AllowAutomaticPurchases { get; set; }
    public bool AllowAutomaticListing { get; set; }
    public bool AutomaticCuratedBagListingEnabled { get; set; } = true;
    public int BagListingReservePerItem { get; set; } = 100;
    public int ProcurementIntervalMinutes { get; set; } = 10;
    public uint ProcurementBudget { get; set; } = 5_000_000;
    public bool ReinvestAvailableGil { get; set; } = true;
    public bool BuyHighQualityOnly { get; set; } = true;
    public int ProcurementBagBufferStacks { get; set; } = 5;
    // Stock health is value as well as spread: a bag full of cheap dye meets the
    // stack target without being worth anything to sell.
    public uint ProcurementBufferValueTarget { get; set; } = 1_000_000;
    // Filling a sale slot is not the objective; holding a good portfolio is. The
    // lower fill margin only ever applies to preferred and high-liquidity stock.
    // At the standard bar the thinner-margin top-up never runs: the margin floors
    // chosen on 2026-11-01 are floors, not starting points.
    public decimal ProcurementFillRoiPercent { get; set; } = 25m;
    /// <summary>
    /// The margin required on preferred stock that is both fast-moving and valuable -
    /// popcorn, potages, raid gemdraughts. These are back out of the bags within a
    /// day or two, so the return comes from turning the gil over repeatedly rather
    /// than from the size of each flip, and holding out for a fat margin on them
    /// mostly leaves millions of gil idle.
    /// </summary>
    public decimal ProcurementFastMoverRoiPercent { get; set; } = 20m;

    // --- Demand-based inventory sizing -------------------------------------------
    // How much stock to hold, measured in days of each market's own observed sales.
    // This is what lets an exceptional high-volume line absorb real capital while
    // stopping a slow line from accumulating dead inventory, whatever its ROI.
    // This much is bought at the usual margin. It was a week, whatever the margin: every
    // million of gil then went into more popcorn at a fifth of profit, four thousand of it.
    public decimal ProcurementPreferredCoverageDays { get; set; } = 1.5m;
    public decimal ProcurementSecondaryCoverageDays { get; set; } = 1.5m;
    public decimal ProcurementOpportunisticCoverageDays { get; set; } = 0.5m;
    /// <summary>
    /// Points of margin on top of the usual one that buy one more day of stock. The more of
    /// something is held, the better an offer has to be. 0: never more than the days above.
    /// </summary>
    public decimal ProcurementMarginPointsPerDay { get; set; } = 10m;
    /// <summary>The most days of stock to hold, however good the offer.</summary>
    public decimal ProcurementMaximumCoverageDays { get; set; } = InventoryCoveragePolicy.FirstLotMaximumDays;
    // Stacks rarely land exactly on target. Buying is only allowed while holdings are
    // below target and may overshoot by at most this much, so one stack can complete
    // a position but a second cannot pile on top of it.
    public decimal ProcurementCoverageOvershootDays { get; set; } = 1m;

    // --- What counts as a high-volume market -------------------------------------
    // Velocity alone does not earn the thin margin: a cheap item that sells quickly
    // is not the same capital proposition as a two-million-gil stack of raid food.
    public decimal ProcurementHighVolumeMinimumSalesPerDay { get; set; } = 10m;
    public uint ProcurementHighVolumeMinimumValuePerSlot { get; set; } = 150_000;
    // Margin bar for non-preferred high-volume stock, and the deliberately stricter
    // bar for low-value stock, which is welcome as a side profit but not as a
    // destination for capital.
    public decimal ProcurementHighVolumeRoiPercent { get; set; } = 25m;
    public decimal ProcurementLowValueRoiPercent { get; set; } = 35m;
    // Nothing is ever bought below this net return, whatever the other bars say.
    public decimal ProcurementAbsoluteMinimumRoiPercent { get; set; } = 20m;
    // The one exception, and off at zero: the margin accepted on stock that our own sales
    // are expected to clear within this many days. The usual margins pay for the time a
    // price can fall in, and a lot that is gone tomorrow needs less of it.
    public decimal ProcurementQuickSaleRoiPercent { get; set; }
    public decimal ProcurementQuickSaleDays { get; set; } = 1m;
    // Days of demand worth of cheap competing stock the market swallows before it
    // should move our resale anchor or provoke an undercut.
    public decimal ProcurementAnchorAbsorptionDays { get; set; } = 0.5m;
    // Hard concentration limit no amount of demand may exceed, and the most
    // listings one item may hold across the retainers: 15% of 60.
    public int ProcurementEmergencyMaximumSlotsPerItem { get; set; } = 9;
    // The share of each home market's sales our listings are assumed to win until
    // the sale tracker has measured the real one. Holdings are sized on it.
    public decimal ProcurementCaptureSharePercent { get; set; } = 30m;

    /// <summary>
    /// The retainer sale tax the game itself last reported, in percent. Every
    /// margin, ceiling, ROI figure and resale floor is computed from this, so the
    /// numbers follow the real rate rather than an assumed one. Falls back to the
    /// standard 5% until the retainer sell window has actually been read.
    /// </summary>
    public decimal ObservedMarketTaxPercent { get; set; } = 5m;
    // Portfolio shape. Preferred (core) stock should occupy most of the retainers;
    // opportunistic arbitrage is capped so it cannot crowd out capital or slots.
    public decimal PreferredPortfolioTargetPercent { get; set; } = 75m;
    public decimal OpportunisticPortfolioMaximumPercent { get; set; } = 10m;
    // A whole retainer slot is the scarce resource. A deal that cannot clear this
    // much profit is not worth occupying one, however good its ROI percentage is.
    // Per purchased lot. A lot that cannot make this much is not worth buying,
    // whatever its percentage.
    public uint ProcurementMinimumProfitPerSaleSlot { get; set; } = 25_000;
    // Optional external market discovery. Recommendations only: every purchase
    // still needs a fresh live board reading and all existing safety checks.
    // Off by default: it downloads a whole-region dataset and is the only part of
    // the portfolio work that adds runtime behaviour outside the planner, so it
    // stays opt-in until the live market-board search is confirmed healthy.
    public bool MarketDiscoveryEnabled { get; set; }
    public int MarketDiscoveryCacheHours { get; set; } = 24;
    public string MarketDiscoveryRegion { get; set; } = "NA";
    // The plugin's own price memory, refreshed without travelling: every traded
    // line's cheapest listings in each region that is shopped on this interval (a small
    // request per twenty items; a fifth of the bargains are gone within two hours), its
    // home market every half hour, and a sales ranking of the home world once per
    // discovery interval. Intelligence only - it changes where shopping looks first and
    // what the dashboard suggests, never what may be bought.
    public bool MarketScanEnabled { get; set; } = true;
    public int MarketScanIntervalMinutes { get; set; } = 10;
    public int MarketDiscoveryScanHours { get; set; } = 24;
    // Food and medicine are the only lines added without asking. This also lets the scan
    // add other goods in which the buying rules find a trip's worth of profit.
    public bool MarketDiscoveryAnyCategory { get; set; }
    // Lines the scan added and the player removed. They are not proposed again.
    public HashSet<uint> DismissedDiscoveries { get; set; } = [];
    // What one listing of dyes, materia and other goods should be worth. Zero spreads the
    // stock at hand evenly over the sale slots.
    public uint ListingValueGoal { get; set; }
    // The day the current food and potions go out of use, such as an expansion release.
    // Their stock is wound down towards it. Never set by the plugin.
    public DateTime? ConsumableSeasonEnds { get; set; }
    // Read the game's own "has sold" message. Every sale is recorded, and a sold
    // slot brings the next retainer check forward so it is refilled within a minute
    // rather than at the next scheduled pass.
    public bool SaleTrackingEnabled { get; set; } = true;
    public bool RelistAfterSale { get; set; } = true;
    // When the market falls below what stock cost: list at break-even straight away
    // instead of holding an ask nobody pays, and once it has stayed there for the
    // relaxation period, follow it down to a small, bounded loss. Never in a crash.
    public bool ListStuckStockAtBreakEven { get; set; } = true;
    public int StuckStockRelaxAfterHours { get; set; } = 24;
    public decimal StuckStockMaximumLossPercent { get; set; } = 5m;
    /// <summary>
    /// When each item's market was first seen under its cost, per "itemId:H|N".
    /// Kept across restarts because the relaxation period is longer than a session.
    /// </summary>
    public Dictionary<string, DateTimeOffset> BelowCostSince { get; set; } = [];
    /// <summary>
    /// Stock the player chose to be rid of, per "itemId:H|N", and since when. It is sold for what
    /// the market pays, whatever it cost, and not bought again until none of it is left.
    /// </summary>
    public Dictionary<string, DateTimeOffset> TakingTheLoss { get; set; } = [];
    // Goods that sell only a few times a week, at a price that has held for eight weeks and
    // for several buyers. They are looked up once a day among everything that sells at home.
    // One listing each; together at most this part of a trip's gil and of all listings.
    public bool SteadyGoodsEnabled { get; set; } = true;
    public decimal SteadyGoodsMaximumPercent { get; set; } = 25m;
    // Patch 8.0 arrives on 23 February 2027, and eight weeks of old prices say nothing about
    // the time after it. Nothing slow is bought from this day on, nor materia XI and XII. Null buys on.
    public DateTime? SteadyGoodsBuyUntil { get; set; } = new DateTime(2027, 2, 2);
    // Listings cheaper than they need to be move up to just under the cheapest
    // competitor, capped at this premium over the same quality's recent median sale.
    public bool RaisePricesToMarket { get; set; } = true;
    public decimal RaiseMedianCapPercent { get; set; } = 110m;
    // One circuit covers every away world. Cross-data-center travel is the
    // expensive part of a trip, so a thorough sweep beats four shallow ones; the
    // route still returns early when the bags or the wallet run out.
    public int PriorityWorldsPerTrip { get; set; } = 31;
    public int PriorityMinutesPerTrip { get; set; } = 180;
    // Targeted trips go straight to the few worlds the price memory shows holding
    // stock cheap enough to buy, and are back within about TargetedTripMinutes. A
    // full circuit runs only when memory knows fewer than TargetedTripMinimumWorlds
    // such worlds, and at most once every FullCircuitIntervalHours.
    public bool TargetedTripsEnabled { get; set; } = true;
    public int TargetedTripMinimumWorlds { get; set; } = 3;
    public int TargetedTripMaximumWorlds { get; set; } = 6;
    public int TargetedTripMinutes { get; set; } = 40;
    public int FullCircuitIntervalHours { get; set; } = 6;
    public DateTimeOffset? LastFullCircuitAt { get; set; }
    // Undercutting stands still during a trip, so a scheduled one has to be expected to
    // earn at least this much, on stock the buying rules would then really buy. A trip to
    // a known bargain takes five to ten minutes, in which the retainers would have earned
    // a few thousand gil more.
    public uint TargetedTripMinimumProfit { get; set; } = 25_000;
    /// <summary>What a trip has to earn while the bags can fill every sale slot by themselves.</summary>
    public uint StockedTripMinimumProfit { get; set; } = 100_000;
    // When a circuit is due, only the worlds without a recent price report are read.
    // On, it goes back to reading all of them.
    public bool FullCircuitReadsEveryWorld { get; set; }
    // Data Center Travel between North America and Europe opened on 1 December
    // 2026. When on, the other region's data centers join the full circuit, the
    // targeted trips and the periodic price scans. Travel there goes through
    // Lifestream like any other data center visit; if it will not start, that
    // region is left out for CrossRegionRetryHours and shopping carries on at home.
    public bool CrossRegionShoppingEnabled { get; set; } = true;
    public int CrossRegionRetryHours { get; set; } = 6;
    // Unattended recovery. A closed bell, a stalled menu or an exception stops the
    // loop for the night unless something restarts it; with this on the plugin
    // reopens the bell and resumes by itself, and only stops for good when the
    // same recovery has failed UnattendedRecoveryAttempts times in a row.
    public bool UnattendedRecoveryEnabled { get; set; } = true;
    public int UnattendedRecoveryAttempts { get; set; } = 5;
    // Keep every retainer stocked however many there are: the number of sale slots
    // to fill follows what the last full retainer check counted (20 a retainer)
    // instead of ProcurementTargetSaleSlots, which then only covers the time before
    // the first check. Off, the fixed number is the limit again.
    public bool MatchSaleSlotsToRetainers { get; set; } = true;
    // The same freshness limit applies to reusing a quote and approving a buy.
    public int HomePriceMaxAgeMinutes { get; set; } = 30;
    // The home price is the resale anchor, so it is kept fresh - and a retainer pass
    // re-reads it for free anyway. Away-world observations only decide where to look
    // and what to compare, and those barely move within a day.
    public int ScoutKnowledgeMaxAgeHours { get; set; } = 24;
    // Optional fixed-buffer mode waits for a batch of vacancies. Continuous
    // trading shops with any open shelves and uses a slower cadence when stocked.
    // Zero disables the fixed-mode vacancy hold entirely.
    public int ShoppingTripMinimumFreeSaleSlots { get; set; } = 10;
    // Travelling with pocket change buys one cheap stack and wastes the trip. Hold
    // until there is a real war chest to shop with. Zero disables the hold.
    public uint ShoppingTripMinimumGil { get; set; } = 1_000_000;
    public bool ContinueShoppingWhenStocked { get; set; } = true;
    public decimal ProcurementBufferGilPercent { get; set; } = 20m;
    /// <summary>From this margin on, a lot of any other good may take all the gil there is, not only that part. 0: never.</summary>
    public decimal ProcurementGoodDealRoiPercent { get; set; } = 45m;
    public uint ProcurementTravelReserve { get; set; } = 5_000;
    public decimal ProcurementWeeklySalesSharePercent { get; set; } = 25m;
    public bool DyeRulesSeeded { get; set; }
    public bool MateriaRulesSeeded { get; set; }
    public bool BuyableDyeRulesSeeded { get; set; }
    public bool TomeMaterialRulesSeeded { get; set; }
    // Favorites are otherwise only seeded into an empty rule list, so a default
    // added later never reaches an existing configuration. Backfilled once, so a
    // favorite the user removes on purpose afterwards stays removed.
    public bool FavoriteRulesBackfilled { get; set; }
    // The 2026-11-01 secondary lines (Nachos, Mason's Abrasive, Multifaceted
    // Alchemic) are added once at start, with names from the item sheet.
    public bool SecondaryLinesSeeded { get; set; }
    /// <summary>
    /// Minimums older versions wrote automatically, cleared by the v46 migration and
    /// kept here so the dashboard can put them back. Keyed by item id.
    /// </summary>
    public Dictionary<uint, ClearedMinimum> ClearedLegacyMinimums { get; set; } = [];
    public bool ClearedLegacyMinimumsReported { get; set; }
    public int ProcurementTargetSaleSlots { get; set; } = 60;
    public int ProcurementInventoryReserve { get; set; } = 10;
    public decimal ProcurementMinimumRoiPercent { get; set; } = 25m;
    public uint ProcurementMinimumProfitPerUnit { get; set; } = 100;
    public string ProcurementDataCenter { get; set; } = "North-America";
    public string MarketBoardTravelCommand { get; set; } = "/li tp Limsa Lominsa Lower Decks";
    public bool PriorityShoppingEnabled { get; set; } = true;
    public string PriorityNextWorld { get; set; } = string.Empty;
    public uint PriorityNextItem { get; set; }
    public List<string> PriorityScoutRoute { get; set; } = [];
    /// <summary>
    /// Markets that were still selling cheaply when buying stopped - usually because
    /// the wallet emptied. The next circuit opens on these worlds instead of
    /// rediscovering them twenty stops later. Expired against
    /// <see cref="ScoutKnowledgeMaxAgeHours"/> and cleared once a world is swept out.
    /// </summary>
    public List<BargainMemory> RememberedBargains { get; set; } = [];
    // Eight of these are the reserved snipe block - six consumables and the two
    // rare dyes - so the rest is what is left for the busiest lines and the
    // rotation. Eight per stop left none at all.
    public int PriorityItemsPerWorld { get; set; } = 14;
    // Empty means "use the market-board command", which is the original behaviour.
    public string SummoningBellTravelCommand { get; set; } = string.Empty;
    public bool LiveWorldStockHuntEnabled { get; set; }
    public int LiveWorldStockThresholdPerItem { get; set; } = 199;
    public int LiveWorldStockHuntMaximumItems { get; set; } = 8;
    public int LiveWorldStockHuntCooldownMinutes { get; set; } = 360;
    public int GuidedTourMaximumWorlds { get; set; } = 6;
    public List<ProcurementRule> ProcurementRules { get; set; } = [];
    public PricingRule GlobalRule { get; set; } = new();
    public Dictionary<uint, PricingRule> PerItemRules { get; set; } = [];
    /// <summary>The character whose stock the tracked costs in <see cref="PerItemRules"/> describe.</summary>
    public ulong PositionCostCharacter { get; set; }
    /// <summary>
    /// The purchase the game has not confirmed yet, from before it is asked for until it is
    /// settled. Still there after a reload or a crash, it is looked for at the next start,
    /// so a stack that did arrive gets its real cost.
    /// </summary>
    public PendingPurchase? UnconfirmedPurchase { get; set; }

    /// <summary>How this item is priced: its own rule or the general one, and what its stock cost.</summary>
    public PricingRule GetEffectiveRule(uint itemId)
    {
        if (!PerItemRules.TryGetValue(itemId, out var own))
            return GlobalRule.Clone();
        if (!own.FollowsGeneralRule)
            return own.Clone();
        var rule = GlobalRule.Clone();
        rule.FollowsGeneralRule = true;
        if (own.CostBasis > 0 || own.AcquisitionFloor > 0)
            (rule.CostBasis, rule.CostBasisUnits, rule.AcquisitionFloor) = (own.CostBasis, own.CostBasisUnits, own.AcquisitionFloor);
        return rule;
    }

    /// <summary>
    /// Give an item pricing of its own, starting from the general rule, or return it to
    /// that rule. What its stock cost is kept either way: that protects it from being
    /// sold at a loss.
    /// </summary>
    public void SetOwnPricing(uint itemId, bool own)
    {
        PerItemRules.TryGetValue(itemId, out var current);
        if (own)
        {
            var rule = GetEffectiveRule(itemId);
            rule.FollowsGeneralRule = false;
            PerItemRules[itemId] = rule;
        }
        else if (current is { CostBasis: 0, AcquisitionFloor: 0 })
            PerItemRules.Remove(itemId);
        else if (current is not null)
            current.FollowsGeneralRule = true;
    }

    public static string QualityKey(uint itemId, bool highQuality) => $"{itemId}:{(highQuality ? 'H' : 'N')}";

    public static uint ItemOf(string qualityKey) => uint.TryParse(qualityKey.Split(':')[0], out var itemId) ? itemId : 0;

    // Methods rather than properties: computed properties end up in the saved file.
    public StuckStockPolicy? CurrentStuckStockPolicy() => ListStuckStockAtBreakEven
        ? new(TimeSpan.FromHours(StuckStockRelaxAfterHours), StuckStockMaximumLossPercent)
        : null;

    /// <summary>The same for one item: goods that sell slowly are given longer before a loss is taken.</summary>
    public StuckStockPolicy? StuckStockPolicyFor(uint itemId) => CurrentStuckStockPolicy() is not { } policy ? null
        : !ProcurementRules.Any(x => x.ItemId == itemId && x.Steady) ? policy
        : policy with { RelaxAfter = TimeSpan.FromHours(Math.Max(StuckStockRelaxAfterHours, SteadyGoodsPolicy.HoursBeforeALoss)) };

    public PriceRaisePolicy? CurrentRaisePolicy() => RaisePricesToMarket
        ? PriceRaisePolicy.Default with { MedianCapPercent = RaiseMedianCapPercent }
        : null;

    public bool IsTakingTheLoss(uint itemId, bool highQuality) => TakingTheLoss.ContainsKey(QualityKey(itemId, highQuality));

    /// <summary>
    /// Sell what is held of an item for whatever the market pays, from the next check on, or stop
    /// doing so. None of it is bought until it is gone.
    /// </summary>
    /// <param name="since">When that was chosen; null to go back to the usual limits.</param>
    public void TakeTheLoss(uint itemId, bool highQuality, DateTimeOffset? since)
    {
        if (since is { } chosen)
            TakingTheLoss[QualityKey(itemId, highQuality)] = chosen;
        else
            TakingTheLoss.Remove(QualityKey(itemId, highQuality));
    }

    public bool IsTakingTheLoss(uint itemId) => IsTakingTheLoss(itemId, true) || IsTakingTheLoss(itemId, false);

    /// <summary>Whether a line may be bought at all now. Price, demand and room are judged later.</summary>
    public bool MayBuy(ProcurementRule rule, DateTimeOffset now) => rule is { Enabled: true, LiquidateOnly: false } &&
        rule.ItemId != 0 && !IsTakingTheLoss(rule.ItemId) && !IsPastItsLastDay(rule, now) &&
        (!rule.Steady || MayBuySteadyGoods(now) && rule.PlanPriceAt is { } judged && now - judged < SteadyGoodsPolicy.GoodFor);

    /// <summary>Whether slow goods may be bought now: the switch is on and their last day has not come.</summary>
    public bool MayBuySteadyGoods(DateTimeOffset now) => SteadyGoodsEnabled && SteadyGoodsMaximumPercent > 0 && !HasLastDayCome(now);

    /// <summary>
    /// Whether the buying of a line has ended ahead of the next expansion. That goes for slow goods
    /// and for the top grades of materia: a lot of either takes days to sell, and after the last
    /// launch the top grades lost a third of their price within a week and half within a month.
    /// </summary>
    public bool IsPastItsLastDay(ProcurementRule rule, DateTimeOffset now) =>
        (rule.Steady || ResaleStockPolicy.IsTradeableMateria(rule.ItemName)) && HasLastDayCome(now);

    private bool HasLastDayCome(DateTimeOffset now) => SteadyGoodsBuyUntil is { } last && now.LocalDateTime.Date >= last.Date;

    public DateTimeOffset? BelowCostSinceFor(uint itemId, bool highQuality) =>
        BelowCostSince.TryGetValue(QualityKey(itemId, highQuality), out var since) ? since : null;

    /// <summary>
    /// The one transaction-cost model. Planning, the displayed ROI, the live
    /// pre-purchase re-check and the resale floor all read it, so the bot cannot
    /// enforce one margin and report another.
    /// </summary>
    [IgnoreDataMember]
    public FeeModel Fees => FeeModel.Default with { MarketTaxPercent = ObservedMarketTaxPercent };

    /// <summary>The portfolio shape every purchase plan is built against.</summary>
    [IgnoreDataMember]
    public ProcurementEconomicPolicy EconomicPolicy => new(
        PreferredCoverageDays: ProcurementPreferredCoverageDays,
        SecondaryCoverageDays: ProcurementSecondaryCoverageDays,
        OpportunisticCoverageDays: ProcurementOpportunisticCoverageDays,
        CoverageOvershootDays: ProcurementCoverageOvershootDays,
        HighVolumeMinimumSalesPerDay: ProcurementHighVolumeMinimumSalesPerDay,
        HighVolumeMinimumValuePerSlot: ProcurementHighVolumeMinimumValuePerSlot,
        CoreHighVolumeRoiPercent: ProcurementFastMoverRoiPercent,
        HighVolumeRoiPercent: ProcurementHighVolumeRoiPercent,
        StandardRoiPercent: ProcurementMinimumRoiPercent,
        LowValueRoiPercent: ProcurementLowValueRoiPercent,
        AbsoluteMinimumRoiPercent: ProcurementAbsoluteMinimumRoiPercent,
        EmergencyMaximumSlotsPerItem: ProcurementEmergencyMaximumSlotsPerItem,
        AnchorAbsorptionDays: ProcurementAnchorAbsorptionDays,
        BulkPreferredPurchases: ContinueShoppingWhenStocked,
        CaptureShare: ProcurementCaptureSharePercent / 100m,
        QuickSaleRoiPercent: ProcurementQuickSaleRoiPercent,
        QuickSaleDays: ProcurementQuickSaleDays,
        MarginPointsPerDay: ProcurementMarginPointsPerDay,
        MaximumCoverageDays: ProcurementMaximumCoverageDays,
        GoodDealRoiPercent: ProcurementGoodDealRoiPercent);

    [IgnoreDataMember]
    public PortfolioGates PortfolioGates
    {
        get
        {
            ulong all = 0, steady = 0;
            foreach (var (item, rule) in PerItemRules)
            {
                if (rule is not { CostBasis: > 0, CostBasisUnits: > 0 })
                    continue;
                var cost = (ulong)rule.CostBasis * rule.CostBasisUnits;
                all += cost;
                if (ProcurementRules.Any(x => x.Steady && x.ItemId == item))
                    steady += cost;
            }
            return new(PreferredPortfolioTargetPercent, OpportunisticPortfolioMaximumPercent, ProcurementMinimumProfitPerSaleSlot,
                SteadyGoodsEnabled ? SteadyGoodsMaximumPercent : 0m, all, steady);
        }
    }

    [IgnoreDataMember]
    public bool KeepsRetainersStocked => AutomationEnabled && ProcessAllRetainers && RepeatBellRuns &&
        AllowAutomaticWrites && AutomaticProcurementEnabled && AllowAutomaticPurchases &&
        AllowAutomaticListing && AutomaticCuratedBagListingEnabled && !LiveWorldStockHuntEnabled;

    public void EnableStockAutomation()
    {
        AutomationEnabled = true;
        ProcessAllRetainers = true;
        RepeatBellRuns = true;
        RepeatMinimumMinutes = RepeatMaximumMinutes = 2;
        AllowAutomaticWrites = true;
        AutomaticProcurementEnabled = true;
        AllowAutomaticPurchases = true;
        AllowAutomaticListing = true;
        AutomaticCuratedBagListingEnabled = true;
        AutomaticallyCollectRetainerGil = true;
        // Use targeted routes for recurring refills. Full live tours remain a manual option.
        LiveWorldStockHuntEnabled = false;
    }

    public void DisableStockAutomation()
    {
        AutomationEnabled = false;
        RepeatBellRuns = false;
        AutomaticProcurementEnabled = false;
        AutomaticCuratedBagListingEnabled = false;
        AllowAutomaticWrites = false;
        AllowAutomaticPurchases = false;
        AllowAutomaticListing = false;
    }

    // "General-purpose" and "Wide-Spectrum" are the high-volume lines; both are
    // written with and without a hyphen in the game's own text.
    // Rare dyes whose away-world listings are occasionally far below the home
    // price. Low volume, so the rotation reaches them seldom; worth pricing every
    // stop precisely because the good listings are rare and disappear fast.
    public static bool IsSnipeDyeName(string name) =>
        name.Contains("Jet Black Dye", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("Pure White Dye", StringComparison.OrdinalIgnoreCase);

    private static bool IsMassMarketDyeName(string name) => ResaleStockPolicy.IsMassMarketDye(name);

    /// <summary>
    /// Clear the minimums older versions ratcheted up automatically on every
    /// purchase: MinimumPrice, MinimumMarginPercent, and the cost basis of a
    /// position no longer tracked. A rule opted into an explicit minimum is left
    /// alone. Every cleared value is kept in <see cref="ClearedLegacyMinimums"/>.
    /// </summary>
    public int ClearLegacyMinimums()
    {
        var cleared = 0;
        foreach (var (itemId, rule) in PerItemRules)
        {
            if (rule is null || rule.ApplyMinimumPriceToPurchasedStock)
                continue;
            var staleCost = rule.CostBasisUnits == 0 && (rule.CostBasis > 0 || rule.AcquisitionFloor > 0);
            if (rule.MinimumPrice <= 1 && rule.MinimumMarginPercent <= 0 && !staleCost)
                continue;
            ClearedLegacyMinimums[itemId] = new()
            {
                MinimumPrice = rule.MinimumPrice,
                MinimumMarginPercent = rule.MinimumMarginPercent,
                CostBasis = staleCost ? rule.CostBasis : 0,
                AcquisitionFloor = staleCost ? rule.AcquisitionFloor : 0,
            };
            rule.MinimumPrice = 1;
            rule.MinimumMarginPercent = 0;
            if (staleCost)
                rule.CostBasis = rule.AcquisitionFloor = 0;
            cleared++;
        }
        return cleared;
    }

    /// <summary>Put back every minimum <see cref="ClearLegacyMinimums"/> cleared.</summary>
    public int RestoreLegacyMinimums()
    {
        var restored = 0;
        foreach (var (itemId, saved) in ClearedLegacyMinimums)
        {
            if (!PerItemRules.TryGetValue(itemId, out var rule) || rule is null)
                continue;
            if (saved.MinimumPrice > 1 || saved.MinimumMarginPercent > 0)
            {
                SetOwnPricing(itemId, true);
                rule = PerItemRules[itemId];
            }
            rule.MinimumPrice = Math.Max(rule.MinimumPrice, saved.MinimumPrice);
            rule.MinimumMarginPercent = Math.Max(rule.MinimumMarginPercent, saved.MinimumMarginPercent);
            // A position bought since carries its own, current basis.
            if (saved.CostBasis > 0 && rule.CostBasisUnits == 0)
            {
                rule.CostBasis = saved.CostBasis;
                rule.AcquisitionFloor = saved.AcquisitionFloor;
            }
            restored++;
        }
        ClearedLegacyMinimums.Clear();
        return restored;
    }

    public void Normalize()
    {
        if (Version < 2)
        {
            // Version 1 shipped with tolerance bands that made a one-gil undercut look idle.
            // Migrate untouched defaults to the requested always-undercut behavior.
            if (GlobalRule is not null && GlobalRule.AbsoluteTolerance == 5 && GlobalRule.PercentageTolerance == 0.5m)
            {
                GlobalRule.AbsoluteTolerance = 0;
                GlobalRule.PercentageTolerance = 0;
            }
            if (MaximumUpdatesPerSession == 20)
                MaximumUpdatesPerSession = 200;
            Version = 2;
        }
        if (Version < 3)
        {
            if (MinimumDelayMs == 800 && MaximumDelayMs == 1500)
            {
                MinimumDelayMs = 250;
                MaximumDelayMs = 450;
            }
            Version = 3;
        }
        if (Version < 4)
        {
            if (MinimumDelayMs == 250 && MaximumDelayMs == 1500)
                MaximumDelayMs = 450;
            Version = 4;
        }
        if (Version < 5)
        {
            // Version 4 could crash the client while confirming Adjust Price. Require
            // the user to explicitly re-arm writes after installing the safe callback fix.
            AllowAutomaticWrites = false;
            Version = 5;
        }
        if (Version < 6)
        {
            ProcessAllRetainers = true;
            if (MarketRequestCooldownMs == 0)
                MarketRequestCooldownMs = 1200;
            Version = 6;
        }
        if (Version < 7)
        {
            if (RepeatMinimumMinutes == 0)
                RepeatMinimumMinutes = 5;
            if (RepeatMaximumMinutes == 0)
                RepeatMaximumMinutes = 10;
            Version = 7;
        }
        if (Version < 8)
        {
            // Market requests now have their own throttle. Undo the old workaround that
            // slowed every unrelated UI action to 1200 ms.
            if (MinimumDelayMs == 1200 && MaximumDelayMs == 1200)
            {
                MinimumDelayMs = 250;
                MaximumDelayMs = 450;
            }
            if (RepeatMinimumMinutes == 5 && RepeatMaximumMinutes == 5)
                RepeatMaximumMinutes = 10;
            Version = 8;
        }
        if (Version < 9)
        {
            // Procurement is deliberately opt-in and starts disarmed.
            AutomaticProcurementEnabled = false;
            AllowAutomaticPurchases = false;
            AllowAutomaticListing = false;
            Version = 9;
        }
        if (Version < 10)
        {
            // The original 20% guard treated ordinary market movement (for example,
            // 5,696 down to roughly 4,200) as a price war and never reached the write
            // step. Preserve protection only for genuinely extreme collapses.
            if (GlobalRule is not null && GlobalRule.PriceWarDropPercent == 20m)
                GlobalRule.PriceWarDropPercent = 60m;
            if (PerItemRules is not null)
            {
                foreach (var rule in PerItemRules.Values.Where(x => x.PriceWarDropPercent == 20m))
                    rule.PriceWarDropPercent = 60m;
            }
            Version = 10;
        }
        if (Version < 11)
        {
            // Repeated Compare Prices requests can be rejected by the game even when
            // the previous request completed. Give distinct items more room and retry
            // transient failures instead of silently abandoning the listing.
            if (MarketRequestCooldownMs <= 1200)
                MarketRequestCooldownMs = 1600;
            if (MarketRequestRetryCount == 0)
                MarketRequestRetryCount = 2;
            if (MarketRetryBackoffMs == 0)
                MarketRetryBackoffMs = 2000;
            Version = 11;
        }
        if (Version < 12)
        {
            ProcurementRules ??= [];
            var removedDefaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Grade 3 Gemdraught of Strength",
                "Grade 3 Gemdraught of Dexterity",
                "Grade 3 Gemdraught of Intelligence",
                "Grade 3 Gemdraught of Mind",
                "Mate Cookie",
                "Mollete",
                "Popoto Potage",
            };
            ProcurementRules.RemoveAll(x => removedDefaults.Contains(x.ItemName));
            foreach (var rule in ProcurementRules.Where(x =>
                         string.Equals(x.ItemName, "Caramel Popcorn", StringComparison.OrdinalIgnoreCase) ||
                         x.ItemName?.StartsWith("Grade 4 Gemdraught of ", StringComparison.OrdinalIgnoreCase) == true))
            {
                rule.AllowHighQuality = true;
                rule.RequireHighQuality = true;
            }
            if (ProcurementIntervalMinutes == 30)
                ProcurementIntervalMinutes = 10;
            Version = 12;
        }
        if (Version < 13)
        {
            if (BagListingReservePerItem == 0)
                BagListingReservePerItem = 100;
            AutomaticCuratedBagListingEnabled = true;
            Version = 13;
        }
        if (Version < 14)
        {
            if (string.IsNullOrWhiteSpace(ProcurementDataCenter) ||
                string.Equals(ProcurementDataCenter.Trim(), "Aether", StringComparison.OrdinalIgnoreCase))
                ProcurementDataCenter = "North-America,Oceania";
            Version = 14;
        }
        if (Version < 15)
        {
            LiveWorldStockHuntEnabled = true;
            if (LiveWorldStockThresholdPerItem == 0)
                LiveWorldStockThresholdPerItem = 199;
            if (LiveWorldStockHuntCooldownMinutes == 0)
                LiveWorldStockHuntCooldownMinutes = 360;
            Version = 15;
        }
        if (Version < 16)
        {
            if (GuidedTourMaximumWorlds == 0)
                GuidedTourMaximumWorlds = 6;
            // Automatic purchase interaction has not been reliable across live
            // client revisions. Disarm it on upgrade; the guided Universalis
            // route remains available without this switch.
            AllowAutomaticPurchases = false;
            LiveWorldStockHuntEnabled = false;
            Version = 16;
        }
        if (Version < 17)
        {
            AutomaticallyCollectRetainerGil = true;
            Version = 17;
        }
        if (Version < 18)
        {
            ReinvestAvailableGil = true;
            Version = 18;
        }
        if (Version < 19)
        {
            // Dyes were briefly seeded as buyable stock. The user keeps no dye or
            // materia inventory, so re-seed both as sell-only on the next start.
            DyeRulesSeeded = false;
            MateriaRulesSeeded = false;
            foreach (var rule in ProcurementRules.Where(x =>
                         x.ItemName.EndsWith(" Dye", StringComparison.OrdinalIgnoreCase)))
            {
                rule.LiquidateOnly = true;
                rule.ListFromBags = true;
                rule.BagReserveQuantity = 0;
            }
            Version = 19;
        }
        if (Version < 20)
        {
            // Ethers joined the sell-off list and the per-item slot cap was raised,
            // so re-seed. Existing sell-only rules are refreshed, not duplicated.
            DyeRulesSeeded = false;
            MateriaRulesSeeded = false;
            Version = 20;
        }
        if (Version < 21)
        {
            // Normal-quality resale stock does not sell for this player.
            BuyHighQualityOnly = true;
            Version = 21;
        }
        if (Version < 22)
        {
            ProcurementBagBufferStacks = 5;
            Version = 22;
        }
        if (Version < 23)
        {
            // High-volume dye lines move from the sell-off list to tradeable stock.
            DyeRulesSeeded = false;
            BuyableDyeRulesSeeded = false;
            ProcurementRules.RemoveAll(x => x.LiquidateOnly &&
                x.ItemName.EndsWith(" Dye", StringComparison.OrdinalIgnoreCase) &&
                (x.ItemName.StartsWith("General-Purpose ", StringComparison.OrdinalIgnoreCase) ||
                 x.ItemName.StartsWith("Wide-Spectrum ", StringComparison.OrdinalIgnoreCase)));
            Version = 23;
        }
        if (Version < 26)
        {
            // The all-world tour becomes an explicit allowlist: raid food and
            // potions first, then the mass-market dye lines, then current materia.
            // Re-seed so the tour flags and the grade XI/XII materia rules exist.
            DyeRulesSeeded = false;
            MateriaRulesSeeded = false;
            BuyableDyeRulesSeeded = false;
            ProcurementRules.RemoveAll(x => x.LiquidateOnly &&
                ResaleStockPolicy.IsTradeableMateria(x.ItemName));
            Version = 26;
        }
        if (Version < 27)
        {
            // Tomestone materials are listed from the bags, never bought.
            TomeMaterialRulesSeeded = false;
            Version = 27;
        }
        if (Version < 28)
        {
            // 1.6s between market-board queries is fast enough that the game starts
            // dropping them silently a few rows into a pass.
            if (MarketRequestCooldownMs < 3000)
                MarketRequestCooldownMs = 3000;
            Version = 28;
        }
        if (Version < 29)
        {
            if (string.Equals(MarketBoardTravelCommand?.Trim(), "/li mb", StringComparison.OrdinalIgnoreCase))
                MarketBoardTravelCommand = "/li tp Limsa Lominsa Lower Decks";
            Version = 29;
        }
        if (Version < 30)
        {
            // A live response arrives in about a second when the board answers at all,
            // so a ten second wait per attempt only made a stalled row expensive.
            if (MarketRequestTimeoutSeconds > 6)
                MarketRequestTimeoutSeconds = 6;
            if (MarketRetryBackoffMs > 1200)
                MarketRetryBackoffMs = 1200;
            Version = 30;
        }
        if (Version < 31)
        {
            // The tour flags were added in v1.0.0.38 but only ever set on newly seeded
            // rules. An existing config therefore kept every gemdraught, popcorn and
            // dye at the default priority and off the tour, so the tour walked only
            // materia and skipped the items actually being flipped. Backfill them in
            // the intended order: raid food and potions, then the mass-market dyes,
            // then current materia.
            foreach (var rule in ProcurementRules.Where(x => x.ItemId != 0 && !x.LiquidateOnly))
            {
                if (ResaleStockPolicy.IsCuratedConsumable(rule.ItemName))
                    (rule.HuntOnTour, rule.TourPriority) = (true, 0);
                else if (IsMassMarketDyeName(rule.ItemName))
                    (rule.HuntOnTour, rule.TourPriority) = (true, 1);
                else if (ResaleStockPolicy.IsTradeableMateria(rule.ItemName))
                    (rule.HuntOnTour, rule.TourPriority) = (true, 2);
            }
            Version = 31;
        }
        if (Version < 32)
        {
            ProcurementBufferValueTarget = 1_000_000;
            PriorityWorldsPerTrip = 8;
            PriorityMinutesPerTrip = 45;
            Version = 32;
        }
        if (Version < 34)
        {
            ProcurementFillRoiPercent = 10m;
            Version = 34;
        }
        if (Version < 35)
        {
            ScoutKnowledgeMaxAgeHours = 24;
            Version = 35;
        }
        if (Version < 36)
        {
            // The objective changed from "fill every sale slot" to "hold a good
            // portfolio". Pin the curated consumables as preferred stock so the
            // core target means something on an existing configuration, and adopt
            // the new portfolio shape and slot-value gate.
            PreferredPortfolioTargetPercent = 75m;
            OpportunisticPortfolioMaximumPercent = 10m;
            ProcurementMinimumProfitPerSaleSlot = 2_500;
            MarketDiscoveryEnabled = true;
            MarketDiscoveryCacheHours = 24;
            foreach (var rule in ProcurementRules.Where(x =>
                         x.ItemId != 0 && !x.LiquidateOnly && ResaleStockPolicy.IsCuratedConsumable(x.ItemName)))
                rule.PreferredStock = true;
            Version = 36;
        }
        if (Version < 37)
        {
            // 1.0.0.58 shipped discovery on, which downloads a whole-region dataset
            // on the first scan after every load. A live market-board search failure
            // was reported on that build, so the new external call is disarmed and
            // its suggestions are retired until it is switched back on deliberately.
            MarketDiscoveryEnabled = false;
            ProcurementRules.RemoveAll(x => x.DiscoveredAutomatically);
            Version = 37;
        }
        if (Version < 38)
        {
            // Food and potions are now checked on every world. At eight items per
            // stop the block would leave almost no room for the rotating lines, so
            // widen a config still sitting on the old default.
            if (PriorityItemsPerWorld == 8)
                PriorityItemsPerWorld = 12;
            Version = 38;
        }
        if (Version < 39)
        {
            // Undercutting every few minutes keeps stock moving, so a trip taken to
            // fill one or two slots is mostly travel time. Wait for a worthwhile
            // batch of vacancies instead.
            ShoppingTripMinimumFreeSaleSlots = 10;
            ShoppingTripMinimumGil = 1_000_000;
            Version = 39;
        }
        if (Version < 40)
        {
            // Price the lines worth sniping on every world instead of waiting for
            // the rotation, and walk the whole circuit rather than two stops per
            // data center, so a deal on a far world is actually found.
            foreach (var rule in ProcurementRules.Where(x => x.ItemId != 0 && !x.LiquidateOnly))
                if (rule.PreferredStock || ResaleStockPolicy.IsCuratedConsumable(rule.ItemName) ||
                    IsSnipeDyeName(rule.ItemName))
                    (rule.AlwaysScout, rule.HuntOnTour) = (true, true);
            if (PriorityItemsPerWorld == 12)
                PriorityItemsPerWorld = 14;
            if (PriorityWorldsPerTrip == 8)
                PriorityWorldsPerTrip = 31;
            if (PriorityMinutesPerTrip == 45)
                PriorityMinutesPerTrip = 180;
            Version = 40;
        }
        if (Version < 41)
        {
            // The circuit now finishes a data center before crossing to the next.
            // A saved route holds the old interleave and is only rebuilt when its
            // set of worlds changes, so drop it - and the cursor into it - and let
            // the next trip lay out a fresh circuit.
            PriorityScoutRoute?.Clear();
            PriorityNextWorld = string.Empty;
            PriorityNextItem = 0;
            Version = 41;
        }
        if (Version < 42)
        {
            // High-volume stock was held to the same 20% as a slow flip, so a trip
            // could walk past popcorn that was a thousand gil cheaper than home and
            // come back having bought nothing. Idle gil earns less than a thin
            // margin that turns over daily.
            ProcurementFastMoverRoiPercent = 10m;
            Version = 42;
        }
        if (Version < 43)
        {
            foreach (var discovered in ProcurementRules.Where(x => x.DiscoveredAutomatically))
                discovered.PreferredStock = false;
            Version = 43;
        }
        if (Version < 44)
        {
            // Bulk food/potion trips should supply thousands of units when demand
            // supports them. Preserve a target the user explicitly changed.
            if (ProcurementPreferredCoverageDays == 3m) ProcurementPreferredCoverageDays = 7m;
            RepeatMinimumMinutes = RepeatMaximumMinutes = 5;
            Version = 44;
        }
        if (Version < 45)
        {
            // The seeder only knew "Wide-Spectrum", but the game writes "Wide
            // Spectrum #1 Dye", so both lines were filed as sell-off stock and never
            // bought. Drop those seeded sell-off rules and re-seed the tradeable dyes. One
            // the user switched off, or told to keep some, says what they want with it.
            ProcurementRules?.RemoveAll(x => x is { LiquidateOnly: true, Enabled: true } && x.ListFromBags != false &&
                x.BagReserveQuantity is null or 0 && IsMassMarketDyeName(x.ItemName ?? string.Empty));
            BuyableDyeRulesSeeded = false;
            // Popoto Potage was dropped as an old default in v12 and made a favorite
            // again later; no existing configuration ever got its rule back.
            FavoriteRulesBackfilled = false;
            Version = 45;
        }
        if (Version < 46)
        {
            // The answers to the 2026-11-01 review: "all recommendations".
            // Margin floors: 20% net for food and potions, 25% for everything else,
            // nothing under 20%, and 25,000 gil profit per lot. The thinner-margin
            // top-up is off, since it would lower the floors just set.
            ProcurementFastMoverRoiPercent = 20m;
            ProcurementHighVolumeRoiPercent = 25m;
            ProcurementMinimumRoiPercent = 25m;
            ProcurementAbsoluteMinimumRoiPercent = 20m;
            ProcurementFillRoiPercent = 25m;
            ProcurementMinimumProfitPerSaleSlot = 25_000;
            // At most 9 of 60 listings per item; holdings sized on a 30% share of
            // each market until the sale tracker measures the real one.
            ProcurementEmergencyMaximumSlotsPerItem = 9;
            ProcurementCaptureSharePercent = 30m;
            // Two minutes between retainer passes.
            RepeatMinimumMinutes = RepeatMaximumMinutes = 2;
            // Listings in the sizes home buyers take; food and potions on their bar.
            ProcurementRules ??= [];
            foreach (var rule in ProcurementRules.Where(x => x is not null && x.ItemId != 0 && !x.LiquidateOnly))
            {
                if (ResaleStockPolicy.DecidedListingSize(rule.ItemName ?? string.Empty) is > 0 and var size)
                    rule.ListingStackSize = size;
                if (ResaleStockPolicy.IsCuratedConsumable(rule.ItemName ?? string.Empty))
                    rule.Consumable = true;
            }
            // Nachos and the two reagents are added at start, from the item sheet.
            SecondaryLinesSeeded = false;
            // The automatic minimums older versions wrote come off; a copy is kept.
            ClearLegacyMinimums();
            ClearedLegacyMinimumsReported = false;
            Version = 46;
        }
        if (Version < 47)
        {
            // North America <-> Europe data center travel (1 December 2026) and the
            // overnight recovery both default to on. The saved circuit is rebuilt
            // by the route planner as soon as it sees the larger world list.
            CrossRegionShoppingEnabled = true;
            UnattendedRecoveryEnabled = true;
            // A limit someone chose is kept; the untouched default of 60 (three
            // retainers) gives way to the real retainer count.
            MatchSaleSlotsToRetainers = ProcurementTargetSaleSlots == 60;
            Version = 47;
        }
        if (Version < 48)
        {
            // Dyes and materia could only be bought in lots of up to twenty, the size
            // they were also listed in, while each lot had to earn 25,000 gil. Most of
            // what was cheap enough was for sale in larger lots, so nothing was bought.
            // The two sizes are separate now: any lot the market sells, listed by what a
            // listing is worth. A size the user changed is left alone.
            ProcurementRules ??= [];
            foreach (var rule in ProcurementRules.Where(x => x is not null && x.ItemId != 0))
            {
                var name = rule.ItemName ?? string.Empty;
                var seededLot = rule.TargetStackSize == 20;
                if (seededLot && !rule.LiquidateOnly && (IsMassMarketDyeName(name) || ResaleStockPolicy.IsTradeableMateria(name)))
                    (rule.TargetStackSize, rule.ListByValue) = (ListingSizePolicy.GameMaximum, true);
                else if (seededLot && rule.LiquidateOnly && ResaleStockPolicy.IsTomeMaterial(name) ||
                         !rule.Consumable && ResaleStockPolicy.SecondaryLineIds.Contains(rule.ItemId))
                    rule.ListByValue = true;
            }
            // The old default. Only the small request for the other worlds runs this often.
            if (MarketScanIntervalMinutes == 30)
                MarketScanIntervalMinutes = 10;
            Version = 48;
        }
        if (Version < 49)
        {
            // Every purchase used to copy the general pricing rule into the item, which
            // then ignored later changes to it. Copies nobody changed follow it from now
            // on; what the stock cost stays with the item.
            GlobalRule ??= new PricingRule();
            foreach (var (itemId, rule) in (PerItemRules ??= []).Where(x => x.Value is not null))
            {
                // Version 46 took the minimums off the copies. The general one still holds
                // for those, or it would no longer cover anything bought before.
                var copy = rule.Clone();
                if (rule is { MinimumPrice: <= 1, MinimumMarginPercent: <= 0 } && (ClearedLegacyMinimums ??= []).ContainsKey(itemId))
                    (copy.MinimumPrice, copy.MinimumMarginPercent) = (GlobalRule.MinimumPrice, GlobalRule.MinimumMarginPercent);
                rule.FollowsGeneralRule = copy.PricesLike(GlobalRule);
            }
            Version = 49;
        }
        if (Version < 50)
        {
            // A week of every preferred line was bought at the usual margin. From now on that
            // buys a day and a half, and more only at a better one. A number the player chose stays.
            if (ProcurementPreferredCoverageDays == 7m)
            {
                ProcurementPreferredCoverageDays = 1.5m;
                UpgradeNotes.Add("Preferred lines are bought up to a day and a half of stock at the usual margin, not a week, and further only at a better one. " +
                    "What you hold beyond that sells off over the next days.");
            }
            Version = 50;
        }
        Version = Math.Max(Version, 50);
        CrossRegionRetryHours = Math.Clamp(CrossRegionRetryHours, 1, 168);
        UnattendedRecoveryAttempts = Math.Clamp(UnattendedRecoveryAttempts, 1, 20);
        DismissedDiscoveries ??= [];
        ListingValueGoal = ListingValueGoal == 0 ? 0 : Math.Clamp(ListingValueGoal, 10_000u, 10_000_000u);
        ProcurementPreferredCoverageDays = Math.Clamp(ProcurementPreferredCoverageDays, 0.25m, 7m);
        ProcurementSecondaryCoverageDays = Math.Clamp(ProcurementSecondaryCoverageDays, 0.25m, 7m);
        ProcurementOpportunisticCoverageDays = Math.Clamp(ProcurementOpportunisticCoverageDays, 0.1m, 2m);
        ProcurementMarginPointsPerDay = Math.Clamp(ProcurementMarginPointsPerDay, 0m, 1_000m);
        ProcurementMaximumCoverageDays = Math.Clamp(ProcurementMaximumCoverageDays, 0.25m, 30m);
        ProcurementCoverageOvershootDays = Math.Clamp(ProcurementCoverageOvershootDays, 0m, 1m);
        ProcurementHighVolumeMinimumSalesPerDay = Math.Clamp(ProcurementHighVolumeMinimumSalesPerDay, 10m, 10_000m);
        ProcurementHighVolumeMinimumValuePerSlot = Math.Clamp(ProcurementHighVolumeMinimumValuePerSlot, 150_000u, 100_000_000u);
        ProcurementAbsoluteMinimumRoiPercent = Math.Clamp(ProcurementAbsoluteMinimumRoiPercent, 8m, 1_000m);
        ProcurementQuickSaleRoiPercent = ProcurementQuickSaleRoiPercent <= 0 ? 0 : Math.Clamp(ProcurementQuickSaleRoiPercent, 8m, 1_000m);
        ProcurementQuickSaleDays = Math.Clamp(ProcurementQuickSaleDays, 0.25m, 3m);
        ProcurementHighVolumeRoiPercent = Math.Clamp(ProcurementHighVolumeRoiPercent, 8m, 1_000m);
        ProcurementLowValueRoiPercent = Math.Clamp(ProcurementLowValueRoiPercent, 8m, 1_000m);
        ProcurementAnchorAbsorptionDays = Math.Clamp(ProcurementAnchorAbsorptionDays, 0m, 0.5m);
        ProcurementEmergencyMaximumSlotsPerItem = Math.Clamp(ProcurementEmergencyMaximumSlotsPerItem, 1, 60);
        ProcurementCaptureSharePercent = Math.Clamp(ProcurementCaptureSharePercent, 5m, 100m);
        // A nonsense reading must never widen a margin. Anything outside the range
        // the game can actually charge falls back to the standard rate.
        if (ObservedMarketTaxPercent is < 0m or >= 100m)
            ObservedMarketTaxPercent = 5m;
        PreferredPortfolioTargetPercent = Math.Clamp(PreferredPortfolioTargetPercent, 0m, 100m);
        OpportunisticPortfolioMaximumPercent = Math.Clamp(OpportunisticPortfolioMaximumPercent, 0m, 100m);
        ProcurementMinimumProfitPerSaleSlot = Math.Min(ProcurementMinimumProfitPerSaleSlot, 100_000_000u);
        MarketDiscoveryCacheHours = Math.Clamp(MarketDiscoveryCacheHours, 1, 168);
        MarketDiscoveryRegion = string.IsNullOrWhiteSpace(MarketDiscoveryRegion) ? "NA" : MarketDiscoveryRegion.Trim();
        StuckStockRelaxAfterHours = Math.Clamp(StuckStockRelaxAfterHours, 1, 720);
        StuckStockMaximumLossPercent = Math.Clamp(StuckStockMaximumLossPercent, 0m, 50m);
        RaiseMedianCapPercent = Math.Clamp(RaiseMedianCapPercent, 100m, 300m);
        BelowCostSince ??= [];
        TakingTheLoss ??= [];
        SteadyGoodsMaximumPercent = Math.Clamp(SteadyGoodsMaximumPercent, 0m, 100m);
        MarketScanIntervalMinutes = Math.Clamp(MarketScanIntervalMinutes, 10, 240);
        MarketDiscoveryScanHours = Math.Clamp(MarketDiscoveryScanHours, 6, 168);
        ScoutKnowledgeMaxAgeHours = Math.Clamp(ScoutKnowledgeMaxAgeHours, 1, 168);
        ProcurementFillRoiPercent = Math.Clamp(ProcurementFillRoiPercent, 0m, 1_000m);
        ProcurementFastMoverRoiPercent = Math.Clamp(ProcurementFastMoverRoiPercent, 0m, 1_000m);
        PriorityScoutRoute ??= [];
        RememberedBargains ??= [];
        // Drop malformed rows only. Expiry belongs to the controller, which owns the
        // injected clock; ageing entries against the wall clock here would discard
        // them under any simulated or shifted time.
        RememberedBargains = RememberedBargains
            .Where(x => x is not null && !string.IsNullOrWhiteSpace(x.WorldName) &&
                        x.ItemId != 0 && x.UnitsBought > 0)
            .Take(BargainMemoryPolicy.MaximumRemembered)
            .ToList();
        PriorityItemsPerWorld = Math.Clamp(PriorityItemsPerWorld, 1, 40);
        ProcurementBufferValueTarget = Math.Min(ProcurementBufferValueTarget, 999_999_999u);
        PriorityWorldsPerTrip = Math.Clamp(PriorityWorldsPerTrip, 1, 64);
        PriorityMinutesPerTrip = Math.Clamp(PriorityMinutesPerTrip, 5, 480);
        TargetedTripMaximumWorlds = Math.Clamp(TargetedTripMaximumWorlds, 1, 20);
        TargetedTripMinimumWorlds = Math.Clamp(TargetedTripMinimumWorlds, 1, TargetedTripMaximumWorlds);
        TargetedTripMinutes = Math.Clamp(TargetedTripMinutes, 10, 240);
        FullCircuitIntervalHours = Math.Clamp(FullCircuitIntervalHours, 1, 168);
        TargetedTripMinimumProfit = Math.Min(TargetedTripMinimumProfit, 100_000_000u);
        StockedTripMinimumProfit = Math.Min(StockedTripMinimumProfit, 100_000_000u);
        HomePriceMaxAgeMinutes = Math.Clamp(HomePriceMaxAgeMinutes, 5, 30);
        LiveWorldStockHuntMaximumItems = Math.Clamp(LiveWorldStockHuntMaximumItems, 1, 40);
        ProcurementBufferGilPercent = Math.Clamp(ProcurementBufferGilPercent, 0m, 100m);
        ProcurementGoodDealRoiPercent = Math.Clamp(ProcurementGoodDealRoiPercent, 0m, 1_000m);
        ProcurementBagBufferStacks = Math.Clamp(ProcurementBagBufferStacks, 0, 50);
        ProcurementTravelReserve = Math.Min(ProcurementTravelReserve, 100_000_000u);
        ProcurementWeeklySalesSharePercent = Math.Clamp(ProcurementWeeklySalesSharePercent, 1m, 100m);
        MinimumDelayMs = Math.Clamp(MinimumDelayMs, 100, 60_000);
        MaximumDelayMs = Math.Clamp(MaximumDelayMs, MinimumDelayMs, 60_000);
        MarketRequestTimeoutSeconds = Math.Clamp(MarketRequestTimeoutSeconds, 2, 60);
        MarketRequestCooldownMs = Math.Clamp(MarketRequestCooldownMs, 1000, 10_000);
        MarketRequestRetryCount = Math.Clamp(MarketRequestRetryCount, 0, 5);
        MarketRetryBackoffMs = Math.Clamp(MarketRetryBackoffMs, 1000, 10_000);
        RepeatMinimumMinutes = Math.Clamp(RepeatMinimumMinutes, 2, 1_440);
        RepeatMaximumMinutes = Math.Clamp(RepeatMaximumMinutes, RepeatMinimumMinutes, 1_440);
        MaximumUpdatesPerSession = Math.Clamp(MaximumUpdatesPerSession, 1, 200);
        ProcurementIntervalMinutes = Math.Clamp(ProcurementIntervalMinutes, 5, 1_440);
        ProcurementBudget = Math.Clamp(ProcurementBudget, 1_000u, 100_000_000u);
        ProcurementTargetSaleSlots = Math.Clamp(ProcurementTargetSaleSlots, 1, 200);
        ProcurementInventoryReserve = Math.Clamp(ProcurementInventoryReserve, 1, 100);
        LiveWorldStockThresholdPerItem = Math.Clamp(LiveWorldStockThresholdPerItem, 1, 9999);
        LiveWorldStockHuntCooldownMinutes = Math.Clamp(LiveWorldStockHuntCooldownMinutes, 60, 10_080);
        GuidedTourMaximumWorlds = Math.Clamp(GuidedTourMaximumWorlds, 1, 20);
        ShoppingTripMinimumFreeSaleSlots = Math.Clamp(ShoppingTripMinimumFreeSaleSlots, 0, 60);
        ShoppingTripMinimumGil = Math.Min(ShoppingTripMinimumGil, 100_000_000u);
        BagListingReservePerItem = Math.Clamp(BagListingReservePerItem, 0, 9999);
        ProcurementMinimumRoiPercent = Math.Clamp(ProcurementMinimumRoiPercent, 0m, 1_000m);
        ProcurementMinimumProfitPerUnit = Math.Clamp(ProcurementMinimumProfitPerUnit, 0u, 100_000_000u);
        ProcurementDataCenter = ProcurementTravelPolicy.ShoppingScope(ProcurementDataCenter);
        SummoningBellTravelCommand = SummoningBellTravelCommand?.Trim() ?? string.Empty;
        MarketBoardTravelCommand = string.IsNullOrWhiteSpace(MarketBoardTravelCommand)
            ? "/li tp Limsa Lominsa Lower Decks"
            : MarketBoardTravelCommand.Trim();
        ProcurementRules ??= [];
        foreach (var rule in ProcurementRules)
        {
            rule.ItemName ??= string.Empty;
            rule.TargetStackSize = Math.Clamp(rule.TargetStackSize, 1, 999);
            rule.MaximumSaleSlots = Math.Clamp(rule.MaximumSaleSlots, 1, 60);
            rule.MinimumWeeklyUnitsSold = Math.Clamp(rule.MinimumWeeklyUnitsSold, 0, 1_000_000);
            if (rule.RequireHighQuality)
                rule.AllowHighQuality = true;
        }
        GlobalRule ??= new PricingRule();
        PerItemRules ??= [];
        ClearedLegacyMinimums ??= [];
    }
}

/// <summary>A minimum the v46 migration cleared, kept so it can be restored.</summary>
public sealed class ClearedMinimum
{
    public uint MinimumPrice { get; set; }
    public decimal MinimumMarginPercent { get; set; }
    public uint CostBasis { get; set; }
    public uint AcquisitionFloor { get; set; }
}
