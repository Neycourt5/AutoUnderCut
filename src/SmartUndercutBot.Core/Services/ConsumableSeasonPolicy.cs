namespace SmartUndercutBot.Core.Services;

/// <summary>
/// Winds down food and potion buying towards a day the player sets, such as the release
/// that makes the current ones obsolete. A week of stock bought the day before would be
/// left unsold, and the recent sales it was sized on would not have shown it coming.
/// </summary>
public static class ConsumableSeasonPolicy
{
    /// <summary>Buying stops this many days before the end, to leave time to sell out.</summary>
    public const decimal LastBuyingDays = 3m;

    public static decimal? DaysLeft(DateTime? ends, DateTimeOffset now) =>
        ends is { } day ? (decimal)(DateTime.SpecifyKind(day, DateTimeKind.Utc) - now.UtcDateTime).TotalDays : null;

    public static bool IsBuying(DateTime? ends, DateTimeOffset now) =>
        DaysLeft(ends, now) is not { } days || days > LastBuyingDays;

    /// <summary>Days of stock to hold: never more than can still be sold in time.</summary>
    public static decimal CoverageDays(decimal configured, DateTime? ends, DateTimeOffset now) =>
        DaysLeft(ends, now) is { } days ? Math.Clamp(days - 1m, Math.Min(configured, 0.25m), configured) : configured;
}
