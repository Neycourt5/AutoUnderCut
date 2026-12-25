using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Windows;

/// <summary>The trip under way or the next one, what it buys, and why anything was bought or left.</summary>
public sealed partial class DashboardWindow
{
    private readonly DataTable stopTable = new("stops", 1, true,
        new("World", 110),
        new("Expected profit", 104, true, "What the stock there should earn after all fees, at the prices last seen."),
        new("Cost", 90, true),
        new("Lots", 44, true),
        new("Prices from", 88, true, "How long ago the oldest of these prices was read. Everything is read again before it is bought."),
        new("What to buy", -1));

    private readonly DataTable planTable = new("plan", 0, false,
        new("World", 110),
        new("Item"),
        new("Units", 50, true),
        new("Price", 76, true),
        new("At most", 76, true, "The highest price a unit may have when the board is read again. Above it, nothing is bought."),
        new("Sell at", 76, true, "What it is expected to be listed for at home."),
        new("Profit", 82, true, "Expected, after both fees."));

    private readonly DataTable decisionTable = new("decisions", 3, true,
        new("Item"),
        new("Group", 96, false, "Preferred: the lines your portfolio is built on. Secondary: other markets with real value and demand. " +
            "Opportunistic: small or slow deals, capped so they cannot take over your slots."),
        new("Result", 74),
        new("Profit", 78, true, "Expected after both fees: from all lots together where it buys, from the best lot where it skips."),
        new("Return", 54, true, "Profit against what the lot costs."),
        new("Sells in", 58, true, "How long until it has sold, counting what you already hold in front of it."),
        new("Sold / day", 66, true, "Units the whole home market buys in a day."),
        new("Why", -1.4f));

    private readonly DataTable homePriceTable = new("home-prices", 1, true,
        new("Item"),
        new("Sold / day", 68, true, "Units the home market buys in a day, high and normal quality apart."),
        new("Listings", 58, true),
        new("Lowest", 78, true),
        new("Median", 78, true),
        new("Resale price", 84, true, "What a deal is judged by: the lowest price that is not somebody's mistake."),
        new("Ignored", 54, true, "Listings under half the median, left out so one mistake cannot make every deal look bad."));

    private readonly DataTable readTable = new("reads", 0, true,
        new("Time", 48),
        new("World", 104),
        new("Item"),
        new("Listings", 58, true),
        new("Units", 54, true),
        new("Lowest", 78, true),
        new("Result", -1.4f));

    private static readonly string[] DecisionFilters = ["All", "Bought or planned", "Skipped"];
    private int decisionFilter;

    private void DrawShopping()
    {
        DrawShoppingStatus();
        if (!ImGui.BeginTabBar("ShoppingTabs"))
            return;
        if (ImGui.BeginTabItem("Trip"))
        {
            DrawTrip();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Why bought or skipped"))
        {
            DrawDecisions();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Prices read"))
        {
            DrawPricesRead();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawShoppingStatus()
    {
        var status = procurement.Status;
        Ui.State(status.State is ProcurementState.Faulted or ProcurementState.Halted ? Ui.Warning : procurement.IsActive ? Ui.Good : Ui.Muted, status.Detail);
        Ui.Wrapped(Numbers.Room, Ui.Muted);
        Ui.Tip(HoldingText());

        ImGui.BeginDisabled(stockAutomation.IsBusy);
        Ask("Look for deals", procurement.ScanNow, "Compares the reported prices and shows a plan below. Nobody travels and nothing is bought.");
        ImGui.SameLine();
        Ask("Buy the plan", procurement.RunNow, "Makes a new plan, travels and buys it. Every price is read again on the board first. " +
            "Needs Buy to be on under Settings > Automation.");
        ImGui.SameLine();
        Ask("Guided route", procurement.RunGuidedNow, "Takes you from world to world and waits at each one while you buy by hand.");
        ImGui.SameLine();
        Ask("Tour every world", procurement.RunLiveStockHuntNow, "Reads the boards of all worlds for a few of your items and comes home. " +
            "It takes one to two hours, with no price checks at home meanwhile, and buys nothing, because it does not ask how much of an item sells. " +
            "To buy, press Buy the plan.");
        ImGui.EndDisabled();
    }

    private string RoomText(int waiting, int open) =>
        $"Can spend {Ui.Gil((ulong)procurement.ShoppingBudget)} gil. {Count(open, "sale slot")} empty, {Count(waiting, "listing")} waiting in your bags.";

    private string HoldingText()
    {
        const string gil = "The gil is what is left after the gil never spent and your limit for a trip.";
        var held = procurement.PortfolioSummary;
        return held.CapacitySlots == 0 ? gil
            : $"{gil}\n\nListings on sale and in your bags together:\nPreferred lines: {held.CoreSlots}\nSecondary lines: {held.SecondarySlots}\n" +
              $"Opportunistic lines: {held.OpportunisticSlots}, none bought from {held.OpportunisticCap} on\nSlow goods: {held.SteadySlots} different ones, no new one from {held.SteadyCap} on";
    }

    private void Ask(string label, Action what, string help)
    {
        if (ImGui.Button(label))
        {
            what();
            figures = null;
        }
        Ui.Tip(help);
    }

    private void DrawTrip()
    {
        if (procurement.CurrentTrip is { } trip)
        {
            Ui.Heading(trip.Buying ? "Buying" : "Comparing prices");
            Ui.Meter(trip.Worlds.Count == 0 ? 0 : (float)trip.WorldIndex / trip.Worlds.Count,
                $"world {Math.Min(trip.WorldIndex + 1, trip.Worlds.Count)} of {trip.Worlds.Count}");
            Ui.Wrapped(string.Join(" > ", trip.Worlds.Select((x, i) => i == trip.WorldIndex ? $"[{x}]" : x)), Ui.Muted);
            Ui.Wrapped($"Left {Ui.Ago(trip.StartedAt, now)}. {Count(trip.LotsBought, "lot")} bought for {Ui.Gil(trip.Spent)} gil" +
                (trip.ForecastProfit > 0 ? $"; it left expecting about {Ui.Gil(trip.ForecastProfit)} gil of profit." : "."));
        }
        else
        {
            Ui.Heading("Next trip", "Worked out from the prices remembered for every world, with the same rules that decide the purchases. " +
                "A trip only leaves for stock those rules would really buy.");
            Ui.Wrapped(Numbers.Trip);
            var stops = automation.LastKnownFreeSaleSlots is null ? [] : procurement.NextTrip.Forecast.Stops;
            if (stops.Count > 0)
            {
                if (IsDue(stopTable))
                    stopTable.Fill(stops.Select(x => new Cell[]
                    {
                        x.World, Cell.Gil((long)x.ExpectedProfit), Cell.Gil(x.Cost), new($"{x.Lots}", x.Lots),
                        new(Ui.Span(now - x.OldestReading), now - x.OldestReading), string.Join(", ", x.Items.Select(ItemName)),
                    }));
                stopTable.Draw(string.Empty, 8);
            }
            if (configuration.Current.LastFullCircuitAt is { } circuit)
                ImGui.TextColored(Ui.Muted, $"Worlds nobody reports prices for were last read {Ui.Ago(circuit, now)}.");
        }
        if (procurement.WorldsLeftOut is { Count: > 0 } leftOut)
        {
            Ui.Wrapped("Left out for now: " + string.Join(", ", leftOut.Select(x =>
                $"{x.World} until {x.Until.LocalDateTime:t} ({(x.Full ? "full" : "not reached or read")})")) + ".", Ui.Muted);
            Ui.Tip("A world that takes no visitors, or whose market board could not be read, is left out of trips for an hour. Then it counts again.");
        }

        var plan = procurement.Plan;
        Ui.Heading("Purchase plan");
        if (plan.Orders.Count > 0)
            ImGui.TextColored(Ui.Muted, $"{Count(plan.Orders.Count, "lot")} for {Ui.Gil(plan.TotalCost)} gil, expected profit {Ui.Gil(plan.ExpectedProfit)}.");
        if (IsDue(planTable))
            planTable.Fill(plan.Orders.Select(x => new Cell[]
            {
                x.WorldName, Ui.Item(x.ItemName, x.IsHighQuality), new($"{x.Quantity:N0}", x.Quantity), Cell.Gil(x.PricePerUnit),
                Cell.Gil(x.MaximumAcceptableUnitPrice), Cell.Gil(x.TargetSalePrice), Cell.Gil((long)x.ExpectedProfit),
            }));
        planTable.Draw("No plan yet. One is made on every trip, and by Look for deals.");

        var waiting = procurementLedger.Snapshot().Where(x => x.PendingQuantity > 0).ToArray();
        if (waiting.Length == 0)
            return;
        Ui.Heading("Bought and waiting to be listed");
        foreach (var entry in waiting)
            ImGui.BulletText($"{Ui.Item(entry.ItemName, entry.IsHighQuality)}: {entry.PendingQuantity:N0} units, to start at {entry.TargetSalePrice:N0} gil");
    }

    private void DrawDecisions()
    {
        ImGui.SetNextItemWidth(170 * Ui.Scale);
        if (ImGui.Combo("Show##decisions", ref decisionFilter, DecisionFilters, DecisionFilters.Length))
            Refill(decisionTable);
        if (IsDue(decisionTable))
            decisionTable.Fill(procurement.PortfolioDecisions
                .Where(x => decisionFilter == 0 || x.Selected == (decisionFilter == 1))
                .Select(x => new Cell[]
                {
                    Ui.Item(x.ItemName, x.IsHighQuality), new(TierName(x.Tier), x.Tier),
                    new(!x.Selected ? "Skip" : x.Lots > 1 ? $"Buy {x.Lots} lots" : "Buy", x.Selected ? 0 : 1, x.Selected ? Ui.Good : Ui.Muted,
                        x.LotsCost == 0 ? string.Empty : $"{Count(x.Lots, "lot")} {(x.Selected ? "planned" : "seen")} for {Ui.Gil(x.LotsCost)} gil together."),
                    Cell.Gil(x.Selected ? (long)x.LotsProfit : x.ExpectedProfit), new($"{x.RoiPercent:N0}%", x.RoiPercent), new(Ui.Days(x.DaysToSell), x.DaysToSell),
                    new($"{x.SalesPerDay:N0}", x.SalesPerDay), Sentence(x.Reason),
                }));
        decisionTable.Draw("Nothing to show yet. The reasons are kept each time a purchase plan is made.",
            height: decisionTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private void DrawPricesRead()
    {
        Ui.Heading("What your lines sell for at home", "Every deal elsewhere is measured against these, read from the live home board.");
        if (procurement.HomePricesUpdatedAt is { } updated)
            ImGui.TextColored(Ui.Muted, $"Read {Ui.Ago(updated, now)}.");
        if (IsDue(homePriceTable))
            homePriceTable.Fill(procurement.HomeReferencePrices.Select(x =>
            {
                var perDay = procurement.SoldAtHomePerDay(x.ItemId, x.IsHighQuality);
                return new Cell[]
                {
                    Ui.Item(x.ItemName, x.IsHighQuality), perDay == 0 ? Cell.Unknown() : new($"{perDay:N1}", perDay), new($"{x.Listings:N0}", x.Listings),
                    Cell.Gil(x.Lowest), Cell.Gil(x.Median), Cell.Gil(x.Reference),
                    x.Ignored == 0 ? Cell.Unknown() : new($"{x.Ignored:N0}", x.Ignored, Ui.Warning),
                };
            }));
        homePriceTable.Draw("They are read at the start of each trip.", 9);

        Ui.Heading("The last boards read", "No listings means the board stayed empty after the server had answered. " +
            "An empty board is never taken for a home price; it is read again.");
        if (IsDue(readTable))
            readTable.Fill(procurement.RecentPrices.Reverse().Take(150).Select(x => new Cell[]
            {
                new($"{x.At.LocalDateTime:t}", x.At), x.World, Ui.Item(x.Item, x.HighQuality),
                new($"{x.Listings:N0}", x.Listings), new($"{x.Units:N0}", x.Units), x.Lowest == 0 ? Cell.Unknown() : Cell.Gil(x.Lowest), x.Decision,
            }));
        readTable.Draw("Nothing has been read yet.", height: readTable.Count == 0 ? 0 : MathF.Max(180 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private static string TierName(PortfolioTier tier) => tier switch
    {
        PortfolioTier.Core => "Preferred",
        PortfolioTier.Secondary => "Secondary",
        _ => "Opportunistic",
    };
}
