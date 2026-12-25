namespace SmartUndercutBot.Core.Services;

/// <summary>
/// When the answer to Compare Prices may be taken for finished.
///
/// The board sends its listings cheapest first, ten to a page, and never says which page is the
/// last. A retainer check needs the cheapest rival and no more, so it goes on soon after the page
/// that shows one. A full page without any says nothing yet: with ten popcorn of our own in front,
/// or ten of the other quality, the rival is on the next page.
/// </summary>
public static class MarketReadPolicy
{
    /// <summary>Silence that ends a read.</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromMilliseconds(350);

    /// <summary>Silence that ends it while no rival was seen. Pages were 0.3 to 0.4 seconds apart in December 2026.</summary>
    public static readonly TimeSpan QuietWithoutARival = TimeSpan.FromMilliseconds(1_000);

    /// <param name="lastPage">Listings on the page that came last.</param>
    /// <param name="read">Listings on all pages so far.</param>
    public static TimeSpan QuietAfter(int lastPage, int read, bool rivalSeen) =>
        rivalSeen || lastPage < MarketResponseTracker.PageSize || read >= MarketResponseTracker.MaximumRows
            ? Quiet : QuietWithoutARival;
}
