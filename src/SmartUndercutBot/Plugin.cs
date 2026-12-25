using Dalamud.Game.Command;
using Dalamud.Game.Network.Structures;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using SmartUndercutBot.Windows;

namespace SmartUndercutBot;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/sub";

    [PluginService] private static IDalamudPluginInterface PluginInterface { get; set; } = null!;
    [PluginService] private static ICommandManager CommandManager { get; set; } = null!;
    [PluginService] private static IFramework Framework { get; set; } = null!;
    [PluginService] private static IClientState ClientState { get; set; } = null!;
    [PluginService] private static IPlayerState PlayerState { get; set; } = null!;
    [PluginService] private static IObjectTable ObjectTable { get; set; } = null!;
    [PluginService] private static IGameGui GameGui { get; set; } = null!;
    [PluginService] private static IDataManager DataManager { get; set; } = null!;
    [PluginService] private static IMarketBoard MarketBoard { get; set; } = null!;
    [PluginService] private static IGameInteropProvider Interop { get; set; } = null!;
    [PluginService] private static IPluginLog PluginLog { get; set; } = null!;
    [PluginService] private static IChatGui ChatGui { get; set; } = null!;
    [PluginService] private static IToastGui ToastGui { get; set; } = null!;

    private readonly WindowSystem windowSystem = new("SmartUndercutBot");
    // Every finished start-up step registers how to undo itself. A constructor that
    // throws half way, and a shutdown step that fails, both still undo the rest.
    private readonly CleanupStack cleanup = new();
    private readonly ConfigurationService configuration;
    private readonly AutomationLog automationLog;
    private bool saveProblemReported;
    private readonly MarketDataService marketData;
    private readonly MarketPurchaseService marketPurchase;
    private readonly AutomationController automation;
    private readonly UniversalisService universalis;
    private readonly ProcurementController procurement;
    private readonly BagListingController bagListing;
    private readonly StockAutomationController stockAutomation;
    private readonly WealthHistoryService wealthHistory;
    private readonly DashboardWindow dashboard;
    private readonly GuidedProcurementWindow guidedProcurement;
    private readonly TaskbarAttentionService taskbarAttention;
    private readonly SaddlebagStatisticsProvider marketStatistics;
    private readonly MarketDiscoveryService marketDiscovery;
    private readonly PriceMemoryService priceMemory;
    private readonly TradeLedgerService tradeLedger;
    private readonly MarketScanService marketScan;
    private readonly SteadyGoodsService steadyGoods;
    private readonly RetainerSaleService retainerSales;

    public Plugin()
    {
        try
        {
            configuration = new ConfigurationService(PluginInterface);
            cleanup.Add("settings", configuration.Flush);
            automationLog = new AutomationLog(PluginLog,
                Path.Combine(PluginInterface.ConfigDirectory.FullName, "logs"));
            cleanup.Add("session log", automationLog.Flush);
            automationLog.Add(AutomationLogLevel.Information,
                $"Smart Undercutter {typeof(Plugin).Assembly.GetName().Version}. Session log: {automationLog.SessionFilePath ?? "disabled"}");
            if (configuration.UpgradeNote is { } upgraded)
                automationLog.Add(AutomationLogLevel.Information, upgraded);
            if (configuration.SettingsUnreadable)
                automationLog.Add(AutomationLogLevel.Error,
                    "The settings file could not be loaded, so defaults are in use and nothing is saved over it. " +
                    $"The original was kept{(configuration.UnreadableSettingsCopy is { } copy ? $" as {copy}" : string.Empty)}.");
            priceMemory = cleanup.Track(new PriceMemoryService(PluginInterface.ConfigDirectory.FullName,
                () => PlayerState.IsLoaded ? PlayerState.ContentId : 0, automationLog));
            tradeLedger = cleanup.Track(new TradeLedgerService(PluginInterface.ConfigDirectory.FullName,
                () => PlayerState.IsLoaded ? PlayerState.ContentId : 0, automationLog));
            var procurementLedger = new ProcurementLedger();
            marketData = cleanup.Track(new MarketDataService(MarketBoard, configuration));
            var retainerListings = new RetainerListingService(ClientState, ObjectTable, GameGui, DataManager);
            var pricingStrategy = new PricingStrategyService();
            automation = cleanup.Track(new AutomationController(
                Framework,
                retainerListings,
                marketData,
                pricingStrategy,
                new PortfolioValuationService(),
                configuration,
                procurementLedger,
                automationLog,
                portfolioCache: new PortfolioCacheService(PluginInterface.ConfigDirectory.FullName,
                    () => PlayerState.IsLoaded ? PlayerState.ContentId : 0, automationLog),
                tradeLedger: tradeLedger));
            universalis = cleanup.Track(new UniversalisService(PlayerState, DataManager, automationLog));
            marketStatistics = cleanup.Track(new SaddlebagStatisticsProvider(
                () => configuration.Current.MarketDiscoveryEnabled,
                () => configuration.Current.MarketDiscoveryRegion,
                automationLog));
            marketDiscovery = cleanup.Track(new MarketDiscoveryService(
                marketStatistics, universalis.LookupItem, configuration, automationLog));
            SeedRules();
            taskbarAttention = cleanup.Track(new TaskbarAttentionService());
            marketPurchase = cleanup.Track(new MarketPurchaseService(
                ClientState, ObjectTable, GameGui, DataManager, automationLog, MarketBoard, Interop));
            var visitRefusals = cleanup.Track(new WorldVisitRefusalService(ChatGui, ToastGui,
                id => DataManager.GetExcelSheet<LogMessage>().GetRowOrDefault(id)?.Text.ExtractText() ?? string.Empty,
                automationLog));
            var worldDirectory = universalis.BuildWorldDirectory();
            procurement = cleanup.Track(new ProcurementController(
                Framework,
                PlayerState,
                CommandManager,
                retainerListings,
                universalis,
                new ProcurementPlannerService(),
                marketPurchase,
                new VnavmeshService(PluginInterface),
                new LifestreamService(PluginInterface, () => PlayerState.IsLoaded ? PlayerState.CharacterName : string.Empty),
                taskbarAttention,
                procurementLedger,
                automation,
                configuration,
                automationLog,
                discovery: marketDiscovery,
                priceMemory: () => priceMemory.Memory,
                characterId: () => PlayerState.IsLoaded ? PlayerState.ContentId : 0,
                tradeLedger: tradeLedger,
                worlds: worldDirectory,
                visitRefusals: visitRefusals));
            bagListing = cleanup.Track(new BagListingController(
                Framework,
                CommandManager,
                PlayerState,
                retainerListings,
                universalis,
                pricingStrategy,
                configuration,
                procurementLedger,
                automation,
                procurement,
                automationLog));
            // Defaults carry no cost floors: running on them after a settings file failed
            // to load would undercut purchased stock below cost. Nothing starts until the
            // user has restored that file or chosen to replace it.
            automation.IsStartBlocked = () => procurement.IsActive || bagListing.IsBusy || configuration.SettingsUnreadable;
            procurement.IsStartBlocked = () => automation.IsActive || bagListing.IsBusy || bagListing.IsAutomaticRunDue ||
                                               configuration.SettingsUnreadable;
            bagListing.IsStartBlocked = () => configuration.SettingsUnreadable;
            stockAutomation = new StockAutomationController(configuration, automation, procurement, bagListing);
            automation.ReadBagPortfolio = () => EstimateBagPortfolio(retainerListings);
            automation.CanRefreshPortfolioInventory = () => PlayerState.IsLoaded && !bagListing.IsBusy;
            wealthHistory = cleanup.Track(new WealthHistoryService(Framework, automation.PortfolioSnapshot, automationLog,
                PluginInterface.ConfigDirectory.FullName,
                characterId: () => PlayerState.IsLoaded ? PlayerState.ContentId : 0,
                // On a trip the gil is already spent while part of the stock is not priced yet.
                canRecord: () => retainerListings.IsPlayerInventoryReady && !automation.IsActive && !bagListing.IsBusy &&
                                 !procurement.IsActive && !automation.ListedSinceCounted,
                readStockCost: StockCost,
                readBooks: () => tradeLedger.Books.ToData()));
            marketScan = cleanup.Track(new MarketScanService(
                new MarketScanSource(universalis, marketStatistics),
                configuration,
                () => priceMemory.Memory,
                HomeWorldName,
                () => automation.KnownRetainerNames,
                () => retainerListings.OwnedRetainerIds,
                universalis.LookupItem,
                universalis.ResolveWorldName,
                automationLog,
                offerLines: marketDiscovery.Offer,
                listingValue: () => procurement.ListingValueTarget,
                // The other region is scanned only while shopping may travel there.
                regions: () => worldDirectory.ShoppingRegions(HomeWorldName(), procurement.CrossRegionShoppingActive)));
            steadyGoods = cleanup.Track(new SteadyGoodsService(
                new MarketScanSource(universalis, marketStatistics),
                configuration,
                PluginInterface.ConfigDirectory.FullName,
                () => PlayerState.IsLoaded ? PlayerState.ContentId : 0,
                HomeWorldName,
                universalis.TradeableGoods,
                universalis.LookupItem,
                universalis.ResolveWorldName,
                () => worldDirectory.ShoppingRegions(HomeWorldName(), procurement.CrossRegionShoppingActive),
                mayChangeLines: () => PlayerState.IsLoaded && !procurement.IsActive,
                isHeld: procurement.Holds,
                automationLog,
                gilForATrip: () => procurement.SteadyGilForATrip,
                tradesThem: () => procurement.OwnsPositionCosts));
            retainerSales = cleanup.Track(new RetainerSaleService(
                ChatGui,
                configuration,
                () => priceMemory.Memory,
                () => automation.KnownListings.Select(x => (x.ItemId, x.IsHighQuality, x.Quantity, x.AskingUnitPrice)),
                universalis.LookupItem,
                automationLog,
                book: tradeLedger.Sold));
            retainerSales.SaleRecorded += OnSaleRecorded;
            cleanup.Add("sale events", () => retainerSales.SaleRecorded -= OnSaleRecorded);
            automation.AllRetainersChecked += OnAllRetainersChecked;
            cleanup.Add("retainer check event", () => automation.AllRetainersChecked -= OnAllRetainersChecked);
            MarketBoard.TaxRatesReceived += OnTaxRatesReceived;
            cleanup.Add("seller fee event", () => MarketBoard.TaxRatesReceived -= OnTaxRatesReceived);
            Framework.Update += OnFrameworkUpdate;
            cleanup.Add("framework update", () => Framework.Update -= OnFrameworkUpdate);
            dashboard = new DashboardWindow(
                configuration, automation, procurement, bagListing, universalis, procurementLedger, marketData,
                automationLog, stockAutomation, wealthHistory, priceMemory, marketScan, tradeLedger, marketDiscovery, steadyGoods);
            guidedProcurement = new GuidedProcurementWindow(procurement);
            automation.RetainerInterfaceOpened += OnRetainerInterfaceOpened;
            cleanup.Add("retainer window event", () => automation.RetainerInterfaceOpened -= OnRetainerInterfaceOpened);
            procurement.GuidedReviewRequested += OnGuidedReviewRequested;
            cleanup.Add("guided review event", () => procurement.GuidedReviewRequested -= OnGuidedReviewRequested);

            windowSystem.AddWindow(dashboard);
            windowSystem.AddWindow(guidedProcurement);
            cleanup.Add("windows", windowSystem.RemoveAllWindows);
            PluginInterface.UiBuilder.Draw += windowSystem.Draw;
            cleanup.Add("window drawing", () => PluginInterface.UiBuilder.Draw -= windowSystem.Draw);
            PluginInterface.UiBuilder.OpenMainUi += ToggleDashboard;
            cleanup.Add("main window button", () => PluginInterface.UiBuilder.OpenMainUi -= ToggleDashboard);
            PluginInterface.UiBuilder.OpenConfigUi += ToggleDashboard;
            cleanup.Add("settings button", () => PluginInterface.UiBuilder.OpenConfigUi -= ToggleDashboard);
            CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
            {
                HelpMessage = "Open Smart Undercutter. /sub start keeps retainers stocked; /sub stop stops all automation; /sub guided opens a manual deal route.",
            });
            cleanup.Add("chat command", () => CommandManager.RemoveHandler(CommandName));
            PluginLog.Information("Smart Undercutter initialized.");
        }
        catch
        {
            // Dalamud does not call Dispose on a plugin whose constructor threw.
            Cleanup();
            throw;
        }
    }

    private void Cleanup() => cleanup.Run((step, ex) =>
        PluginLog.Warning(ex, "Smart Undercutter could not undo '{Step}' cleanly.", step));

    /// <summary>
    /// Add the rules this plugin ships with, once each. Lines the user changed or
    /// made buyable on purpose are never overwritten.
    /// </summary>
    private void SeedRules()
    {
        if (configuration.Current.ProcurementRules.Count == 0)
        {
            configuration.Current.ProcurementRules.AddRange(universalis.CreateFavoriteRules());
            configuration.Save();
        }
        if (!configuration.Current.FavoriteRulesBackfilled)
        {
            foreach (var rule in universalis.CreateFavoriteRules())
            {
                if (configuration.Current.ProcurementRules.Any(x => x.ItemId == rule.ItemId))
                    continue;
                configuration.Current.ProcurementRules.Add(rule);
                automationLog.Add(AutomationLogLevel.Information,
                    $"Added the missing favorite {rule.ItemName} as preferred stock, priced on every world.");
            }
            configuration.Current.FavoriteRulesBackfilled = true;
            configuration.Save();
        }
        if (!configuration.Current.DyeRulesSeeded || !configuration.Current.MateriaRulesSeeded)
        {
            var liquidate = universalis.CreateLiquidationRules();
            foreach (var rule in liquidate)
            {
                var existing = configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == rule.ItemId);
                if (existing is null)
                    configuration.Current.ProcurementRules.Add(rule);
                else if (existing.LiquidateOnly)
                {
                    // Refresh a rule this plugin seeded, never one the user made
                    // buyable on purpose.
                    existing.ListFromBags = true;
                    existing.BagReserveQuantity = 0;
                    existing.MaximumSaleSlots = rule.MaximumSaleSlots;
                    existing.TargetStackSize = rule.TargetStackSize;
                }
            }
            configuration.Current.DyeRulesSeeded = true;
            configuration.Current.MateriaRulesSeeded = true;
            configuration.Save();
        }
        if (!configuration.Current.TomeMaterialRulesSeeded)
        {
            var tome = universalis.CreateTomeMaterialRules();
            foreach (var rule in tome)
            {
                var existing = configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == rule.ItemId);
                if (existing is null)
                    configuration.Current.ProcurementRules.Add(rule);
                else if (existing.LiquidateOnly)
                {
                    existing.ListFromBags = true;
                    existing.BagReserveQuantity = 0;
                    existing.TargetStackSize = rule.TargetStackSize;
                    existing.MaximumSaleSlots = rule.MaximumSaleSlots;
                }
            }
            automationLog.Add(AutomationLogLevel.Information,
                $"SELL-OFF matched {tome.Count}/{ResaleStockPolicy.TomeMaterialNames.Length} tomestone material name(s) " +
                "in the item sheet.");
            configuration.Current.TomeMaterialRulesSeeded = true;
            configuration.Save();
        }
        if (!configuration.Current.BuyableDyeRulesSeeded)
        {
            foreach (var rule in universalis.CreateBuyableDyeRules()
                         .Concat(universalis.CreateTradeableMateriaRules()))
                if (configuration.Current.ProcurementRules.All(x => x.ItemId != rule.ItemId))
                    configuration.Current.ProcurementRules.Add(rule);
            configuration.Current.BuyableDyeRulesSeeded = true;
            configuration.Save();
        }
        if (!configuration.Current.SecondaryLinesSeeded)
        {
            foreach (var rule in universalis.CreateSecondaryLineRules())
            {
                if (configuration.Current.ProcurementRules.Any(x => x.ItemId == rule.ItemId))
                    continue;
                configuration.Current.ProcurementRules.Add(rule);
                automationLog.Add(AutomationLogLevel.Information,
                    $"Added {rule.ItemName} as a secondary line: bought when the margin and demand work, " +
                    $"listed {rule.ListingStackSize} at a time.");
            }
            configuration.Current.SecondaryLinesSeeded = true;
            configuration.Save();
        }
        if (configuration.Current.ClearedLegacyMinimums.Count > 0 && !configuration.Current.ClearedLegacyMinimumsReported)
        {
            string Name(uint id) => configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == id)?.ItemName
                                    is { Length: > 0 } name ? name : $"item {id}";
            automationLog.Add(AutomationLogLevel.Information,
                $"OLD MINIMUMS CLEARED on {configuration.Current.ClearedLegacyMinimums.Count} item(s): " +
                string.Join("; ", configuration.Current.ClearedLegacyMinimums.Select(x =>
                    $"{Name(x.Key)} {x.Value.MinimumPrice:N0}" +
                    (x.Value.MinimumMarginPercent > 0 ? $" +{x.Value.MinimumMarginPercent:N0}%" : string.Empty) +
                    (x.Value.CostBasis > 0 ? $" (old cost {x.Value.CostBasis:N0})" : string.Empty))) +
                ". Older versions wrote these automatically; Settings > Pricing can put them back.");
            configuration.Current.ClearedLegacyMinimumsReported = true;
            configuration.Save();
        }
    }

    private IReadOnlyList<PortfolioBagStockEstimate> EstimateBagPortfolio(IRetainerListingService retainers)
    {
        var holdings = retainers.ReadBagListingCandidates()
            .Select(x => new PortfolioBagHolding(x.ItemId, x.ItemName, x.IsHighQuality, x.Quantity)).ToArray();
        var absorption = configuration.Current.EconomicPolicy.AnchorAbsorptionDays;
        var prices = holdings.GroupBy(x => (x.ItemId, x.IsHighQuality)).Select(group =>
        {
            uint? marketPrice = null;
            if (automation.ObservedHomePrices.TryGetValue(group.Key.ItemId, out var observed))
            {
                // A few cheap units in a market that sells hundreds a day do not set the price.
                var perDay = priceMemory.Memory.LatestHome(group.Key.ItemId, group.Key.IsHighQuality,
                    DateTimeOffset.UtcNow, TimeSpan.FromDays(2))?.UnitsPerDay ?? 0m;
                var price = HomePriceReference.DepthAdjustedLowest(observed.Listings
                    .Where(x => x.IsHighQuality == group.Key.IsHighQuality && !retainers.OwnedRetainerIds.Contains(x.RetainerId) &&
                        MarketPriceSafety.IsSafeAutomaticUnitPrice(group.First().ItemName, x.PricePerUnit, x.Quantity))
                    .Select(x => (x.PricePerUnit, x.Quantity)), perDay, absorption);
                marketPrice = price > 0 ? price : null;
            }
            marketPrice ??= automation.LastEstimatedHomePrice(group.Key.ItemId, group.Key.IsHighQuality);
            var cost = configuration.Current.GetEffectiveRule(group.Key.ItemId).CostBasis;
            return new PortfolioBagPrice(group.Key.ItemId, group.Key.IsHighQuality, marketPrice, cost > 0 ? cost : null);
        }).ToArray();
        return BagStockValuationService.Estimate(holdings, configuration.Current.ProcurementRules,
            (uint)Math.Max(0, configuration.Current.BagListingReservePerItem), prices,
            configuration.Current.Fees.MarketTaxPercent);
    }

    private void OnCommand(string _, string arguments)
    {
        if (arguments.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase))
        {
            stockAutomation.Stop("Stopped with /sub stop. Start again from the dashboard when ready.");
        }
        else if (arguments.Trim().Equals("start", StringComparison.OrdinalIgnoreCase))
        {
            stockAutomation.Start();
            dashboard.IsOpen = true;
        }
        else if (arguments.Trim().Equals("guided", StringComparison.OrdinalIgnoreCase))
            procurement.RunGuidedNow();
        else
            ToggleDashboard();
    }

    private static string? HomeWorldName()
    {
        if (!PlayerState.IsLoaded)
            return null;
        try
        {
            var name = PlayerState.HomeWorld.Value.Name.ToString();
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        // Each on its own: one that keeps failing must not keep the others from saving.
        Guarded("settings", () => { configuration.Update(); ReportSaveProblem(); });
        Guarded("price memory", () => priceMemory.Update());
        Guarded("trade books", () => tradeLedger.Update(stockAutomation.IsRunning));
        Guarded("market scan", () => marketScan.Update());
        Guarded("steady goods", () => steadyGoods.Update());
    }

    private readonly Dictionary<string, DateTimeOffset> failedUpdates = [];

    private void Guarded(string what, System.Action update)
    {
        try
        {
            update();
        }
        catch (Exception ex)
        {
            // This runs every frame. Once a minute says as much as sixty times a second.
            var now = DateTimeOffset.UtcNow;
            if (failedUpdates.TryGetValue(what, out var last) && now - last < TimeSpan.FromMinutes(1))
                return;
            failedUpdates[what] = now;
            PluginLog.Warning(ex, $"The update of the {what} failed.");
            automationLog.Add(AutomationLogLevel.Warning, $"The update of the {what} failed ({ex.Message}). It is tried again.");
        }
    }

    private void ReportSaveProblem()
    {
        var problem = configuration.SaveProblem;
        if (problem is not null == saveProblemReported)
            return;
        saveProblemReported = problem is not null;
        if (problem is null)
            automationLog.Add(AutomationLogLevel.Information, "The settings are being saved again.");
        else
            automationLog.Add(AutomationLogLevel.Error,
                $"SETTINGS NOT SAVED: {problem} Shopping waits, and saving is tried again every half minute.");
    }

    // A sold slot is refilled at the next retainer check. Bring that check forward,
    // so the slot sits empty for about a minute rather than until the next pass.
    private void OnSaleRecorded(RetainerSale sale)
    {
        // The sale may just have shown what this city charges.
        automation.ApplySellerFees();
        if (configuration.Current.RelistAfterSale)
            automation.RequestEarlyCheck(
                $"Sold {sale.ItemName}{(sale.IsHighQuality ? " HQ" : string.Empty)} x{sale.Quantity}; refilling the slot.");
    }

    // What everything held for trade had cost, as the Overview counts it. Null until all retainers have been checked.
    private ulong? StockCost() => procurement.HeldTradeStock() is not { } held ? null
        : StockOverview.Place(0, 0, StockOverview.Build(held, tradeLedger.Books.Positions(), automation.KnownListings,
            automation.KnownBagStock, [], (_, _) => 0m, DateTimeOffset.UtcNow)).Worth;

    private void OnAllRetainersChecked(int listings, uint wallet) =>
        tradeLedger.PassCompleted(listings, procurement.HeldTradeStock(), procurement.SavedPositionCosts(), wallet);

    // Sent when the player asks a retainer vocate what each city charges sellers. The
    // keys are the game's own town numbers, the ones retainers carry.
    private void OnTaxRatesReceived(IMarketTaxRates rates)
    {
        tradeLedger.TownFeesQuoted(new Dictionary<uint, decimal>
        {
            [1] = rates.LimsaLominsaTax,
            [2] = rates.GridaniaTax,
            [3] = rates.UldahTax,
            [4] = rates.IshgardTax,
            [7] = rates.KuganeTax,
            [10] = rates.CrystariumTax,
            [12] = rates.SharlayanTax,
            [14] = rates.TuliyollalTax,
        }, validUntil: null);
        automation.ApplySellerFees();
    }

    private void OnRetainerInterfaceOpened()
    {
        if (configuration.Current.OpenDashboardOnRetainer)
            dashboard.IsOpen = true;
    }

    private void OnGuidedReviewRequested()
    {
        guidedProcurement.IsOpen = true;
        guidedProcurement.BringToFront();
    }

    private void ToggleDashboard() => dashboard.Toggle();

    public void Dispose() => Cleanup();
}
