using Dalamud.Game.Network.Structures;
using Dalamud.Plugin.Services;
using SmartUndercutBot.Services;
using Xunit;

// Only what the retainer price check reads of Dalamud's market board.
namespace Dalamud.Game.Network.Structures
{
    public interface IMarketBoardItemListing
    {
        uint ItemId { get; }
        uint PricePerUnit { get; }
        uint ItemQuantity { get; }
        bool IsHq { get; }
        bool OnMannequin { get; }
        string RetainerName { get; }
        ulong RetainerId { get; }
        ulong ListingId { get; }
    }
    public interface IMarketBoardCurrentOfferings
    {
        int RequestId { get; }
        IReadOnlyList<IMarketBoardItemListing> ItemListings { get; }
    }
    public interface IMarketBoardHistoryListing
    {
        uint SalePrice { get; }
        bool IsHq { get; }
    }
    public interface IMarketBoardHistory
    {
        uint ItemId { get; }
        IReadOnlyList<IMarketBoardHistoryListing> HistoryListings { get; }
    }
}

namespace Dalamud.Plugin.Services
{
    public interface IMarketBoard
    {
        event Action<IMarketBoardCurrentOfferings> OfferingsReceived;
        event Action<IMarketBoardHistory> HistoryReceived;
    }
}

namespace SmartUndercutBot.Core.Tests.Automation
{
    public sealed class MarketDataServiceTests
    {
        private const ulong Ours = 7;

        [Fact]
        public async Task AListingOnAMannequinIsNoRival()
        {
            var board = new Board();
            using var service = new MarketDataService(board, new ConfigurationService());
            var read = service.GetSnapshotAsync(42, x => x.RetainerId != Ours, TestContext.Current.CancellationToken);
            board.Send(new Row(1, 8, 100, OnMannequin: true), new Row(2, 8, 500));

            Assert.Equal(500u, Assert.Single((await read).Listings).PricePerUnit);
        }

        // Its page is still ten long, so another one may follow.
        [Fact]
        public async Task AMannequinStillCountsAsARowOfItsPage()
        {
            var board = new Board();
            using var service = new MarketDataService(board, new ConfigurationService());
            var read = service.GetSnapshotAsync(42, x => x.RetainerId != Ours, TestContext.Current.CancellationToken);
            board.Send([new Row(1, 8, 100, OnMannequin: true),
                .. Enumerable.Range(2, 9).Select(i => new Row((ulong)i, Ours, 200))]);
            await Task.Delay(600, TestContext.Current.CancellationToken);
            board.Send(new Row(11, 8, 300));

            var listings = (await read).Listings;
            Assert.Equal(10, listings.Count);
            Assert.Contains(listings, x => x.ListingId == 11);
            Assert.DoesNotContain(listings, x => x.ListingId == 1);
        }

        private sealed record Row(ulong ListingId, ulong RetainerId, uint PricePerUnit, bool OnMannequin = false)
            : IMarketBoardItemListing
        {
            public uint ItemId => 42;
            public uint ItemQuantity => 1;
            public bool IsHq => false;
            public string RetainerName => "Retainer";
        }

        private sealed record Page(int RequestId, IReadOnlyList<IMarketBoardItemListing> ItemListings)
            : IMarketBoardCurrentOfferings;

        private sealed class Board : IMarketBoard
        {
            public event Action<IMarketBoardCurrentOfferings>? OfferingsReceived;
            public event Action<IMarketBoardHistory>? HistoryReceived { add { } remove { } }
            public void Send(params Row[] rows) => OfferingsReceived?.Invoke(new Page(1, rows));
        }
    }
}
