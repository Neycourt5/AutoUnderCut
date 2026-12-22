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

/// <param name="Target">Units held at which buying stops.</param>
/// <param name="Ceiling">Units one last lot may carry the holding to.</param>
/// <param name="FirstLot">The largest lot a position may be opened with.</param>
public readonly record struct CoverageRoom(ulong Target, ulong Ceiling, ulong FirstLot)
{
    public bool CanAdd(ulong ownedUnits, uint quantity) => quantity > 0 &&
        (ownedUnits < Target && ownedUnits + quantity <= Ceiling || ownedUnits == 0 && quantity <= FirstLot);
}
