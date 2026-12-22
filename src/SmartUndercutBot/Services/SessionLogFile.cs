using System.Collections.Concurrent;
using System.Text;

namespace SmartUndercutBot.Services;

/// <summary>
/// One text file per session, written off the calling thread. Opening a file costs more
/// than the line that goes into it, and lines come in bursts, on the thread that draws
/// the game. Lines keep their order, and a crash loses at most the last few milliseconds.
/// </summary>
public sealed class SessionLogFile
{
    public const int KeepFiles = 10;

    private readonly ConcurrentQueue<string> waiting = new();
    private readonly object writing = new();
    private readonly StringBuilder text = new();
    private int scheduled;

    /// <param name="directory">Where the files go; null keeps no file.</param>
    /// <param name="onFailure">Told why when no file can be made.</param>
    public SessionLogFile(string? directory, Action<string>? onFailure = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return;
        try
        {
            Directory.CreateDirectory(directory);
            foreach (var stale in new DirectoryInfo(directory).GetFiles("session-*.log")
                         .OrderByDescending(x => x.CreationTimeUtc).Skip(KeepFiles - 1))
                stale.Delete();
            var path = Path.Combine(directory, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            File.AppendAllText(path, $"Smart Undercutter session log started {DateTimeOffset.Now:u}{Environment.NewLine}");
            FilePath = path;
        }
        catch (Exception ex)
        {
            onFailure?.Invoke(ex.Message);
        }
    }

    public string? FilePath { get; }

    public void Add(string line)
    {
        if (FilePath is null)
            return;
        waiting.Enqueue(line);
        if (Interlocked.Exchange(ref scheduled, 1) == 0)
            Task.Run(() =>
            {
                // Cleared first: a line that arrives while this writes schedules the next one.
                Volatile.Write(ref scheduled, 0);
                Flush();
            });
    }

    /// <summary>Write everything that is waiting, on this thread.</summary>
    public void Flush()
    {
        if (FilePath is null)
            return;
        lock (writing)
        {
            while (waiting.TryDequeue(out var line))
                text.AppendLine(line);
            if (text.Length == 0)
                return;
            try
            {
                File.AppendAllText(FilePath, text.ToString());
                text.Clear();
            }
            catch
            {
                // Never let logging break a run. Another program has the file open: these
                // lines go with the next ones, unless that lasts far too long.
                if (text.Length > 1_000_000)
                    text.Clear();
            }
        }
    }
}
