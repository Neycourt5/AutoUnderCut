namespace SmartUndercutBot.Services;

/// <summary>
/// Protects the settings file, which holds every buying rule and tracked cost floor.
///
/// A file that loaded is copied to <c>.bak</c> once per start. A file that exists but
/// did not load is kept as a dated copy, and nothing may be saved over it: saving
/// defaults made the next start load them happily, which then replaced the good
/// <c>.bak</c> and lifted the start block with no cost floors in place. While the
/// original stays unreadable, both the block and the backup survive every restart.
/// </summary>
public sealed class SettingsFileGuard(string path, Func<DateTime>? localNow = null)
{
    public string BackupPath => path + ".bak";

    /// <summary>An existing settings file could not be loaded. Defaults are in memory only.</summary>
    public bool IsUnreadable { get; private set; }

    /// <summary>The dated copy of the unreadable file, or null when it could not be made.</summary>
    public string? UnreadableCopy { get; private set; }

    /// <summary>Call once, straight after the first load attempt and before any save.</summary>
    public void AfterLoad(bool loaded)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length == 0)
                return;
            if (loaded)
            {
                File.Copy(path, BackupPath, overwrite: true);
                return;
            }
            IsUnreadable = true;
            var copy = $"{path}.unreadable-{(localNow?.Invoke() ?? DateTime.Now):yyyyMMdd-HHmmss}";
            File.Copy(path, copy, overwrite: false);
            UnreadableCopy = copy;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Best effort: a copy that cannot be made must not stop the plugin
            // loading. An unreadable original still stays protected from saves.
        }
    }

    /// <summary>
    /// The user chose to give up on the unreadable file and continue with what is in
    /// memory. The dated copy and the last good backup are left where they are.
    /// </summary>
    public void AcceptReplacement() => IsUnreadable = false;
}
