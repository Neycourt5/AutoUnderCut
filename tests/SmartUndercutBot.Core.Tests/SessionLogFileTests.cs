using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class SessionLogFileTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "SmartUndercutLogTests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void EveryLineArrivesInOrderWithoutTheCallerWriting()
    {
        var log = new SessionLogFile(directory);
        for (var i = 0; i < 2_000; i++)
            log.Add($"line {i}");
        // Nobody asks for it: the last line has to arrive on its own.
        for (var i = 0; i < 500 && Lines(log).Length < 2_001; i++)
            Thread.Sleep(10);
        Assert.Equal(Enumerable.Range(0, 2_000).Select(x => $"line {x}"), Lines(log).Skip(1));
    }

    [Fact]
    public async Task LinesFromSeveralThreadsKeepTheirOwnOrderAndNoneIsLost()
    {
        var log = new SessionLogFile(directory);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(thread => Task.Run(() =>
        {
            for (var i = 0; i < 500; i++)
            {
                log.Add($"{thread}:{i}");
                if (i % 50 == 0) log.Flush();
            }
        })));
        log.Flush();
        var lines = Lines(log).Skip(1).ToArray();
        Assert.Equal(2_000, lines.Length);
        for (var thread = 0; thread < 4; thread++)
            Assert.Equal(Enumerable.Range(0, 500).Select(x => $"{thread}:{x}"), lines.Where(x => x.StartsWith($"{thread}:")));
    }

    [Fact]
    public void OldSessionsAreClearedAwayAndAFolderThatCannotBeUsedIsReported()
    {
        Directory.CreateDirectory(directory);
        for (var i = 0; i < 14; i++)
        {
            var old = Path.Combine(directory, $"session-20260101-0000{i:00}.log");
            File.WriteAllText(old, "old");
            File.SetCreationTimeUtc(old, new DateTime(2026, 1, 1, 0, 0, i, DateTimeKind.Utc));
        }
        var log = new SessionLogFile(directory);
        Assert.Equal(SessionLogFile.KeepFiles, Directory.GetFiles(directory).Length);
        Assert.True(File.Exists(log.FilePath));
        Assert.False(File.Exists(Path.Combine(directory, "session-20260101-000000.log")));

        string? why = null;
        var broken = new SessionLogFile(Path.Combine(log.FilePath!, "not a folder"), x => why = x);
        Assert.Null(broken.FilePath);
        Assert.NotNull(why);
        broken.Add("goes nowhere");
        broken.Flush();
        Assert.Null(new SessionLogFile(null).FilePath);
    }

    [Fact]
    public void LinesWaitWhileAnotherProgramHoldsTheFile()
    {
        var log = new SessionLogFile(directory);
        using (new FileStream(log.FilePath!, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            log.Add("while locked");
            log.Flush();
        }
        log.Add("afterwards");
        log.Flush();
        Assert.Equal(["while locked", "afterwards"], Lines(log).Skip(1));
    }

    private static string[] Lines(SessionLogFile log)
    {
        using var stream = new FileStream(log.FilePath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return new StreamReader(stream).ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
