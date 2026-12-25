using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Services;

public interface IMarketDataService
{
    /// <param name="isRival">Tells a competitor's listing. Without it the read ends at the first pause.</param>
    Task<MarketSnapshot> GetSnapshotAsync(uint itemId, Func<MarketListing, bool>? isRival, CancellationToken cancellationToken);
    void ClearCache();
    // What the last request actually observed, so a timeout can say whether any
    // market packet arrived at all rather than just "timed out".
    string LastRequestSummary => string.Empty;
    // False means the game sent nothing at all, which is what a throttled or
    // dropped market-board request looks like from here.
    bool LastRequestSawAnyPacket => true;
}

