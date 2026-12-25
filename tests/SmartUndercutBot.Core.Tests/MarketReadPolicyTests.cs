using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class MarketReadPolicyTests
{
    [Theory]
    // A rival is in sight: the rest of the board does not matter.
    [InlineData(10, 10, true, false)]
    // Ten of our own, or of the other quality, and more to come.
    [InlineData(10, 10, false, true)]
    [InlineData(10, 20, false, true)]
    // A short page is the last one, and a hundred rows are all the board can hold.
    [InlineData(4, 14, false, false)]
    [InlineData(10, 100, false, false)]
    public void AFullPageWithoutARivalIsWaitedOn(int lastPage, int read, bool rivalSeen, bool waits) =>
        Assert.Equal(waits ? MarketReadPolicy.QuietWithoutARival : MarketReadPolicy.Quiet,
            MarketReadPolicy.QuietAfter(lastPage, read, rivalSeen));

    [Theory]
    [InlineData(7ul, true, 500u, true)]
    // One of our retainers, the other quality, and rows that say nothing.
    [InlineData(2ul, true, 500u, false)]
    [InlineData(7ul, false, 500u, false)]
    [InlineData(7ul, true, 0u, false)]
    public void OnlySomebodyElsesListingInTheSameQualityIsARival(ulong retainer, bool highQuality, uint price, bool rival)
    {
        var ours = new RetainerListing(1, "Ours", 0, 42, "Popcorn", 50, 2_000, true);
        Assert.Equal(rival, PricingStrategyService.IsRival(new(price, 50, highQuality, "Somebody", retainer, 9), ours,
            new PricingRule { QualityFilter = QualityFilterMode.SameQuality }, new HashSet<ulong> { 1, 2 }));
    }
}
