using System.Text.Json;
using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Services;

/// <summary>
/// One JSON file per character, <c>&lt;name&gt;-&lt;character&gt;.json</c>, that a crash cannot lose.
///
/// Every write goes to a temporary file, is flushed, and then replaces the old one,
/// which stays behind as <c>.bak</c>. A file that cannot be read never replaces the
/// backup, and when neither can be read the damaged one is set aside rather than
/// overwritten. Writing runs off the framework thread, so saving costs no frame time.
/// </summary>
public sealed class CharacterFile<T> where T : class
{
    private readonly string directory;
    private readonly string name;
    private readonly string label;
    private readonly Func<ulong> characterId;
    private readonly Func<T, bool> isUsable;
    private readonly AutomationLog log;
    private readonly TimeSpan interval;
    private readonly TimeProvider time;
    private readonly object sync = new();
    private long savedRevision = -1;
    private DateTimeOffset lastSaveAt = DateTimeOffset.MinValue;
    private bool primaryReadable;
    private Task? saving;
    private string? saveProblem;

    /// <param name="label">How the log refers to this file, for example "PRICE MEMORY".</param>
    /// <param name="interval">The least time between two background saves.</param>
    public CharacterFile(string directory, string name, string label, Func<ulong> characterId, Func<T, bool> isUsable,
        AutomationLog log, TimeSpan interval, TimeProvider? timeProvider = null)
    {
        this.directory = directory;
        this.name = name;
        this.label = label;
        this.characterId = characterId;
        this.isUsable = isUsable;
        this.log = log;
        this.interval = interval;
        time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>The character whose file is in use, or zero before one has loaded.</summary>
    public ulong Character { get; private set; }
    public DateTimeOffset? LastSavedAt => lastSaveAt == DateTimeOffset.MinValue ? null : lastSaveAt;
    private string FilePath => Path.Combine(directory, $"{name}-{Character}.json");

    /// <summary>
    /// Whether another character has loaded since the last call to <see cref="Load"/>.
    /// Zero is a loading screen, not another character.
    /// </summary>
    public bool CharacterChanged => characterId() is not 0 and var id && id != Character;

    /// <summary>
    /// Read the current character's file. Save the previous character's data first.
    /// </summary>
    /// <param name="revisionOnceLoaded">
    /// Called after loading with what was read, and returns the revision that is
    /// therefore already on disk.
    /// </param>
    public void Load(Func<T?, long> revisionOnceLoaded)
    {
        ArgumentNullException.ThrowIfNull(revisionOnceLoaded);
        Character = characterId();
        primaryReadable = false;
        savedRevision = -1;
        lastSaveAt = DateTimeOffset.MinValue;
        T? data = null;
        var damaged = false;
        foreach (var candidate in new[] { FilePath, FilePath + ".bak" })
        {
            if (!File.Exists(candidate))
                continue;
            try
            {
                var read = JsonSerializer.Deserialize<T>(File.ReadAllText(candidate));
                if (read is null || !isUsable(read))
                    throw new InvalidDataException("The file is incomplete.");
                data = read;
                primaryReadable = candidate == FilePath;
                break;
            }
            catch (Exception ex)
            {
                damaged = true;
                log.Add(AutomationLogLevel.Warning, $"{label}: could not read {Path.GetFileName(candidate)}: {ex.Message}");
            }
        }
        if (data is null && damaged)
            SetDamagedFileAside();
        var revision = revisionOnceLoaded(data);
        // Data recovered from the backup still has to repair the damaged primary.
        savedRevision = primaryReadable ? revision : -1;
    }

    /// <summary>Save in the background when something changed and the last save is long enough ago.</summary>
    /// <param name="revision">Read before <paramref name="copy"/> runs, so a change in between is saved again.</param>
    public void SaveWhenDue(long revision, Func<T> copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        var now = time.GetUtcNow();
        if (Character == 0 || revision == Volatile.Read(ref savedRevision) || now - lastSaveAt < interval)
            return;
        lock (sync)
        {
            if (saving is { IsCompleted: false })
                return;
            var data = copy();
            var path = FilePath;
            lastSaveAt = now;
            saving = Task.Run(() => Write(path, data, revision));
        }
    }

    /// <summary>Write anything unsaved now, on the calling thread. For shutting down and changing character.</summary>
    public void SaveNow(long revision, Func<T> copy)
    {
        ArgumentNullException.ThrowIfNull(copy);
        if (Character == 0)
            return;
        Task? pending;
        lock (sync)
            pending = saving;
        try { pending?.Wait(TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { /* the task logs its own failure */ }
        if (revision != Volatile.Read(ref savedRevision))
            Write(FilePath, copy(), revision);
    }

    private void Write(string path, T data, long revision)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var temporary = path + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data);
                stream.Flush(flushToDisk: true);
            }
            lock (sync)
            {
                if (File.Exists(path))
                    File.Replace(temporary, path, primaryReadable ? path + ".bak" : null);
                else
                    File.Move(temporary, path);
                primaryReadable = true;
                Volatile.Write(ref savedRevision, Math.Max(savedRevision, revision));
            }
            if (Interlocked.Exchange(ref saveProblem, null) is not null)
                log.Add(AutomationLogLevel.Information, $"{label}: saved again.");
        }
        catch (Exception ex)
        {
            // Saving is tried again every minute or so. Saying it once keeps the other warnings in sight.
            if (Interlocked.Exchange(ref saveProblem, ex.Message) != ex.Message)
                log.Add(AutomationLogLevel.Warning, $"{label}: could not save: {ex.Message} It is tried again until it works.");
        }
    }

    private void SetDamagedFileAside()
    {
        try
        {
            var aside = $"{FilePath}.unreadable-{time.GetLocalNow():yyyyMMdd-HHmmss}";
            File.Move(File.Exists(FilePath) ? FilePath : FilePath + ".bak", aside);
            log.Add(AutomationLogLevel.Warning, $"{label}: starting fresh; the damaged file was kept as {Path.GetFileName(aside)}.");
        }
        catch (Exception ex)
        {
            log.Add(AutomationLogLevel.Warning, $"{label}: the damaged file could not be kept: {ex.Message}");
        }
    }
}
