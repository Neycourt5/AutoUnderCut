using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Windows;

/// <summary>What is held for trade, what will be listed from the bags, and what each retainer has and charges.</summary>
public sealed partial class DashboardWindow
{
    private readonly DataTable stockTable = new("stock", 3, true,
        new("Item"),
        new("On sale", 58, true, "Units on your retainers."),
        new("In bags", 58, true, "Units in your bags, including what you keep for yourself."),
        new("Cost", 82, true, "What it was bought for, buyer tax included. A dash means the cost is not on record: stock from before the books began, or your own."),
        new("Should bring", 90, true, "What all of it should sell for at today's prices, after the seller fee. An estimate, not income."),
        new("Gain", 78, true, "What the units of known cost should bring beyond that cost. Not earned until they sell."),
        new("Up for", 86, true, "How long the oldest listing has been on sale."),
        new("Lasts", 56, true, "How long your own listings need to sell all of it, at the pace expected of them."),
        new("Old stock", 92, false, "For what is worth less than it cost. Taking the loss follows the cheapest rival down whatever you paid, " +
            "past the largest loss set under Settings > Pricing, and buys none of it until it is gone."));

    private readonly DataTable retainerTable = new("retainers", 0, false,
        new("Retainer"),
        new("City", 100),
        new("Seller fee", 70, true, "What the city takes of every sale."),
        new("Listings", 60, true),
        new("Asking", 90, true, "Everything on sale at its asking price."),
        new("Should bring", 90, true, "After the seller fee, at today's prices. An estimate, not income."),
        new("Gil", 90, true, "Sale income not collected yet."));

    private void DrawStock()
    {
        if (!ImGui.BeginTabBar("StockTabs"))
            return;
        if (ImGui.BeginTabItem("Held for trade"))
        {
            DrawHeldStock();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("In your bags"))
        {
            DrawBagListing();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Retainers"))
        {
            DrawRetainers();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private string lossMessage = string.Empty;

    private void DrawHeldStock()
    {
        var numbers = Numbers;
        var money = numbers.Money;
        Ui.Wrapped(numbers.Stock.Count == 0
            ? "Nothing is held yet, or the retainers have not been checked."
            : $"{Count(numbers.Stock.Count, "line")} held. " + (money.StockCost == 0 ? "What they cost is not on record yet."
                : $"Stock of known cost took {Ui.Gil(money.StockCost)} gil and should bring {Ui.Gil((ulong)Math.Max(0, (long)money.StockCost + money.Unrealized))} " +
                  "after fees, at today's prices. Only what sells is earned."), Ui.Muted);
        // Always one line, so that the table does not move under the pointer after a click.
        ImGui.TextColored(lossMessage.Length > 0 ? Ui.Text : Ui.Muted, lossMessage.Length > 0 ? lossMessage
            : StockOverview.BelowCost(numbers.Stock) is { Brings: > 0 } old
                ? $"Worth less than it cost: stock that should bring about {Ui.Gil(old.Brings)} gil, {Ui.Gil(old.Loss)} less than you paid."
                : "Everything of known cost is worth at least what it cost.");
        if (IsDue(stockTable))
            stockTable.Fill(numbers.Stock.Select(StockRow));
        stockTable.Draw("Your stock appears here after the first complete retainer check.", height: MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private Cell[] StockRow(StockLine line)
    {
        var partly = line.CostedUnits < line.Units ? $" Cost is known for {line.CostedUnits:N0} of {line.Units:N0} units." : string.Empty;
        return
        [
            new(Ui.Item(line.ItemName, line.IsHighQuality)),
            line.ListedUnits == 0 ? Cell.Unknown("Nothing on sale.") : new($"{line.ListedUnits:N0}", line.ListedUnits, Tip: $"In {Count(line.Listings, "listing")}."),
            line.BagUnits == 0 ? Cell.Unknown("Nothing in your bags.") : new($"{line.BagUnits:N0}", line.BagUnits),
            line.CostedUnits == 0 ? Cell.Unknown("Its cost is not on record.")
                : Cell.Gil(line.Cost, $"{Ui.Gil(line.UnitCost ?? 0)} gil each.{partly}"),
            line.WorthNow == 0 ? Cell.Unknown("No home price is known yet.") : Cell.Gil(line.WorthNow, $"About {Ui.Gil(line.WorthNow / Math.Max(1, line.Units))} gil each after fees."),
            line.Gain is { } gain ? Cell.Gil(gain, partly.Trim()) : Cell.Unknown("Known once both the cost and a home price are."),
            line.OldestDays is not { } age ? Cell.Unknown()
                : line.OldestIsAtLeast && age < 1 / 24m ? Cell.Unknown("It was already on sale when the books began, less than an hour ago.")
                : new($"{(line.OldestIsAtLeast ? "> " : string.Empty)}{Ui.Age(age)}", age, age >= 3 ? Ui.Warning : null,
                    line.OldestIsAtLeast ? "It was already on sale when the books began." : string.Empty),
            line.DaysLeft is { } days
                ? new(Ui.Days(days), days, null, $"Your listings should sell about {line.UnitsPerDay:N1} a day.")
                : Cell.Unknown("No sales pace is known for it."),
            LossCell(line),
        ];
    }

    private Cell LossCell(StockLine line)
    {
        var name = Ui.Item(line.ItemName, line.IsHighQuality);
        if (configuration.Current.IsTakingTheLoss(line.ItemId, line.IsHighQuality))
            return new("Stop", 2, null, $"{name} follows the cheapest rival down, whatever it cost, and is not bought. " +
                "Only a price far below the recent sales is not followed. Click to go back to the usual limits.",
                () => TakeTheLoss(line, name, false));
        var lowest = PositionCostPolicy.ClearancePrice(configuration.Current.GetEffectiveRule(line.ItemId));
        return line.Gain is < 0 and var loss
            ? new("Take the loss", 1, null, $"Sells {name} just under the cheapest rival from the next check on, whatever it cost: about " +
                $"{Ui.Gil(line.CostedWorth)} gil after fees{(line.CostedUnits < line.Units ? $" for the {line.CostedUnits:N0} of known cost" : string.Empty)}, " +
                $"{Ui.Gil(-loss)} less than you paid. None of it is bought until it is gone." +
                (lowest > 1 ? $" It still never goes below the {lowest:N0} gil you set." : string.Empty), () => TakeTheLoss(line, name, true))
            : Cell.Unknown(line.Gain is null ? "Its cost is not on record, so no cost holds its price up." : "It sells for more than it cost.");
    }

    private void TakeTheLoss(StockLine line, string name, bool take)
    {
        configuration.Current.TakeTheLoss(line.ItemId, line.IsHighQuality, take ? now : null);
        SaveConfiguration();
        lossMessage = take ? $"{name} follows the market down from the next check on, and is not bought until it is gone."
            : $"{name} is back to the usual limits from the next check on.";
        log.Add(AutomationLogLevel.Information, take ? $"TAKING THE LOSS on {name}, as chosen on the dashboard." : $"No longer taking a loss on {name}.");
        figures = null;
        Refill(stockTable);
    }

    private IReadOnlyList<CuratedBagStock> bagStock = [];
    private DateTimeOffset bagStockAt;

    private void DrawBagListing()
    {
        var config = configuration.Current;
        var status = bagListing.Status;
        Ui.State(status.State == BagListingState.Failed ? Ui.Warning : bagListing.IsBusy ? Ui.Good : Ui.Muted, status.Detail);

        if (ImGui.Button("Refresh"))
        {
            bagListing.Refresh();
            bagStockAt = default;
        }
        ImGui.SameLine();
        var blocked = bagListing.IsBusy || automation.IsActive || procurement.IsActive ? "Wait for the current operation to finish."
            : !bagListing.IsRetainerListOpen ? "Open the retainer list of a summoning bell first." : null;
        ImGui.BeginDisabled(blocked is not null);
        if (ImGui.Button("List now"))
            bagListing.PrepareAutomaticRun();
        ImGui.EndDisabled();
        Ui.Tip(blocked ?? "Prices everything marked Sell and lists it on the open slots of every retainer.");
        ImGui.SameLine();
        var automatic = config.AutomaticCuratedBagListingEnabled;
        if (ImGui.Checkbox("Fill empty sale slots from the bags automatically", ref automatic))
        {
            config.AutomaticCuratedBagListingEnabled = automatic;
            configurationDirty = true;
        }

        if (now - bagStockAt > TimeSpan.FromSeconds(1))
            (bagStock, bagStockAt) = (bagListing.Stock, now);
        if (bagStock.Count == 0)
        {
            Ui.Wrapped("No marketable items were found in your bags.", Ui.Muted);
            return;
        }
        var padding = ImGui.GetStyle().CellPadding.Y * 2;
        var needed = ImGui.GetTextLineHeight() + padding + (ImGui.GetFrameHeight() + padding) * bagStock.Count + 3 * Ui.Scale;
        if (!ImGui.BeginTable("BagStock", 7,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.PadOuterX,
                new Vector2(0, MathF.Min(needed, MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y)))))
            return;
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("What happens", ImGuiTableColumnFlags.WidthFixed, 92 * Ui.Scale);
        ImGui.TableSetupColumn("Units", ImGuiTableColumnFlags.WidthFixed, 56 * Ui.Scale);
        ImGui.TableSetupColumn("Keep", ImGuiTableColumnFlags.WidthFixed, 96 * Ui.Scale);
        ImGui.TableSetupColumn("Listings", ImGuiTableColumnFlags.WidthFixed, 76 * Ui.Scale);
        ImGui.TableSetupColumn("Lowest price", ImGuiTableColumnFlags.WidthFixed, 82 * Ui.Scale);
        ImGui.TableSetupColumn("Would ask", ImGuiTableColumnFlags.WidthFixed, 82 * Ui.Scale);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        BagHeading("Item", string.Empty);
        BagHeading("What happens", "Sell: listed whenever a sale slot is open. Waiting: as many of it are on sale as one item usually gets, so more goes " +
            "up as those sell, or where a slot would stay empty. Left alone: no rule allows selling it, so it stays in your bags.");
        BagHeading("Units", string.Empty);
        BagHeading("Keep", "Units that always stay in your bags. Change it here for one item. Food and potions follow the amount set under " +
            "Settings > Listing until you do; right-click to go back to that.");
        BagHeading("Listings", "How many listings it makes, and the units in each.");
        BagHeading("Lowest price", "It is never listed below this: what it cost, plus the seller fee.");
        BagHeading("Would ask", "Worked out from the last prices seen. The live board decides when it is really listed.");
        foreach (var item in bagStock)
            DrawBagRow(item);
        ImGui.EndTable();

        static void BagHeading(string name, string help)
        {
            ImGui.TableNextColumn();
            ImGui.TableHeader(name);
            Ui.Tip(help);
        }
    }

    private void DrawBagRow(CuratedBagStock item)
    {
        ImGui.PushID((int)item.ItemId * 2 + (item.IsHighQuality ? 1 : 0));
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(Ui.Item(item.ItemName, item.IsHighQuality));
        ImGui.TableNextColumn();
        ImGui.TextColored(item.Eligible ? Ui.Good : Ui.Muted, !item.Eligible ? "Left alone"
            : item.StackCount > 0 ? item.SellOff ? "Sell off" : "Sell"
            : item.Surplus > 0 && item.SlotsLeft == 0 ? "Waiting" : "Kept");
        ImGui.TableNextColumn();
        Ui.Figure($"{item.TotalQuantity:N0}");
        ImGui.TableNextColumn();
        var rule = item.Eligible ? configuration.Current.ProcurementRules.FirstOrDefault(x => x.ItemId == item.ItemId) : null;
        if (rule is null)
            Ui.Figure(item.ReservedQuantity == 0 ? "-" : $"{item.ReservedQuantity:N0}", Ui.Muted);
        else
        {
            ImGui.SetNextItemWidth(-1);
            var own = (int)Math.Min(rule.OwnUnits, 9_999);
            var changed = Ui.Whole("##keep", (int)Math.Min(item.ReservedQuantity, 9_999), own, 9_999, string.Empty, out var keep);
            if (own > 0)
                Ui.Tip($"{own:N0} of these were not bought by the plugin. They are yours, and it never sells them.");
            if (changed)
                rule.BagReserveQuantity = (uint)keep;
            else if (ImGui.IsItemClicked(ImGuiMouseButton.Right) && ResaleStockPolicy.IsCuratedConsumable(item.ItemName))
            {
                rule.BagReserveQuantity = null;
                changed = true;
            }
            if (changed)
            {
                configurationDirty = true;
                bagListing.AmountKeptChanged(rule.ItemId);
                bagStockAt = default;
            }
        }
        ImGui.TableNextColumn();
        Ui.Figure(item.ListingsWaiting == 0 ? "-" : $"{item.ListingsWaiting} x {Math.Max(1, item.TargetStackSize)}");
        ImGui.TableNextColumn();
        Ui.Figure(item.EffectiveFloor <= 1 ? "-" : $"{item.EffectiveFloor:N0}");
        ImGui.TableNextColumn();
        Ui.Figure(item.SuggestedPrice is not { } price || price == PricingStrategyService.MaximumListingPrice ? "asks the board" : $"{price:N0}",
            item.SuggestedPrice is null or PricingStrategyService.MaximumListingPrice ? Ui.Muted : null);
        ImGui.PopID();
    }

    private void DrawRetainers()
    {
        var numbers = Numbers;
        var portfolio = numbers.Portfolio;
        if (portfolio.CompletedAt is { } completed)
            ImGui.TextColored(portfolio.IsComplete && portfolio.IsFullBellRun ? Ui.Muted : Ui.Warning,
                $"{(portfolio.IsComplete && portfolio.IsFullBellRun ? "All" : $"Only {portfolio.RetainersScanned} of {portfolio.ExpectedRetainers}")} " +
                $"retainers checked, {Ui.Ago(completed, now)}.");
        if (IsDue(retainerTable))
        {
            var cities = tradeLedger.Books.RetainersInUse(now).ToDictionary(x => x.RetainerId);
            retainerTable.Fill(portfolio.Retainers.Select(x => new Cell[]
            {
                new(x.RetainerName),
                cities.TryGetValue(x.RetainerId, out var at) && at.TownId != 0 ? new(SellerCities.Name(at.TownId)) : Cell.Unknown("Known after the next check."),
                new($"{at.FeePercent ?? x.SellerFeePercent:0.##}%", at.FeePercent ?? x.SellerFeePercent,
                    Tip: at.FeePercent is null ? "Assumed until a sale or a retainer vocate shows the real fee." : "Shown by a sale or a retainer vocate."),
                new($"{x.Listings} of 20", x.Listings),
                Cell.Gil(x.GrossAskingValue), Cell.Gil(x.EstimatedNetMarketAligned), Cell.Gil(x.RetainerGil),
            }));
        }
        retainerTable.Draw("Your retainers appear here after the first check.");

        Ui.Heading("What each city takes of a sale this week",
            "The game changes these fees every week. A retainer pays the fee of the city it is registered in, and a retainer vocate in the city you " +
            "want can move it there. The fee comes off every sale, so on a 20% margin a 5% fee is about a quarter of what you would earn.");
        var fees = CityFees();
        if (fees.Count == 0)
        {
            ImGui.TextColored(Ui.Muted, "Known after the next daily market scan, or as soon as you ask a retainer vocate.");
            return;
        }
        Ui.Wrapped(string.Join("     ", fees.OrderBy(x => x.Value).ThenBy(x => x.Key).Select(x => $"{SellerCities.Name(x.Key)} {x.Value:0.#}%")));
        if (numbers.Fees is { } advice)
            Ui.State(Ui.Blue, advice.WeeklySaving > 0
                ? $"{FeeText(advice)} {Count(advice.RetainersToMove, "retainer")} would have to move."
                : $"Your retainers pay {advice.CurrentPercent:0.#}%. {Names(advice.BestCities)} would take {advice.BestPercent:0.#}%.");
        else
            Ui.State(Ui.Good, "Your retainers already sell where the fee is lowest, as far as is known.");
    }
}
