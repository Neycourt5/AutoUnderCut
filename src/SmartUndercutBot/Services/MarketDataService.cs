using Dalamud.Game.Network.Structures;
using Dalamud.Plugin.Services;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

/// <summary>
/// Captures the market-board packets produced by the game's Compare Prices button.
/// This keeps pricing tied to the live in-game result instead of a delayed web cache.
/// </summary>
public sealed class MarketDataService : IMarketDataService, IDisposable
{
    private readonly IMarketBoard marketBoard;
    private readonly ConfigurationService configuration;
    private readonly object sync = new();
    private readonly HashSet<int> completedRequestIds = [];
    private readonly Queue<int> completedRequestOrder = [];
    private PendingRequest? pending;

    public MarketDataService(IMarketBoard marketBoard, ConfigurationService configuration)
    {
        this.marketBoard = marketBoard;
        this.configuration = configuration;
        marketBoard.OfferingsReceived += OnOfferingsReceived;
        marketBoard.HistoryReceived += OnHistoryReceived;
    }

    public async Task<MarketSnapshot> GetSnapshotAsync(uint itemId, Func<MarketListing, bool>? isRival,
        CancellationToken cancellationToken)
    {
        PendingRequest request;
        lock (sync)
        {
            pending?.Cancel();
            request = new PendingRequest(itemId, isRival);
            pending = request;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(configuration.Current.MarketRequestTimeoutSeconds));
        using var registration = timeout.Token.Register(request.Cancel);

        try
        {
            var listings = await request.Offerings.Task.ConfigureAwait(false);

            // History normally arrives with the same search. Give it a short grace period so
            // the price-war guard can use the live sale history without slowing every item.
            var historyReady = request.History.Task;
            await Task.WhenAny(historyReady, Task.Delay(750, timeout.Token)).ConfigureAwait(false);
            var historical = historyReady.IsCompletedSuccessfully ? historyReady.Result : [];

            return new MarketSnapshot(request.ResolvedItemId, DateTimeOffset.UtcNow, listings,
                Median(historical.Select(x => x.Price), 1),
                HistoricalMedianHighQuality: Median(historical.Where(x => x.IsHq).Select(x => x.Price), MinimumQualitySales),
                HistoricalMedianNormalQuality: Median(historical.Where(x => !x.IsHq).Select(x => x.Price), MinimumQualitySales));
        }
        finally
        {
            LastRequestSawAnyPacket = request.OfferingPackets > 0 || request.HistorySeen;
            LastRequestSummary =
                $"item {itemId}: {request.OfferingPackets} offering packet(s), {request.RowsSeen} row(s), " +
                $"history {(request.HistorySeen ? "received" : "not received")}, " +
                $"request id {(request.RequestId?.ToString() ?? "none")}";
            lock (sync)
            {
                if (request.RequestId is { } requestId)
                    RememberCompletedRequest(requestId);
                if (ReferenceEquals(pending, request))
                    pending = null;
            }
        }
    }

    public string LastRequestSummary { get; private set; } = string.Empty;
    public bool LastRequestSawAnyPacket { get; private set; } = true;

    public void ClearCache()
    {
        lock (sync)
        {
            pending?.Cancel();
            pending = null;
        }
    }

    private void OnOfferingsReceived(IMarketBoardCurrentOfferings offerings)
    {
        PendingRequest? request;
        lock (sync)
        {
            request = pending;
            if (request is null || completedRequestIds.Contains(offerings.RequestId))
                return;
        }

        var receivedItemId = offerings.ItemListings.FirstOrDefault()?.ItemId ?? 0;
        if (request.RequestedItemId != 0 && receivedItemId != 0 && receivedItemId != request.RequestedItemId)
            return;
        request.ResolveItem(receivedItemId);

        var page = offerings.ItemListings
            .Where(x => request.ResolvedItemId == 0 || x.ItemId == request.ResolvedItemId)
            .ToArray();
        // What stands on a mannequin cannot be bought at the board and is no rival.
        var offered = page
            .Where(x => !x.OnMannequin)
            .Select(x => new MarketListing(
                x.PricePerUnit,
                x.ItemQuantity,
                x.IsHq,
                x.RetainerName,
                x.RetainerId,
                x.ListingId))
            .ToArray();

        // Dalamud emits one event for each raw market packet (up to ten listings),
        // not one event for the complete result page. Aggregate packets sharing the
        // request ID and finish after a short quiet period. This also prevents a late
        // packet from the previous same-item search becoming the next row's result.
        request.AddOfferingsPacket(offerings.RequestId, page.Length, offered);
    }

    private void OnHistoryReceived(IMarketBoardHistory history)
    {
        PendingRequest? request;
        lock (sync)
            request = pending;
        if (request is null || (request.RequestedItemId != 0 && history.ItemId != request.RequestedItemId))
            return;

        request.ResolveItem(history.ItemId);
        request.MarkHistorySeen();
        request.History.TrySetResult(history.HistoryListings
            .Where(x => x.SalePrice > 0)
            .Select(x => (x.SalePrice, x.IsHq))
            .ToArray());
    }

    // A raise is capped against what one quality sold for, and one or two sales say
    // nothing about that. The mixed median keeps its old one-sale rule.
    private const int MinimumQualitySales = 3;

    private static uint? Median(IEnumerable<uint> prices, int minimumSales)
    {
        var sorted = prices.Order().ToArray();
        return sorted.Length < Math.Max(1, minimumSales) ? null : sorted[sorted.Length / 2];
    }

    public void Dispose()
    {
        ClearCache();
        marketBoard.OfferingsReceived -= OnOfferingsReceived;
        marketBoard.HistoryReceived -= OnHistoryReceived;
    }

    private void RememberCompletedRequest(int requestId)
    {
        if (!completedRequestIds.Add(requestId))
            return;
        completedRequestOrder.Enqueue(requestId);
        while (completedRequestOrder.Count > 8)
            completedRequestIds.Remove(completedRequestOrder.Dequeue());
    }

    private sealed class PendingRequest(uint itemId, Func<MarketListing, bool>? isRival)
    {
        private readonly object packetSync = new();
        private bool rivalSeen = isRival is null;
        private readonly HashSet<MarketListing> accumulatedListings = [];
        private int packetGeneration;

        public int OfferingPackets { get; private set; }
        public int RowsSeen { get; private set; }
        public bool HistorySeen { get; private set; }
        public uint RequestedItemId { get; } = itemId;
        public uint ResolvedItemId { get; private set; } = itemId;
        public int? RequestId { get; private set; }
        public TaskCompletionSource<IReadOnlyList<MarketListing>> Offerings { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<(uint Price, bool IsHq)[]> History { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void MarkHistorySeen() => HistorySeen = true;

        public void ResolveItem(uint resolvedItemId)
        {
            if (resolvedItemId != 0 && ResolvedItemId == 0)
                ResolvedItemId = resolvedItemId;
        }

        /// <param name="pageRows">
        /// Rows of the page, with those not offered: its length says whether another page may follow.
        /// </param>
        public void AddOfferingsPacket(int requestId, int pageRows, IReadOnlyList<MarketListing> listings)
        {
            int generation;
            TimeSpan quiet;
            lock (packetSync)
            {
                if (Offerings.Task.IsCompleted)
                    return;
                if (RequestId.HasValue && RequestId.Value != requestId)
                    return;
                RequestId = requestId;
                OfferingPackets++;
                RowsSeen += pageRows;
                foreach (var listing in listings)
                    accumulatedListings.Add(listing);
                rivalSeen = rivalSeen || listings.Any(isRival!);
                quiet = MarketReadPolicy.QuietAfter(pageRows, RowsSeen, rivalSeen);
                generation = ++packetGeneration;
            }
            _ = CompleteAfterQuietPeriodAsync(generation, quiet);
        }

        private async Task CompleteAfterQuietPeriodAsync(int generation, TimeSpan quiet)
        {
            await Task.Delay(quiet).ConfigureAwait(false);
            lock (packetSync)
            {
                if (generation != packetGeneration || Offerings.Task.IsCompleted)
                    return;
                Offerings.TrySetResult(accumulatedListings.ToArray());
            }
        }

        public void Cancel()
        {
            Offerings.TrySetCanceled();
            History.TrySetCanceled();
        }
    }
}
