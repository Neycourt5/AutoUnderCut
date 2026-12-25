using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class LaneBufferTests
{
    [Fact]
    public void ChatterDoesNotPushOutWhatMatters()
    {
        var log = new LaneBuffer<string>(3, 2, 2);
        log.Add(2, "warning");
        log.Add(1, "bought");
        for (var i = 0; i < 1_000; i++)
            log.Add(0, $"detail {i}");
        Assert.Equal(["warning", "bought", "detail 997", "detail 998", "detail 999"], log.Snapshot());
        Assert.Equal(["warning", "bought"], log.Snapshot(1));
        Assert.Equal(["warning"], log.Snapshot(2));
    }

    [Fact]
    public void EntriesComeBackInTheOrderTheyWereAdded()
    {
        var log = new LaneBuffer<int>(10, 10);
        for (var i = 0; i < 12; i++)
            log.Add(i % 2, i);
        Assert.Equal(Enumerable.Range(0, 12), log.Snapshot());
        // Each lane forgets its own oldest entry, no other.
        for (var i = 12; i < 24; i += 2)
            log.Add(0, i);
        Assert.Equal([1, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 14, 16, 18, 20, 22], log.Snapshot());
    }
}
