using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// What the inventory currently held actually cost, and the resale floor that
/// protects it.
///
/// The old rule took MAX(oldBasis, newBasis) and never let go, so one expensive
/// acquisition pinned an unsellable floor on an otherwise healthy line forever.
/// The basis here is a weighted average over the units on hand: buying more of
/// something cheaply pulls the basis down, and selling a position out and
/// restocking rebases it entirely. Capital is still protected, because the floor
/// covers the average cost of what is actually sitting in the bags.
/// </summary>
public static class PositionCostPolicy
{
    /// <summary>
    /// Blend a confirmed purchase into the tracked position.
    ///
    /// <paramref name="holdingsKnown"/> is the honest part. When the caller cannot
    /// see how much of the item is really held, the old units backing the basis are
    /// unknown, and averaging against a guess could lower the floor below what the
    /// existing stock cost. In that case the protective MAX is kept. This is the
    /// documented approximation: exact per-lot accounting is not available, so the
    /// basis is a weighted average when holdings are observable and a high-water
    /// mark when they are not.
    /// </summary>
    public static void RecordPurchase(PricingRule rule, ulong heldUnits, uint quantity,
        ulong landedCost, bool holdingsKnown, FeeModel? fees = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (quantity == 0)
            return;
        var unit = (uint)Math.Min(uint.MaxValue, decimal.Ceiling((decimal)landedCost / quantity));
        // Only units the existing basis actually accounts for may dilute it. A
        // position larger than the recorded units is treated as recorded units, so
        // stock of unknown cost cannot be averaged in at a price it never paid.
        var blendUnits = Math.Min(heldUnits, rule.CostBasisUnits);
        rule.CostBasis = !holdingsKnown || rule.CostBasis == 0
            ? Math.Max(rule.CostBasis, unit)
            : (uint)Math.Min(uint.MaxValue, decimal.Ceiling(
                ((decimal)rule.CostBasis * blendUnits + landedCost) / (blendUnits + quantity)));
        rule.CostBasisUnits = (uint)Math.Min(uint.MaxValue, (ulong)blendUnits + quantity);
        // The ROI required to buy more stock is not a promise to keep existing
        // stock listed at that margin forever. Any profitable sale may release it.
        rule.AcquisitionFloor = ProcurementPriceSafety.MinimumProfitableResalePrice(rule.CostBasis, fees);
    }

    /// <summary>
    /// Recompute the resale floor from the current landed basis and sale tax, so
    /// saved acquisition floors from earlier, higher purchase margins cannot
    /// strand a profitable listing. A tracked purchase also ignores legacy
    /// automatically ratcheted margin percentages and MinimumPrice values; manual
    /// cost rules retain theirs. An explicit opt-in applies an additional minimum
    /// to purchased stock without mistaking old automatic floors for manual ones.
    /// </summary>
    public static uint MinimumListingPrice(PricingRule rule, FeeModel? fees = null, uint acquisitionCost = 0)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var cost = acquisitionCost == 0 ? rule.CostBasis : acquisitionCost;
        var trackedPurchase = rule.CostBasisUnits > 0 && cost > 0;
        var configured = trackedPurchase && !rule.ApplyMinimumPriceToPurchasedStock
            ? 1u
            : Math.Max(1u, rule.MinimumPrice);
        if (cost == 0)
            return Math.Max(configured, rule.AcquisitionFloor);
        var margin = trackedPurchase ? 0m : rule.MinimumMarginPercent;
        return Math.Max(configured, ProcurementPriceSafety.MinimumProfitableResalePrice(cost, fees, margin));
    }

    /// <summary>
    /// The floor once stock has sat below cost long enough to accept a small loss:
    /// a price whose proceeds after sale tax are <paramref name="maximumLossPercent"/>
    /// under the landed cost. A minimum the user set by hand still wins, and stock
    /// of unknown cost has nothing to relax, so both keep the ordinary floor.
    /// </summary>
    public static uint RelaxedListingPrice(
        PricingRule rule, FeeModel? fees, uint acquisitionCost, decimal maximumLossPercent)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var floor = MinimumListingPrice(rule, fees, acquisitionCost);
        var cost = acquisitionCost == 0 ? rule.CostBasis : acquisitionCost;
        var model = fees ?? FeeModel.Default;
        if (cost == 0 || maximumLossPercent <= 0 || !model.IsValid)
            return floor;
        var trackedPurchase = rule.CostBasisUnits > 0;
        var configured = trackedPurchase && !rule.ApplyMinimumPriceToPurchasedStock
            ? 1u
            : Math.Max(1u, rule.MinimumPrice);
        var requiredNet = (uint)Math.Max(1m,
            decimal.Ceiling(cost * (1m - Math.Min(maximumLossPercent, 50m) / 100m)));
        return Math.Min(floor, Math.Max(configured, model.ListingPriceForNet(requiredNet)));
    }

    /// <summary>
    /// The least stock may be listed for once the player has chosen to take the loss on it:
    /// only a minimum set by hand still counts.
    /// </summary>
    public static uint ClearancePrice(PricingRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return rule.CostBasisUnits > 0 && !rule.ApplyMinimumPriceToPurchasedStock ? 1u : Math.Max(1u, rule.MinimumPrice);
    }

    /// <summary>
    /// Retire cost information for units that have left the position. Once the
    /// tracked units reach zero the basis is cleared with them, so the next
    /// purchase rebases the item instead of inheriting an old, higher price.
    /// </summary>
    public static void RecordSale(PricingRule rule, uint quantity)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (quantity == 0 || rule.CostBasisUnits == 0)
            return;
        rule.CostBasisUnits = quantity >= rule.CostBasisUnits ? 0 : rule.CostBasisUnits - quantity;
        if (rule.CostBasisUnits != 0)
            return;
        rule.CostBasis = 0;
        rule.AcquisitionFloor = 0;
    }
}
