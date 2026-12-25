using Dalamud.Plugin.Services;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

public enum AutomationLogLevel
{
    Debug,
    Information,
    Warning,
    Error,
}

public sealed record AutomationLogEntry(DateTimeOffset Timestamp, AutomationLogLevel Level, string Message);

public sealed class AutomationLog
{
    // Debug, Information, Warning and Error. Each keeps its own, so that details do not push
    // out what the bot did, and neither of them a warning.
    private readonly LaneBuffer<AutomationLogEntry> entries = new(300, 700, 150, 150);
    private readonly IPluginLog pluginLog;
    // Everything, including Debug, goes to the file. The in-game view keeps only the
    // most recent entries, which is not enough to diagnose a run after the fact.
    private readonly SessionLogFile file;

    public AutomationLog(IPluginLog pluginLog, string? logDirectory = null)
    {
        this.pluginLog = pluginLog;
        file = new(logDirectory, why => pluginLog.Warning($"Could not start the session log file: {why}"));
    }

    /// <summary>Full path of this session's log file, or null when file logging is unavailable.</summary>
    public string? SessionFilePath => file.FilePath;

    public void Add(AutomationLogLevel level, string message)
    {
        var now = DateTimeOffset.Now;
        entries.Add((int)level, new AutomationLogEntry(now, level, message));
        file.Add($"{now:HH:mm:ss.fff} [{level.ToString()[0]}] {message}");

        switch (level)
        {
            case AutomationLogLevel.Debug: pluginLog.Debug(message); break;
            case AutomationLogLevel.Information: pluginLog.Information(message); break;
            case AutomationLogLevel.Warning: pluginLog.Warning(message); break;
            case AutomationLogLevel.Error: pluginLog.Error(message); break;
        }
    }

    /// <summary>Write the last lines before the plugin unloads.</summary>
    public void Flush() => file.Flush();

    /// <summary>What is kept in the game of this level and above, oldest first.</summary>
    public IReadOnlyList<AutomationLogEntry> Snapshot(AutomationLogLevel least = AutomationLogLevel.Debug) =>
        entries.Snapshot((int)least);
}
