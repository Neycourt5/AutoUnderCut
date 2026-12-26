using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

public sealed record ProcurementLedgerEntry(
    uint ItemId,
    string ItemName,
    uint PurchasedQuantity,
    uint ListedQuantity,
    uint TargetSalePrice,
    int TargetStackSize,
    bool IsHighQuality,
    bool RequireFullStacks = false,
    uint ReserveQuantity = 0,
    bool IsBagStock = false,
    int MaximumListingSlots = int.MaxValue,
    int ListingsCreated = 0,
    // Units a day our own listings are expected to sell; zero when nothing is known.
    decimal OwnUnitsPerDay = 0m,
    // More than the item's usual listings may go up, into slots nothing else can fill.
    bool MayPassLimit = false)
{
    public uint PendingQuantity => ListingsCreated < MaximumListingSlots && PurchasedQuantity > ListedQuantity
        ? PurchasedQuantity - ListedQuantity : 0;
}

public sealed class ProcurementLedger
{
    private readonly object sync = new();
    private readonly Dictionary<(uint ItemId, bool IsHighQuality), ProcurementLedgerEntry> entries = [];

    public int PendingSaleSlots
    {
        get
        {
            lock (sync)
                return (int)Math.Min(int.MaxValue, entries.Values.Sum(x =>
                    x.PendingQuantity == 0 ? 0L : Math.Min(x.PendingQuantity,
                        (long)x.MaximumListingSlots - x.ListingsCreated)));
        }
    }

    public IReadOnlyList<ProcurementLedgerEntry> Snapshot()
    {
        lock (sync)
            return entries.Values.OrderBy(x => x.ItemName).ToArray();
    }

    /// <param name="openListings">How many more listings of it may go up now; the rest waits in the bags. Null for no limit.</param>
    /// <param name="reserveQuantity">Units the player keeps in the bags. Bought ones do not go up out of them.</param>
    public void RecordPurchase(ProcurementOrder order, int targetStackSize, int? openListings = null, uint reserveQuantity = 0)
    {
        lock (sync)
        {
            var key = (order.ItemId, order.IsHighQuality);
            var requiredSlots = Math.Max(order.SaleSlots, ListingSizePolicy.Count(order.Quantity, targetStackSize));
            if (openListings is { } open)
                requiredSlots = Math.Clamp(open - (entries.GetValueOrDefault(key) is { } waiting
                    ? waiting.MaximumListingSlots - waiting.ListingsCreated : 0), 0, requiredSlots);
            if (entries.TryGetValue(key, out var existing))
            {
                entries[key] = existing with
                {
                    PurchasedQuantity = (uint)Math.Min(uint.MaxValue, (ulong)existing.PurchasedQuantity + order.Quantity),
                    TargetSalePrice = order.TargetSalePrice,
                    TargetStackSize = targetStackSize,
                    MaximumListingSlots = (int)Math.Min(int.MaxValue, (long)existing.MaximumListingSlots + requiredSlots),
                    OwnUnitsPerDay = order.OwnSalesPerDay,
                    ReserveQuantity = reserveQuantity,
                };
            }
            else
            {
                entries[key] = new(
                    order.ItemId, order.ItemName, order.Quantity, 0, order.TargetSalePrice, targetStackSize,
                    order.IsHighQuality, ReserveQuantity: reserveQuantity, MaximumListingSlots: requiredSlots, OwnUnitsPerDay: order.OwnSalesPerDay);
            }
        }
    }

    /// <summary>
    /// Queue what the bags hold of an item. Purchases of it that still wait are part of that, so
    /// this takes the place of their entry: one price, and one amount kept back.
    /// </summary>
    public void QueueExistingStock(
        uint itemId,
        string itemName,
        uint quantity,
        uint targetSalePrice,
        int targetStackSize,
        bool isHighQuality,
        uint reserveQuantity,
        bool requireFullStacks = true,
        int? maximumListingSlots = null,
        decimal ownUnitsPerDay = 0m,
        bool mayPassLimit = false)
    {
        lock (sync)
            entries[(itemId, isHighQuality)] = new(
                itemId,
                itemName,
                quantity,
                0,
                targetSalePrice,
                targetStackSize,
                isHighQuality,
                requireFullStacks,
                reserveQuantity,
                true,
                maximumListingSlots ?? (int)(((long)quantity + Math.Max(1, targetStackSize) - 1) / Math.Max(1, targetStackSize)),
                OwnUnitsPerDay: ownUnitsPerDay,
                MayPassLimit: mayPassLimit);
    }

    /// <param name="itemId">Only this item; all of them without one.</param>
    public void ClearBagStockQueue(uint? itemId = null)
    {
        lock (sync)
        {
            foreach (var key in entries.Where(x => x.Value.IsBagStock && (itemId is null || x.Key.ItemId == itemId)).Select(x => x.Key).ToArray())
                entries.Remove(key);
        }
    }

    public bool TryGetPending(uint itemId, bool isHighQuality, out ProcurementLedgerEntry? entry)
    {
        lock (sync)
        {
            entry = entries.GetValueOrDefault((itemId, isHighQuality));
            return entry?.PendingQuantity > 0;
        }
    }

    public void MarkListed(uint itemId, bool isHighQuality, uint quantity)
    {
        lock (sync)
        {
            var key = (itemId, isHighQuality);
            if (!entries.TryGetValue(key, out var entry))
                return;
            entries[key] = entry with
            {
                    ListedQuantity = (uint)Math.Min(entry.PurchasedQuantity, (ulong)entry.ListedQuantity + quantity),
                    ListingsCreated = entry.ListingsCreated + 1,
            };
        }
    }

    /// <summary>No more of it waits to be listed than there is: the player may have used it or put it up by hand.</summary>
    public void KeepAtMost(uint itemId, bool isHighQuality, uint units)
    {
        lock (sync)
            if (entries.TryGetValue((itemId, isHighQuality), out var entry) && entry.PendingQuantity > units)
                entries[(itemId, isHighQuality)] = entry with { PurchasedQuantity = entry.ListedQuantity + units };
    }

    /// <summary>Forget everything: the bags it was meant for are not the ones at hand any more.</summary>
    public void Clear()
    {
        lock (sync)
            entries.Clear();
    }

    public void ClearCompleted()
    {
        lock (sync)
        {
            foreach (var key in entries.Where(x => x.Value.PendingQuantity == 0).Select(x => x.Key).ToArray())
                entries.Remove(key);
        }
    }
}
