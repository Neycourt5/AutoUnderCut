using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

/// <summary>
/// Feeds the <see cref="TradeLedger"/> from the automation and keeps it on disk, one
/// file per character: <c>trade-ledger-&lt;character&gt;.json</c>. It only writes down what
/// happened. Nothing here can buy, sell or change a price.
/// </summary>
public sealed class TradeLedgerService : IDisposable
{
    // The game crashed on 25 December with a listing up that was not on disk yet. It sold, nobody
    // could tell what had, and two sales were missing from the day's profit.
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(5);

    private readonly CharacterFile<TradeLedgerData> file;
    private readonly AutomationLog log;
    private readonly TimeProvider time;
    private readonly TimeZoneInfo? localTime;
    private DateTimeOffset lastPruneAt;

    public TradeLedgerService(string directory, Func<ulong> characterId, AutomationLog log,
        TimeProvider? timeProvider = null, TimeZoneInfo? localTime = null)
    {
        this.log = log;
        this.localTime = localTime;
        time = timeProvider ?? TimeProvider.System;
        file = new(directory, "trade-ledger", "TRADE LEDGER", characterId, TradeLedger.IsUsable, log, SaveInterval, time);
        Books = new(localTime: localTime);
    }

    /// <summary>The books of the character in play. Replaced when the character changes.</summary>
    public TradeLedger Books { get; private set; }

    /// <summary>The fee every purchase should be planned with, given what has been proven so far.</summary>
    public decimal PlanningFeePercent => Current.PlanningFee(time.GetUtcNow());

    // Every entry goes through here, so nothing that happens in the first moments after
    // a character change can land in the previous character's books.
    private TradeLedger Current
    {
        get
        {
            if (file.CharacterChanged)
            {
                file.SaveNow(Books.Revision, Books.ToData);
                file.Load(Open);
            }
            return Books;
        }
    }

    /// <summary>Call every frame: loads on a character change, counts running time and saves when due.</summary>
    public void Update(bool automationRunning)
    {
        var books = Current;
        if (file.Character == 0)
            return;
        var now = time.GetUtcNow();
        books.MarkRunning(now, automationRunning);
        if (now - lastPruneAt >= TimeSpan.FromHours(1))
        {
            lastPruneAt = now;
            books.Prune(now);
        }
        file.SaveWhenDue(books.Revision, books.ToData);
    }

    private long Open(TradeLedgerData? data)
    {
        var now = time.GetUtcNow();
        Books = new(data, localTime);
        lastPruneAt = now;
        var saved = Books.Revision;
        Books.CloseOpenTrips("Cut off: the game or the plugin was closed, or another character logged in", now);
        Books.Prune(now);
        if (data is not null)
            log.Add(AutomationLogLevel.Information,
                $"TRADE LEDGER: loaded. Since {data.StartedAt?.LocalDateTime:d}: {Books.Totals(now, 7).Sales:N0} sale(s) in the last " +
                $"7 days, {Books.Positions().Count:N0} line(s) in stock.");
        return saved;
    }

    // ---- What the automation reports ----------------------------------------

    public void Purchased(PendingPurchase bought, ulong expectedProfit, decimal expectedDaysToSell, long tripId) =>
        Current.RecordPurchase(time.GetUtcNow(), bought.ItemId, bought.ItemName, bought.IsHighQuality, bought.Quantity,
            bought.Cost, bought.World, bought.TargetSalePrice, expectedDaysToSell, expectedProfit, tripId);

    /// <summary>A sale the game announced.</summary>
    public LedgerSale? Sold(RetainerSale sale) => Current.RecordSaleMessage(sale);

    /// <summary>
    /// Look at the open retainer. Sales made since the last look, including those made
    /// while the game was closed, are booked when its gil proves them.
    /// </summary>
    public void ObserveRetainer(IRetainerListingService retainers, IReadOnlyList<RetainerListing> listings, bool newVisit)
    {
        var id = retainers.ActiveRetainerId;
        if (id == 0 || !retainers.IsSellListInventoryReady)
            return;
        var found = Current.ObserveRetainer(id, retainers.ActiveRetainerTown, retainers.ActiveRetainerGil,
            listings.Select(x => new TrackedListing
            {
                Slot = x.Slot, ItemId = x.ItemId, ItemName = x.ItemName, IsHighQuality = x.IsHighQuality,
                Quantity = x.Quantity, UnitPrice = x.CurrentPrice,
            }), time.GetUtcNow(), newVisit);
        foreach (var sale in found.NewSales)
            log.Add(AutomationLogLevel.Information,
                $"SOLD {sale.ItemName}{(sale.IsHighQuality ? " HQ" : string.Empty)} x{sale.Quantity} for {sale.GilAfterFees:N0} gil " +
                $"after a {sale.FeePercent:0}% fee, proven by {retainers.ActiveRetainerName}'s gil" +
                (sale.CostedUnits > 0 ? $"; profit {sale.Profit:N0} gil." : "; what it cost is not on record."));
        if (found.UnexplainedGil > 0)
            log.Add(AutomationLogLevel.Information,
                $"TRADE LEDGER: {found.UnexplainedGil:N0} gil on {retainers.ActiveRetainerName} matches no listing seen before. " +
                "It is counted as unexplained income, not as profit.");
    }

    public void Collected(ulong retainerId, uint amount) => Current.RecordCollected(retainerId, amount, time.GetUtcNow());

    /// <summary>A rate shown by the sell window.</summary>
    public void FeeShown(ulong retainerId, decimal percent) => Current.RecordShownFee(retainerId, percent, time.GetUtcNow());

    /// <summary>The rates a retainer vocate quoted, by town.</summary>
    public void TownFeesQuoted(IEnumerable<KeyValuePair<uint, decimal>> rates, DateTimeOffset? validUntil) =>
        Current.RecordTownFees(rates, time.GetUtcNow(), validUntil);

    /// <summary>Every retainer has been checked, so stock and slots are known in full.</summary>
    public void PassCompleted(int occupiedSlots, IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), HeldStock>? held,
        IReadOnlyDictionary<uint, (uint UnitCost, uint Units)> savedCosts, uint wallet)
    {
        var books = Current;
        var now = time.GetUtcNow();
        books.RecordPass(now, occupiedSlots);
        if (held is null)
            return;
        var paid = new List<LedgerSale>();
        var units = books.Reconcile(held, now, savedCosts, wallet, paid);
        foreach (var sale in paid)
            log.Add(AutomationLogLevel.Information,
                $"SOLD WHILE AWAY {sale.ItemName}{(sale.IsHighQuality ? " HQ" : string.Empty)} x{sale.Quantity} for " +
                $"{sale.GilAfterFees:N0} gil: it left while the plugin was not watching, and your gil rose to match" +
                (sale.CostedUnits > 0 ? $"; profit {sale.Profit:N0} gil." : "; what it cost is not on record."));
        if (units > 0)
            log.Add(AutomationLogLevel.Information,
                $"TRADE LEDGER: {units:N0} unit(s) left without a recorded sale. They were used, moved or sold unseen, " +
                "and are written off separately from profit.");
    }

    public long TripStarted(TripKind kind, IEnumerable<string> worlds, ulong forecastProfit, ulong gilAtStart) =>
        Current.BeginTrip(kind, time.GetUtcNow(), worlds, forecastProfit, gilAtStart);

    public void TripEnded(long tripId, string outcome, ulong otherGil, IEnumerable<string> worldsVisited) =>
        Current.EndTrip(tripId, outcome, otherGil, time.GetUtcNow(), worldsVisited);

    public void Dispose() => file.SaveNow(Books.Revision, Books.ToData);
}
