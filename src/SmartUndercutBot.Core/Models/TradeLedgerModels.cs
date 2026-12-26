namespace SmartUndercutBot.Core.Models;

/// <summary>How we know what a held unit cost.</summary>
public enum CostSource
{
    /// <summary>Stock that was there before the ledger, crafted, or moved in by hand.</summary>
    Unknown = 0,
    /// <summary>The exact price and tax of a purchase this plugin made.</summary>
    Purchase = 1,
    /// <summary>The average cost an older version had saved when the ledger started.</summary>
    SavedAverage = 2,
}

/// <summary>What proves that a sale happened.</summary>
public enum SaleEvidence
{
    /// <summary>The game's own "has sold" message.</summary>
    Message = 0,
    /// <summary>
    /// A listing disappeared and its retainer's gil rose by exactly its proceeds.
    /// This is how sales made while the game was closed are recognised.
    /// </summary>
    RetainerGil = 1,
    /// <summary>
    /// A listing disappeared, its units are gone from the bags too, and the wallet rose by what
    /// it was listed at. For gil taken off the retainers by hand.
    /// </summary>
    Wallet = 2,
}

/// <summary>Units still held from one acquisition. The oldest units are taken to sell first.</summary>
public sealed record CostLot
{
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public bool IsHighQuality { get; set; }
    public DateTimeOffset AcquiredAt { get; set; }
    public uint Units { get; set; }
    /// <summary>What the remaining units cost together, buyer tax included. Zero when unknown.</summary>
    public ulong Cost { get; set; }
    public CostSource Source { get; set; }
    public string World { get; set; } = string.Empty;
    /// <summary>The listing price per unit the purchase was justified with.</summary>
    public uint ExpectedUnitPrice { get; set; }
    /// <summary>How long the average unit of this purchase was expected to be held.</summary>
    public decimal ExpectedDaysToSell { get; set; }
    public long TripId { get; set; }
}

/// <summary>One completed sale and what the units sold had cost.</summary>
/// <param name="CostedUnits">
/// Units whose cost is known; <paramref name="Cost"/> is what they cost together. The
/// rest of the quantity was sold too, but no profit can honestly be claimed on it.
/// </param>
/// <param name="DaysListed">How long the listing was watched before it sold.</param>
/// <param name="ListedSinceKnown">False when the listing was already up when the ledger started.</param>
/// <param name="MessageSeen">False for a sale proven by retainer gil whose message may still arrive.</param>
public sealed record LedgerSale(
    DateTimeOffset At,
    uint ItemId,
    string ItemName,
    bool IsHighQuality,
    uint Quantity,
    ulong GilAfterFees,
    SaleEvidence Evidence,
    uint CostedUnits = 0,
    ulong Cost = 0,
    uint AskingUnitPrice = 0,
    decimal? FeePercent = null,
    decimal? DaysListed = null,
    bool ListedSinceKnown = true,
    decimal? DaysHeld = null,
    uint ExpectedUnitPrice = 0,
    decimal ExpectedDaysToSell = 0m,
    bool MessageSeen = true)
{
    /// <summary>The part of the proceeds earned by units of known cost.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ulong CostedRevenue => Quantity == 0 ? 0 : (ulong)((decimal)GilAfterFees * CostedUnits / Quantity);
    [System.Text.Json.Serialization.JsonIgnore]
    public long Profit => (long)CostedRevenue - (long)Cost;
}

public enum TripKind { Targeted, FullCircuit, LiveHunt, Planned, Survey }

/// <summary>One shopping trip: what it was sent out for, what it did and what came of it.</summary>
public sealed record TripRecord
{
    public long Id { get; set; }
    public TripKind Kind { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public List<string> Worlds { get; set; } = [];
    public string Outcome { get; set; } = string.Empty;
    public int Purchases { get; set; }
    public ulong UnitsBought { get; set; }
    public ulong Spent { get; set; }
    /// <summary>Gil in the wallet when it left. Zero for trips from before this was noted.</summary>
    public ulong GilAtStart { get; set; }
    /// <summary>What remembered prices promised when the trip left.</summary>
    public ulong ForecastProfit { get; set; }
    /// <summary>What the purchases should earn, at the prices actually paid.</summary>
    public ulong ExpectedProfit { get; set; }
    /// <summary>Gil the trip used on anything but stock: teleports, mostly.</summary>
    public ulong OtherGil { get; set; }
    // What its purchases have earned so far.
    public ulong UnitsSold { get; set; }
    public ulong Revenue { get; set; }
    public ulong CostOfSold { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public long RealizedProfit => (long)Revenue - (long)CostOfSold;
    [System.Text.Json.Serialization.JsonIgnore]
    public decimal SoldPercent => UnitsBought == 0 ? 0m : Math.Min(100m, UnitsSold * 100m / UnitsBought);
    public TimeSpan Duration(DateTimeOffset now) => (EndedAt ?? now) - StartedAt;
}

/// <summary>
/// Everything that happened on one local calendar day. Kept long after the
/// individual sales have been dropped, so weeks and months stay comparable.
/// </summary>
public sealed record DayRecord
{
    public int Sales { get; set; }
    public ulong UnitsSold { get; set; }
    /// <summary>What the retainers received: sale prices after the seller fee.</summary>
    public ulong Revenue { get; set; }
    /// <summary>Proceeds of the units whose cost is known, and what those units cost.</summary>
    public ulong CostedRevenue { get; set; }
    public ulong CostOfSales { get; set; }
    public ulong SellerFees { get; set; }
    public int Purchases { get; set; }
    public ulong UnitsBought { get; set; }
    public ulong Spent { get; set; }
    public ulong Collected { get; set; }
    /// <summary>Retainer gil that no listing we know of explains.</summary>
    public ulong UnexplainedIncome { get; set; }
    /// <summary>Stock that left without a sale: eaten, traded, moved, or sold unseen.</summary>
    public ulong UnitsGone { get; set; }
    public ulong CostGone { get; set; }
    public int Trips { get; set; }
    public decimal TripMinutes { get; set; }
    public ulong TripOtherGil { get; set; }
    public decimal RunningMinutes { get; set; }
    public decimal OccupiedSlotHours { get; set; }

    /// <summary>The same realized profit as <see cref="TradeTotals.Profit"/>, for this day alone.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long Profit => (long)CostedRevenue - (long)CostOfSales - (long)TripOtherGil;
}

/// <summary>A stack on a retainer, as last seen, with when it first appeared.</summary>
public sealed record TrackedListing
{
    public short Slot { get; set; }
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public bool IsHighQuality { get; set; }
    public uint Quantity { get; set; }
    public uint UnitPrice { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    /// <summary>False when the listing was already up when the ledger first looked.</summary>
    public bool AgeKnown { get; set; } = true;
    /// <summary>The last look that still showed it, once it has disappeared.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }
    /// <summary>Visits since it disappeared without anything showing that it was paid for.</summary>
    public int VisitsUnpaid { get; set; }
    /// <summary>Complete counts of all stock since it disappeared.</summary>
    public int CountsGone { get; set; }

    public bool SameStack(TrackedListing other) => ItemId == other.ItemId &&
        IsHighQuality == other.IsHighQuality && Quantity == other.Quantity;
}

/// <summary>One retainer's sell list and gil, as far as they have been accounted for.</summary>
public sealed record RetainerState
{
    public DateTimeOffset At { get; set; }
    /// <summary>When the last visit to it began. What it shows is not older than that.</summary>
    public DateTimeOffset OpenedAt { get; set; }
    public uint TownId { get; set; }
    /// <summary>
    /// The gil the retainer should hold according to the sales already recorded. Can be
    /// negative after a withdrawal that included gil nothing has explained yet.
    /// </summary>
    public long ExplainedGil { get; set; }
    public List<TrackedListing> Listings { get; set; } = [];
    /// <summary>Listings that disappeared while nothing yet shows they were paid for.</summary>
    public List<TrackedListing> Unpaid { get; set; } = [];
    /// <summary>
    /// Those the retainer was not paid for in its few visits. The player may have taken the gil
    /// off it, which only the wallet shows, and only once all stock has been counted twice.
    /// </summary>
    public List<TrackedListing> OpenForWallet { get; set; } = [];
    /// <summary>Visits in a row that left some of the gil unexplained.</summary>
    public int UnsettledVisits { get; set; }
    /// <summary>Complete checks of all retainers in a row that did not come by this one.</summary>
    public int ChecksWithoutIt { get; set; }
    /// <summary>
    /// What the retainer held when that was not <see cref="ExplainedGil"/>, so that what comes
    /// in next can be told from what is still open. If it was less, either the gil had not
    /// caught up with a sale or the player had taken some out, and this is the least it held
    /// since. If it was more, nothing explains the rest so far, and this is what it held last.
    /// </summary>
    public long? SeenGil { get; set; }
    /// <summary>What it held at the last look, less what was collected since. Null in older files.</summary>
    public uint? Gil { get; set; }
}

/// <summary>The gil of the character and its retainers when all stock was last counted.</summary>
public sealed record MoneyLook
{
    public DateTimeOffset At { get; set; }
    public long Money { get; set; }
    /// <summary>What the books themselves moved since: sales booked, less purchases and travel.</summary>
    public long Explained { get; set; }
    /// <summary>What had come in unexplained since the look before this one.</summary>
    public long Rise { get; set; }
    public List<ulong> Retainers { get; set; } = [];
}

/// <summary>Stock the last count wrote off, kept until the next one in case its sale is proven.</summary>
public sealed record WriteOff
{
    /// <summary>Only in files from before v1.0.0.86: the count before the one that first missed what is in here.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LastThere { get; set; }
    public string Day { get; set; } = string.Empty;
    public List<CostLot> Lots { get; set; } = [];
}

/// <summary>A sale message whose stack has not been seen to be gone yet.</summary>
/// <param name="RetainerId">Whose sale it was, when only one retainer had such a stack; otherwise zero.</param>
/// <param name="TownId">The city it was sold in, or zero when that was not said.</param>
public sealed record OpenSaleMessage(DateTimeOffset At, uint ItemId, bool IsHighQuality, uint Quantity, ulong GilAfterFees,
    ulong RetainerId = 0, uint TownId = 0)
{
    /// <summary>The first complete count that found nothing of its gil, although its retainer had been opened after it.</summary>
    public DateTimeOffset? MissedAt { get; init; }
}

/// <summary>A seller fee the game has shown, and for how long to believe it.</summary>
/// <param name="FromWindow">
/// Read off the sell window rather than proven by a sale or quoted by a vocate. The
/// window never reported the 3% three retainers really paid in September 2026, so it
/// only counts while there is no proof.
/// </param>
public sealed record SellerFeeReading(decimal Percent, DateTimeOffset ObservedAt, DateTimeOffset ValidUntil, bool FromWindow = false);

/// <summary>The saved form of <see cref="Services.TradeLedger"/>.</summary>
public sealed class TradeLedgerData
{
    public int Version { get; set; } = 1;
    public DateTimeOffset? StartedAt { get; set; }
    /// <summary>Whether the stock held when the ledger began has been entered.</summary>
    public bool Opened { get; set; }
    public List<CostLot> Lots { get; set; } = [];
    public List<LedgerSale> Sales { get; set; } = [];
    public List<TripRecord> Trips { get; set; } = [];
    public Dictionary<string, DayRecord> Days { get; set; } = [];
    public Dictionary<ulong, RetainerState> Retainers { get; set; } = [];
    public List<OpenSaleMessage> OpenMessages { get; set; } = [];
    public Dictionary<ulong, SellerFeeReading> RetainerFees { get; set; } = [];
    public Dictionary<uint, SellerFeeReading> TownFees { get; set; } = [];
    public Dictionary<string, long> HoldingGaps { get; set; } = [];
    public List<MoneyLook> Looks { get; set; } = [];
    public WriteOff? LastWriteOff { get; set; }
    public DateTimeOffset? LastPassAt { get; set; }
    public int LastOccupiedSlots { get; set; }
    public long NextTripId { get; set; } = 1;
}

/// <summary>Units of one line held for trade right now, listed or in the bags.</summary>
/// <param name="Kept">How many of them the player keeps for themself.</param>
public sealed record HeldStock(string ItemName, long Units, long Kept = 0);

/// <summary>Money over a period, kept apart by what it really is.</summary>
public sealed record TradeTotals(
    int Sales, ulong UnitsSold, ulong Revenue, ulong CostedRevenue, ulong CostOfSales, ulong SellerFees,
    int Purchases, ulong UnitsBought, ulong Spent, ulong Collected, ulong UnexplainedIncome,
    ulong UnitsGone, ulong CostGone, int Trips, decimal TripMinutes, ulong TripOtherGil,
    decimal RunningHours, decimal OccupiedSlotDays, int Days)
{
    /// <summary>
    /// Realized profit: what units of known cost brought in after the seller fee, minus
    /// what they cost with the buyer tax, minus what the trips spent on travel.
    /// </summary>
    public long Profit => (long)CostedRevenue - (long)CostOfSales - (long)TripOtherGil;
    /// <summary>Proceeds of stock whose cost is not on record. Income, but not a known profit.</summary>
    public ulong UncostedRevenue => Revenue - CostedRevenue;
    public decimal? ReturnPercent => CostOfSales == 0 ? null : Profit * 100m / CostOfSales;
    public decimal? ProfitPerRunningHour => RunningHours < 1m ? null : Profit / RunningHours;
    public decimal? ProfitPerSlotDay => OccupiedSlotDays < 1m ? null : Profit / OccupiedSlotDays;
}

/// <summary>How one line has done over a period.</summary>
/// <param name="PriceVersusPlan">Price asked when it sold over the price the purchase was justified with.</param>
/// <param name="TimeVersusPlan">Days held over the days expected. Above one means slower than planned.</param>
public sealed record ItemPerformance(
    uint ItemId, string ItemName, bool IsHighQuality, int Sales, ulong Units, ulong Revenue,
    ulong CostedRevenue, ulong CostOfSales, decimal? MedianDaysListed,
    decimal? PriceVersusPlan, decimal? TimeVersusPlan, DateTimeOffset LastSaleAt)
{
    public long Profit => (long)CostedRevenue - (long)CostOfSales;
    public decimal? ReturnPercent => CostOfSales == 0 ? null : Profit * 100m / CostOfSales;
}

/// <summary>Stock held of one line at what it cost.</summary>
public sealed record HeldPosition(
    uint ItemId, string ItemName, bool IsHighQuality, ulong Units, ulong CostedUnits, ulong Cost,
    DateTimeOffset OldestAt)
{
    public decimal? UnitCost => CostedUnits == 0 ? null : (decimal)Cost / CostedUnits;
}

/// <summary>
/// How long one line has been on sale and what that brought.
/// </summary>
/// <param name="ListedDays">Days with at least one listing up.</param>
/// <param name="ListingDays">Days summed over every listing.</param>
public sealed record ListingExposure(int Sales, ulong Units, decimal ListedDays, decimal ListingDays);

/// <summary>What looking at a retainer proved.</summary>
public sealed record RetainerFindings(
    IReadOnlyList<LedgerSale> NewSales, int ConfirmedMessages, decimal? FeePercent, ulong UnexplainedGil, int Withdrawn)
{
    public static RetainerFindings Nothing { get; } = new([], 0, null, 0, 0);
}
