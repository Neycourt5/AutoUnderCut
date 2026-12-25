namespace SmartUndercutBot.Core.Models;

/// <summary>
/// How far ahead preferred lines are bought, as one choice. It only sets the two numbers, which
/// can also be set by themselves.
/// </summary>
/// <param name="Days">Days of stock bought at the usual margin.</param>
/// <param name="PointsPerDay">Points of margin that every further day of stock takes.</param>
public sealed record StockUpStyle(string Name, decimal Days, decimal PointsPerDay)
{
    public static IReadOnlyList<StockUpStyle> All { get; } = [new("Careful", 1m, 15m), new("Balanced", 1.5m, 10m), new("Eager", 3m, 5m)];

    /// <summary>The place of the style these numbers belong to, or -1 when they are the player's own.</summary>
    public static int Of(decimal days, decimal pointsPerDay) =>
        All.ToList().FindIndex(x => x.Days == days && x.PointsPerDay == pointsPerDay);
}
