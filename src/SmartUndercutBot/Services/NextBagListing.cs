using FFXIVClientStructs.FFXIV.Client.Game;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

/// <summary>A filled slot of the four bags.</summary>
public readonly record struct BagSlot(InventoryType Type, ushort Slot, uint ItemId, uint Quantity, bool IsHighQuality);

/// <summary>The bag slot the next listing is taken from, and how much of it.</summary>
public sealed record NextBagListing(BagSlot From, uint Quantity, ProcurementLedgerEntry Entry)
{
    /// <param name="bags">Every filled bag slot, in the order of the bags.</param>
    /// <param name="ledger">What is waiting to be listed, and at which price.</param>
    /// <param name="worthOfListing">What a listing is worth, or null for one that may not go up. The one worth most wins.</param>
    public static NextBagListing? Choose(IReadOnlyList<BagSlot> bags, ProcurementLedger ledger,
        Func<ProcurementLedgerEntry, uint, ListingWorth?>? worthOfListing)
    {
        NextBagListing? best = null;
        var most = default(ListingWorth);
        foreach (var slot in bags)
        {
            if (!ledger.TryGetPending(slot.ItemId, slot.IsHighQuality, out var entry) || entry is null ||
                entry.RequireFullStacks && slot.Quantity < entry.TargetStackSize)
                continue;
            var quantity = Math.Min(entry.PendingQuantity, entry.RequireFullStacks
                ? (uint)entry.TargetStackSize
                : ListingSizePolicy.Next(Math.Min(slot.Quantity, entry.PendingQuantity), entry.TargetStackSize));
            var held = bags.Where(x => x.ItemId == slot.ItemId && x.IsHighQuality == slot.IsHighQuality).Sum(x => (long)x.Quantity);
            quantity = (uint)Math.Min(quantity, Math.Max(0, held - entry.ReserveQuantity));
            if (quantity == 0 || entry.RequireFullStacks && quantity < entry.TargetStackSize ||
                !MarketPriceSafety.IsSafeAutomaticUnitPrice(entry.ItemName, entry.TargetSalePrice, quantity))
                continue;

            // Bags are in no useful order, and a free slot is worth more under one
            // stack than another. The first of equals wins.
            var worth = worthOfListing is null ? default(ListingWorth) : worthOfListing(entry, quantity);
            if (worth is { } value && (best is null || value.CompareTo(most) > 0))
                (best, most) = (new(slot, quantity, entry), value);
        }
        return best;
    }
}
