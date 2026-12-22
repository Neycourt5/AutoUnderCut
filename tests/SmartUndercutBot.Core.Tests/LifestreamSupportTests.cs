using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class LifestreamSupportTests
{
    [Theory]
    // The version the September sessions ran with, and the ones around each change.
    [InlineData("2.5.4.23", false, false)]
    [InlineData("2.6.0.12", false, false)]
    [InlineData("2.6.0.13", true, false)]
    [InlineData("2.6.1.0", true, false)]
    [InlineData("2.6.1.6", true, false)]
    [InlineData("2.6.1.7", true, true)]
    [InlineData("2.6.1.10", true, true)]
    [InlineData("2.6.2.0", true, true)]
    [InlineData("3.0.0.0", true, true)]
    public void EachKindOfTravelNeedsTheVersionThatKnowsIt(string installed, bool worlds, bool otherRegion)
    {
        Assert.Equal(worlds, LifestreamSupport.CanVisitWorlds(Version.Parse(installed)));
        Assert.Equal(otherRegion, LifestreamSupport.CanVisitOtherRegion(Version.Parse(installed)));
    }

    [Fact]
    public void AVersionThatCannotBeToldHoldsNothingBack()
    {
        Assert.True(LifestreamSupport.CanVisitWorlds(null));
        Assert.True(LifestreamSupport.CanVisitOtherRegion(null));
    }
}
