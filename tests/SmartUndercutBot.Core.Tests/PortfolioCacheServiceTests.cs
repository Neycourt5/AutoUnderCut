using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class PortfolioCacheServiceTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SmartUndercutBot-PortfolioTests-" + Guid.NewGuid());
    private readonly AutomationLog log = new();
    private ulong characterId = 100;

    [Fact]
    public void RestoresListingsBalancesBagStockAndCompletionAcrossRestart()
    {
        var expected = Snapshot(500);
        var first = Service();
        Assert.True(first.SelectCharacter(out var initial));
        Assert.Null(initial);
        first.Save(expected);

        var restarted = Service();
        Assert.True(restarted.SelectCharacter(out var actual));

        AssertSnapshotEqual(expected, actual);
        Assert.True(actual!.Listings[0].IsHighQuality);
        Assert.Equal(BagValuationSource.HomeMarket, actual.BagStock[0].Source);
    }

    [Fact]
    public void LoadingDoesNotSwitchCharacterOrOverwriteLastObservedHoldings()
    {
        var service = Service();
        service.SelectCharacter(out _);
        service.Save(Snapshot(500));

        characterId = 0;
        Assert.False(service.SelectCharacter(out _));
        Assert.False(service.CanSave);
        service.Save(Snapshot(0));

        characterId = 100;
        Assert.False(service.SelectCharacter(out _));
        Assert.True(service.CanSave);
        Assert.True(Service().SelectCharacter(out var restored));
        Assert.Equal(500u, restored!.PlayerGil);
        Assert.Single(restored.Listings);
    }

    [Fact]
    public void KeepsCharactersSeparateAndRestoresEachOnReturn()
    {
        var service = Service();
        service.SelectCharacter(out _);
        service.Save(Snapshot(500));

        characterId = 200;
        Assert.False(service.CanSave);
        // Identity changed before the next selection: never write the other
        // character's readings into the previous character's file.
        service.Save(Snapshot(9_999));
        Assert.True(service.SelectCharacter(out var secondInitial));
        Assert.Null(secondInitial);
        service.Save(Snapshot(800));

        characterId = 100;
        Assert.True(service.SelectCharacter(out var first));
        Assert.Equal(500u, first!.PlayerGil);
        characterId = 200;
        Assert.True(service.SelectCharacter(out var second));
        Assert.Equal(800u, second!.PlayerGil);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"Listings\":[null],\"Retainers\":[],\"BagStock\":[]}")]
    public void RecoversBackupAndPreservesItWhenRepairingDamagedPrimary(string damaged)
    {
        var initial = Service();
        initial.SelectCharacter(out _);
        initial.Save(Snapshot(500));
        initial.Save(Snapshot(800));
        Assert.True(File.Exists(PrimaryPath + ".bak"), string.Join(Environment.NewLine, log.Messages));
        File.WriteAllText(PrimaryPath, damaged);

        var recoveredService = Service();
        Assert.True(recoveredService.SelectCharacter(out var recovered));
        Assert.Equal(500u, recovered!.PlayerGil);
        recoveredService.Save(recovered);
        Assert.Equal(500u, Read(PrimaryPath)!.PlayerGil);

        // Damage the repaired primary before another update. The same valid
        // backup must survive the repair rather than becoming the corrupt file.
        File.WriteAllText(PrimaryPath, damaged);
        Assert.True(Service().SelectCharacter(out var recoveredAgain));
        Assert.Equal(500u, recoveredAgain!.PlayerGil);
    }

    [Fact]
    public void InvalidPrimaryWithoutBackupReturnsNoSnapshotAndCanRecoverOnSave()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(PrimaryPath, "{}");
        var service = Service();

        Assert.True(service.SelectCharacter(out var invalid));
        Assert.Null(invalid);
        service.Save(Snapshot(500));
        Assert.DoesNotContain(log.Messages, x => x.Contains("Could not save"));
        Assert.True(Service().SelectCharacter(out var valid));
        Assert.Equal(500u, valid!.PlayerGil);
        Assert.NotEmpty(log.Messages);
    }

    [Fact]
    public void HoldingsSeenDuringACheckAreWrittenAFewTimesAMinuteAndTheLastOnesOnExit()
    {
        var clock = new Clock();
        var service = new PortfolioCacheService(directory, () => characterId, log, clock);
        service.Update();
        service.SelectCharacter(out _);
        service.Update();
        Assert.False(File.Exists(PrimaryPath));

        service.Observe(Snapshot(500));
        service.Update();
        Until(() => File.Exists(PrimaryPath) && Read(PrimaryPath)?.PlayerGil == 500);

        // Sixty price updates later the file has not been touched again.
        for (uint gil = 501; gil <= 560; gil++)
        {
            service.Observe(Snapshot(gil));
            service.Update();
        }
        Assert.Equal(500u, Read(PrimaryPath)!.PlayerGil);
        clock.Now += PortfolioCacheService.SaveInterval;
        // It asks on every frame: while the first save still runs, the next one waits.
        Until(() =>
        {
            service.Update();
            return Read(PrimaryPath)?.PlayerGil == 560;
        });

        service.Observe(Snapshot(600));
        service.Flush();
        Assert.Equal(600u, Read(PrimaryPath)!.PlayerGil);
        // Nothing new: the file is left alone.
        File.Delete(PrimaryPath);
        service.Observe(Snapshot(600));
        clock.Now += PortfolioCacheService.SaveInterval;
        service.Update();
        service.Flush();
        Assert.False(File.Exists(PrimaryPath));
    }

    [Fact]
    public void AnotherCharacterLeavesTheUnsavedHoldingsOfTheFirstInTheirOwnFile()
    {
        var service = new PortfolioCacheService(directory, () => characterId, log, new Clock());
        service.SelectCharacter(out _);
        service.Observe(Snapshot(500));
        characterId = 200;
        service.Observe(Snapshot(9_999));
        Assert.True(service.SelectCharacter(out var second));
        Assert.Null(second);
        Assert.False(File.Exists(PrimaryPath));
        characterId = 100;
        Assert.Equal(500u, Read(PrimaryPath)!.PlayerGil);
    }

    [Fact]
    public void AFileThatCannotBeWrittenIsReportedOnceAndSavedWhenItCanBe()
    {
        // A file stands where the folder should be, so every write fails.
        File.WriteAllText(directory, string.Empty);
        var service = Service();
        service.SelectCharacter(out _);
        for (uint gil = 1; gil <= 5; gil++)
            service.Save(Snapshot(gil));
        Assert.Single(log.Messages, x => x.Contains("could not save"));

        File.Delete(directory);
        service.Save(Snapshot(6));
        Assert.Equal(6u, Read(PrimaryPath)!.PlayerGil);
        Assert.Single(log.Messages, x => x.Contains("saved again"));
    }

    private static void Until(Func<bool> done)
    {
        for (var i = 0; i < 500; i++)
        {
            try { if (done()) return; }
            catch (IOException) { /* being replaced right now */ }
            Thread.Sleep(10);
        }
        Assert.Fail("The file was not written.");
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private string PrimaryPath => Path.Combine(directory, $"portfolio-{characterId}.json");
    private PortfolioCacheService Service() => new(directory, () => characterId, log);
    private static SavedPortfolio? Read(string path) => JsonSerializer.Deserialize<SavedPortfolio>(File.ReadAllText(path));

    private static SavedPortfolio Snapshot(uint playerGil) => new(
        [new(1, "Alpha", 0, 10, "Potion", 99, 5_300, 4_699, true, 5m, true)],
        [new(1, "Alpha", 10_000, 5m), new(2, "Beta", 20_000, 3m)],
        playerGil,
        DateTimeOffset.Parse("2026-09-15T12:00:00Z"),
        DateTimeOffset.Parse("2026-09-15T12:03:00Z"),
        true, true, 2,
        [new(10, "Potion", true, 198, 4_699, BagValuationSource.HomeMarket, 5m)]);

    private static void AssertSnapshotEqual(SavedPortfolio expected, SavedPortfolio? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            foreach (var path in Directory.EnumerateFiles(directory))
                File.Delete(path);
            Directory.Delete(directory);
        }
    }
}
