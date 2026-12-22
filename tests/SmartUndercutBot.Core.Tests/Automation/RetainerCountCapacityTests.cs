using SmartUndercutBot.Automation;
using Xunit;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// "Keep all my retainers stocked, however many I have": the number of sale slots
/// shopping fills follows the retainers the last full check counted.
/// </summary>
public sealed class RetainerCountCapacityTests
{
    [Fact]
    public void UntilRetainersAreCountedTheFixedNumberApplies()
    {
        using var run = new ProcurementControllerTests.Route();
        run.Config.Current.ProcurementTargetSaleSlots = 60;
        Assert.Null(run.Repricing.LastKnownSaleSlotCapacity);
        Assert.Equal(60, run.Controller.TargetSaleSlots);
    }

    [Theory]
    [InlineData(1, 20)]
    [InlineData(2, 40)]
    [InlineData(3, 60)]
    [InlineData(5, 100)]
    [InlineData(10, 200)]
    public void TheTargetFollowsTheRetainersCounted(int retainers, int expected)
    {
        using var run = new ProcurementControllerTests.Route();
        run.Repricing.LastKnownSaleSlotCapacity = retainers * 20;
        Assert.Equal(expected, run.Controller.TargetSaleSlots);
    }

    [Fact]
    public void SwitchedOffTheFixedNumberIsTheLimitAgain()
    {
        using var run = new ProcurementControllerTests.Route();
        run.Config.Current.MatchSaleSlotsToRetainers = false;
        run.Config.Current.ProcurementTargetSaleSlots = 30;
        run.Repricing.LastKnownSaleSlotCapacity = 100;
        Assert.Equal(30, run.Controller.TargetSaleSlots);
    }

    [Fact]
    public void AnUntouchedDefaultMigratesToFollowingRetainersButAChosenLimitIsKept()
    {
        var untouched = new Configuration { Version = 46, ProcurementTargetSaleSlots = 60, MatchSaleSlotsToRetainers = false };
        untouched.Normalize();
        Assert.True(untouched.MatchSaleSlotsToRetainers);

        var chosen = new Configuration { Version = 46, ProcurementTargetSaleSlots = 40, MatchSaleSlotsToRetainers = true };
        chosen.Normalize();
        Assert.False(chosen.MatchSaleSlotsToRetainers);
        Assert.Equal(40, chosen.ProcurementTargetSaleSlots);
    }
}
