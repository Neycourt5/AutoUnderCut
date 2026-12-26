using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Windows;

/// <summary>Every setting, one page per subject. Edits apply at once; the usual value is one right-click away.</summary>
public sealed partial class DashboardWindow
{
    private enum Page { Money, Holdings, Trips, Items, Pricing, Listing, Markets, Automation }

    private static readonly (Page Page, string Name)[] Pages =
    [
        (Page.Money, "Money"), (Page.Holdings, "Stock levels"), (Page.Trips, "Trips"), (Page.Items, "Items"),
        (Page.Pricing, "Pricing"), (Page.Listing, "Listing"), (Page.Markets, "Markets"), (Page.Automation, "Automation"),
    ];

    private static readonly Configuration Usual = new();
    private Page page;

    private void DrawSettings()
    {
        ImGui.BeginChild("pages", new Vector2(116 * Ui.Scale, 0), false);
        foreach (var (item, name) in Pages)
            if (ImGui.Selectable(name, page == item))
                page = item;
        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild("page", Vector2.Zero, false);
        if (page is not (Page.Items or Page.Pricing))
            ImGui.TextColored(Ui.Muted, "Point at a name to see what it does. Right-click a field to go back to its usual value.");
        switch (page)
        {
            case Page.Money: DrawMoneyPage(); break;
            case Page.Holdings: DrawHoldingsPage(); break;
            case Page.Trips: DrawTripsPage(); break;
            case Page.Items: DrawItemsPage(); break;
            case Page.Pricing: DrawPricingPage(); break;
            case Page.Listing: DrawListingPage(); break;
            case Page.Markets: DrawMarketsPage(); break;
            case Page.Automation: DrawAutomationPage(); break;
        }
        ImGui.EndChild();
    }

    // ---- Pages ----------------------------------------------------------------

    private void DrawMoneyPage()
    {
        var config = configuration.Current;
        if (Section("Spending"))
        {
            Switch("Use all available gil", "Every trip may spend the whole wallet except the gil kept back. Off: a trip spends at most the amount below.",
                static x => x.ReinvestAvailableGil, static (x, v) => x.ReinvestAvailableGil = v);
            if (!config.ReinvestAvailableGil)
                Amount("Most gil per trip", "Starts again after each return home.", 1_000, 100_000_000,
                    static x => x.ProcurementBudget, static (x, v) => x.ProcurementBudget = v);
            Amount("Gil never spent", "Always stays in your wallet, so there is enough for a teleport home.", 0, 100_000_000,
                static x => x.ProcurementTravelReserve, static (x, v) => x.ProcurementTravelReserve = v);
            Amount("Gil needed for a trip", "While your bags can fill every open sale slot and a few more listings wait there, no trip leaves with less " +
                "than this. Otherwise 300,000 is enough. A trip you start by hand does not wait for it. 0: any amount will do.", 0, 100_000_000,
                static x => x.ShoppingTripMinimumGil, static (x, v) => x.ShoppingTripMinimumGil = v);
            Percent("Gil for other spare stock", "Once every sale slot is covered by stock you already hold, at most this share of your gil goes into " +
                "spare stock outside your preferred lines. Preferred lines are not limited by it.", 0, 100,
                static x => x.ProcurementBufferGilPercent, static (x, v) => x.ProcurementBufferGilPercent = v);
            Percent("Margin of a really good deal", "A lot of any other line with at least this margin may take all your gil, and is bought even while " +
                "plenty waits in your bags. It also has to earn the least profit of a lot every day, and at least 25,000 gil, in each sale slot it " +
                $"fills. A lot that takes longer than {InventoryCoveragePolicy.FirstLotMaximumDays:0} days to sell has to bring back " +
                $"{LongLot.Return:0} times its cost by then instead, and earn that profit once for each sale slot it fills, {ProcurementEconomicPolicy.LongLotLeastListings} times " +
                "at least. The limits for opportunistic lines and slow goods still hold. 0: no such exception.", 0, 1_000,
                static x => x.ProcurementGoodDealRoiPercent, static (x, v) => x.ProcurementGoodDealRoiPercent = v);
            ImGui.EndTable();
        }
        if (Section("Smallest margin", "Profit against what a lot costs, after the buyer tax and the seller fee. A lower margin finds more to buy and earns " +
                "less on each sale, with less room for a price that falls before the stock sells."))
        {
            Percent("Preferred lines that sell fast", "Popcorn, potages and raid potions, as long as they count as fast sellers below.", 0, 1_000,
                static x => x.ProcurementFastMoverRoiPercent, static (x, v) => x.ProcurementFastMoverRoiPercent = v);
            Percent("Other lines that sell fast", "Anything else that counts as a fast seller below.", 8, 1_000,
                static x => x.ProcurementHighVolumeRoiPercent, static (x, v) => x.ProcurementHighVolumeRoiPercent = v);
            Percent("Slower lines", "Worth a full listing, but not a fast seller.", 0, 1_000,
                static x => x.ProcurementMinimumRoiPercent, static (x, v) => x.ProcurementMinimumRoiPercent = v);
            Percent("Low-value lots", "A big percentage of very little is still very little, so these have to clear more.", 8, 1_000,
                static x => x.ProcurementLowValueRoiPercent, static (x, v) => x.ProcurementLowValueRoiPercent = v);
            Percent("Never below", "Nothing is bought under this margin, whatever the others say. Only the quick-sale margin below may go under it.", 8, 1_000,
                static x => x.ProcurementAbsoluteMinimumRoiPercent, static (x, v) => x.ProcurementAbsoluteMinimumRoiPercent = v);
            Percent("To fill empty slots", "If a plan leaves sale slots empty, preferred and fast lines are looked at again with this margin. It does nothing " +
                "unless it is lower than the margin of slower lines.", 0, 1_000,
                static x => x.ProcurementFillRoiPercent, static (x, v) => x.ProcurementFillRoiPercent = v);
            ImGui.EndTable();
        }
        if (Section("Quick sales (optional)", "A thinner margin for a lot your own listings should sell almost at once, because there is hardly any time for its " +
                "price to fall. Off unless you set a margin."))
        {
            Percent("Margin for quick sales", "0 is off. 12 to 15% is a sensible first try. On invented markets 12% earned more in every situation tested. In 90 days " +
                "of real home prices, about one in ten lots bought at 12% and sold within a day would have ended at a small loss, against one in seventeen at 20%.",
                0, 1_000, static x => x.ProcurementQuickSaleRoiPercent,
                // Steps from off straight to the smallest margin allowed, and back.
                static (x, v) => x.ProcurementQuickSaleRoiPercent = v <= 0 || v == 7m && x.ProcurementQuickSaleRoiPercent == 8m ? 0 : Math.Max(8m, v));
            ImGui.BeginDisabled(config.ProcurementQuickSaleRoiPercent <= 0);
            Number("Sold again within", "How soon your own listings should have sold the lot, counting everything of it you already hold.", 0.25m, 3m, 0.25f, "%g d",
                static x => x.ProcurementQuickSaleDays, static (x, v) => x.ProcurementQuickSaleDays = v);
            ImGui.EndDisabled();
            ImGui.EndTable();
        }
        if (Section("Smallest profit"))
        {
            Amount("Per lot", "A lot that should earn less is left, however good its percentage. Preferred lines included.", 0, 100_000_000,
                static x => x.ProcurementMinimumProfitPerSaleSlot, static (x, v) => x.ProcurementMinimumProfitPerSaleSlot = v);
            Amount("Per unit", "The least one unit has to earn.", 0, 100_000_000,
                static x => x.ProcurementMinimumProfitPerUnit, static (x, v) => x.ProcurementMinimumProfitPerUnit = v);
            ImGui.EndTable();
        }
        if (Section("What counts as a fast seller", "Both are needed. A cheap item that sells quickly brings its gil back fast, but there is hardly any of it."))
        {
            Number("Units sold a day, at least", "By everybody on your home world together.", 10, 10_000, 5, "%g",
                static x => x.ProcurementHighVolumeMinimumSalesPerDay, static (x, v) => x.ProcurementHighVolumeMinimumSalesPerDay = v);
            Amount("Worth of a full listing, at least", string.Empty, 150_000, 100_000_000,
                static x => x.ProcurementHighVolumeMinimumValuePerSlot, static (x, v) => x.ProcurementHighVolumeMinimumValuePerSlot = v);
            ImGui.EndTable();
        }
    }

    private void DrawHoldingsPage()
    {
        var config = configuration.Current;
        if (Section("How much to hold", "Counted in days of what your own listings sell, with everything on sale and in your bags. Up to the first number an offer " +
                "needs the usual margin. Stock behind that waits until all of it has sold, while its price can fall and its gil cannot buy anything else, " +
                "so the more there is already, the better the next offer has to be."))
        {
            StockUp(config);
            Number("Preferred lines", "Bought up to this many days at the usual margin, and up to a third of them while plenty waits in your bags.",
                0.25m, 7m, 0.5f, "%g d",
                static x => x.ProcurementPreferredCoverageDays, static (x, v) => x.ProcurementPreferredCoverageDays = v);
            Number("Secondary lines", "Other markets with real value and demand.", 0.25m, 7m, 0.25f, "%g d",
                static x => x.ProcurementSecondaryCoverageDays, static (x, v) => x.ProcurementSecondaryCoverageDays = v);
            Number("Opportunistic lines", "Small or slow deals.", 0.1m, 2m, 0.1f, "%g d",
                static x => x.ProcurementOpportunisticCoverageDays, static (x, v) => x.ProcurementOpportunisticCoverageDays = v);
            Number("More margin for each further day", "A small number buys more ahead, a large one keeps more of your gil free. 0: nothing is bought past the days above, except for the single lot described below.",
                0, 1_000, 1, "%g%%", static x => x.ProcurementMarginPointsPerDay, static (x, v) => x.ProcurementMarginPointsPerDay = v);
            Number("Never more than", "However good an offer is. Of a line that is not preferred, and that you have none of, one single lot may take longer to " +
                $"sell: when {InventoryCoveragePolicy.FirstLotMaximumDays:0} days of sales bring back {LongLot.Return:0} times what it costs, " +
                "and earn the least profit of a lot. For food and potions no more days count than are set here.", 0.25m, 30m, 1, "%g d",
                static x => x.ProcurementMaximumCoverageDays, static (x, v) => x.ProcurementMaximumCoverageDays = v);
            Percent("Your share of the home market", "How much of everything sold at home your listings are taken to win, until a line has a record of its own. " +
                LearnedShares(), 5, 100, static x => x.ProcurementCaptureSharePercent, static (x, v) => x.ProcurementCaptureSharePercent = v);
            Number("Cheap stock to look past", "Cheaper listings that the market buys up within this time neither lower the price a deal is judged by nor your own " +
                "price. 0: the single cheapest listing always counts.", 0, 0.5m, 0.1f, "%g d",
                static x => x.ProcurementAnchorAbsorptionDays, static (x, v) => x.ProcurementAnchorAbsorptionDays = v);
            ImGui.EndTable();
            Ui.Wrapped(StockByMargin(config), Ui.Muted);
        }
        if (Section("Sale slots"))
        {
            Whole("Most listings of one item", "So one deep position cannot crowd out the rest. What is bought beyond it waits in your bags and goes up as these sell. " +
                    $"Only slots that would stay empty get more of the same, up to {BagListingPolicy.MostListingsToFillSlots}. Slow goods have one listing, and get " +
                    "a second one only there too.",
                1, 60, string.Empty, static x => x.ProcurementEmergencyMaximumSlotsPerItem, static (x, v) => x.ProcurementEmergencyMaximumSlotsPerItem = v);
            var counted = automation.LastKnownSaleSlotCapacity ?? 0;
            Switch("Fill every retainer", "Twenty sale slots for each one you have, counted at every full check. " + (counted > 0
                    ? $"Last time: {counted / 20} retainer(s), {counted} slots." : "Until the first one, the number below is used.") +
                " Off: only as many as you set, so some stay free for yourself.",
                static x => x.MatchSaleSlotsToRetainers, static (x, v) => x.MatchSaleSlotsToRetainers = v);
            if (!config.MatchSaleSlotsToRetainers || counted == 0)
                Whole("Slots to fill", "Twenty for each retainer. Lower it to keep some slots for yourself.", 1, 200, string.Empty,
                    static x => x.ProcurementTargetSaleSlots, static (x, v) => x.ProcurementTargetSaleSlots = v);
            Percent("Limit for opportunistic lines", "At this share no more of them are bought until some have sold.", 0, 100,
                static x => x.OpportunisticPortfolioMaximumPercent, static (x, v) => x.OpportunisticPortfolioMaximumPercent = v);
            ImGui.EndTable();
        }
        if (Section("Bags"))
        {
            Switch("Keep buying ahead", "Good deals are bought before a slot is open, up to the days of stock above. Off: a fixed number of spare listings is kept instead, " +
                    "and no trip leaves until enough slots are open.",
                static x => x.ContinueShoppingWhenStocked, static (x, v) => x.ContinueShoppingWhenStocked = v);
            if (!config.ContinueShoppingWhenStocked)
            {
                Whole("Spare listings to keep", string.Empty, 0, 50, string.Empty,
                    static x => x.ProcurementBagBufferStacks, static (x, v) => x.ProcurementBagBufferStacks = v);
                Amount("Worth of the spare stock", "Buying goes on while the spare stock is worth less than this. 0: only the number of listings counts.", 0, 999_999_999,
                    static x => x.ProcurementBufferValueTarget, static (x, v) => x.ProcurementBufferValueTarget = v);
                Whole("Open slots before a trip", "0: any open slot will do.", 0, 60, string.Empty,
                    static x => x.ShoppingTripMinimumFreeSaleSlots, static (x, v) => x.ShoppingTripMinimumFreeSaleSlots = v);
            }
            Whole("Bag slots kept free", "Buying stops when only this many are left.", 1, 100, string.Empty,
                static x => x.ProcurementInventoryReserve, static (x, v) => x.ProcurementInventoryReserve = v);
            ImGui.EndTable();
        }
        if (Section("End of the season"))
        {
            Day("Food and potions are used until", SeasonHelp, static x => x.ConsumableSeasonEnds, static (x, v) => x.ConsumableSeasonEnds = v);
            ImGui.EndTable();
        }
    }

    private static readonly string[] StockUpNames = StockUpStyle.All.Select(x => x.Name).ToArray();

    /// <summary>One choice for the numbers most of the balance hangs on. None is pressed when they are the player's own.</summary>
    private void StockUp(Configuration config)
    {
        Name("How much to stock up", "Careful: least gil in stock, and a line may sell out between two trips. Eager: the bags fill up, and more is bought at " +
            "ordinary margins. It sets the days for preferred lines and the margin for each further day.");
        var style = StockUpStyle.Of(config.ProcurementPreferredCoverageDays, config.ProcurementMarginPointsPerDay);
        var chosen = style;
        Ui.Switch(StockUpNames, ref chosen);
        if (chosen != style)
            Change(static (x, v) =>
            {
                x.ProcurementPreferredCoverageDays = v.Days;
                x.ProcurementMarginPointsPerDay = v.PointsPerDay;
            }, StockUpStyle.All[chosen]);
    }

    /// <summary>The numbers of this page at work on a preferred line, so nobody has to do the sum.</summary>
    private static string StockByMargin(Configuration config)
    {
        var policy = config.EconomicPolicy;
        var usual = policy.CoreHighVolumeRoiPercent;
        decimal Days(decimal margin) => policy.CoverageDaysFor(PortfolioTier.Core, margin, usual);
        var most = Days(100_000m);
        var steps = new[] { usual, usual + 20m, usual + 40m, usual + 80m }
            .Select(x => (Margin: x, Days: Days(x))).DistinctBy(x => x.Days).ToArray();
        var less = Days(usual) - policy.WhilePlentyWaits().CoverageDaysFor(PortfolioTier.Core, usual, usual);
        return steps.Length == 1
            ? $"With these numbers a preferred line is bought up to {steps[0].Days:0.#} days of stock, whatever the margin."
            : $"With these numbers a preferred line that sells fast is bought up to {string.Join(", ", steps.Select(x => $"{x.Days:0.#} days at {x.Margin:0}%"))}, " +
              $"and never past {most:0.#}." + (config.ContinueShoppingWhenStocked && less > 0
                  ? $" While plenty waits in your bags, only {Days(usual) - less:0.#} days instead of {Days(usual):0.#} are bought at {usual:0}%." : string.Empty);
    }

    private const string SeasonHelp = "The day new food and potions replace the ones you trade, such as the release of an expansion. Less and less of them is " +
        "bought as it comes near, and none in the last three days, so you are not left with stock nobody wants. Type it as 2027-02-23. Empty: no such day is known.";

    private string learnedShares = string.Empty;
    private DateTimeOffset learnedSharesAt;

    private string LearnedShares()
    {
        if (now - learnedSharesAt < TimeSpan.FromSeconds(10))
            return learnedShares;
        var measured = procurement.MeasuredCaptureShares();
        learnedSharesAt = now;
        return learnedShares = measured.Count == 0
            ? "Nothing learned yet."
            : $"Learned so far: {string.Join(", ", measured.Take(12).Select(x => $"{Ui.Item(ItemName(x.Key.ItemId), x.Key.IsHighQuality)} {x.Value:P0}"))}.";
    }

    private void DrawTripsPage()
    {
        var config = configuration.Current;
        if (Section("Trips"))
        {
            Switch("Compare before buying", "All worlds of a trip are read first and the best deals bought after. Off: each trip follows " +
                "a plan made from reported prices alone.", static x => x.PriorityShoppingEnabled, static (x, v) => x.PriorityShoppingEnabled = v, atOnce: true);
            Switch("Go straight to known deals", "Trips visit the few worlds where remembered prices show something your rules would buy, and are back in minutes. " +
                "Off: every trip is a full circuit.", static x => x.TargetedTripsEnabled, static (x, v) => x.TargetedTripsEnabled = v);
            Amount("Profit worth a trip", "Nobody checks your prices while you are away, so a trip has to promise at least this much.", 0, 100_000_000,
                static x => x.TargetedTripMinimumProfit, static (x, v) => x.TargetedTripMinimumProfit = v);
            Amount("The same with full bags", "While plenty waits in your bags, a trip has to promise at least this much. If they can also fill every open sale slot, " +
                    "deals are looked for six times less often, and at most once an hour.", 0, 100_000_000,
                static x => x.StockedTripMinimumProfit, static (x, v) => x.StockedTripMinimumProfit = v);
            Whole("Time for a trip", "How long a trip to known deals may take.", 10, 240, "min",
                static x => x.TargetedTripMinutes, static (x, v) => x.TargetedTripMinutes = v);
            Whole("Most worlds on a trip", string.Empty, 1, 20, string.Empty, static x => x.TargetedTripMaximumWorlds, static (x, v) =>
                (x.TargetedTripMaximumWorlds, x.TargetedTripMinimumWorlds) = (v, Math.Min(v, x.TargetedTripMinimumWorlds)));
            Whole("Time between searches", "How long after one trip the next may leave.", 5, 1_440, "min",
                static x => x.ProcurementIntervalMinutes, static (x, v) => x.ProcurementIntervalMinutes = v);
            Whole("Items read on each world", "More finds more, and takes longer: about six seconds for each.", 1, 40, string.Empty,
                static x => x.PriorityItemsPerWorld, static (x, v) => x.PriorityItemsPerWorld = v);
            Whole("Home prices are good for", "Older ones are read again before anything is judged by them.", 5, 30, "min",
                static x => x.HomePriceMaxAgeMinutes, static (x, v) => x.HomePriceMaxAgeMinutes = v);
            Whole("Prices elsewhere are known for", "An item seen on a world within this time is not looked up there again. It is still read once more before any purchase.",
                1, 168, "h", static x => x.ScoutKnowledgeMaxAgeHours, static (x, v) => x.ScoutKnowledgeMaxAgeHours = v);
            ImGui.EndTable();
        }
        if (Section("Full circuits", "A long trip that looks for prices nobody has reported. It only runs when too few worlds with known deals are left."))
        {
            Whole("When fewer worlds have deals than", string.Empty, 1, 20, string.Empty,
                static x => x.TargetedTripMinimumWorlds, static (x, v) => x.TargetedTripMinimumWorlds = Math.Min(v, x.TargetedTripMaximumWorlds));
            Whole("Time between circuits", string.Empty, 1, 168, "h", static x => x.FullCircuitIntervalHours, static (x, v) => x.FullCircuitIntervalHours = v);
            Switch("Visit every world", "Off: only the worlds without a recent price report are visited. Nearly all of them have one, so a full round mostly reads " +
                "what is known already, and takes well over an hour.", static x => x.FullCircuitReadsEveryWorld, static (x, v) => x.FullCircuitReadsEveryWorld = v);
            Whole("Most worlds on a circuit", string.Empty, 1, 64, string.Empty, static x => x.PriorityWorldsPerTrip, static (x, v) => x.PriorityWorldsPerTrip = v);
            Whole("Longest time comparing", "After this it buys the best of what it has seen.", 5, 480, "min",
                static x => x.PriorityMinutesPerTrip, static (x, v) => x.PriorityMinutesPerTrip = v);
            ImGui.EndTable();
        }
        if (Section("Travel"))
        {
            Switch("Shop in the other region too", "North America and Europe can visit each other for as long as Square Enix keeps that travel open. Worlds there are compared, " +
                "planned and bought on like any others. Off: only your home region. Worlds in Oceania are never visited.", static x => x.CrossRegionShoppingEnabled, static (x, v) => x.CrossRegionShoppingEnabled = v, atOnce: true);
            if (config.CrossRegionShoppingEnabled)
                Whole("Leave it out after failed travel", "When two visits there in a row do not start, shopping carries on in the home region for this long.",
                    1, 168, "h", static x => x.CrossRegionRetryHours, static (x, v) => x.CrossRegionRetryHours = v);
            Words("Command to reach a market board", "Lifestream takes you there with it. Try it in the chat first.", string.Empty,
                static x => x.MarketBoardTravelCommand, static (x, v) => x.MarketBoardTravelCommand = v.Trim() is { Length: > 0 } command
                    ? command : Usual.MarketBoardTravelCommand);
            Words("Command to reach a bell", "Used on the way back. Empty: the same as the market board. A quieter place than Limsa Lominsa, such as an estate, " +
                "works too if it has a summoning bell.", "same as the market board",
                static x => x.SummoningBellTravelCommand, static (x, v) => x.SummoningBellTravelCommand = v.Trim());
            ImGui.EndTable();
            if (procurement.CrossRegionOutdatedLifestream is { } old)
                Ui.State(Ui.Warning, $"{procurement.OtherRegionName} waits for a newer Lifestream: visits there need {LifestreamSupport.VisitsOtherRegion}, " +
                    $"and {old} is installed.");
            else if (procurement.CrossRegionRetryAt is { } again)
                Ui.State(Ui.Warning, $"Travel to {procurement.OtherRegionName} failed. It is tried again {Ui.When(again)}.");
        }
        if (Section("Tours and guided routes", "For the buttons on the Shopping tab."))
        {
            Whole("Items on a tour", "Each one is read on every world.", 1, 40, string.Empty,
                static x => x.LiveWorldStockHuntMaximumItems, static (x, v) => x.LiveWorldStockHuntMaximumItems = v);
            Whole("Only items you hold fewer of than", string.Empty, 1, 9_999, string.Empty,
                static x => x.LiveWorldStockThresholdPerItem, static (x, v) => x.LiveWorldStockThresholdPerItem = v);
            Whole("Most worlds on a guided route", string.Empty, 1, 20, string.Empty,
                static x => x.GuidedTourMaximumWorlds, static (x, v) => x.GuidedTourMaximumWorlds = v);
            Words("Where guided routes look", "Data centers or regions as Universalis names them, separated by commas. Trips made with \"Compare before buying\" off " +
                "look there too. All others follow the switch for the other region, above.",
                "North-America", static x => x.ProcurementDataCenter, static (x, v) => x.ProcurementDataCenter = ProcurementTravelPolicy.ShoppingScope(v));
            ImGui.EndTable();
        }
    }

    private void DrawListingPage()
    {
        if (Section("Listing from the bags"))
        {
            Switch("Fill empty sale slots", "Everything marked Sell under Stock > In your bags is listed whenever a slot is open.",
                static x => x.AutomaticCuratedBagListingEnabled, static (x, v) => x.AutomaticCuratedBagListingEnabled = v);
            Whole("Food and potions you keep", "This many of each stay in your bags for your own use and are never sold. For a single item, set it under " +
                "Stock > In your bags.", 0, 9_999, string.Empty, static x => x.BagListingReservePerItem, static (x, v) => x.BagListingReservePerItem = v,
                changed: () => bagListing.AmountKeptChanged());
            Amount("Worth of one listing", "For dyes, materia and other goods marked \"sized by worth\". 0 spreads all your stock evenly over the sale slots, which is " +
                $"about {Ui.Gil((long)procurement.ListingValueTarget)} gil for each right now. No listing is made larger than buyers usually take.", 0, 10_000_000,
                static x => x.ListingValueGoal, static (x, v) => x.ListingValueGoal = v == 0 ? 0 : Math.Max(10_000, v));
            ImGui.EndTable();
        }
        if (Section("When something sells"))
        {
            Switch("Notice sales at once", "Reads the game's own message about each sale. Without it a sale is only noticed at the next check.",
                static x => x.SaleTrackingEnabled, static (x, v) => x.SaleTrackingEnabled = v);
            Switch("Refill the slot right away", "Brings the next check forward to within a minute.",
                static x => x.RelistAfterSale, static (x, v) => x.RelistAfterSale = v);
            ImGui.EndTable();
        }
    }

    private void DrawMarketsPage()
    {
        if (Section("Reading prices", "From Universalis, where other players' reports are collected. They only decide where to look. Every purchase and every price " +
                "change is checked on the game's own board."))
        {
            Switch("Read prices on its own", string.Empty, static x => x.MarketScanEnabled, static (x, v) => x.MarketScanEnabled = v);
            Whole("Time between readings", "A fifth of the good deals are gone within two hours, so newer is better.", 10, 240, "min",
                static x => x.MarketScanIntervalMinutes, static (x, v) => x.MarketScanIntervalMinutes = v);
            Whole("Time between looks at other markets", "How often everything that sells well at home is compared with the rest of the region.", 6, 168, "h",
                static x => x.MarketDiscoveryScanHours, static (x, v) => x.MarketDiscoveryScanHours = v);
            ImGui.EndTable();
        }
        if (Section("New lines", "Food and medicine that keep selling well at home are added on their own, two at a time and six at most. They are never made preferred."))
        {
            Switch("Other goods too", "Also adds dyes, materials, gear and anything else in which your own buying rules find enough profit. Off: they are only suggested, " +
                "under Markets > Other markets.", static x => x.MarketDiscoveryAnyCategory, static (x, v) => x.MarketDiscoveryAnyCategory = v);
            Switch("Use a second source", "A large daily download of sales statistics for the whole region. Rarely finds anything the first one does not.",
                static x => x.MarketDiscoveryEnabled, static (x, v) => x.MarketDiscoveryEnabled = v);
            if (configuration.Current.MarketDiscoveryEnabled)
                Whole("Time between downloads", string.Empty, 1, 168, "h", static x => x.MarketDiscoveryCacheHours, static (x, v) => x.MarketDiscoveryCacheHours = v);
            ImGui.EndTable();
        }
        DrawSteadySettings();
    }

    private void DrawSteadySettings()
    {
        if (!Section("Steady sellers", "Goods that sell only a few times a week, but to several buyers and at a price that has held for weeks: mounts, furniture, " +
                "materials and the like. Each gets one listing, and more only where a slot would stay empty. What was found is under Markets > Steady sellers."))
            return;
        Switch("Buy steady sellers", "Everything sold at home is gone through once a day in the background. Off: none is bought any more, and what you hold is sold off.",
            static x => x.SteadyGoodsEnabled, static (x, v) => x.SteadyGoodsEnabled = v);
        if (configuration.Current.SteadyGoodsEnabled)
            Percent("Most they may take", "Of a trip's gil, of all you have put into stock and gil together, and of your sale slots. At 25% that is 15 different goods " +
                "with three retainers. Each counts once, even if a second listing of it fills an empty slot. The rest stays with the busy lines.",
                0, 100, static x => x.SteadyGoodsMaximumPercent, static (x, v) => x.SteadyGoodsMaximumPercent = v);
        Day("Bought until", "They take days to sell, so buying stops three weeks before the next expansion, when many prices fall. Materia XI and XII " +
            "are not bought from that day on either. What you hold then is sold off. Type it as 2027-02-02. Empty: no such day.",
            static x => x.SteadyGoodsBuyUntil, static (x, v) => x.SteadyGoodsBuyUntil = v);
        ImGui.EndTable();
    }

    private void DrawAutomationPage()
    {
        var config = configuration.Current;
        if (Section("What runs on its own", "Start switches all of these on and Stop switches them off again. Change them here only for something in between."))
        {
            Switch("Check prices at a bell", "Checks every listing as soon as a retainer list is open.",
                static x => x.AutomationEnabled, static (x, v) => x.AutomationEnabled = v, atOnce: true);
            Switch("Change prices", "Off: decisions are only shown under Activity, and nothing is changed.",
                static x => x.AllowAutomaticWrites, static (x, v) => x.AllowAutomaticWrites = v, atOnce: true);
            Switch("Go shopping", "Leaves for a trip between two checks.",
                static x => x.AutomaticProcurementEnabled, static (x, v) => x.AutomaticProcurementEnabled = v, atOnce: true);
            Switch("Buy", "Off: trips and plans are made, and nothing is bought.",
                static x => x.AllowAutomaticPurchases, static (x, v) => x.AllowAutomaticPurchases = v, atOnce: true);
            Switch("List stock", "Off: what is bought stays in your bags.",
                static x => x.AllowAutomaticListing, static (x, v) => x.AllowAutomaticListing = v, atOnce: true);
            ImGui.EndTable();
        }
        if (Section("Retainer checks"))
        {
            Switch("Check every retainer", "Off: only the one you open.", static x => x.ProcessAllRetainers, static (x, v) => x.ProcessAllRetainers = v, atOnce: true);
            Switch("Collect their gil", "Only after a retainer's listings are done, and never beyond what you can carry.",
                static x => x.AutomaticallyCollectRetainerGil, static (x, v) => x.AutomaticallyCollectRetainerGil = v, atOnce: true);
            Switch("Repeat", "Checks again and again while you stay at the bell.",
                static x => x.RepeatBellRuns, static (x, v) => x.RepeatBellRuns = v, atOnce: true);
            ImGui.BeginDisabled(!config.RepeatBellRuns);
            Whole("Shortest pause", "A pause between these two is chosen each time. Pressing Start sets both to two minutes.", 2, 1_440, "min",
                static x => x.RepeatMinimumMinutes, static (x, v) => (x.RepeatMinimumMinutes, x.RepeatMaximumMinutes) = (v, Math.Max(v, x.RepeatMaximumMinutes)));
            Whole("Longest pause", string.Empty, 2, 1_440, "min",
                static x => x.RepeatMaximumMinutes, static (x, v) => (x.RepeatMinimumMinutes, x.RepeatMaximumMinutes) = (Math.Min(v, x.RepeatMinimumMinutes), v));
            ImGui.EndDisabled();
            Whole("Most price changes in one check", "Listing new stock does not count.", 1, 200, string.Empty,
                static x => x.MaximumUpdatesPerSession, static (x, v) => x.MaximumUpdatesPerSession = v);
            Switch("Open this window at a bell", string.Empty, static x => x.OpenDashboardOnRetainer, static (x, v) => x.OpenDashboardOnRetainer = v);
            ImGui.EndTable();
            ImGui.BeginDisabled(stockAutomation.IsBusy || configuration.SettingsUnreadable);
            if (ImGui.Button("Check once now"))
            {
                automation.ResetRecoveryBudget();
                automation.StartNow();
            }
            ImGui.EndDisabled();
            Ui.Tip("One check of the open retainer list, with the switches above as they are.");
        }
        if (Section("When something goes wrong", "For leaving it running overnight."))
        {
            Switch("Recover on its own", "When the bell list closes, a menu stalls, a check runs into an error, or a listing or purchase is never confirmed, it goes " +
                "back to the bell, or home from a trip. A fresh check then reads listings, gil and bags again before anything else is done. " +
                "Off: everything stops until you press Start.",
                static x => x.UnattendedRecoveryEnabled, static (x, v) => x.UnattendedRecoveryEnabled = v, atOnce: true);
            if (config.UnattendedRecoveryEnabled)
                Whole("Tries before it stops", "In a row, without a finished check in between." + (automation.UnattendedRecoveries > 0
                        ? $" Used up right now: {automation.UnattendedRecoveries}." : string.Empty), 1, 20, string.Empty,
                    static x => x.UnattendedRecoveryAttempts, static (x, v) => x.UnattendedRecoveryAttempts = v);
            ImGui.EndTable();
        }
        if (Section("Pace", "The game limits how fast market boards may be read. Faster settings make it refuse, and that costs more time than it saves."))
        {
            Whole("Shortest wait between actions", string.Empty, 100, 60_000, "ms",
                static x => x.MinimumDelayMs, static (x, v) => (x.MinimumDelayMs, x.MaximumDelayMs) = (v, Math.Max(v, x.MaximumDelayMs)));
            Whole("Longest wait between actions", string.Empty, 100, 60_000, "ms",
                static x => x.MaximumDelayMs, static (x, v) => (x.MinimumDelayMs, x.MaximumDelayMs) = (Math.Min(v, x.MinimumDelayMs), v));
            Whole("Wait between two boards", string.Empty, 1_000, 10_000, "ms",
                static x => x.MarketRequestCooldownMs, static (x, v) => x.MarketRequestCooldownMs = v);
            Whole("Give up on a board after", string.Empty, 2, 60, "s",
                static x => x.MarketRequestTimeoutSeconds, static (x, v) => x.MarketRequestTimeoutSeconds = v);
            Whole("Tries again", string.Empty, 0, 5, "times", static x => x.MarketRequestRetryCount, static (x, v) => x.MarketRequestRetryCount = v);
            Whole("Wait before trying again", string.Empty, 1_000, 10_000, "ms",
                static x => x.MarketRetryBackoffMs, static (x, v) => x.MarketRetryBackoffMs = v);
            ImGui.EndTable();
            if (ImGui.Button("Forget the board being read"))
                marketData.ClearCache();
            Ui.Tip("Drops a price request that seems stuck. The next one starts afresh.");
        }
    }

    // ---- Fields ---------------------------------------------------------------

    // Names on the left, fields in one column next to them, however wide the window is.
    private static bool Section(string title, string? help = null)
    {
        var width = MathF.Min(560 * Ui.Scale, ImGui.GetContentRegionAvail().X);
        Ui.Heading(title, help, width);
        if (!ImGui.BeginTable(title, 2, ImGuiTableFlags.None, new Vector2(width, 0)))
            return false;
        ImGui.TableSetupColumn("name", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("field", ImGuiTableColumnFlags.WidthFixed, 210 * Ui.Scale);
        return true;
    }

    private static void Name(string name, string help)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(name);
        Ui.Tip(help);
        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1);
    }

    /// <summary>What a field does and usually is, on hover. True when it was right-clicked to go back to that.</summary>
    private static bool BackToUsual<T>(string help, T usual, string format)
    {
        if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            return false;
        Ui.Tip($"{help}{(help.Length > 0 ? "\n\n" : string.Empty)}Usually {string.Format(CultureInfo.CurrentCulture, format, usual)}.");
        return ImGui.IsItemClicked(ImGuiMouseButton.Right);
    }

    private void Change<T>(Action<Configuration, T> set, T value, bool atOnce = false, Action? changed = null)
    {
        set(configuration.Current, value);
        if (atOnce)
            SaveConfiguration();
        else
            configurationDirty = true;
        changed?.Invoke();
    }

    private void Switch(string name, string help, Func<Configuration, bool> get, Action<Configuration, bool> set, bool atOnce = false)
    {
        Name(name, help);
        var on = get(configuration.Current);
        if (ImGui.Checkbox($"##{name}", ref on))
            Change(set, on, atOnce);
        if (BackToUsual(help, get(Usual) ? "on" : "off", "{0}") && on != get(Usual))
            Change(set, get(Usual), atOnce);
    }

    private void Whole(string name, string help, int least, int most, string unit,
        Func<Configuration, int> get, Action<Configuration, int> set, Action? changed = null)
    {
        Name(name, help);
        if (Ui.Whole($"##{name}", get(configuration.Current), least, most, unit, out var value))
            Change(set, value, changed: changed);
        if (BackToUsual(help, get(Usual), unit.Length == 0 ? "{0:N0}" : $"{{0:N0}} {unit}"))
            Change(set, get(Usual), changed: changed);
    }

    private void Number(string name, string help, decimal least, decimal most, float step, string format,
        Func<Configuration, decimal> get, Action<Configuration, decimal> set)
    {
        Name(name, help);
        if (Ui.Decimal($"##{name}", get(configuration.Current), least, most, step, format, out var value))
            Change(set, value);
        if (BackToUsual(help, get(Usual), format.Replace("%g", "{0:0.##}").Replace("%%", "%")))
            Change(set, get(Usual));
    }

    private void Percent(string name, string help, decimal least, decimal most, Func<Configuration, decimal> get, Action<Configuration, decimal> set) =>
        Number(name, help, least, most, 1, "%g%%", get, set);

    private void Amount(string name, string help, uint least, uint most, Func<Configuration, uint> get, Action<Configuration, uint> set)
    {
        Name(name, help);
        if (Ui.Amount($"##{name}", get(configuration.Current), least, most, out var value))
            Change(set, value);
        if (BackToUsual(help, get(Usual), "{0:N0} gil"))
            Change(set, get(Usual));
    }

    /// <summary>A day, or none when the field is empty. What is no day changes nothing.</summary>
    private void Day(string name, string help, Func<Configuration, DateTime?> get, Action<Configuration, DateTime?> set)
    {
        Name(name, help);
        if (Ui.Words($"##{name}", get(configuration.Current)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty, 10, "year-month-day", out var typed))
        {
            if (typed.Trim().Length == 0)
                Change(set, null);
            else if (DateTime.TryParseExact(typed.Trim(), "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                Change<DateTime?>(set, day);
        }
        if (BackToUsual(help, get(Usual)?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "empty", "{0}"))
            Change(set, get(Usual));
    }

    private void Words(string name, string help, string hint, Func<Configuration, string> get, Action<Configuration, string> set)
    {
        Name(name, help);
        if (Ui.Words($"##{name}", get(configuration.Current), 128, hint, out var value))
            Change(set, value);
        if (BackToUsual(help, get(Usual) is { Length: > 0 } usual ? usual : "empty", "{0}"))
            Change(set, get(Usual));
    }
}
