using System.Numerics;
using Dalamud.Bindings.ImGui;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;

namespace SmartUndercutBot.Windows;

/// <summary>The first screen: what was earned, where the money is, what happens next and what needs a look.</summary>
public sealed partial class DashboardWindow
{
    private const int ChartDays = 14;

    private const string ProfitMeaning =
        "What your sales brought in after the seller fee, minus what those items cost you with the buyer tax, minus teleport fees. " +
        "Only sales of stock whose cost is on record count. Stock that has not sold yet is never counted as profit.";

    private void DrawOverview()
    {
        var numbers = Numbers;
        DrawHeadlines(numbers);
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var room = ImGui.GetContentRegionAvail().X - gap;
        var left = MathF.Floor(room * 0.56f);

        Ui.BeginRow("worth");
        Ui.BeginPanel("Net worth", left, WorthMeaning);
        Ui.PanelSwitch(WorthRangeNames, ref worthRange);
        DrawWorth("##worth", atPrices: false);
        Ui.EndPanel();
        ImGui.SameLine();
        Ui.BeginPanel("Now and next", room - left);
        DrawNext(numbers);
        ImGui.Separator();
        if (numbers.Notices.Count == 0)
            Ui.State(Ui.Good, "Nothing needs your attention.");
        foreach (var notice in numbers.Notices)
        {
            Ui.State(notice.Color, notice.Text);
            if (notice.More is not { } tab)
                continue;
            if (ImGui.IsItemClicked())
                openTab = tab;
            Ui.Tip($"Click to open {tab}.");
        }
        Ui.EndPanel();

        Ui.BeginRow("money");
        Ui.BeginPanel("Net profit by day", left, ProfitMeaning);
        Ui.Bars("##days", numbers.Days, Ui.Rest(160 * Ui.Scale));
        Ui.EndPanel();
        ImGui.SameLine();
        Ui.BeginPanel("Where your gil is", room - left,
            "Stock is shown at what it cost, not at what it might bring. Your own items and stock of unknown cost are not in the bar.");
        DrawPlacement(numbers.Money);
        Ui.EndPanel();

        Ui.BeginRow("results");
        Ui.BeginPanel("Results", ImGui.GetContentRegionAvail().X);
        DrawPeriods(numbers);
        Ui.EndPanel();
    }

    private void DrawHeadlines(Figures numbers)
    {
        var width = Ui.Column(4);
        var since = tradeLedger.Books.StartedAt;
        Ui.Tile("Net profit today", Ui.Gil(numbers.Today.Profit), $"yesterday {Ui.Gil(numbers.Yesterday.Profit)}", ProfitMeaning, width,
            lead: true, color: numbers.Today.Profit < 0 ? Ui.Critical : null);
        ImGui.SameLine();
        Ui.Tile("Net profit, 7 days", Ui.Gil(numbers.Week.Profit),
            since is null ? "counted from the first check"
            : since > now.AddDays(-7) ? $"counted since {since.Value.LocalDateTime:d MMM}"
            : $"the 7 days before {Ui.Gil(numbers.WeekBefore.Profit)}", ProfitMeaning, width,
            lead: true, color: numbers.Week.Profit < 0 ? Ui.Critical : null);
        ImGui.SameLine();
        Ui.Tile("Gil", Ui.Gil(numbers.Money.Gil),
            numbers.Money.RetainerGil > 0 ? $"{Ui.Gil(numbers.Money.RetainerGil)} still on retainers" : "all in your wallet",
            $"Wallet {Ui.Gil(numbers.Money.Wallet)}, retainers {Ui.Gil(numbers.Money.RetainerGil)}. " +
            $"The next trip can spend {Ui.Gil((ulong)procurement.ShoppingBudget)}.", width, lead: true);
        ImGui.SameLine();
        var waiting = numbers.Waiting;
        Ui.Tile("Sale slots in use", numbers.Slots == 0 ? "-" : $"{numbers.SlotsInUse} / {numbers.Slots}",
            numbers.Slots == 0 ? "known after the first check"
            : waiting > 0 ? $"{Count(waiting, "listing")} waiting in your bags"
            : numbers.OnlySlowGoods ? "only slow goods in your bags" : "nothing waiting in your bags",
            "How many of your retainers' sale slots held a listing at the last check. An empty slot is filled from your bags at the next check. " +
            $"It stays empty when nothing there may go up: food and potions wait for a full listing, one item has {BagListingPolicy.MostListingsToFillSlots} " +
            "at most, and past its usual number only what should sell within two weeks goes up.", width, lead: true);
    }

    private static void DrawPlacement(MoneyPlacement money)
    {
        Ui.Split([
            new("Gil", money.Gil, "In your wallet and on your retainers."),
            new("On sale", money.ListedCost, "What the stock on your retainers cost."),
            new("In your bags", money.BagCost, "What the stock waiting in your bags cost."),
        ]);
        ImGui.Separator();
        ImGui.TextUnformatted("All stock should bring");
        Ui.Tip("After the seller fee, at today's prices, with the food and potions you keep for yourself. An estimate that changes with the market: none of it is earned until it sells.");
        Ui.Right(Ui.Gil(money.StockWorth));
        ImGui.TextUnformatted("Not earned yet");
        Ui.Tip("What stock of known cost should bring beyond that cost, if it sells at today's prices.");
        Ui.Right((money.Unrealized > 0 ? "+" : string.Empty) + Ui.Gil(money.Unrealized), money.Unrealized < 0 ? Ui.Critical : null);
        if (money.WorthOfUnknownCost == 0)
            return;
        ImGui.TextUnformatted("Stock of unknown cost");
        Ui.Tip("What stock should bring that you had before the books began. Nobody can say how much of it is profit. What you keep for yourself is not in it.");
        Ui.Right(Ui.Gil(money.WorthOfUnknownCost));
    }

    private static readonly (string Name, string Help, Func<TradeTotals, string> Value)[] ResultRows =
    [
        ("Net profit", ProfitMeaning, x => Ui.Short(x.Profit)),
        ("Return on cost", "Net profit against what the stock sold had cost.", x => x.ReturnPercent is { } percent ? $"{percent:N1}%" : "-"),
        ("Sales", "Listings sold.", x => $"{x.Sales:N0}"),
        ("Income", "What the sales brought in, after the seller fee. Not profit: the stock had to be bought first.",
            x => Ui.Short((long)x.Revenue)),
        ("Spent on stock", "Purchases with the buyer tax. Most of it comes back when the stock sells.", x => Ui.Short((long)x.Spent)),
        ("Per hour running", "Net profit for every hour the automation was on.",
            x => x.ProfitPerRunningHour is { } rate ? Ui.Short((long)rate) : "-"),
        ("Per slot and day", "Net profit for every day one sale slot held a listing.",
            x => x.ProfitPerSlotDay is { } rate ? Ui.Short((long)rate) : "-"),
    ];

    private static readonly string[] PeriodNames = ["Today", "7 days", "30 days"];

    private static void DrawPeriods(Figures numbers)
    {
        if (!ImGui.BeginTable("periods", 4, ImGuiTableFlags.BordersInnerH))
            return;
        ImGui.TableSetupColumn("name", ImGuiTableColumnFlags.WidthStretch, 1.5f);
        foreach (var name in PeriodNames)
            ImGui.TableSetupColumn(name, ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        foreach (var name in PeriodNames)
        {
            ImGui.TableNextColumn();
            Ui.Figure(name, Ui.Muted);
        }
        foreach (var row in ResultRows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.Name);
            Ui.Tip(row.Help);
            ImGui.TableNextColumn();
            Ui.Figure(row.Value(numbers.Today));
            ImGui.TableNextColumn();
            Ui.Figure(row.Value(numbers.Week));
            ImGui.TableNextColumn();
            Ui.Figure(row.Value(numbers.Month));
        }
        ImGui.EndTable();
    }

    private static void DrawNext(Figures numbers)
    {
        if (!ImGui.BeginTable("next", 2))
            return;
        ImGui.TableSetupColumn("what", ImGuiTableColumnFlags.WidthFixed, 74 * Ui.Scale);
        ImGui.TableSetupColumn("detail", ImGuiTableColumnFlags.WidthStretch);
        NextRow("Retainers", numbers.Retainers);
        NextRow("Bags", numbers.Bags);
        if (numbers.Depth is { } depth)
            NextRow("Stock", depth);
        NextRow("Shopping", numbers.Trip);
        if (numbers.LastTrip is { } last)
            NextRow("Last trip", last);
        ImGui.EndTable();

        static void NextRow(string name, string text)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextColored(Ui.Muted, name);
            ImGui.TableNextColumn();
            Ui.Wrapped(text);
        }
    }

    private string RetainerText()
    {
        var status = automation.Status;
        return automation.IsActive
                ? $"Being checked now{(status.TotalRetainers > 0 ? $", {status.CurrentRetainer} of {status.TotalRetainers}" : string.Empty)}."
            : stockAutomation.NeedsAttention ? "Not checked until you press Start."
            : procurement.IsActive || procurement.IsWaitingToReturnHome ? "Checked again after the trip."
            : status.State == AutomationState.WaitingForScheduledRun && status.NextActionAt is { } next ? $"Next check {Ui.Until(next, now)}."
            : !configuration.Current.KeepsRetainersStocked ? "Not checked while the automation is off."
            : "Checked once the retainer list is open.";
    }

    /// <param name="fillable">How many open slots the bags could fill now.</param>
    private string BagText(IReadOnlyList<StockExposure> bags, int waiting, int fillable, int open)
    {
        if (bagListing.IsBusy)
            return "Being listed now.";
        if (bagListing.Status.State == BagListingState.Failed)
            return bagListing.Status.Detail;
        var next = Math.Min(open, fillable);
        if (waiting == 0)
            return next > 0 ? $"Only slow goods wait in your bags. The next check puts up {next:N0}." : "No trading stock is waiting.";
        var most = bags.GroupBy(x => x.ItemId).MaxBy(x => x.Sum(y => y.WholeListings))!;
        var top = most.Sum(x => x.WholeListings);
        var stock = (top == waiting ? $"{Count(waiting, "listing")} of {ItemName(most.Key)}"
            : $"{Count(waiting, "listing")}, {top:N0} of them {ItemName(most.Key)},") + (waiting == 1 ? " waits" : " wait");
        return next > 0 ? $"{stock} in your bags. The next check puts up {next:N0}{(next > waiting ? ", slow goods included" : string.Empty)}."
            : open > 0 ? $"{stock} in your bags. None of it may go into the {Count(open, "empty slot")}."
            : $"{stock} for a slot to open.";
    }

    /// <summary>Which preferred lines there is plenty of, and what it takes to buy more. Null when there are none.</summary>
    private string? DepthText()
    {
        var deep = procurement.DeepLines();
        if (deep.Count == 0)
            return null;
        var lines = deep.Take(3).Select(x => $"{ItemName(x.ItemId)}: {x.Days:N1} days in stock. " +
            (x.MarginNeeded is not { } margin ? "No more is bought."
                : $"More only at {margin:N0}% margin, {(x.BestOffer is { } best ? $"and {best:N0}% is the best now" : "and nothing is on offer")}."));
        return string.Join('\n', lines) + (deep.Count > 3 ? $"\nAnd {deep.Count - 3} more." : string.Empty);
    }

    private string TripText()
    {
        if (procurement.CurrentTrip is { } trip)
            return $"{(trip.Buying ? "Buying on" : "Comparing prices on")} world {Math.Min(trip.WorldIndex + 1, trip.Worlds.Count)} of " +
                $"{trip.Worlds.Count}, {Ui.Span(now - trip.StartedAt)} out. {Count(trip.LotsBought, "lot")} for {Ui.Gil(trip.Spent)} gil so far.";
        if (procurement.RequiresManualRestart || procurement.IsWaitingToReturnHome)
            return procurement.Status.Detail;
        if (stockAutomation.NeedsAttention)
            return "No trip until you press Start.";
        if (automation.LastKnownFreeSaleSlots is null)
            return "Decided once every retainer has been checked.";
        if (procurement.ShoppingWaitReason is { } wait)
            return Sentence(wait);
        if (procurement.StockedHuntAt is { } hunt && configuration.Current.AutomaticProcurementEnabled)
            return $"Plenty waits in your bags. Next search for deals {Ui.Until(hunt, now)}.";
        var next = procurement.NextTrip;
        var when = procurement.Status.NextAutomaticScan is { } at
            ? $" Leaves {(at <= now ? "after the next check" : Ui.Until(at, now))}." : " Automatic shopping is off.";
        var stops = next.Forecast.Stops;
        return next.Choice switch
        {
            TripChoice.StayHome => $"No trip, though {Ui.Short(procurement.ShoppingBudget)} gil is at hand: {Sentence(next.Reason, capital: false)}",
            TripChoice.Targeted => $"{string.Join(", ", stops.Take(4).Select(x => x.World))}" +
                $"{(stops.Count > 4 ? $" and {stops.Count - 4} more" : string.Empty)}, hoping for about {Ui.Short((long)next.Forecast.ExpectedProfit)} gil of profit.{when}",
            _ => Sentence(next.Reason) + when,
        };
    }

    /// <summary>What the last trip did with the gil. Null before one, and while one is under way.</summary>
    private string? LastTripText(TradeLedger books)
    {
        if (books.Trips is not [{ EndedAt: { } ended } trip, ..])
            return null;
        var bought = trip.Purchases == 0 ? "bought nothing"
            : $"spent {Ui.Gil(trip.Spent)} gil on {Count(trip.Purchases, "lot")}, hoping for {Ui.Gil(trip.ExpectedProfit)} of profit";
        return $"{Sentence(Ui.Ago(ended, now)).TrimEnd('.')}: {(trip.GilAtStart == 0 ? string.Empty : $"left with {Ui.Gil(trip.GilAtStart)} gil and ")}{bought}.";
    }

    private IReadOnlyList<Notice> Notices(TradeLedger books, SellerFeeAdvice? fees, IReadOnlyList<StockLine> stock)
    {
        var notices = new List<Notice>();
        if (stockAutomation.NeedsAttention)
            notices.Add(new(Ui.Warning,
                $"{Sentence(procurement.RequiresManualRestart ? procurement.Status.Detail : automation.Status.Detail)} Press Start to go on."));
        // While the automation is off, the line next to the Start button says this already.
        if (procurement.OutdatedLifestream is { } outdated && (configuration.Current.KeepsRetainersStocked || stockAutomation.IsBusy))
            notices.Add(new(Ui.Warning, $"No trips until you update Lifestream in the plugin installer: version {outdated} cannot visit " +
                "other worlds since patch 7.58. Prices and listings go on."));
        else if (procurement.CrossRegionOutdatedLifestream is { } old)
            notices.Add(new(Ui.Warning, $"{procurement.OtherRegionName} is left out of trips: visits there need Lifestream " +
                $"{LifestreamSupport.VisitsOtherRegion} or newer, and {old} is installed. Update it in the plugin installer."));
        if (automation.LastWriteFailure is { } failure)
            notices.Add(new(Ui.Warning, $"The game refused a price change and that listing is left alone for now: {failure}", Tab.Activity));
        var clearing = stock.Where(x => configuration.Current.IsTakingTheLoss(x.ItemId, x.IsHighQuality)).ToArray();
        if (clearing.Length > 0)
            notices.Add(new(Ui.Blue, $"Sold at a loss, as you chose, and not bought again until it is gone: " +
                $"{Names(clearing.Select(x => Ui.Item(x.ItemName, x.IsHighQuality)).ToArray())}.", Tab.Stock));
        if (procurement.HoldingForGil && !procurement.HasAmpleResaleStock && StockOverview.BelowCost(stock.Except(clearing)) is { Brings: > 0 } below)
            notices.Add(new(Ui.Blue, $"Trips wait for gil. Stock worth less than it cost should still bring about {Ui.Gil(below.Brings)} gil, " +
                $"{Ui.Gil(below.Loss)} less than you paid. Stock > Take the loss sells it for that.", Tab.Stock));
        if (fees is { WeeklySaving: >= 10_000 })
            notices.Add(new(Ui.Blue, FeeText(fees), Tab.Stock));
        if (configuration.Current.ConsumableSeasonEnds is { } end && ConsumableSeasonPolicy.DaysLeft(end, now) is { } days and < 21)
            notices.Add(new(Ui.Blue, ConsumableSeasonPolicy.IsBuying(end, now)
                ? $"Food and potions are bought in smaller and smaller amounts: their season ends {end:d MMMM}, in {days:N0} days."
                : $"Food and potions are no longer bought: their season ends {end:d MMMM}.", Tab.Settings));
        if (books.StartedAt is null)
            notices.Add(new(Ui.Blue, "Profit is counted from the first complete retainer check on. Nothing before that can be worked out."));
        // Shown until the plugin is loaded again. The log keeps it.
        if (configuration.UpgradeNote is { } upgraded)
            notices.Add(new(Ui.Blue, upgraded, Tab.Settings));
        foreach (var entry in log.Snapshot(AutomationLogLevel.Warning).Reverse()
                     .Where(x => now - x.Timestamp < TimeSpan.FromHours(12)).Take(3))
            notices.Add(new(entry.Level == AutomationLogLevel.Error ? Ui.Critical : Ui.Warning,
                $"{Sentence(Ui.Ago(entry.Timestamp, now)).TrimEnd('.')}: {entry.Message}", Tab.Activity));
        return notices;
    }

    private static string FeeText(SellerFeeAdvice fees) =>
        $"Your retainers pay {fees.CurrentPercent:0.#}% on every sale. {Names(fees.BestCities)} {(fees.BestCities.Count == 1 ? "charges" : "charge")} " +
        $"{fees.BestPercent:0.#}% this week, which would have left about {Ui.Gil(fees.WeeklySaving)} gil more of the last 7 days' sales.";

    private static Ui.Bar DayBar(DateOnly date, DayRecord? day, DateTimeOffset? started)
    {
        var name = date.ToString("dddd d MMMM");
        var label = date.ToString("d MMM");
        if (started is null || date < DateOnly.FromDateTime(started.Value.LocalDateTime))
            return new(label, null, $"{name}\nBefore the books began.");
        if (day is null)
            return new(label, 0, $"{name}\nNothing recorded.");
        return new(label, day.Profit,
            $"{name}\nNet profit {Ui.Gil(day.Profit)} gil\n{Count(day.Sales, "sale")}, {Ui.Gil(day.Revenue)} gil after fees\n" +
            $"{Count(day.Purchases, "lot")} bought for {Ui.Gil(day.Spent)} gil");
    }

    // ---- Words ----------------------------------------------------------------

    private static string Count(int number, string what) => $"{number:N0} {what}{(number == 1 ? string.Empty : "s")}";

    private static string Sentence(string text, bool capital = true) => text.Length == 0 ? text
        : (capital ? char.ToUpper(text[0]) : text[0]) + text[1..] + (text[^1] is '.' or '!' or '?' ? string.Empty : ".");

    private static string Names(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "Another city",
        1 => names[0],
        _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}",
    };
}
