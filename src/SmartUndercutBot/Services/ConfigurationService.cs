using Dalamud.Plugin;

namespace SmartUndercutBot.Services;

public sealed class ConfigurationService
{
    // Dragging a slider reports a change every frame, and the file holds every rule.
    private static readonly TimeSpan EditSettleTime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly SettingsFileGuard file;
    private DateTimeOffset? saveDueAt;

    public ConfigurationService(IDalamudPluginInterface pluginInterface)
    {
        this.pluginInterface = pluginInterface;
        Configuration? loaded = null;
        try
        {
            loaded = pluginInterface.GetPluginConfig() as Configuration;
        }
        catch (Exception)
        {
            // Handled below: an unreadable file is preserved, never silently replaced.
        }
        file = new SettingsFileGuard(pluginInterface.ConfigFile.FullName);
        file.AfterLoad(loaded is not null);
        Current = loaded ?? new Configuration();
        var oldVersion = Current.Version;
        Current.Normalize();
        if (loaded is not null && Current.Version != oldVersion)
        {
            var copy = file.KeepVersion(oldVersion);
            UpgradeNote = $"Settings updated from version {oldVersion} to {Current.Version}. " +
                          string.Concat(Current.UpgradeNotes.Select(x => x + " ")) +
                          (copy is null ? "The old ones could not be copied first." : $"The old ones are kept in {Path.GetFileName(copy)}.");
        }
        var stopped = file.StopNoted;
        if (stopped)
            Current.DisableStockAutomation();
        if (Current.Version != oldVersion || stopped)
            Save();
    }

    public Configuration Current { get; }

    /// <summary>
    /// An existing settings file could not be loaded. Defaults are in memory, nothing
    /// is saved, and automation stays blocked until the file is restored or replaced.
    /// </summary>
    public bool SettingsUnreadable => file.IsUnreadable;

    /// <summary>The dated copy kept of an unreadable settings file, when one could be made.</summary>
    public string? UnreadableSettingsCopy => file.UnreadableCopy;

    /// <summary>What this start changed in the settings of an older version, or null.</summary>
    public string? UpgradeNote { get; }

    /// <summary>Why the settings could not be written, until they can be again.</summary>
    public string? SaveProblem { get; private set; }

    /// <summary>
    /// False when the settings were not written. That is never an exception: a full disk
    /// must not get in the way of whatever saves on its way out, a stop above all. It is
    /// tried again every half minute. A purchase, which has to be on file first, asks.
    /// </summary>
    public bool Save()
    {
        saveDueAt = null;
        Current.Normalize();
        // Defaults saved over an unreadable file load happily next time, and the
        // start after that replaces the good backup with them.
        if (file.IsUnreadable)
            return false;
        try
        {
            pluginInterface.SavePluginConfig(Current);
            SaveProblem = null;
            file.ForgetStop();
            return true;
        }
        catch (Exception ex)
        {
            SaveProblem = ex.Message;
            saveDueAt = DateTimeOffset.UtcNow + RetryAfter;
            return false;
        }
    }

    /// <summary>
    /// The user stopped automation and that could not be saved. Whatever the settings on disk
    /// say, it stays off at the next start, until they can be written again.
    /// </summary>
    public void NoteUnsavedStop() => file.NoteStop();

    /// <summary>
    /// Apply an edit now and write it once the edits pause, so dragging a value does
    /// not rewrite the whole settings file every frame.
    /// </summary>
    public void SaveSoon()
    {
        Current.Normalize();
        saveDueAt = DateTimeOffset.UtcNow + EditSettleTime;
    }

    /// <summary>Called every frame: writes a settled edit.</summary>
    public void Update()
    {
        if (saveDueAt is { } due && DateTimeOffset.UtcNow >= due)
            Save();
    }

    /// <summary>Write an edit that has not settled yet. Used on shutdown.</summary>
    public void Flush()
    {
        if (saveDueAt is not null)
            Save();
    }

    /// <summary>Give up on the unreadable file and keep the settings now in memory.</summary>
    /// <returns>False when the last good settings could not be put aside first.</returns>
    public bool ReplaceUnreadableSettings()
    {
        if (!file.AcceptReplacement())
            return false;
        Save();
        return true;
    }
}
