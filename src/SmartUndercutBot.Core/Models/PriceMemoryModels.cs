using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartUndercutBot.Core.Models;

/// <summary>
/// Where a remembered price came from. Only a live board reading describes stock
/// the bot actually saw; cached sources only ever decide where to look.
/// </summary>
public enum PriceSource
{
    LiveBoard = 0,
    Universalis = 1,
    Saddlebag = 2,
}

/// <summary>One remembered market-board row.</summary>
public sealed record RememberedListing(
    ulong ListingId,
    ulong RetainerId,
    uint PricePerUnit,
    uint Quantity);

/// <summary>
/// What one world's board showed for one item and quality at one moment: the
/// cheapest rows, plus how much of that quality was on the board in total.
/// </summary>
/// <param name="CompleteBelowPrice">
/// Zero when the whole board was read. A regional listing view only returns the
/// cheapest rows across every world, so for those snapshots every row priced below
/// this value is present and anything above it may be missing.
/// </param>
public sealed record WorldPriceSnapshot(
    string World,
    uint ItemId,
    bool IsHighQuality,
    PriceSource Source,
    DateTimeOffset ObservedAt,
    int Listings,
    ulong Units,
    RememberedListing[] Cheapest,
    uint CompleteBelowPrice = 0)
{
    public uint Lowest => Cheapest is { Length: > 0 } ? Cheapest[0].PricePerUnit : 0;

    /// <summary>Units remembered at or below a unit price.</summary>
    public ulong UnitsAtOrBelow(uint price) => Cheapest is null
        ? 0
        : Cheapest.Where(x => x.PricePerUnit <= price).Aggregate(0UL, (sum, x) => sum + x.Quantity);
}

/// <summary>What the home market looked like for one item and quality.</summary>
/// <param name="DepthFloor">
/// The price our stock would really meet: the cheapest one with more competing units in
/// front of it than the market takes in a few hours. Zero in older saved readings, where
/// only the cheapest listing was kept.
/// </param>
/// <param name="WeekSales">Sales seen in the last seven days, which says how far the figures can be trusted.</param>
/// <param name="WeekUnits">Units those sales came to, for a line's minimum weekly volume.</param>
/// <param name="Purchases">Those sales counted by size. Null in older saved readings.</param>
public sealed record HomeMarketSnapshot(
    uint ItemId,
    bool IsHighQuality,
    PriceSource Source,
    DateTimeOffset ObservedAt,
    uint LowestCompetitor,
    int CompetingListings,
    ulong CompetingUnits,
    decimal UnitsPerDay,
    decimal SalesPerDay,
    uint MedianSalePrice,
    uint MedianSaleQuantity,
    uint DepthFloor = 0,
    int WeekSales = 0,
    ulong WeekUnits = 0,
    PurchaseSize[]? Purchases = null)
{
    /// <summary>The days those sales cover: a week, or less where the list was cut off.</summary>
    public decimal CoveredDays => SalesPerDay > 0 ? Math.Clamp(WeekSales / SalesPerDay, 0.5m, 7m) : 7m;
}

/// <summary>How many purchases of exactly this many units were seen.</summary>
public sealed record PurchaseSize(uint Units, int Sales);

/// <summary>One of our own completed retainer sales, as the game reported it.</summary>
public sealed record RetainerSale(
    DateTimeOffset At,
    uint ItemId,
    bool IsHighQuality,
    uint Quantity,
    ulong GilAfterFees,
    uint TownId,
    string ItemName = "")
{
    public decimal NetUnitPrice => Quantity == 0 ? 0m : GilAfterFees / (decimal)Quantity;
}

/// <summary>Our own sales of one item and quality over a window.</summary>
public sealed record SalesSummary(
    uint ItemId,
    string ItemName,
    bool IsHighQuality,
    int Sales,
    ulong Units,
    ulong GilAfterFees,
    DateTimeOffset LastSaleAt);

/// <summary>
/// What the buying rules would have bought of one market at one moment, on every world
/// together, and what that would have earned.
/// </summary>
public sealed record MarketReach(
    decimal Profit, ulong Cost, int Lots, int Worlds, string BestWorld, decimal BestWorldProfit,
    uint ResalePrice, int ListingUnits)
{
    public static MarketReach Nothing { get; } = new(0m, 0, 0, 0, string.Empty, 0m, 0, 0);
}

/// <summary>
/// A market the discovery scan found worth watching. Intelligence only: nothing
/// here authorizes a purchase.
/// </summary>
/// <param name="HomePrice">A conservative home resale price: the lower of the recent median and the current floor.</param>
/// <param name="CheapestElsewhere">Cheapest cached listing on another world, or zero when unknown.</param>
/// <param name="Trend">The source's own label for recent price movement, such as "stable" or "crashing".</param>
/// <param name="Reach">What could be earned on it that day; null where nobody looked.</param>
public sealed record MarketCandidate(
    uint ItemId,
    string ItemName,
    bool IsHighQuality,
    string Category,
    decimal UnitsPerDay,
    decimal SalesPerDay,
    uint HomePrice,
    uint CheapestElsewhere,
    string CheapestWorld,
    string Trend,
    PriceSource Source,
    DateTimeOffset ObservedAt,
    MarketReach? Reach = null)
{
    /// <summary>Net margin after both taxes if bought at the cheapest cached price and sold at the home price.</summary>
    public decimal? NetRoiPercent(decimal marketTaxPercent, decimal buyerFeePercent)
    {
        if (HomePrice == 0 || CheapestElsewhere == 0)
            return null;
        var landed = CheapestElsewhere * (1m + buyerFeePercent / 100m);
        var net = HomePrice * (1m - marketTaxPercent / 100m);
        return landed <= 0 ? null : (net - landed) / landed * 100m;
    }

    /// <summary>Gil the whole home market turns over per day at the home price.</summary>
    public decimal HomeGilPerDay => UnitsPerDay * HomePrice;

    /// <summary>Average units per sale, the stack size buyers actually take.</summary>
    public decimal UnitsPerSale => SalesPerDay <= 0 ? 0m : UnitsPerDay / SalesPerDay;

    /// <summary>
    /// The same market by the figures of the quality that would be traded. The home ranking
    /// counts both qualities of an item as one and names the cheapest listing of either, so a
    /// few normal-quality units on sale made a high-quality market look worthless.
    /// </summary>
    /// <param name="salesPerDay">Left out when unknown: then a sale is as large as both qualities' sales are together.</param>
    public MarketCandidate InOwnQuality(uint lowestPrice, uint soldFor, decimal unitsPerDay, decimal? salesPerDay = null) => this with
    {
        HomePrice = lowestPrice > 0 && soldFor > 0 ? Math.Min(lowestPrice, soldFor) : Math.Max(lowestPrice, soldFor),
        UnitsPerDay = unitsPerDay,
        SalesPerDay = salesPerDay ?? (UnitsPerDay <= 0 ? 0m : SalesPerDay * Math.Min(1m, unitsPerDay / UnitsPerDay)),
    };
}

/// <summary>What one quality of an item goes for on one world. Zero where nothing is listed or was sold.</summary>
public sealed record WorldQualityFigures(uint LowestPrice, uint AverageSalePrice, decimal UnitsPerDay);

/// <summary>The persisted shape of the price memory.</summary>
public sealed class PriceMemoryData
{
    /// <summary>
    /// What is written now. Live board readings of an older file are left out: until 1.0.0.87
    /// offers could be hidden on a board, so its prices are not to be trusted.
    /// </summary>
    public const int CurrentVersion = 2;

    /// <summary>The version of the file that was read; zero when it names none or no number.</summary>
    [JsonConverter(typeof(FileVersionConverter))]
    public int Version { get; set; }
    public List<WorldPriceSnapshot> Worlds { get; set; } = [];
    public List<HomeMarketSnapshot> Home { get; set; } = [];
    public List<RetainerSale> Sales { get; set; } = [];
    public List<MarketCandidate> Candidates { get; set; } = [];
    public DateTimeOffset? CandidatesObservedAt { get; set; }
}

/// <summary>Reads anything but a whole number as zero, so that an odd version does not cost the whole file.</summary>
internal sealed class FileVersionConverter : JsonConverter<int>
{
    public override bool HandleNull => true;

    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var version))
            return version;
        reader.Skip();
        return 0;
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
}
