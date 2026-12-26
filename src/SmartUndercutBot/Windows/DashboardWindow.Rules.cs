using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Windows;

/// <summary>Which items are traded, on what terms, and how prices are set.</summary>
public sealed partial class DashboardWindow
{
    private static readonly (PricingMode, string)[] PricingModes =
        [(PricingMode.Undercut, "Go under the cheapest"), (PricingMode.MatchLowest, "Match the cheapest")];

    private static readonly (PriceWarAction, string)[] CrashChoices =
        [(PriceWarAction.LeaveUnchanged, "Keep my price"), (PriceWarAction.MatchProtectedFloor, "Go down to that limit")];

    private static readonly (PriceRoundingMode, string)[] Roundings =
        [(PriceRoundingMode.None, "Any price"), (PriceRoundingMode.EndIn99, "Ending in 99"), (PriceRoundingMode.EndIn999, "Ending in 999")];

    private static readonly (QualityFilterMode, string)[] QualityFilters =
    [
        (QualityFilterMode.SameQuality, "The same quality"), (QualityFilterMode.AllQualities, "Both qualities"),
        (QualityFilterMode.HighQualityOnly, "High quality only"), (QualityFilterMode.NormalQualityOnly, "Normal quality only"),
    ];

    // ---- Items ----------------------------------------------------------------

    private sealed record ItemRow(uint ItemId, string Name, ProcurementRule? Rule);

    private static readonly string[] ItemFilters = ["Bought and sold", "Only sold off", "Switched off", "With pricing of their own", "All"];

    private IReadOnlyList<ItemRow> itemRows = [];
    private DateTimeOffset itemRowsAt;
    private int itemFilter;
    private string itemSearch = string.Empty;
    private uint chosenItem;
    private string itemToAdd = string.Empty;
    private IReadOnlyList<MarketItemFacts> itemsFound = [];
    private string itemMessage = string.Empty;

    private void DrawItemsPage()
    {
        DrawAddItem();
        var width = MathF.Floor(ImGui.GetContentRegionAvail().X * 0.48f);
        ImGui.BeginChild("item-list", new Vector2(width, 0), false);
        ImGui.SetNextItemWidth(MathF.Floor(width * 0.45f));
        if (ImGui.InputTextWithHint("##item-search", "Search", ref itemSearch, 64))
            itemRowsAt = default;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.Combo("##item-filter", ref itemFilter, ItemFilters, ItemFilters.Length))
            itemRowsAt = default;
        if (now - itemRowsAt > TimeSpan.FromSeconds(1))
            (itemRows, itemRowsAt) = (FindItemRows(), now);
        DrawItemList();
        ImGui.EndChild();
        ImGui.SameLine();
        ImGui.BeginChild("item-detail", Vector2.Zero, false);
        DrawChosenItem();
        ImGui.EndChild();
    }

    private void DrawAddItem()
    {
        var config = configuration.Current;
        ImGui.SetNextItemWidth(230 * Ui.Scale);
        var entered = ImGui.InputTextWithHint("##item-to-add", "Item name or number", ref itemToAdd, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((ImGui.Button("Find") || entered) && itemToAdd.Trim().Length > 0)
        {
            itemsFound = universalis.FindItems(itemToAdd);
            itemMessage = itemsFound.Count == 0 ? "Nothing that can be sold on the market board goes by that name." : string.Empty;
        }
        ImGui.SameLine();
        if (ImGui.Button("Add the usual food and potions"))
        {
            var missing = universalis.CreateFavoriteRules().Where(x => config.ProcurementRules.All(y => y.ItemId != x.ItemId)).ToArray();
            config.ProcurementRules.AddRange(missing);
            itemMessage = missing.Length == 0 ? "They are all on the list already." : $"Added {string.Join(", ", missing.Select(x => x.ItemName))}.";
            configurationDirty |= missing.Length > 0;
            itemRowsAt = default;
        }
        Ui.Tip("Puts back the grade 4 gemdraughts, Caramel Popcorn and Popoto Potage as preferred lines, if any of them is missing.");
        ImGui.SameLine();
        var highQuality = config.BuyHighQualityOnly;
        if (ImGui.Checkbox("High quality only", ref highQuality))
        {
            config.BuyHighQualityOnly = highQuality;
            configurationDirty = true;
        }
        Ui.Tip("Of anything that exists in high quality, only that is bought. Dyes, materia and other goods without one are bought as they are.");
        if (itemMessage.Length > 0)
            ImGui.TextColored(Ui.Muted, itemMessage);
        foreach (var found in itemsFound)
        {
            ImGui.PushID((int)found.ItemId);
            if (ImGui.SmallButton("Add"))
            {
                itemMessage = marketDiscovery.Trade(new(found.ItemId, found.Name, found.CanBeHighQuality, found.Category, 0, 0, 0, 0,
                    string.Empty, string.Empty, PriceSource.Universalis, now));
                (chosenItem, itemsFound, itemToAdd, itemRowsAt) = (found.ItemId, [], string.Empty, default);
                ImGui.PopID();
                break;
            }
            Ui.Tip("Buy it and sell it on.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Only price it"))
            {
                if (!HasOwnPricing(found.ItemId))
                    config.SetOwnPricing(found.ItemId, true);
                // The list shows it under the items with pricing of their own.
                (chosenItem, itemsFound, itemToAdd, itemRowsAt) = (found.ItemId, [], string.Empty, default);
                (itemFilter, itemSearch) = (3, string.Empty);
                itemMessage = $"{found.Name} has pricing of its own now. Nothing else about it changed.";
                configurationDirty = true;
                ImGui.PopID();
                break;
            }
            Ui.Tip("Gives it pricing of its own without buying it, for something you sell yourself.");
            ImGui.SameLine();
            ImGui.TextUnformatted(found.Name);
            ImGui.PopID();
        }
        ImGui.Spacing();
    }

    private IReadOnlyList<ItemRow> FindItemRows()
    {
        var config = configuration.Current;
        var rows = config.ProcurementRules.Select(x => new ItemRow(x.ItemId, x.ItemName, x));
        if (itemFilter >= 3)
        {
            var traded = config.ProcurementRules.Select(x => x.ItemId).ToHashSet();
            rows = rows.Concat(config.PerItemRules.Where(x => !x.Value.FollowsGeneralRule && !traded.Contains(x.Key))
                .Select(x => new ItemRow(x.Key, KnownName(x.Key), null)));
        }
        var search = itemSearch.Trim();
        return rows.Where(x => itemFilter switch
            {
                0 => x.Rule is { Enabled: true, LiquidateOnly: false },
                1 => x.Rule is { Enabled: true, LiquidateOnly: true },
                2 => x.Rule is { Enabled: false },
                3 => HasOwnPricing(x.ItemId),
                _ => true,
            })
            .Where(x => search.Length == 0 || x.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) || x.ItemId.ToString() == search)
            .OrderBy(x => x.Rule is { PreferredStock: true, Enabled: true, LiquidateOnly: false } ? 0 : 1)
            .ThenBy(x => x.Rule is { Steady: true } ? 1 : 0)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private bool HasOwnPricing(uint itemId) =>
        configuration.Current.PerItemRules.TryGetValue(itemId, out var rule) && !rule.FollowsGeneralRule;

    private string KnownName(uint itemId) => ItemName(itemId) is var name && !name.StartsWith("Item #", StringComparison.Ordinal)
        ? name : universalis.LookupItem(itemId)?.Name ?? name;

    private static string KindOf(ProcurementRule? rule) => rule is null ? "Not traded" : !rule.Enabled ? "Off"
        : rule.LiquidateOnly ? "Sell off" : rule.Steady ? "Steady" : rule.PreferredStock ? "Preferred" : "Traded";

    private void DrawItemList()
    {
        if (itemRows.Count == 0)
        {
            Ui.Wrapped(itemSearch.Length > 0 ? "No item here goes by that name." : "None.", Ui.Muted);
            return;
        }
        var line = ImGui.GetFrameHeight() + ImGui.GetStyle().CellPadding.Y * 2;
        if (!ImGui.BeginTable("item-rules", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
                new Vector2(0, MathF.Min(ImGui.GetContentRegionAvail().Y, line * (itemRows.Count + 1)))))
            return;
        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 26 * Ui.Scale);
        ImGui.TableSetupColumn($"Item ({itemRows.Count:N0})", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Kind", ImGuiTableColumnFlags.WidthFixed, 72 * Ui.Scale);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();
        var first = (int)(ImGui.GetScrollY() / line) - 1;
        var last = first + (int)(ImGui.GetWindowHeight() / line) + 3;
        for (var i = 0; i < itemRows.Count; i++)
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, line);
            if (i < first || i > last)
                continue;
            var row = itemRows[i];
            ImGui.PushID((int)row.ItemId);
            ImGui.TableNextColumn();
            if (row.Rule is { } rule)
            {
                var enabled = rule.Enabled;
                if (ImGui.Checkbox("##on", ref enabled))
                {
                    rule.Enabled = enabled;
                    configurationDirty = true;
                }
                Ui.Tip("Off: neither bought nor listed from your bags. What is already on sale is still priced.");
            }
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (ImGui.Selectable(row.Name, chosenItem == row.ItemId, ImGuiSelectableFlags.SpanAllColumns))
                chosenItem = row.ItemId;
            ImGui.TableNextColumn();
            ImGui.TextColored(Ui.Muted, KindOf(row.Rule));
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void DrawChosenItem()
    {
        var config = configuration.Current;
        var rule = config.ProcurementRules.FirstOrDefault(x => x.ItemId == chosenItem);
        if (chosenItem == 0 || rule is null && !config.PerItemRules.ContainsKey(chosenItem))
        {
            Ui.Wrapped("Choose an item to change how it is traded and priced.", Ui.Muted);
            return;
        }
        ImGui.PushID((int)chosenItem);
        ImGui.TextUnformatted(rule?.ItemName ?? KnownName(chosenItem));
        ImGui.SameLine();
        ImGui.TextColored(Ui.Muted, $"#{chosenItem}");
        if (rule is { Steady: true })
            DrawSteadyLine(rule);
        else if (rule is not null)
            DrawTrading(rule);
        DrawItemPricing();
        ImGui.PopID();
    }

    private void DrawTrading(ProcurementRule rule)
    {
        var config = configuration.Current;
        if (rule.DiscoveredAutomatically)
            Ui.Wrapped("Added by the market scan, which keeps its sizes up to date. Change one yourself and it is yours to keep.", Ui.Muted);
        if (Fields("trading"))
        {
            if (Tick("Buy it", "Off: what you hold is sold off, and no more is bought.", !rule.LiquidateOnly, out var buy))
                rule.LiquidateOnly = !buy;
            ImGui.BeginDisabled(rule.LiquidateOnly);
            if (Tick("Preferred", "Preferred lines are read on every world, may be held for more days, and may use all of your gil. " +
                    "Meant for food and potions that sell every day.", rule.PreferredStock, out var preferred))
                rule.PreferredStock = preferred;
            if (Tick("Read on every world", "Looked up wherever a trip goes, instead of taking turns with the other lines. For goods that are rarely cheap and " +
                    "quickly gone.", rule.AlwaysScout || rule.PreferredStock, out var everywhere) && !rule.PreferredStock)
                rule.AlwaysScout = everywhere;
            if (Entry("Largest lot", "Bigger listings elsewhere are left alone. A listing holds 99 units at most.", rule.TargetStackSize, 1, 999, out var lot))
                (rule.TargetStackSize, rule.DiscoveredAutomatically) = (lot, false);
            if (Gil("Highest price", "Never pay more than this for a unit. 0: only the margins decide.", rule.MaximumUnitPrice, 0, 100_000_000, out var highest))
                rule.MaximumUnitPrice = highest;
            if (Entry("Sold a week, at least", "Units the whole home market has to have bought in the last seven days. Slower than that, it is not bought.",
                    rule.MinimumWeeklyUnitsSold, 0, 1_000_000, out var weekly))
                rule.MinimumWeeklyUnitsSold = weekly;
            ImGui.EndDisabled();
            if (Tick("High quality only", string.Empty, rule.RequireHighQuality, out var highQuality))
                (rule.RequireHighQuality, rule.AllowHighQuality) = (highQuality, highQuality || rule.AllowHighQuality);
            if (Entry("Units in a listing", "What one listing of it holds. 0: as much as was bought in one lot, or what its worth calls for.",
                    rule.ListingStackSize, 0, 999, out var listing))
                (rule.ListingStackSize, rule.DiscoveredAutomatically) = (listing, false);
            if (Tick("Sized by worth", $"Makes listings worth about {Ui.Gil((long)procurement.ListingValueTarget)} gil each, never larger than buyers usually " +
                    "take. A number above is then the least one holds.", rule.ListByValue, out var byWorth))
                (rule.ListByValue, rule.DiscoveredAutomatically) = (byWorth, false);
            if (Entry(rule.LiquidateOnly ? "Most listings" : "Listings always allowed", rule.LiquidateOnly
                    ? "How many sale slots the sell-off may use."
                    : "Demand may allow more, up to the most for one item under Stock levels.", rule.MaximumSaleSlots, 1, 60, out var slots))
                rule.MaximumSaleSlots = slots;
            var general = (uint)Math.Max(0, config.BagListingReservePerItem);
            if (Entry("Kept in your bags", "Units that are never listed. Right-click for the usual amount.",
                    (int)Math.Min(9_999, ResaleStockPolicy.BagReserve(rule, rule.ItemName, general)), 0, 9_999, out var kept))
            {
                rule.BagReserveQuantity = (uint)kept;
                bagListing.AmountKeptChanged(rule.ItemId);
            }
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && rule.BagReserveQuantity is not null)
            {
                rule.BagReserveQuantity = null;
                configurationDirty = true;
                bagListing.AmountKeptChanged(rule.ItemId);
            }
            ImGui.EndTable();
        }
        DrawRemoval(rule);
    }

    /// <summary>A line the daily look keeps. Its numbers are not for editing: they would be replaced at the next look.</summary>
    private void DrawSteadyLine(ProcurementRule rule)
    {
        Ui.Wrapped(rule.LiquidateOnly
            ? "Found as a steady seller, and no longer one. What you hold of it is sold, and no more is bought."
            : $"Found as a steady seller. It is listed {(rule.ListingStackSize > 1 ? $"{rule.ListingStackSize:N0} at a time" : "one at a time")} and " +
              $"planned to sell for {Ui.Gil(rule.PlanPrice)} gil a unit. About {rule.LastObservedSalesPerDay:0.#} a day sell at home. The daily look " +
              "keeps this up to date.", Ui.Muted);
        if (ImGui.Button("Make it a line of your own"))
        {
            itemMessage = marketDiscovery.Trade(new(rule.ItemId, rule.ItemName, rule.IsHighQualityOnly(), string.Empty, rule.LastObservedSalesPerDay, 0, 0,
                rule.PlanPrice, string.Empty, string.Empty, PriceSource.Universalis, now));
            itemRowsAt = default;
        }
        Ui.Tip("Trades it under your ordinary limits, and lets you change them here.");
        ImGui.SameLine();
        DrawRemoval(rule);
    }

    private void DrawRemoval(ProcurementRule rule)
    {
        ImGui.BeginDisabled(!ImGui.GetIO().KeyCtrl);
        if (ImGui.Button("Take it off the list"))
        {
            marketDiscovery.Remove(rule);
            (configurationDirty, itemRowsAt) = (true, default);
        }
        ImGui.EndDisabled();
        Ui.Tip("Hold Ctrl and click. It is neither bought nor listed from your bags any more. What its stock cost stays on record, " +
            "so what is already on sale is still not sold at a loss.");
    }

    private void DrawItemPricing()
    {
        var config = configuration.Current;
        Ui.Heading("Pricing");
        config.PerItemRules.TryGetValue(chosenItem, out var rule);
        var own = rule is { FollowsGeneralRule: false };
        if (!Fields("pricing"))
            return;
        if (Tick("Pricing of its own", "Off: it follows the general rule on the Pricing page.", own, out var wanted))
        {
            config.SetOwnPricing(chosenItem, wanted);
            config.PerItemRules.TryGetValue(chosenItem, out rule);
            (own, itemRowsAt) = (wanted, default);
        }
        if (Gil("What a unit cost", (rule?.CostBasisUnits > 0 ? $"The average of the {rule.CostBasisUnits:N0} units you bought and still hold, buyer tax included. "
                : "Not known, or set by you. ") + "It is not sold for less, except as the Pricing page allows for stock the market fell below. " +
                "Change it only if it is wrong.", rule?.CostBasis ?? 0, 0, 999_999_999, out var cost))
        {
            if (rule is null)
                config.PerItemRules[chosenItem] = rule = new() { FollowsGeneralRule = true };
            rule.CostBasis = cost;
            rule.CostBasisUnits = cost == 0 ? 0 : rule.CostBasisUnits;
            rule.AcquisitionFloor = cost == 0 ? 0 : ProcurementPriceSafety.MinimumProfitableResalePrice(cost, config.Fees);
        }
        if (own && rule is not null)
            DrawPricingFields(rule);
        ImGui.EndTable();
    }

    // ---- Pricing --------------------------------------------------------------

    private void DrawPricingPage()
    {
        var config = configuration.Current;
        Ui.Heading("General rule", "For every item without pricing of its own. Stock you bought is never listed below what it cost plus the seller fee, " +
            "except as set under \"When the market falls below your cost\".", MathF.Min(560 * Ui.Scale, ImGui.GetContentRegionAvail().X));
        if (Fields("general"))
        {
            DrawPricingFields(config.GlobalRule);
            ImGui.EndTable();
        }
        if (config.PerItemRules.Count(x => !x.Value.FollowsGeneralRule) is > 0 and var others)
        {
            ImGui.TextColored(Ui.Muted, $"{Count(others, "item")} {(others == 1 ? "has" : "have")} pricing of {(others == 1 ? "its" : "their")} own.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Show"))
                (page, itemFilter, itemSearch, itemRowsAt) = (Page.Items, 3, string.Empty, default);
        }

        if (Section("When the market falls below your cost", "A price nobody pays earns nothing and blocks a slot. None of this applies while a price collapse is recognized."))
        {
            Switch("Go down to break-even", "Lists it for exactly what it cost plus the seller fee, straight away.",
                static x => x.ListStuckStockAtBreakEven, static (x, v) => x.ListStuckStockAtBreakEven = v);
            ImGui.BeginDisabled(!config.ListStuckStockAtBreakEven);
            Whole("Accept a small loss after", "If the market stays below your cost this long, the price follows it down as far as the next line allows.", 1, 720, "h",
                static x => x.StuckStockRelaxAfterHours, static (x, v) => x.StuckStockRelaxAfterHours = v);
            Percent("Largest loss", "Of what the stock cost. 0: never sell at a loss.", 0, 50,
                static x => x.StuckStockMaximumLossPercent, static (x, v) => x.StuckStockMaximumLossPercent = v);
            ImGui.EndDisabled();
            ImGui.EndTable();
        }
        if (config.BelowCostSince.Count > 0)
            Ui.Wrapped("Below cost now: " + string.Join(", ", config.BelowCostSince.OrderBy(x => x.Value).Take(12).Select(x =>
                $"{Ui.Item(uint.TryParse(x.Key.Split(':')[0], out var id) ? ItemName(id) : x.Key, x.Key.EndsWith(":H", StringComparison.Ordinal))} " +
                $"for {Ui.Span(now - x.Value)}")) + ".", Ui.Muted);

        if (Section("When your price is lower than it needs to be"))
        {
            Switch("Raise it", "To just under the cheapest competitor.", static x => x.RaisePricesToMarket, static (x, v) => x.RaisePricesToMarket = v);
            ImGui.BeginDisabled(!config.RaisePricesToMarket);
            Percent("Highest, against recent sales", "Never above this share of the middle price it recently sold for.", 100, 300,
                static x => x.RaiseMedianCapPercent, static (x, v) => x.RaiseMedianCapPercent = v);
            ImGui.EndDisabled();
            ImGui.EndTable();
        }

        if (config.ClearedLegacyMinimums.Count == 0)
            return;
        Ui.Heading("Old lowest prices");
        Ui.Wrapped($"Older versions set a lowest price on {Count(config.ClearedLegacyMinimums.Count, "item")} by themselves. " +
            "They kept stock from selling and were cleared. If you had set any of them yourself, put them back.");
        if (ImGui.Button("Put them back"))
        {
            var restored = config.RestoreLegacyMinimums();
            (configurationDirty, itemRowsAt) = (true, default);
            log.Add(AutomationLogLevel.Information, $"Restored {restored} old minimum(s) cleared by the 1.0.0.77 update.");
        }
    }

    private void DrawPricingFields(PricingRule rule)
    {
        Name("Against the cheapest", string.Empty);
        if (Ui.Choice("##mode", rule.Mode, PricingModes, out var mode))
            (rule.Mode, configurationDirty) = (mode, true);
        Ui.Tip("Buyers take the cheapest listing first. In tests on invented markets, matching instead of going under it lost a seventh of the profit.");
        if (rule.Mode == PricingMode.Undercut &&
            Gil("Go under by", "One gil is enough to be first. Every gil more is given away on each unit.", rule.UndercutAmount, 0, 1_000_000, out var amount))
            rule.UndercutAmount = amount;
        if (Gil("Never below", "A lowest price of your own, for anything whose cost is not on record.", rule.MinimumPrice, 1, 999_999_999, out var lowest))
            rule.MinimumPrice = lowest;
        if (Tick("Also for stock you bought", "Without it, what the stock cost is the only limit for things you bought.", rule.ApplyMinimumPriceToPurchasedStock, out var also))
            rule.ApplyMinimumPriceToPurchasedStock = also;
        if (Share("Margin on a cost set by hand", "For items whose cost you typed in yourself. Stock you bought through the plugin may sell at any profit.",
                rule.MinimumMarginPercent, 0, 10_000, out var margin))
            rule.MinimumMarginPercent = margin;
        if (Gil("Leave it when this close", "No change while your price is within this many gil of the cheapest. 0: always go first.", rule.AbsoluteTolerance, 0, 1_000_000, out var close))
            rule.AbsoluteTolerance = close;
        if (Share("Or this close", "The same as a percentage. 0: always go first.", rule.PercentageTolerance, 0, 100, out var near))
            rule.PercentageTolerance = near;
        if (Share("Price collapse at", "When the cheapest listing is this far under recent sales, it is taken for a mistake or a crash instead of the market. " +
                "Stock that would still earn a profit is sold all the same.", rule.PriceWarDropPercent, 0, 99.9m, out var drop))
            rule.PriceWarDropPercent = drop;
        Name("In a collapse", string.Empty);
        if (Ui.Choice("##crash", rule.PriceWarAction, CrashChoices, out var action))
            (rule.PriceWarAction, configurationDirty) = (action, true);
        Name("Round prices", string.Empty);
        if (Ui.Choice("##rounding", rule.Rounding, Roundings, out var rounding))
            (rule.Rounding, configurationDirty) = (rounding, true);
        Name("Compete with", string.Empty);
        if (Ui.Choice("##quality", rule.QualityFilter, QualityFilters, out var quality))
            (rule.QualityFilter, configurationDirty) = (quality, true);
    }

    // ---- Fields that are not one plain setting ----------------------------------

    private static bool Fields(string id)
    {
        if (!ImGui.BeginTable(id, 2, ImGuiTableFlags.None, new Vector2(MathF.Min(560 * Ui.Scale, ImGui.GetContentRegionAvail().X), 0)))
            return false;
        // The same columns as on the other pages where there is room for them.
        ImGui.TableSetupColumn("name", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("field", ImGuiTableColumnFlags.WidthFixed, MathF.Min(210 * Ui.Scale, ImGui.GetContentRegionAvail().X * 0.46f));
        return true;
    }

    private bool Tick(string name, string help, bool value, out bool result)
    {
        Name(name, help);
        result = value;
        var changed = ImGui.Checkbox($"##{name}", ref result);
        Ui.Tip(help);
        configurationDirty |= changed;
        return changed;
    }

    private bool Entry(string name, string help, int value, int least, int most, out int result)
    {
        Name(name, help);
        var changed = Ui.Whole($"##{name}", value, least, most, string.Empty, out result);
        Ui.Tip(help);
        configurationDirty |= changed;
        return changed;
    }

    private bool Gil(string name, string help, uint value, uint least, uint most, out uint result)
    {
        Name(name, help);
        var changed = Ui.Amount($"##{name}", value, least, most, out result);
        Ui.Tip(help);
        configurationDirty |= changed;
        return changed;
    }

    private bool Share(string name, string help, decimal value, decimal least, decimal most, out decimal result)
    {
        Name(name, help);
        var changed = Ui.Decimal($"##{name}", value, least, most, 1, "%g%%", out result);
        Ui.Tip(help);
        configurationDirty |= changed;
        return changed;
    }
}
