namespace SmartUndercutBot.Core.Models;

/// <summary>One line held for trade: what it cost, what it should bring and how long it will last.</summary>
/// <param name="Cost">What the units of known cost were bought for, buyer tax included.</param>
/// <param name="CostedUnits">Units whose cost is on record. The rest is stock from before the ledger, or your own.</param>
/// <param name="WorthNow">Expected proceeds after the seller fee at today's prices. An estimate, not income.</param>
/// <param name="Gain">
/// What the units of known cost should bring beyond their cost; null when none has a cost on record.
/// </param>
/// <param name="OldestDays">How long the oldest listing has been up; null when nothing is on sale.</param>
/// <param name="OldestIsAtLeast">The oldest listing was already up when the books were opened.</param>
/// <param name="UnitsPerDay">What our own listings of it should sell in a day.</param>
/// <param name="DaysLeft">How long everything held will take to sell; null when no sales pace is known.</param>
public sealed record StockLine(
    uint ItemId,
    string ItemName,
    bool IsHighQuality,
    ulong ListedUnits,
    int Listings,
    ulong BagUnits,
    ulong Cost,
    ulong CostedUnits,
    ulong WorthNow,
    long? Gain,
    decimal? OldestDays,
    bool OldestIsAtLeast,
    decimal UnitsPerDay,
    decimal? DaysLeft,
    ulong KeptUnits = 0)
{
    public ulong Units => ListedUnits + BagUnits;
    public decimal? UnitCost => CostedUnits == 0 ? null : (decimal)Cost / CostedUnits;
    /// <summary>What the units of known cost should bring, the part a gain or a loss is about.</summary>
    public ulong CostedWorth => Units == 0 ? 0 : (ulong)((decimal)WorthNow * CostedUnits / Units);
    /// <summary>
    /// What the units of unknown cost should bring, beyond those the player keeps. The first purchase
    /// of a potion would otherwise put a price on seventy of the player's own as well.
    /// </summary>
    public ulong WorthOfUnknownCost => Units <= CostedUnits + KeptUnits ? 0
        : (ulong)((decimal)WorthNow * (Units - CostedUnits - KeptUnits) / Units);
    /// <summary>The part of the cost that is on the retainers, by units.</summary>
    public ulong ListedCost => Units == 0 ? 0 : (ulong)((decimal)Cost * ListedUnits / Units);
}

/// <summary>Where the money is right now. Only gil is gil: stock is shown at what it cost.</summary>
/// <param name="StockWorth">Expected proceeds of all stock after fees. Not earned until it sells.</param>
/// <param name="Unrealized">What stock of known cost should bring beyond that cost.</param>
/// <param name="WorthOfUnknownCost">
/// The part of <paramref name="StockWorth"/> no cost is on record for, without what the player keeps.
/// </param>
public sealed record MoneyPlacement(
    ulong Wallet, ulong RetainerGil, ulong ListedCost, ulong BagCost, ulong StockWorth, long Unrealized, ulong WorthOfUnknownCost)
{
    public ulong Gil => Wallet + RetainerGil;
    public ulong StockCost => ListedCost + BagCost;
    /// <summary>
    /// Net worth: gil, stock at what it cost, and stock of unknown cost at today's price. Buying does
    /// not change it and a sale moves it by what it earned.
    /// </summary>
    public ulong Worth => Gil + StockCost + WorthOfUnknownCost;
    /// <summary>The share of the trading money that is working as stock.</summary>
    public decimal? WorkingPercent => Gil + StockCost == 0 ? null : StockCost * 100m / (Gil + StockCost);
}

/// <summary>What moving retainers to a cheaper city would be worth.</summary>
/// <param name="CurrentPercent">The seller fee paid now, averaged over the listings.</param>
/// <param name="WeeklySaving">Extra gil the last seven days' sales would have left. Zero when nothing sold.</param>
public sealed record SellerFeeAdvice(
    decimal CurrentPercent, decimal BestPercent, IReadOnlyList<string> BestCities, int RetainersToMove, ulong WeeklySaving);
