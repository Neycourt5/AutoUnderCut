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
            if (!file.Exists)
            {
                // A first start, or settings reset in the plugin installer. The backup is
                // replaced at the next start, so the last good settings get a dated copy.
                if (File.Exists(BackupPath))
                    File.Copy(BackupPath, Dated("before-defaults"), overwrite: false);
                return;
            }
            if (loaded)
            {
                File.Copy(path, BackupPath, overwrite: true);
                return;
            }
            if (file.Length == 0)
            {
                // Nothing in it to keep. Next to a backup it once held settings.
                IsUnreadable = File.Exists(BackupPath);
                return;
            }
            IsUnreadable = true;
            var copy = Dated("unreadable");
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
    /// memory. The dated copy is left where it is. The last good backup gets a dated copy
    /// too, because the next start replaces it with the settings used from now on.
    /// </summary>
    /// <returns>False when that copy could not be made. Nothing has changed then.</returns>
    public bool AcceptReplacement()
    {
        try
        {
            if (IsUnreadable && File.Exists(BackupPath))
                File.Copy(BackupPath, Dated("before-defaults"), overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
        IsUnreadable = false;
        return true;
    }

    /// <summary>
    /// Put the settings of an older version aside before the first save of this one, so its
    /// changes can be looked up and taken back. The backup is replaced at every start.
    /// </summary>
    /// <returns>The copy, or null when it could not be made.</returns>
    public string? KeepVersion(int version)
    {
        string? kept = null;
        BestEffort(() =>
        {
            if (!File.Exists(path))
                return;
            var copy = Dated($"version-{version}");
            File.Copy(path, copy, overwrite: false);
            kept = copy;
        });
        return kept;
    }

    /// <summary>
    /// Whether automation was stopped without the settings file hearing of it. The file still
    /// says that everything is on, and the next start would take up work again.
    /// </summary>
    public bool StopNoted => File.Exists(StopNotePath);

    /// <summary>
    /// Note a stop that could not be saved, as an empty file beside the settings. That can
    /// usually still be made when the settings file is locked or the disk is full.
    /// </summary>
    public void NoteStop() => BestEffort(() => File.Create(StopNotePath).Dispose());

    /// <summary>The settings file says it by itself now.</summary>
    public void ForgetStop() => BestEffort(() => File.Delete(StopNotePath));

    private static void BestEffort(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    private string StopNotePath => path + ".stopped";
    private string Dated(string label) => $"{path}.{label}-{localNow?.Invoke() ?? DateTime.Now:yyyyMMdd-HHmmss}";
}
