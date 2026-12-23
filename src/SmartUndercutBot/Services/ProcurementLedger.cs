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
    decimal OwnUnitsPerDay = 0m)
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
    public void RecordPurchase(ProcurementOrder order, int targetStackSize, int? openListings = null)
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
                };
            }
            else
            {
                entries[key] = new(
                    order.ItemId, order.ItemName, order.Quantity, 0, order.TargetSalePrice, targetStackSize,
                    order.IsHighQuality, MaximumListingSlots: requiredSlots, OwnUnitsPerDay: order.OwnSalesPerDay);
            }
        }
    }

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
        decimal ownUnitsPerDay = 0m)
    {
        lock (sync)
        {
            var key = (itemId, isHighQuality);
            if (entries.TryGetValue(key, out var existing) && !existing.IsBagStock && existing.PendingQuantity > 0)
                return;
            entries[key] = new(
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
                OwnUnitsPerDay: ownUnitsPerDay);
        }
    }

    public void ClearBagStockQueue()
    {
        lock (sync)
        {
            foreach (var key in entries.Where(x => x.Value.IsBagStock).Select(x => x.Key).ToArray())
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
