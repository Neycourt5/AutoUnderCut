using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Windows;

/// <summary>
/// The dashboard. Overview answers "how is it going"; every other tab holds the detail
/// behind one part of it. Everything here is read from the services. No purchase or price
/// depends on anything worked out in a window.
/// </summary>
public sealed partial class DashboardWindow : Window
{
    private enum Tab { Overview, Stock, Shopping, Markets, Results, Settings, Activity }

    private static readonly Tab[] Tabs = Enum.GetValues<Tab>();

    private readonly ConfigurationService configuration;
    private readonly AutomationController automation;
    private readonly ProcurementController procurement;
    private readonly BagListingController bagListing;
    private readonly IUniversalisService universalis;
    private readonly ProcurementLedger procurementLedger;
    private readonly IMarketDataService marketData;
    private readonly AutomationLog log;
    private readonly StockAutomationController stockAutomation;
    private readonly WealthHistoryService wealthHistory;
    private readonly PriceMemoryService priceMemory;
    private readonly MarketScanService marketScan;
    private readonly TradeLedgerService tradeLedger;
    private readonly MarketDiscoveryService marketDiscovery;
    private readonly SteadyGoodsService steadyGoods;

    // Set to bring a tab to the front on the next frame: how one screen links to another.
    private Tab? openTab;
    private bool configurationDirty;
    private bool backupInTheWay;
    private DateTimeOffset now = DateTimeOffset.UtcNow;

    public DashboardWindow(
        ConfigurationService configuration,
        AutomationController automation,
        ProcurementController procurement,
        BagListingController bagListing,
        IUniversalisService universalis,
        ProcurementLedger procurementLedger,
        IMarketDataService marketData,
        AutomationLog log,
        StockAutomationController stockAutomation,
        WealthHistoryService wealthHistory,
        PriceMemoryService priceMemory,
        MarketScanService marketScan,
        TradeLedgerService tradeLedger,
        MarketDiscoveryService marketDiscovery,
        SteadyGoodsService steadyGoods)
        : base("Smart Undercutter##Dashboard")
    {
        this.configuration = configuration;
        this.automation = automation;
        this.procurement = procurement;
        this.bagListing = bagListing;
        this.universalis = universalis;
        this.procurementLedger = procurementLedger;
        this.marketData = marketData;
        this.log = log;
        this.stockAutomation = stockAutomation;
        this.wealthHistory = wealthHistory;
        this.priceMemory = priceMemory;
        this.marketScan = marketScan;
        this.tradeLedger = tradeLedger;
        this.marketDiscovery = marketDiscovery;
        this.steadyGoods = steadyGoods;
        Size = new Vector2(980, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(820, 520),
            MaximumSize = new Vector2(float.MaxValue),
        };
    }

    public override void Draw()
    {
        now = DateTimeOffset.UtcNow;
        DrawHeader();
        if (ImGui.BeginTabBar("DashboardTabs"))
        {
            var wanted = openTab;
            openTab = null;
            foreach (var tab in Tabs)
            {
                if (!ImGui.BeginTabItem(tab.ToString(), wanted == tab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
                    continue;
                // The page scrolls; the status and the tabs stay in sight.
                ImGui.BeginChild(tab.ToString(), Vector2.Zero, false);
                switch (tab)
                {
                    case Tab.Overview: DrawOverview(); break;
                    case Tab.Stock: DrawStock(); break;
                    case Tab.Shopping: DrawShopping(); break;
                    case Tab.Markets: DrawMarkets(); break;
                    case Tab.Results: DrawResults(); break;
                    case Tab.Settings: DrawSettings(); break;
                    case Tab.Activity: DrawActivity(); break;
                }
                ImGui.EndChild();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        if (!configurationDirty)
            return;
        // Edits apply at once and are written when they pause, not once per frame.
        configurationDirty = false;
        configuration.SaveSoon();
    }

    private void SaveConfiguration()
    {
        configuration.Save();
        configurationDirty = false;
    }

    // ---- Header ---------------------------------------------------------------

    private void DrawHeader()
    {
        var (color, state, detail, issue) = Numbers.Activity;
        var button = new Vector2(82, 30) * Ui.Scale;
        if (ImGui.BeginTable("header", 2))
        {
            ImGui.TableSetupColumn("state", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("run", ImGuiTableColumnFlags.WidthFixed, button.X * 2 + ImGui.GetStyle().ItemSpacing.X);
            ImGui.TableNextColumn();
            Ui.State(color, state, wrap: false);
            // One line, whatever it says, so the page below never jumps.
            ImGui.TextColored(Ui.Muted, detail);
            Ui.Tip(detail);
            ImGui.TableNextColumn();
            ImGui.BeginDisabled(issue is not null);
            if (ImGui.Button("Start", button))
            {
                stockAutomation.Start();
                figures = null;
            }
            ImGui.EndDisabled();
            Ui.Tip(issue ?? "Keeps your retainers stocked: checks prices, lists from your bags, buys good deals and collects gil, " +
                "over and over, within the limits under Settings. Leave the retainer list open.");
            ImGui.SameLine();
            if (ImGui.Button("Stop", button))
            {
                stockAutomation.Stop();
                figures = null;
            }
            Ui.Tip("Stops everything now and keeps it off until you press Start again.");
            ImGui.EndTable();
        }
        if (configuration.SettingsUnreadable)
            DrawUnreadableSettings();
        else if (!configuration.Current.KeepsRetainersStocked && !stockAutomation.IsBusy && issue is not null)
            ImGui.TextColored(Ui.Muted, $"To start: {issue}");
        if (procurement.StrandedOn is { } world)
        {
            Ui.State(configuration.Current.KeepsRetainersStocked ? Ui.Warning : Ui.Muted,
                $"You are on {world}. Your retainers can only be checked at home.", wrap: false);
            ImGui.SameLine();
            ImGui.BeginDisabled(procurement.TravelReadinessIssue is not null || stockAutomation.IsBusy);
            if (ImGui.SmallButton("Go home"))
                procurement.ReturnHomeNow();
            ImGui.EndDisabled();
            Ui.Tip(procurement.TravelReadinessIssue ?? "Travels home and opens the summoning bell. Nothing is bought.");
        }
        if (procurement.UnconfirmedPurchase is { } open)
            Ui.State(Ui.Warning, $"The game has not confirmed {open.ItemName} x{open.Quantity} for {Ui.Gil(open.Cost)} gil on {open.World} yet. " +
                "Nothing else is bought until that is settled, and it is never sent again.");
        ImGui.Spacing();
    }

    private readonly record struct Activity(Vector4 Color, string State, string Detail, string? StartIssue);

    private Activity CurrentActivity(string retainers, string trip)
    {
        if (configuration.SettingsUnreadable)
            return new(Ui.Critical, "Your settings could not be loaded", "Nothing runs until you decide what to do with them.",
                "The settings file could not be loaded.");
        var on = configuration.Current.KeepsRetainersStocked;
        var partly = PartlyOn(configuration.Current);
        var detail = procurement.IsActive ? procurement.Status.Detail
            : automation.IsActive ? automation.Status.Detail
            : bagListing.IsBusy ? bagListing.Status.Detail
            : procurement.RequiresManualRestart || procurement.IsWaitingToReturnHome ? procurement.Status.Detail
            : automation.RequiresManualRestart ? automation.Status.Detail
            : partly is not null ? $"{partly} Start switches everything on."
            : !on ? "Check your limits under Settings, open a summoning bell and press Start."
            : !bagListing.IsRetainerListOpen ? "Waiting for the retainer list of a summoning bell to open."
            : $"{retainers} Shopping: {trip}";
        var (color, state) = stockAutomation.NeedsAttention ? (Ui.Warning, "Stopped, needs you")
            : procurement.IsActive ? (Ui.Good, "Shopping")
            : bagListing.IsBusy ? (Ui.Good, "Listing stock")
            : automation.IsActive ? (Ui.Good, "Checking retainers")
            : on ? (Ui.Good, "On")
            : partly is not null ? (Ui.Warning, "Partly on")
            : (Ui.Muted, "Off");
        return new(color, state, detail, stockAutomation.StartIssue);
    }

    /// <summary>What rests while the rest runs, or null when everything is on or nothing is.</summary>
    private static string? PartlyOn(Configuration config)
    {
        if (config.KeepsRetainersStocked || !config.AutomationEnabled && !config.AutomaticProcurementEnabled)
            return null;
        var resting = new (bool On, string Name)[]
        {
            (config.AutomationEnabled, "checking prices"),
            (config.ProcessAllRetainers, "checking every retainer"),
            (config.RepeatBellRuns, "repeating the check"),
            (config.AllowAutomaticWrites, "changing prices"),
            (config.AllowAutomaticListing && config.AutomaticCuratedBagListingEnabled, "listing stock"),
            (config.AutomaticProcurementEnabled, "shopping"),
            (config.AllowAutomaticPurchases, "buying"),
        }.Where(x => !x.On).Select(x => x.Name).ToArray();
        return resting.Length > 0 ? $"Switched off: {string.Join(", ", resting)}." : "It shops by world tour.";
    }

    private void DrawUnreadableSettings()
    {
        Ui.Wrapped("The defaults know nothing about what your stock cost and would sell it below cost, so nothing starts and nothing is " +
            "saved until you decide. To get your settings back, close the game, copy SmartUndercutBot.json.bak over " +
            "SmartUndercutBot.json, then start the game again." +
            (configuration.UnreadableSettingsCopy is { } copy ? $" The unreadable file was kept as {copy}." : string.Empty), Ui.Critical);
        ImGui.BeginDisabled(!ImGui.GetIO().KeyCtrl);
        if (ImGui.Button("Give up on the old settings and start from defaults"))
            backupInTheWay = !configuration.ReplaceUnreadableSettings();
        ImGui.EndDisabled();
        Ui.Tip("Hold Ctrl and click. Item rules, limits and tracked costs start from scratch. " +
            "The unreadable file stays on disk, and so does the last good backup, as SmartUndercutBot.json.before-defaults with the date.");
        if (backupInTheWay)
            Ui.Wrapped("Nothing was changed: SmartUndercutBot.json.bak, your last good settings, could not be copied aside and would have been lost. " +
                "Check that the disk is not full and that no other program has the file open, then try again.", Ui.Critical);
    }

    // ---- Figures --------------------------------------------------------------

    private readonly record struct Notice(Vector4 Color, string Text, Tab? More = null);

    private sealed record Figures(
        TradeTotals Today, TradeTotals Yesterday, TradeTotals Week, TradeTotals WeekBefore, TradeTotals Month,
        IReadOnlyList<Ui.Bar> Days, IReadOnlyList<StockLine> Stock, MoneyPlacement Money, PortfolioValuation Portfolio,
        SellerFeeAdvice? Fees, IReadOnlyList<Notice> Notices, int SlotsInUse, int Slots, int Ready,
        Activity Activity, string Retainers, string Bags, string Trip, string? LastTrip, string Room);

    private Figures? figures;
    private DateTimeOffset figuresAt;

    // Counted once a second at most, however many places on screen ask for them. Buttons that
    // change what is going on clear them, so the answer shows at once.
    private Figures Numbers => figures is { } ready && now - figuresAt < TimeSpan.FromSeconds(1) ? ready : Recount();

    private Figures Recount()
    {
        var books = tradeLedger.Books;
        var portfolio = automation.PortfolioSnapshot();
        var stock = StockOverview.Build(
            procurement.HeldTradeStock() ?? new Dictionary<(uint, bool), HeldStock>(),
            books.Positions(), automation.KnownListings, automation.KnownBagStock, books.Listings,
            (item, quality) => SoldAtHomePerDay(item, quality) * procurement.CaptureShareFor(item, quality), now);
        var week = books.Totals(now, 7);
        var fees = SellerCities.Advise(books.RetainersInUse(now), CityFees(), week.Revenue);
        var (used, slots) = automation.SaleSlots;
        var ready = procurement.ListableBagSlots;
        var (retainers, trip) = (RetainerText(), TripText());
        figuresAt = now;
        return figures = new(
            books.Totals(now, 1), books.Totals(now.AddDays(-1), 1), week, books.Totals(now.AddDays(-7), 7), books.Totals(now, 30),
            books.Daily(now, ChartDays).Select(x => DayBar(x.Date, x.Record, books.StartedAt)).ToArray(),
            stock, StockOverview.Place(portfolio.PlayerGil, portfolio.RetainerGil, stock), portfolio, fees, Notices(books, fees, stock),
            used, slots, ready, CurrentActivity(retainers, trip), retainers, BagText(ready, used < slots), trip, LastTripText(books), RoomText());
    }

    /// <summary>Units the home market buys in a day, from the last trip or else the last market scan.</summary>
    private decimal SoldAtHomePerDay(uint itemId, bool highQuality) => procurement.HomeSalesPerDay(itemId, highQuality) is > 0 and var live
        ? live : priceMemory.Memory.LatestHome(itemId, highQuality, now, TimeSpan.FromDays(2))?.UnitsPerDay ?? 0;

    /// <summary>What each city charges this week: what a vocate quoted, or else what Universalis reports.</summary>
    private IReadOnlyDictionary<uint, decimal> CityFees()
    {
        var fees = new Dictionary<uint, decimal>(marketScan.TownFees);
        foreach (var (town, reading) in tradeLedger.Books.TownFees)
            if (reading is { FromWindow: false } && reading.ValidUntil > now)
                fees[town] = reading.Percent;
        return fees;
    }

    // Lists are rebuilt about once a second, and only the ones in sight.
    private readonly Dictionary<DataTable, DateTimeOffset> filledAt = [];

    private bool IsDue(DataTable table)
    {
        if (filledAt.TryGetValue(table, out var at) && now - at < TimeSpan.FromSeconds(1))
            return false;
        filledAt[table] = now;
        return true;
    }

    /// <summary>Have a list rebuilt on the next frame, for example because its filter changed.</summary>
    private void Refill(DataTable table) => filledAt.Remove(table);

    private string ItemName(uint itemId) => configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == itemId)?.ItemName
        is { Length: > 0 } name ? name : $"Item #{itemId}";
}
