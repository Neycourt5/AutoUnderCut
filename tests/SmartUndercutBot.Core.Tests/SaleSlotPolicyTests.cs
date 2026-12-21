using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class SaleSlotPolicyTests
{
    [Fact]
    public void AStackThatClearsWithinADayIsWorthItsWholePrice() =>
        Assert.Equal(200_000m, SaleSlotPolicy.GilPerDay(2_000, 100, 0, 600m));

    [Fact]
    public void AValuableSlowStackDoesNotBeatACheaperFastOne() =>
        Assert.True(SaleSlotPolicy.GilPerDay(2_000, 50, 0, 600m) > SaleSlotPolicy.GilPerDay(90_000, 5, 0, 1m));

    [Fact]
    public void ATailComesAfterAFullStackOfTheSameItem() =>
        Assert.True(SaleSlotPolicy.GilPerDay(2_000, 50, 0, 600m) > SaleSlotPolicy.GilPerDay(2_000, 7, 0, 600m));

    [Fact]
    public void WithoutASalesRateAStackIsAssumedToTakeAMonth() =>
        Assert.Equal(1_000m, SaleSlotPolicy.GilPerDay(1_000, 30, 0, 0m));
}
