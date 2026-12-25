using System.Text.Json;
using Dalamud.Plugin.Services;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class WealthHistoryServiceTests
{
    [Fact]
    public void ACompletedEstimateIsPersistedAndNotRepeatedWhileIdleOrAfterRestart()
    {
        using var fixture = new Fixture();
        using (var service = fixture.CreateService())
        {
            fixture.Pulse();
            fixture.Pulse(TimeSpan.FromMinutes(20));
            Assert.Single(service.History.Samples);
            Assert.True(File.Exists(fixture.HistoryFile));
        }

        using var restored = fixture.CreateService();
        fixture.Pulse();
        Assert.Equal(9_000ul, Assert.Single(restored.History.Samples).Total);
    }

    [Fact]
    public void WalletAndBagChangesUpdateTheGraphWithoutAnotherBellScan()
    {
        using var fixture = new Fixture();
        using var service = fixture.CreateService();
        fixture.Pulse();
        fixture.Valuation = fixture.Valuation with
        {
            CurrentGil = 900,
            EstimatedBagNetValue = 2_000,
            ProjectedWealthMarketAligned = 11_400,
        };
        fixture.Pulse(TimeSpan.FromSeconds(6));

        Assert.Equal(2, service.History.Samples.Count);
        var point = service.History.Samples[^1];
        Assert.Equal(900ul, point.Gil);
        Assert.Equal(2_000ul, point.BagNet);
        Assert.Equal(11_400ul, point.Total);
    }

    [Fact]
    public void TravelAndInventoryLoadingDoNotRecordTemporaryZeroBalances()
    {
        using var fixture = new Fixture { UseCharacters = true };
        using var service = fixture.CreateService();
        fixture.Pulse();
        fixture.Ready = false;
        fixture.Valuation = fixture.Valuation with { CurrentGil = 0, ProjectedWealthMarketAligned = 0 };
        fixture.Pulse(TimeSpan.FromSeconds(6));
        Assert.Equal(9_000ul, Assert.Single(service.History.Samples).Total);

        fixture.Ready = true;
        fixture.Character = 0;
        fixture.Pulse(TimeSpan.FromSeconds(6));
        Assert.Equal(9_000ul, Assert.Single(service.History.Samples).Total);
    }

    [Fact]
    public void AnIncompleteOrSingleRetainerEstimateCannotReplaceTheSavedFullAccountPoint()
    {
        using var fixture = new Fixture();
        using var service = fixture.CreateService();
        fixture.Pulse();
        fixture.Valuation = fixture.Valuation with { IsComplete = false, ProjectedWealthMarketAligned = 100 };
        fixture.Pulse(TimeSpan.FromSeconds(6));
        fixture.Valuation = fixture.Valuation with { IsComplete = true, IsFullBellRun = false };
        fixture.Pulse(TimeSpan.FromSeconds(6));
        Assert.Equal(9_000ul, Assert.Single(service.History.Samples).Total);
    }

    [Fact]
    public void CharacterHistoriesAreIndependentAndLegacyHistoryMigratesOnlyOnce()
    {
        using var fixture = new Fixture { UseCharacters = true, Ready = false };
        File.WriteAllText(fixture.LegacyFile, JsonSerializer.Serialize(new[]
        {
            new WealthSample(fixture.Clock.GetUtcNow(), 200, 800, 1_000),
        }));
        using var service = fixture.CreateService();
        fixture.Pulse();
        Assert.Equal(1_000ul, Assert.Single(service.History.Samples).Total);
        Assert.True(File.Exists(fixture.HistoryFile));
        Assert.False(File.Exists(fixture.LegacyFile));

        fixture.Character = 22;
        fixture.Pulse();
        Assert.Empty(service.History.Samples);
        fixture.Ready = true;
        fixture.Pulse(TimeSpan.FromSeconds(6));
        Assert.Equal(9_000ul, Assert.Single(service.History.Samples).Total);

        fixture.Character = 11;
        fixture.Ready = false;
        fixture.Pulse();
        Assert.Equal(1_000ul, Assert.Single(service.History.Samples).Total);
    }

    [Fact]
    public void ACorruptPrimaryFallsBackToTheBackupAndDoesNotOverwriteItWithCorruptData()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.HistoryFile, "{interrupted write");
        var backup = JsonSerializer.Serialize(new[]
        {
            new WealthSample(fixture.Clock.GetUtcNow().AddHours(-1), 200, 800, 1_000),
        });
        File.WriteAllText(fixture.HistoryFile + ".bak", backup);
        using var service = fixture.CreateService();
        Assert.Equal(1_000ul, Assert.Single(service.History.Samples).Total);

        fixture.Pulse();
        Assert.Equal(2, service.History.Samples.Count);
        Assert.Equal(backup, File.ReadAllText(fixture.HistoryFile + ".bak"));
        Assert.Equal(2, JsonSerializer.Deserialize<List<WealthSample>>(File.ReadAllText(fixture.HistoryFile))!.Count);
        Assert.Contains(fixture.Log.Messages, x => x.Contains("Could not read the saved wealth history"));
    }

    [Fact]
    public void FailedSaveIsRetriedEvenWhenTheEstimateHasNotChanged()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.HistoryFile);
        using var service = fixture.CreateService();
        fixture.Pulse();
        Assert.Single(service.History.Samples);
        Assert.False(File.Exists(fixture.HistoryFile));
        // It is tried again every few seconds. The log says so once.
        for (var i = 0; i < 5; i++)
            fixture.Pulse(TimeSpan.FromSeconds(6));
        Assert.Single(fixture.Log.Messages, x => x.StartsWith("Could not save the wealth history"));

        Directory.Delete(fixture.HistoryFile);
        fixture.Pulse(TimeSpan.FromSeconds(6));
        Assert.Equal(9_000ul, Assert.Single(
            JsonSerializer.Deserialize<List<WealthSample>>(File.ReadAllText(fixture.HistoryFile))!).Total);
    }

    [Fact]
    public void ASlowDiskDoesNotHoldUpTheGame()
    {
        using var fixture = new Fixture();
        var started = new List<(Func<string?> Write, TaskCompletionSource<string?> Done)>();
        fixture.RunWrite = write =>
        {
            started.Add((write, new()));
            return started[^1].Done.Task;
        };
        var service = fixture.CreateService();
        fixture.Pulse();
        // The game goes on while the disk is busy, and no second write starts beside the first.
        fixture.Valuation = fixture.Valuation with { CurrentGil = 900, ProjectedWealthMarketAligned = 9_400 };
        fixture.Pulse(TimeSpan.FromMinutes(16));
        fixture.Pulse(TimeSpan.FromMinutes(16));
        Assert.Single(started);
        Assert.Equal(2, service.History.Samples.Count);

        // The disk was full. Nothing is lost: the next look writes everything again.
        started[0].Done.SetResult("There is not enough space on the disk.");
        fixture.Pulse(TimeSpan.FromSeconds(6));
        Assert.Contains(fixture.Log.Messages, x => x.Contains("Could not save the wealth history: There is not enough space"));
        Assert.Equal(2, started.Count);
        started[1].Done.SetResult(started[1].Write());
        Assert.Equal(2, JsonSerializer.Deserialize<List<WealthSample>>(File.ReadAllText(fixture.HistoryFile))!.Count);

        // On the way out it is written on the spot, whatever the background does.
        fixture.Pulse(TimeSpan.FromSeconds(6));
        fixture.Valuation = fixture.Valuation with { CurrentGil = 901, ProjectedWealthMarketAligned = 9_401 };
        fixture.Pulse(TimeSpan.FromSeconds(16));
        service.Dispose();
        Assert.Equal(2, started.Count);
        Assert.Equal(9_401ul, JsonSerializer.Deserialize<List<WealthSample>>(File.ReadAllText(fixture.HistoryFile))![^1].Total);
    }

    [Fact]
    public void ABusyWalletDoesNotRewriteTheFileEveryFewSeconds()
    {
        using var fixture = new Fixture();
        int Saved() => JsonSerializer.Deserialize<List<WealthSample>>(File.ReadAllText(fixture.HistoryFile))!.Count;
        using (var service = fixture.CreateService())
        {
            fixture.Pulse();
            var first = File.ReadAllText(fixture.HistoryFile);
            for (ulong gil = 501; gil <= 530; gil++)
            {
                fixture.Valuation = fixture.Valuation with { CurrentGil = gil, ProjectedWealthMarketAligned = 8_500 + gil };
                fixture.Pulse(TimeSpan.FromSeconds(6));
            }
            Assert.Equal(9_030ul, service.History.Samples[^1].Total);
            Assert.Equal(first, File.ReadAllText(fixture.HistoryFile));

            // Written once the wait is over, without another change.
            fixture.Pulse(TimeSpan.FromMinutes(5));
            Assert.Equal(2, Saved());
            fixture.Valuation = fixture.Valuation with { CurrentGil = 900, ProjectedWealthMarketAligned = 9_400 };
            fixture.Pulse(TimeSpan.FromMinutes(16));
        }
        // And whatever is left on the way out.
        Assert.Equal(3, Saved());
    }

    [Fact]
    public void TheCostOfTheStockIsReadWithEveryPoint()
    {
        using var fixture = new Fixture { StockCost = () => 6_000 };
        using var service = fixture.CreateService();
        fixture.Pulse();
        Assert.Equal(6_500ul, Assert.Single(service.History.Samples).Worth);
        // Until all retainers have been checked nobody knows it. The point is still worth having.
        fixture.StockCost = () => null;
        fixture.Valuation = fixture.Valuation with { CurrentGil = 900, ProjectedWealthMarketAligned = 9_400 };
        fixture.Pulse(TimeSpan.FromMinutes(20));
        Assert.Equal([6_500ul, null], service.History.Samples.Select(x => x.Worth));
    }

    [Fact]
    public void ListingsLastSeenHoursAgoMakeNoNewPoint()
    {
        using var fixture = new Fixture();
        using var service = fixture.CreateService();
        fixture.Pulse();
        // The listing has sold in the meantime, and the player has already taken its gil.
        fixture.Valuation = fixture.Valuation with { CurrentGil = 9_000, ProjectedWealthMarketAligned = 17_500 };
        fixture.Pulse(TimeSpan.FromHours(4));
        Assert.Equal(9_000ul, Assert.Single(service.History.Samples).Total);

        fixture.Valuation = fixture.Valuation with
        {
            CompletedAt = fixture.Clock.GetUtcNow(), EstimatedNetMarketAligned = 0, ProjectedWealthMarketAligned = 9_000,
        };
        fixture.Pulse(TimeSpan.FromSeconds(6));
        Assert.Equal([9_000ul, 9_000ul], service.History.Samples.Select(x => x.Total));
    }

    [Fact]
    public void PointsFromBeforeTheUpdateGetTheirCostFromTheBooks()
    {
        using var fixture = new Fixture { StockCost = () => 6_000 };
        var start = fixture.Clock.GetUtcNow();
        File.WriteAllText(fixture.HistoryFile, JsonSerializer.Serialize(new[]
        {
            new WealthSample(start.AddHours(-3), 4_500, 4_000, 8_500), new WealthSample(start.AddHours(-1), 500, 8_500, 9_000),
        }));
        var asked = 0;
        fixture.Books = () =>
        {
            asked++;
            return new()
            {
                StartedAt = start.AddDays(-1),
                Trips = [new() { Id = 1, StartedAt = start.AddHours(-2.5), EndedAt = start.AddHours(-2), Spent = 4_000 }],
            };
        };
        using var service = fixture.CreateService();
        fixture.Pulse();
        Assert.Equal([2_000ul, 6_000ul, 6_000ul], service.History.Samples.Select(x => x.StockCost!.Value));
        Assert.All(service.History.Samples, x => Assert.Equal(6_500ul, x.Worth));

        fixture.Valuation = fixture.Valuation with { CurrentGil = 900, ProjectedWealthMarketAligned = 9_400 };
        fixture.Pulse(TimeSpan.FromMinutes(20));
        Assert.Equal(1, asked);
    }

    [Fact]
    public void WhatTheLastVersionMadeOfTheOldPointsIsWorkedOutAgain()
    {
        using var fixture = new Fixture { StockCost = () => 6_000 };
        var start = fixture.Clock.GetUtcNow();
        // The first point is older than the books, the others were filled in from them, too low.
        File.WriteAllText(fixture.HistoryFile, JsonSerializer.Serialize(new[]
        {
            new WealthSample(start.AddHours(-30), 400, 4_000, 4_400) { StockCost = 1_111 },
            new WealthSample(start.AddHours(-3), 4_500, 4_000, 8_500) { StockCost = 222 },
            new WealthSample(start.AddHours(-1), 500, 8_500, 9_000) { StockCost = 333 },
        }));
        fixture.Books = () => new()
        {
            StartedAt = start.AddDays(-1),
            Trips = [new() { Id = 1, StartedAt = start.AddHours(-2.5), EndedAt = start.AddHours(-2), Spent = 4_000 }],
        };
        using (var service = fixture.CreateService())
        {
            fixture.Pulse();
            Assert.Equal([1_111ul, 2_000ul, 6_000ul, 6_000ul], service.History.Samples.Select(x => x.StockCost!.Value));
        }
        // The gain beside the graph is another one from then on, so the log says why. Once.
        using var next = fixture.CreateService();
        fixture.Pulse(TimeSpan.FromMinutes(20));
        Assert.Contains($"up to {5_667:N0} gil higher", Assert.Single(fixture.Log.Messages, x => x.StartsWith("NET WORTH")));
    }

    [Fact]
    public void WeeksLaterTheOldPointsAreLeftAsTheyAre()
    {
        using var fixture = new Fixture { StockCost = () => 6_000 };
        // The books hold a hundred and fifty trips. By now the ones that paid for this stock are gone.
        var start = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        fixture.Clock.Advance(start.AddDays(18) - fixture.Clock.GetUtcNow());
        fixture.Valuation = fixture.Valuation with { CompletedAt = fixture.Clock.GetUtcNow() };
        File.WriteAllText(fixture.HistoryFile, JsonSerializer.Serialize(new[]
        {
            new WealthSample(start, 4_500, 4_000, 8_500) { StockCost = 2_000 },
            new WealthSample(start.AddDays(9), 500, 8_500, 9_000) { StockCost = 6_000 },
        }));
        fixture.Books = () => new()
        {
            StartedAt = start.AddDays(-1),
            Sales = [new(start.AddDays(3), 1, "Potion", true, 99, 40_000, SaleEvidence.Message, 99, 30_000)],
            Trips = [new() { Id = 41, StartedAt = start.AddDays(8), EndedAt = start.AddDays(8).AddHours(1), Spent = 4_000 }],
        };
        using var service = fixture.CreateService();
        fixture.Pulse();
        Assert.Equal([2_000ul, 6_000ul, 6_000ul], service.History.Samples.Select(x => x.StockCost!.Value));
        Assert.DoesNotContain(fixture.Log.Messages, x => x.StartsWith("NET WORTH"));
    }

    [Fact]
    public void ClearStartsAgainFromTheSavedEstimateWithoutRequiringAnotherScan()
    {
        using var fixture = new Fixture();
        using var service = fixture.CreateService();
        fixture.Pulse();
        service.Clear();
        Assert.Empty(service.History.Samples);
        fixture.Pulse();
        Assert.Equal(9_000ul, Assert.Single(service.History.Samples).Total);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string directory = Path.Combine(Path.GetTempPath(), "SmartUndercutWealthTests", Guid.NewGuid().ToString("N"));
        private readonly TestFramework framework = new();
        public TestClock Clock { get; } = new();
        public AutomationLog Log { get; } = new();
        public ulong Character { get; set; } = 11;
        public bool UseCharacters { get; init; }
        public bool Ready { get; set; } = true;
        public PortfolioValuation Valuation { get; set; }
        public string LegacyFile => Path.Combine(directory, "wealth-history.json");
        public string HistoryFile => UseCharacters ? Path.Combine(directory, $"wealth-history-{Character}.json") : LegacyFile;

        public Fixture()
        {
            Directory.CreateDirectory(directory);
            Valuation = new PortfolioValuationService().Calculate(
                [new(1, "Retainer", 0, 42, "Potion", 1, 8_500, 8_500, true, 0)],
                [new(1, "Retainer", 0, 0)],
                500, Clock.GetUtcNow(), Clock.GetUtcNow(), true, true, 1);
        }

        public WealthHistoryService CreateService() => new(
            framework, () => Valuation, Log, directory, Clock,
            UseCharacters ? () => Character : null, () => Ready, RunWrite, () => StockCost?.Invoke(), Books);

        public Func<ulong?>? StockCost { get; set; }
        public Func<TradeLedgerData>? Books { get; set; }

        /// <summary>Saves run at once unless a test wants to see them under way.</summary>
        public Func<Func<string?>, Task<string?>> RunWrite { get; set; } = write => Task.FromResult(write());

        public void Pulse(TimeSpan elapsed = default)
        {
            Clock.Advance(elapsed);
            framework.Pulse();
        }

        public void Dispose() => Directory.Delete(directory, recursive: true);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = new(2026, 9, 15, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }

    private sealed class TestFramework : IFramework
    {
        public event Action<IFramework>? Update;
        public void Pulse() => Update?.Invoke(this);
    }
}
