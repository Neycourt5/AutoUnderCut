using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

/// <summary>
/// The settings file holds every buying rule and tracked cost floor. One that will
/// not load must survive any number of restarts, together with its last good backup.
/// </summary>
public sealed class SettingsAndCleanupTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("sub-settings-").FullName;
    private string SettingsFile => Path.Combine(directory, "SmartUndercutBot.json");

    [Fact]
    public void AnUnreadableFileKeepsItsBackupAndItsBlockAcrossRestarts()
    {
        File.WriteAllText(SettingsFile, "good settings");
        Load(readable: true);
        Assert.Equal("good settings", File.ReadAllText(SettingsFile + ".bak"));

        File.WriteAllText(SettingsFile, "{ damaged");
        for (var restart = 0; restart < 3; restart++)
        {
            var guard = Load(readable: false, restart);
            Assert.True(guard.IsUnreadable);
            // The service saves only when the guard allows it; saving defaults here is
            // what used to make the next start look healthy and lose the backup.
            if (!guard.IsUnreadable)
                File.WriteAllText(SettingsFile, "defaults");
        }

        Assert.Equal("{ damaged", File.ReadAllText(SettingsFile));
        Assert.Equal("good settings", File.ReadAllText(SettingsFile + ".bak"));
    }

    [Fact]
    public void AnUnreadableFileIsKeptAsADatedCopy()
    {
        File.WriteAllText(SettingsFile, "{ damaged");
        var guard = Load(readable: false);
        Assert.Equal("{ damaged", File.ReadAllText(guard.UnreadableCopy!));
    }

    [Fact]
    public void AFirstStartWithoutAFileIsNotADamagedOne()
    {
        var guard = Load(readable: false);
        Assert.False(guard.IsUnreadable);
        Assert.Empty(Directory.GetFiles(directory));
    }

    [Fact]
    public void AnEmptiedFileNextToAGoodBackupIsADamagedOne()
    {
        File.WriteAllText(SettingsFile, "good settings");
        Load(readable: true);
        File.WriteAllText(SettingsFile, string.Empty);
        for (var restart = 0; restart < 3; restart++)
            Assert.True(Load(readable: false, restart).IsUnreadable);
        Assert.Equal("good settings", File.ReadAllText(SettingsFile + ".bak"));
    }

    [Fact]
    public void SettingsResetInTheInstallerStartAfreshAndKeepTheLastGoodOnes()
    {
        File.WriteAllText(SettingsFile, "good settings");
        Load(readable: true);
        // The plugin installer deletes the file; it knows nothing of the backup.
        File.Delete(SettingsFile);
        Assert.False(Load(readable: false).IsUnreadable);
        File.WriteAllText(SettingsFile, "defaults");
        Load(readable: true, restart: 1);

        Assert.Equal("defaults", File.ReadAllText(SettingsFile + ".bak"));
        Assert.Equal("good settings", File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "*before-defaults*"))));
    }

    [Fact]
    public void ChoosingDefaultsUnblocksButLeavesTheOldFilesOnDisk()
    {
        File.WriteAllText(SettingsFile, "good settings");
        Load(readable: true);
        File.WriteAllText(SettingsFile, "{ damaged");
        var guard = Load(readable: false);
        guard.AcceptReplacement();

        Assert.False(guard.IsUnreadable);
        Assert.True(File.Exists(guard.UnreadableCopy));
        Assert.Equal("good settings", File.ReadAllText(SettingsFile + ".bak"));
    }

    [Fact]
    public void TheLastGoodSettingsOutliveTheStartsAfterChoosingDefaults()
    {
        File.WriteAllText(SettingsFile, "good settings");
        Load(readable: true);
        File.WriteAllText(SettingsFile, "{ damaged");
        Load(readable: false).AcceptReplacement();
        // Every start copies the settings it could load over the backup.
        File.WriteAllText(SettingsFile, "defaults");
        Load(readable: true);

        Assert.Equal("defaults", File.ReadAllText(SettingsFile + ".bak"));
        Assert.Equal("good settings", File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "*before-defaults*"))));
    }

    [Fact]
    public void DefaultsAreNotAcceptedWhileTheLastGoodSettingsWouldBeLost()
    {
        File.WriteAllText(SettingsFile, "good settings");
        Load(readable: true);
        File.WriteAllText(SettingsFile, "{ damaged");
        var guard = Load(readable: false);
        using (File.Open(SettingsFile + ".bak", FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(guard.AcceptReplacement());
        Assert.True(guard.IsUnreadable);

        Assert.True(guard.AcceptReplacement());
        Assert.False(guard.IsUnreadable);
        Assert.Equal("good settings", File.ReadAllText(Assert.Single(Directory.GetFiles(directory, "*before-defaults*"))));
    }

    [Fact]
    public void TheSettingsOfAnOlderVersionStayOnDiskHoweverOftenThePluginStarts()
    {
        File.WriteAllText(SettingsFile, "version 49");
        var copy = Load(readable: true).KeepVersion(49);
        for (var restart = 1; restart < 3; restart++)
        {
            File.WriteAllText(SettingsFile, "version 50");
            Load(readable: true, restart);
        }
        Assert.Equal("version 50", File.ReadAllText(SettingsFile + ".bak"));
        Assert.Contains("version-49", Path.GetFileName(copy!));
        Assert.Equal("version 49", File.ReadAllText(copy!));
    }

    [Fact]
    public void ThereIsNothingToKeepOnAFirstStart() => Assert.Null(Load(readable: false).KeepVersion(49));

    [Fact]
    public void AStopThatCouldNotBeSavedIsRememberedUntilTheSettingsSayIt()
    {
        File.WriteAllText(SettingsFile, "everything on");
        var guard = Load(readable: true);
        Assert.False(guard.StopNoted);
        using (File.Open(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            guard.NoteStop();

        var next = Load(readable: true, restart: 1);
        Assert.True(next.StopNoted);
        next.ForgetStop();
        Assert.False(Load(readable: true, restart: 2).StopNoted);
        next.ForgetStop();
    }

    [Fact]
    public void CleanupRunsEveryStepNewestFirstEvenWhenOneFails()
    {
        var order = new List<string>();
        var failures = new List<string>();
        var cleanup = new CleanupStack();
        cleanup.Add("first", () => order.Add("first"));
        cleanup.Add("broken", () => throw new InvalidOperationException("boom"));
        cleanup.Add("last", () => order.Add("last"));

        cleanup.Run((name, _) => failures.Add(name));
        cleanup.Run((name, _) => failures.Add(name));

        Assert.Equal(["last", "first"], order);
        Assert.Equal(["broken"], failures);
    }

    private SettingsFileGuard Load(bool readable, int restart = 0)
    {
        var guard = new SettingsFileGuard(SettingsFile, () => new DateTime(2026, 1, 1).AddMinutes(restart));
        guard.AfterLoad(readable);
        return guard;
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
