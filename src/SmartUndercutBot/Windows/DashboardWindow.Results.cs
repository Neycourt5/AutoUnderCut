using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Windows;

/// <summary>What was really earned: by item, by trip and by day, and how total wealth has moved.</summary>
public sealed partial class DashboardWindow
{
    private readonly DataTable itemTable = new("items", 1, true,
        new("Item"),
        new("Net profit", 84, true, "What its sales left after fees and cost."),
        new("Return", 54, true, "Profit against what the units sold had cost."),
        new("Income", 84, true, "What its sales brought in after the seller fee."),
        new("Sales", 44, true),
        new("Sold after", 82, true, "How long half of its listings were up before they sold. Short is good."),
        new("Price vs plan", 58, true, "The price it sold at against the one expected when it was bought. Under 100%: the market fell, or the estimate was too high."),
        new("Time vs plan", 58, true, "How long it was held against how long that was expected to take. Over 100%: slower than planned."),
        new("Last sale", 82, true, "How long ago."));

    private readonly DataTable tripTable = new("trips", 0, true,
        new("Left", 118),
        new("Kind", 86),
        new("Away", 88, true),
        new("Worlds", 48, true),
        new("Lots", 38, true),
        new("Spent", 80, true),
        new("Hoped for", 80, true, "The profit remembered prices promised when it left."),
        new("Bought", 80, true, "The profit expected of what it really bought."),
        new("Earned", 80, true, "The profit its purchases have really made so far."),
        new("Sold", 46, true, "How much of what it bought has sold."),
        new("Outcome", -1));

    private readonly DataTable dayTable = new("day-list", 0, true,
        new("Day"),
        new("Net profit", 84, true, ProfitMeaning),
        new("Income", 84, true, "After the seller fee."),
        new("Sales", 46, true),
        new("Spent", 84, true, "Purchases with the buyer tax."),
        new("Lots", 42, true),
        new("Seller fees", 78, true),
        new("Teleports", 70, true, "Gil that trips spent on anything but stock."),
        new("Trips", 42, true),
        new("Away", 88, true),
        new("Running", 88, true, "How long the automation was on."));

    private static readonly (string Name, int Days)[] ResultPeriods = [("Today", 1), ("7 days", 7), ("30 days", 30)];
    private int resultPeriod = 1;

    private void DrawResults()
    {
        if (!ImGui.BeginTabBar("ResultTabs"))
            return;
        if (ImGui.BeginTabItem("Items"))
        {
            DrawItemResults();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Trips"))
        {
            DrawTripResults();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Days"))
        {
            DrawDayResults();
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem("Wealth"))
        {
            DrawWealth();
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawItemResults()
    {
        for (var i = 0; i < ResultPeriods.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine();
            if (ImGui.RadioButton(ResultPeriods[i].Name, resultPeriod == i))
            {
                resultPeriod = i;
                Refill(itemTable);
            }
        }
        var totals = resultPeriod switch { 0 => Numbers.Today, 1 => Numbers.Week, _ => Numbers.Month };
        ImGui.SameLine();
        ImGui.TextColored(Ui.Muted, $"   {Count(totals.Sales, "sale")}, net profit {Ui.Gil(totals.Profit)} gil" +
            (totals.TripOtherGil > 0 ? $" after {Ui.Gil(totals.TripOtherGil)} of trip costs" : string.Empty));
        if (totals.UncostedRevenue > 0)
            Ui.Help($"{Ui.Gil(totals.UncostedRevenue)} gil more came from stock whose cost is not on record. It is income, but nobody can say how much of it is profit.");
        if (IsDue(itemTable))
        {
            // Whole calendar days, like every other figure.
            var from = new DateTimeOffset(now.LocalDateTime.Date.AddDays(1 - ResultPeriods[resultPeriod].Days));
            itemTable.Fill(tradeLedger.Books.Performance(from).Select(x => new Cell[]
            {
                Ui.Item(x.ItemName, x.IsHighQuality),
                x.CostedRevenue == 0 ? Cell.Unknown("Its cost is not on record.") : Cell.Gil(x.Profit),
                x.ReturnPercent is { } percent ? new($"{percent:N0}%", percent, percent < 0 ? Ui.Loss : null) : Cell.Unknown(),
                Cell.Gil(x.Revenue), new($"{x.Sales:N0}", x.Sales, null, $"{x.Units:N0} units."),
                x.MedianDaysListed is { } days ? new(Ui.Age(days), days) : Cell.Unknown("Nothing it was seen being listed has sold yet."),
                x.PriceVersusPlan is { } price ? new($"{price:P0}", price, price < 0.9m ? Ui.Warning : null) : Cell.Unknown(),
                x.TimeVersusPlan is { } time ? new($"{time:P0}", time, time > 1.5m ? Ui.Warning : null) : Cell.Unknown(),
                new(Ui.Span(now - x.LastSaleAt), x.LastSaleAt),
            }));
        }
        itemTable.Draw("No sales in this period. Sales are taken from the game's own messages and from your retainers' gil, so those made while " +
            "you are away count too, at the next check.", height: itemTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private void DrawTripResults()
    {
        if (IsDue(tripTable))
            tripTable.Fill(tradeLedger.Books.Trips.Select(x => new Cell[]
            {
                new(Ui.When(x.StartedAt), x.StartedAt), TripName(x.Kind),
                new(Ui.Span(x.Duration(now)), x.Duration(now)), new($"{x.Worlds.Count}", x.Worlds.Count, null, string.Join(", ", x.Worlds)),
                new($"{x.Purchases}", x.Purchases), Cell.Gil(x.Spent, x.OtherGil > 0 ? $"And {Ui.Gil(x.OtherGil)} on anything but stock: teleports, mostly." : string.Empty),
                x.ForecastProfit == 0 ? Cell.Unknown() : Cell.Gil(x.ForecastProfit), x.Purchases == 0 ? Cell.Unknown() : Cell.Gil(x.ExpectedProfit),
                x.UnitsSold == 0 ? Cell.Unknown() : Cell.Gil(x.RealizedProfit), x.UnitsBought == 0 ? Cell.Unknown() : new($"{x.SoldPercent:N0}%", x.SoldPercent),
                x.EndedAt is null ? "Under way" : Sentence(x.Outcome),
            }));
        tripTable.Draw("No trips yet.", height: tripTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));
    }

    private void DrawDayResults()
    {
        if (IsDue(dayTable))
            dayTable.Fill(tradeLedger.Books.Daily(now, 90).Where(x => x.Record is not null).Select(x =>
            {
                var day = x.Record!;
                return new Cell[]
                {
                    new($"{x.Date:ddd d MMM}", x.Date), Cell.Gil(day.Profit), Cell.Gil(day.Revenue,
                        day.Revenue > day.CostedRevenue ? $"{Ui.Gil(day.Revenue - day.CostedRevenue)} of it from stock whose cost is not on record." : string.Empty),
                    new($"{day.Sales:N0}", day.Sales), Cell.Gil(day.Spent), new($"{day.Purchases:N0}", day.Purchases), Cell.Gil(day.SellerFees),
                    Cell.Gil(day.TripOtherGil), new($"{day.Trips:N0}", day.Trips), Minutes(day.TripMinutes), Minutes(day.RunningMinutes),
                };
            }));
        dayTable.Draw("The books start with the first complete retainer check.",
            height: dayTable.Count == 0 ? 0 : MathF.Max(200 * Ui.Scale, ImGui.GetContentRegionAvail().Y));

        static Cell Minutes(decimal minutes) => minutes <= 0 ? Cell.Unknown() : new(Ui.Span(TimeSpan.FromMinutes((double)minutes)), minutes);
    }

    private static string TripName(TripKind kind) => kind switch
    {
        TripKind.Targeted => "Known deals",
        TripKind.FullCircuit => "Every world",
        TripKind.LiveHunt => "World tour",
        TripKind.Survey => "New prices",
        _ => "Planned",
    };

    // ---- Wealth ---------------------------------------------------------------

    private void DrawWealth()
    {
        Ui.Switch(WorthRangeNames, ref worthRange);
        Ui.Help(WorthMeaning + " The gray line counts your stock at that day's prices instead. It rises as soon as you buy, before anything has sold.");
        ImGui.SameLine();
        ImGui.BeginDisabled(!ImGui.GetIO().KeyCtrl);
        if (ImGui.SmallButton("Clear"))
            wealthHistory.Clear();
        ImGui.EndDisabled();
        Ui.Tip("Hold Ctrl and click to throw this graph's points away and start again. The trade books are not touched.");
        DrawWorth("##wealth", atPrices: true);

        var (money, portfolio) = (Numbers.Money, Numbers.Portfolio);
        Ui.Heading("What it is made of now");
        if (!ImGui.BeginTable("wealth-parts", 3, ImGuiTableFlags.BordersInnerH, new Vector2(MathF.Min(620 * Ui.Scale, ImGui.GetContentRegionAvail().X), 0)))
            return;
        ImGui.TableSetupColumn("part", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("cost", ImGuiTableColumnFlags.WidthFixed, 130 * Ui.Scale);
        ImGui.TableSetupColumn("prices", ImGuiTableColumnFlags.WidthFixed, 150 * Ui.Scale);
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(1);
        Ui.Figure("Stock at cost", Ui.Muted);
        ImGui.TableNextColumn();
        Ui.Figure("At today's prices", Ui.Muted);
        Part("Gil", money.Gil, portfolio.PlayerGil + portfolio.RetainerGil, $"Wallet {Ui.Gil(money.Wallet)}, retainers {Ui.Gil(money.RetainerGil)}.");
        Part("On sale", money.ListedCost, portfolio.EstimatedNetMarketAligned,
            $"Prices are after the seller fee. {portfolio.LiveEstimatedListings} of {portfolio.Listings} listings are valued by a live board, the rest by " +
            $"their asking price. At the asking prices it would be {Ui.Gil(portfolio.EstimatedNetAtAsking)}.");
        Part("In your bags", money.BagCost, portfolio.EstimatedBagNetValue,
            "Prices are after the seller fee, and leave out what you keep for yourself." +
            (portfolio.UnknownBagUnits > 0 ? $" {portfolio.UnknownBagUnits:N0} units have no known price and are left out." : string.Empty));
        if (money.WorthOfUnknownCost > 0)
            Part("Stock of unknown cost", money.WorthOfUnknownCost, null,
                "Counted at today's price in the first column. In the second it is part of the lines above.");
        Part("Net worth", money.Worth, portfolio.ProjectedWealthMarketAligned,
            "The first column is the blue line: gil you have and gil you paid. The second is an estimate, not a promise of what a sale brings.");
        ImGui.EndTable();

        static void Part(string name, ulong atCost, ulong? atPrices, string help)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(name);
            Ui.Tip(help);
            ImGui.TableNextColumn();
            Ui.Figure(Ui.Gil(atCost));
            ImGui.TableNextColumn();
            Ui.Figure(atPrices is { } value ? Ui.Gil(value) : "-");
        }
    }
}
