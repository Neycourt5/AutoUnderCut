using System.Numerics;
using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Services;

public sealed record LivePurchaseListing(
    int Index,
    uint ItemId,
    ulong ListingId,
    ulong RetainerId,
    uint PricePerUnit,
    uint Quantity,
    bool IsHighQuality,
    uint TotalTax);

public interface IMarketPurchaseService
{
    string? SearchStatus => null;
    uint PurchaseError => 0;
    bool IsMarketBoardOpen { get; }
    uint FreeInventorySlots { get; }
    uint Gil { get; }
    int GetInventoryCount(uint itemId, bool highQuality);
    Vector3? FindNearest(string objectName);
    float DistanceTo(Vector3 position);
    bool InteractNearest(string objectName, float maximumDistance = 5f);

    /// <summary>The crystal that visits to other worlds start from, or null in a place without one.</summary>
    Vector3? FindWorldVisitAetheryte() => null;

    /// <summary>
    /// Put the game's list of worlds away. A refused visit can leave it open, and the
    /// character can neither walk nor log out behind it.
    /// </summary>
    void CloseWorldList() { }

    bool RequestListings(uint itemId);
    bool AreListingsReady(uint itemId);
    void ResetListingRequest();
    IReadOnlyList<LivePurchaseListing> ReadLiveListings(uint itemId);

    /// <summary>
    /// Whether the listings already in hand for this item may be reused for another
    /// purchase instead of repeating the whole search. Bounded by how long ago the
    /// response was actually observed on the network, not by when it was last read.
    /// </summary>
    bool IsListingSessionReusable(uint itemId, TimeSpan maximumAge);

    /// <summary>
    /// When the current listings for this item were observed to be complete. Null
    /// when no complete response is held, so callers cannot restamp cached rows as
    /// though they had just arrived.
    /// </summary>
    DateTimeOffset? ListingsObservedAt(uint itemId);

    /// <summary>
    /// How long ago the listings for this item were actually requested from the
    /// server (the result row was opened), or null before that. Lets a route time
    /// the server's answer from the request rather than from typing the search.
    /// </summary>
    TimeSpan? ListingRequestAge(uint itemId) => null;

    /// <summary>
    /// Whether the finished board holds fewer rows than the server declared. Such
    /// a board still has the cheapest rows, but cannot speak for market depth.
    /// </summary>
    bool IsListingBoardPartial(uint itemId) => false;

    /// <summary>
    /// Resolves the listing to buy. Excluded listing IDs are removed before any
    /// candidate is chosen - filtering after selection lets an already-purchased row
    /// that is still visible keep winning, and the fallback would never reach the
    /// next eligible stack.
    /// </summary>
    bool TrySelectLiveListing(
        ProcurementOrder expected,
        IReadOnlySet<ulong> excludedRetainerIds,
        IReadOnlySet<ulong> excludedListingIds,
        out LivePurchaseListing? listing);
    bool SubmitPurchase(LivePurchaseListing listing);
    // Optional UI purchase path only. Direct packet submissions do not require a prompt.
    bool TryConfirmPurchase(string itemName) => false;
    void CloseMarketBoard();
    void CloseRetainerList();
}
