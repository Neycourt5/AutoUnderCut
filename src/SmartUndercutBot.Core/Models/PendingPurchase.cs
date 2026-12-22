namespace SmartUndercutBot.Core.Models;

/// <summary>
/// A purchase request that has been handed to the game and not yet confirmed.
///
/// It outlives the route that made it. A stop, a disconnect or a plugin reload in
/// the seconds between the request and the item arriving says nothing about whether
/// the game took the gil, so the record is kept only to confirm that purchase later
/// - never to send it again. It is saved before the request goes out, so a crash of the
/// game does not lose it either.
/// </summary>
public sealed class PendingPurchase
{
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public bool IsHighQuality { get; set; }
    public uint Quantity { get; set; }
    public uint UnitPrice { get; set; }
    public uint BuyerTax { get; set; }
    public string World { get; set; } = string.Empty;
    public ulong ListingId { get; set; }
    public ulong RetainerId { get; set; }
    public uint TargetSalePrice { get; set; }
    public decimal SalesPerDay { get; set; }
    public decimal CaptureShare { get; set; } = 1m;
    public PortfolioTier Tier { get; set; }
    /// <summary>Units of this item and quality in the bags just before the request.</summary>
    public int UnitsBefore { get; set; }
    public uint GilBefore { get; set; }
    /// <summary>Units held anywhere, for blending the average cost.</summary>
    public ulong PositionUnitsBefore { get; set; }
    public DateTimeOffset SubmittedAt { get; set; }
    /// <summary>The shopping trip it was made on, for the trade ledger.</summary>
    public long TripId { get; set; }
    /// <summary>Whose bags and gil can prove it. Zero when not known.</summary>
    public ulong CharacterId { get; set; }

    /// <summary>Everything the purchase takes from the wallet, buyer tax included.</summary>
    public ulong Cost => (ulong)UnitPrice * Quantity + BuyerTax;

    public bool HasArrived(int unitsNow) => unitsNow >= UnitsBefore + (long)Quantity;

    /// <summary>The wallet is down by at least the price, so the game may have taken the gil.</summary>
    public bool MayBePaid(uint gilNow) => gilNow <= GilBefore && GilBefore - (ulong)gilNow >= Cost;

    /// <summary>
    /// The stricter test used once the route is no longer watching: the items are
    /// there and the wallet is down by at least their price. Bag counts alone could
    /// be explained by the player moving stock around after pressing Stop.
    /// </summary>
    public bool IsProvenBy(int unitsNow, uint gilNow) => HasArrived(unitsNow) && MayBePaid(gilNow);
}
