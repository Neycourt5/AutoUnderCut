using System.Collections.Concurrent;
using Dalamud.Plugin.Services;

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
    private const int Capacity = 500;
    private readonly ConcurrentQueue<AutomationLogEntry> entries = new();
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
        entries.Enqueue(new AutomationLogEntry(now, level, message));
        while (entries.Count > Capacity)
            entries.TryDequeue(out _);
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

    public IReadOnlyList<AutomationLogEntry> Snapshot() => entries.ToArray();
}
