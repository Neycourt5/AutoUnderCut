namespace SmartUndercutBot.Core.Services;

/// <summary>Which stack in the bags deserves the next free sale slot.</summary>
public static class SaleSlotPolicy
{
    /// <summary>
    /// Gil a day a new listing is expected to bring in. It sells after the units of the
    /// same item that are already up, so a tenth listing of one item is worth less than
    /// the first of another. The stock is paid for, which is why this counts what comes
    /// back and not the profit. Where the sales rate is unknown, a month is assumed.
    /// </summary>
    public static decimal GilPerDay(uint unitPrice, uint quantity, ulong unitsAlreadyListed, decimal ownUnitsPerDay) =>
        (decimal)unitPrice * quantity / Math.Max(PortfolioPolicy.ProfitNormalizationDays,
            PortfolioPolicy.MarginalDaysToClear(unitsAlreadyListed, quantity, ownUnitsPerDay));
}
