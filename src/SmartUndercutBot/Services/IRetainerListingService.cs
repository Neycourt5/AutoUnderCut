using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

public sealed record SafetySnapshot(bool IsSafe, string Reason);
public sealed record PriceUpdateResult(bool Succeeded, string Message);
public sealed record PendingAutoListing(
    uint ItemId,
    string ItemName,
    uint Quantity,
    uint UnitPrice,
    short MarketSlot,
    bool IsHighQuality);
public sealed record BagListingCandidate(
    InventoryType SourceType,
    ushort SourceSlot,
    uint ItemId,
    string ItemName,
    uint Quantity,
    bool IsHighQuality,
    uint StackSize);

public interface IRetainerListingService
{
    bool IsRetainerListOpen { get; }
    bool IsRetainerListReady => IsRetainerListOpen && AvailableRetainerIndices.Count > 0;
    // Menu recovery only: never navigate or spend gil to reopen the bell.
    bool TryReopenRetainerList() => false;
    void CloseRetainerList() { }
    bool IsRetainerMenuOpen { get; }
    bool IsSellListOpen { get; }
    bool IsContextMenuOpen { get; }
    bool IsPriceEditorOpen { get; }
    bool IsBankOpen { get; }
    bool IsTalkOpen { get; }
    int RetainerCount { get; }
    IReadOnlyList<int> AvailableRetainerIndices { get; }
    IReadOnlySet<ulong> OwnedRetainerIds { get; }
    // Still the player's, but closed and with nothing for sale: a paid retainer whose service
    // has ended. The game lists it greyed out and keeps its stock until it is paid for again.
    IReadOnlySet<ulong> LockedRetainerIds => new HashSet<ulong>();
    ulong ActiveRetainerId { get; }
    string ActiveRetainerName { get; }
    uint PlayerGil { get; }
    uint ActiveRetainerGil { get; }
    // The city whose market it sells in, which sets the seller fee. Zero when unknown.
    uint ActiveRetainerTown => 0;
    bool IsPlayerInventoryReady => true;
    bool IsSellListInventoryReady => IsSellListOpen;
    SafetySnapshot CheckSafety(Vector3 sessionPosition);
    IReadOnlyList<RetainerListing> ReadCurrentListings();
    bool TryReadListing(short slot, out RetainerListing? listing);
    bool TryResolveOpenPriceEditor(uint itemId, IReadOnlySet<short> excludedSlots, out RetainerListing? listing);
    bool IsOpenPriceEditorFor(RetainerListing expected, bool requirePriceMatch);
    bool SelectRetainer(int index);
    bool SelectSellItems();
    bool OpenListingContextMenu(int rowIndex);
    bool SelectAdjustPrice();
    bool RequestComparePrices();
    bool TryReadSellerFeePercent(out decimal feePercent);
    void CloseComparePrices();
    void CloseContextMenu();
    void CancelPriceEditor();
    PriceUpdateResult CommitPrice(RetainerListing expected, uint targetPrice);
    bool CloseSellList();
    bool SelectEntrustGil(out string message);
    bool SetWithdrawAllRetainerGil(out uint amount, out string message);
    bool ConfirmGilWithdrawal();
    void CancelBankDialog();
    bool CloseRetainerMenu();
    bool AdvanceTalk();
    // Puts the queued stack worth most to a sale slot into the next free one.
    // worthOfListing answers null for an item that already fills its share of the retainers.
    bool TryAutoListPurchase(
        ProcurementLedger ledger, Func<ProcurementLedgerEntry, uint, ListingWorth?>? worthOfListing, out PendingAutoListing? pending);
    IReadOnlyList<BagListingCandidate> ReadBagListingCandidates();
    bool TryListBagItem(
        BagListingCandidate candidate,
        uint quantity,
        uint unitPrice,
        out PendingAutoListing? pending,
        out string message);
    bool VerifyAutoListing(PendingAutoListing pending);
    Vector3? GetPlayerPosition();
}

