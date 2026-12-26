using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// How much of a market we already hold, measured in days of that market's demand,
/// and whether another stack is welcome.
///
/// This replaces "have I reached eight slots?" with "how many days of this market's
/// sales am I already sitting on?". A line selling a hundred units a day can absorb
/// several stacks and millions of gil; a line selling three a day cannot absorb one,
/// however good the margin looks.
/// </summary>
public static class InventoryCoveragePolicy
{
    /// <summary>Days of demand represented by <paramref name="ownedUnits"/>.</summary>
    public static decimal CoverageDays(ulong ownedUnits, decimal salesPerDay) =>
        salesPerDay <= 0
            ? (ownedUnits == 0 ? 0m : PortfolioPolicy.MaximumDaysToSell)
            : ownedUnits / salesPerDay;

    /// <summary>Units representing the target holding for this class of stock.</summary>
    public static ulong TargetUnits(decimal salesPerDay, decimal coverageDays)
    {
        if (salesPerDay <= 0 || coverageDays <= 0)
            return 0;
        var units = decimal.Ceiling(salesPerDay * coverageDays);
        return (ulong)Math.Clamp(units, 0m, (decimal)ulong.MaxValue);
    }

    /// <summary>
    /// Whether one more stack of this size may be bought.
    ///
    /// Two conditions, and both matter. Holdings must currently be below target, so
    /// a full position stops buying outright rather than topping up forever. And the
    /// purchase may not carry holdings past target plus the overshoot allowance, so a
    /// single stack may complete a position but a second cannot pile on top of it.
    ///
    /// When velocity is unknown the answer is no: without demand there is no basis
    /// for sizing a position, and the caller falls back to its own limits.
    /// </summary>
    public static bool CanAdd(
        ulong ownedUnits, uint quantity, decimal salesPerDay, decimal coverageDays, decimal overshootDays)
    {
        var (target, ceiling) = LimitsAt(salesPerDay, coverageDays, overshootDays);
        return new CoverageRoom(target, ceiling, 0).CanAdd(ownedUnits, quantity);
    }

    /// <summary>
    /// <see cref="CanAdd(ulong, uint, decimal, decimal, decimal)"/> measured on our own
    /// expected sales - the market's rate times the share our listings win. A
    /// position may still be opened with one lot the whole market's rate would
    /// carry: the share decides how deep a position goes, never whether a line is
    /// traded at all, or a thin market could not be stocked with even one lot.
    /// </summary>
    public static bool CanAdd(
        ulong ownedUnits, uint quantity, decimal marketSalesPerDay, decimal captureShare,
        decimal coverageDays, decimal overshootDays) =>
        RoomFor(marketSalesPerDay, captureShare, coverageDays, overshootDays).CanAdd(ownedUnits, quantity);

    /// <summary>
    /// How much of a market may be held, for asking about many lots of it: the limits are
    /// worked out once and each question is a comparison.
    /// </summary>
    public static CoverageRoom RoomFor(
        decimal marketSalesPerDay, decimal captureShare, decimal coverageDays, decimal overshootDays)
    {
        var own = LimitsAt(marketSalesPerDay * Math.Clamp(captureShare, 0m, 1m), coverageDays, overshootDays);
        return new(own.Target, own.Ceiling, LimitsAt(marketSalesPerDay, coverageDays, overshootDays).Ceiling);
    }

    private static (ulong Target, ulong Ceiling) LimitsAt(decimal salesPerDay, decimal coverageDays, decimal overshootDays)
    {
        var target = TargetUnits(salesPerDay, coverageDays);
        return target == 0
            ? (0, 0)
            : (target, Math.Max(target, TargetUnits(salesPerDay, coverageDays + Math.Max(0m, overshootDays))));
    }

    /// <summary>
    /// The longest a first lot of a line that is not core stock may be expected to last.
    /// Opening a position on the whole market's rate lets a thin line in; it must not let
    /// in a lot that our own share of its buyers would take weeks to clear.
    /// </summary>
    public const decimal FirstLotMaximumDays = 10m;

    /// <summary>
    /// Sale slots this market's demand justifies, used to lift the fixed per-item
    /// slot cap for markets that genuinely support more capital. Bounded by the
    /// emergency limit so a velocity spike cannot concentrate the whole portfolio.
    /// </summary>
    public static int DemandJustifiedSlots(
        decimal salesPerDay, decimal coverageDays, int stackSize, int emergencyMaximum)
    {
        if (salesPerDay <= 0 || coverageDays <= 0 || stackSize <= 0)
            return 0;
        var units = TargetUnits(salesPerDay, coverageDays);
        var slots = (int)Math.Min(int.MaxValue, (units + (ulong)stackSize - 1) / (ulong)stackSize);
        return Math.Clamp(slots, 0, Math.Max(0, emergencyMaximum));
    }
}

/// <summary>
/// A first lot that our own sales take longer than <see cref="InventoryCoveragePolicy.FirstLotMaximumDays"/>
/// to clear. It is only bought when the sales of those days pay for it several times over. What is
/// left of it by then counts for nothing here, so it may take as long as it takes.
/// </summary>
/// <param name="DaysCounted">
/// The days whose sales count: those of a first lot, or fewer for food and potions when their season ends before or the player holds less.
/// </param>
/// <param name="LeastProfit">What a lot has to earn. This one has to earn it in time.</param>
/// <param name="Listings">Retainer listings it fills at once.</param>
public readonly record struct LongLot(
    uint Quantity, decimal OwnSalesPerDay, decimal Cost, decimal Proceeds, decimal DaysCounted, decimal LeastProfit, int Listings = 1)
{
    /// <summary>
    /// What it has to bring back in time, as a multiple of its cost. It is then still paid for if
    /// the price falls to a third.
    /// </summary>
    public const decimal Return = 3m;

    public decimal Days => Quantity / OwnSalesPerDay;
    public decimal BackInTime => Proceeds * Math.Min(1m, DaysCounted / Days);
    public decimal Needed => Math.Max(Cost * Return, Cost + LeastProfit);
    public bool IsWorthTheWait => BackInTime >= Needed;

    /// <summary>Only one of a line, and never on top of stock: its first unit is taken to sell today.</summary>
    /// <param name="held">Units of its line in stock or already chosen.</param>
    /// <param name="allStockKnown">False while nobody can tell what is in stock.</param>
    public bool MayBeBought(ulong held, bool allStockKnown) => IsWorthTheWait && held == 0 && allStockKnown;

    // It is always more than ten, also where rounding would say ten.
    private string Wait => $"about {Math.Max(InventoryCoveragePolicy.FirstLotMaximumDays + 1, Days):N0} days";
    private string Counted => DaysCounted == 1 ? "the sales of one day" : $"{DaysCounted:0.#} days of sales";

    /// <summary>For the log, after the name of the lot.</summary>
    public string WhyNot(ulong held, bool allStockKnown) => $"would take {Wait} to sell at our pace" + (
        !IsWorthTheWait ? $", and {Counted} only bring back {BackInTime:N0} gil. A lot that takes so long has to bring back {Needed:N0} by then"
        : held > 0 ? $". Only one lot that takes so long is bought, and only when there is none of it: {held:N0} {(held == 1 ? "is" : "are")} in stock or already chosen"
        : !allStockKnown ? ". A lot that takes so long is only bought while every retainer is checked, and after the first check. Otherwise nobody knows whether some of it is in stock"
        : ". Even all sellers together would need too long for so many");

    public string WhyBought =>
        $"it takes {Wait} to sell, but {Counted} bring back {BackInTime / Math.Max(1m, Cost):0.#} times what it costs";
}

/// <param name="Target">Units held at which buying stops.</param>
/// <param name="Ceiling">Units one last lot may carry the holding to.</param>
/// <param name="FirstLot">The largest lot a position may be opened with.</param>
public readonly record struct CoverageRoom(ulong Target, ulong Ceiling, ulong FirstLot)
{
    public bool CanAdd(ulong ownedUnits, uint quantity) => quantity > 0 &&
        (ownedUnits < Target && ownedUnits + quantity <= Ceiling || ownedUnits == 0 && quantity <= FirstLot);
}
