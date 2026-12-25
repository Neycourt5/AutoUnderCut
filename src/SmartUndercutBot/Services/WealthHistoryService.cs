using System.Text.Json;
using Dalamud.Plugin.Services;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

/// <summary>Persists complete account estimates, including changes to saved stock and wallet values.</summary>
public sealed class WealthHistoryService : IDisposable
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    // The newest point is refined every few seconds while gil changes hands. The file can wait.
    private static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(5);
    // Listings last seen longer ago than this may have sold since, with their gil already in the
    // wallet. Added up, they would count twice. Longer than any trip, after which they are looked at.
    private static readonly TimeSpan FreshCheck = TimeSpan.FromHours(2);
    // The cost of the stock is only noted since 1.0.0.84. That version filled it in for the points
    // before, half a million too low where stock had sold unseen, so those are worked out again.
    // Only in the first days: later the books no longer hold every trip and sale since, and what
    // came of it is in the file by then.
    private static readonly DateTimeOffset CostNotedSince = new(2026, 12, 25, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WorkedOutAgainUntil = CostNotedSince.AddDays(5);

    private readonly IFramework framework;
    private readonly Func<PortfolioValuation> readValuation;
    private readonly Func<ulong>? characterId;
    private readonly Func<bool>? canRecord;
    private readonly Func<ulong?>? readStockCost;
    private readonly Func<TradeLedgerData>? readBooks;
    private readonly AutomationLog log;
    private readonly string? configDirectory;
    private readonly TimeProvider time;
    private readonly Func<Func<string?>, Task<string?>> runWrite;
    private string? file;
    private ulong activeCharacter;
    private WealthHistory history = new();
    private DateTimeOffset nextPoll;
    private DateTimeOffset lastSavedAt;
    private bool dirty;
    private bool primaryValidated;
    private string? saveProblem;
    // Whether the books have been asked about the points saved without a cost.
    private bool olderPointsFilled;
    // The write under way; its result is what went wrong, or null.
    private Task<string?>? writing;

    /// <param name="runWrite">
    /// How a routine save is run, a background thread unless given. Waiting for the disk took up to
    /// a second on the game's own thread, a second in which the game stood still.
    /// </param>
    /// <param name="readStockCost">What everything held for trade had cost, or null while that is not known.</param>
    /// <param name="readBooks">The trade books, to work out the same for points saved without it.</param>
    public WealthHistoryService(
        IFramework framework,
        Func<PortfolioValuation> readValuation,
        AutomationLog log,
        string? configDirectory,
        TimeProvider? timeProvider = null,
        Func<ulong>? characterId = null,
        Func<bool>? canRecord = null,
        Func<Func<string?>, Task<string?>>? runWrite = null,
        Func<ulong?>? readStockCost = null,
        Func<TradeLedgerData>? readBooks = null)
    {
        this.framework = framework;
        this.readValuation = readValuation;
        this.log = log;
        this.configDirectory = string.IsNullOrWhiteSpace(configDirectory) ? null : configDirectory;
        this.characterId = characterId;
        this.canRecord = canRecord;
        this.runWrite = runWrite ?? Task.Run;
        this.readStockCost = readStockCost;
        this.readBooks = readBooks;
        time = timeProvider ?? TimeProvider.System;
        if (characterId is null)
        {
            file = HistoryPath(null);
            history = new WealthHistory(Load(file));
        }
        framework.Update += OnUpdate;
    }

    public WealthHistory History => history;

    public void Clear()
    {
        history = new WealthHistory();
        nextPoll = default;
        dirty = true;
        SaveNow();
    }

    private void OnUpdate(IFramework _)
    {
        try
        {
            if (!SelectCharacter())
                return;
            var now = time.GetUtcNow();
            if (now < nextPoll)
                return;
            nextPoll = now + PollInterval;
            TakeWriteResult();
            var saveDue = now - lastSavedAt >= SaveInterval;
            // Retry a failed write even when no new valuation has arrived.
            if (saveDue)
                BeginSave();
            if (canRecord?.Invoke() == false)
                return;

            var valuation = readValuation();
            if (valuation.CompletedAt is not { } completed || now - completed > FreshCheck ||
                WealthHistory.FromValuation(valuation, now) is not { } sample)
                return;
            // A full estimate remains useful while the bell is closed.
            // Revisit it when its components change, even if CompletedAt is a while ago.
            if (history.Samples.LastOrDefault() is { } previous &&
                previous.Gil == sample.Gil && previous.ListedNet == sample.ListedNet &&
                previous.BagNet == sample.BagNet && previous.Total == sample.Total &&
                completed <= previous.At)
                return;
            sample = sample with { StockCost = readStockCost?.Invoke() };
            if (!history.Record(sample, MinimumInterval))
                return;
            dirty = true;
            if (!olderPointsFilled && sample.StockCost is not null && readBooks is not null)
            {
                olderPointsFilled = true;
                var saved = history.Samples;
                if (WealthRebuild.FillStockCost(saved.Select((x, i) => i < saved.Count - 1 && x.At < CostNotedSince && now < WorkedOutAgainUntil
                        ? x with { StockCost = null } : x).ToArray(), readBooks(), now) is { } filled)
                {
                    // What the books no longer reach back to stays as it was.
                    var points = filled.Zip(saved, (x, before) => x.StockCost is null ? before : x).ToArray();
                    history = new WealthHistory(points);
                    var moved = points.Zip(saved, (x, before) => before.StockCost is { } was ? (decimal)x.StockCost!.Value - was : 0m)
                        .MaxBy(x => Math.Abs(x));
                    if (moved != 0)
                        log.Add(AutomationLogLevel.Information, $"NET WORTH: the older points of the graph were worked out again from your books. They are up to " +
                            $"{Math.Abs(moved):N0} gil {(moved > 0 ? "higher" : "lower")} than before. Your gil, stock and profit have not changed.");
                }
            }
            if (saveDue)
                BeginSave();
        }
        catch (Exception ex)
        {
            log.Add(AutomationLogLevel.Warning, $"Could not record the wealth history point: {ex.Message}");
        }
    }

    private string? HistoryPath(ulong? id) => configDirectory is null
        ? null
        : Path.Combine(configDirectory, id is { } value ? $"wealth-history-{value}.json" : "wealth-history.json");

    private bool SelectCharacter()
    {
        if (characterId is null)
            return true;
        var id = characterId();
        if (id == 0)
            return false;
        if (id == activeCharacter)
            return true;

        SaveNow();
        // Do not abandon unsaved data when a write has temporarily failed.
        if (dirty)
            return false;
        var destination = HistoryPath(id);
        var legacy = HistoryPath(null);
        if (destination is not null && legacy is not null && (File.Exists(legacy) || File.Exists(legacy + ".bak")))
        {
            // Claim the unscoped file once; another character must never inherit it.
            if (!File.Exists(destination) && !File.Exists(destination + ".bak"))
            {
                if (File.Exists(legacy))
                    File.Move(legacy, destination);
                if (File.Exists(legacy + ".bak"))
                    File.Move(legacy + ".bak", destination + ".bak", true);
            }
            else
            {
                if (File.Exists(legacy))
                    File.Move(legacy, legacy + ".migrated", true);
                if (File.Exists(legacy + ".bak"))
                    File.Move(legacy + ".bak", legacy + ".bak.migrated", true);
            }
        }
        file = destination;
        history = new WealthHistory(Load(file));
        activeCharacter = id;
        olderPointsFilled = false;
        nextPoll = lastSavedAt = default;
        return true;
    }

    private IReadOnlyList<WealthSample>? Load(string? path)
    {
        primaryValidated = false;
        if (path is null)
            return null;
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            if (!File.Exists(candidate))
                continue;
            try
            {
                var loaded = JsonSerializer.Deserialize<List<WealthSample>>(File.ReadAllText(candidate));
                if (loaded is null || loaded.Any(x => x is null))
                    throw new JsonException("The saved history did not contain any sample data.");
                primaryValidated = candidate == path;
                // Repair a damaged primary on the next poll even if the latest
                // saved estimate is unchanged and produces no additional point.
                dirty = !primaryValidated;
                return loaded;
            }
            catch (Exception ex)
            {
                log.Add(AutomationLogLevel.Warning, $"Could not read the saved wealth history ({Path.GetFileName(candidate)}): {ex.Message}");
            }
        }
        return null;
    }

    private void BeginSave() => BeginSave(runWrite);

    private void BeginSave(Func<Func<string?>, Task<string?>> run)
    {
        if (!dirty || writing is not null)
            return;
        // What changes from here on belongs to the next save.
        dirty = false;
        if (file is not { } path)
            return;
        var samples = history.Samples.ToArray();
        var keepsBackup = primaryValidated;
        writing = run(() => Write(path, samples, keepsBackup));
        TakeWriteResult();
    }

    private void TakeWriteResult()
    {
        if (writing is not { IsCompleted: true } finished)
            return;
        writing = null;
        var problem = finished.IsCompletedSuccessfully ? finished.Result
            : finished.Exception?.GetBaseException().Message ?? "The save was cancelled.";
        if (problem is null)
        {
            primaryValidated = true;
            lastSavedAt = time.GetUtcNow();
            saveProblem = null;
            return;
        }
        dirty = true;
        // It is tried again every few seconds, which one line is enough for.
        if (problem != saveProblem)
            log.Add(AutomationLogLevel.Warning, $"Could not save the wealth history: {problem} It is tried again until it works.");
        saveProblem = problem;
    }

    /// <summary>Write anything unsaved on the calling thread. For shutting down and changing character.</summary>
    private void SaveNow()
    {
        try { writing?.Wait(TimeSpan.FromSeconds(10)); }
        catch (AggregateException) { /* its result is taken in below */ }
        TakeWriteResult();
        // Two writers would share one temporary file.
        if (writing is not null)
        {
            dirty = true;
            return;
        }
        BeginSave(write => Task.FromResult(write()));
    }

    private static string? Write(string file, WealthSample[] samples, bool keepsBackup)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, samples);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(file))
                File.Replace(temporary, file, keepsBackup ? file + ".bak" : null);
            else
                File.Move(temporary, file);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        SaveNow();
    }
}
