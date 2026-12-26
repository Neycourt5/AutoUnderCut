using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;
using Session = SmartUndercutBot.Core.Tests.Automation.RetainerAutomationTests.Session;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// The real controllers feeding the trade ledger: what a retainer pass proves about
/// sales and fees, and what a shopping trip leaves on record.
/// </summary>
public sealed class TradeLedgerFeedTests : IDisposable
{
    private const uint Potage = 100;
    private readonly string directory = Path.Combine(Path.GetTempPath(), "sub-ledger-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ASaleMadeWhileAwayIsBookedAtTheNextCheckAndProvesTheSellerFee()
    {
        using var run = Stocked();
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(5m, run.Config.Current.ObservedMarketTaxPercent);

        // Overnight one stack sells through a retainer whose city charges 3%.
        run.Game.Listings.RemoveAt(0);
        run.Game.RetainerWallets[1] += (uint)SaleReconciler.Proceeds(5_300, 99, 3m);
        run.Tick(8 * 3_600);
        run.CompletePass();

        var sale = Assert.Single(run.Books!.Books.SalesSince(run.Now.AddDays(-1)));
        Assert.Equal((SaleEvidence.RetainerGil, 99u, (decimal?)3m), (sale.Evidence, sale.Quantity, sale.FeePercent));
        Assert.Equal(3m, run.Config.Current.ObservedMarketTaxPercent);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("SELLER FEE: 5% -> 3%"));
        Assert.Contains(run.Log.Messages, x => x.StartsWith("SOLD Popoto Potage HQ x99") && x.Contains("proven by"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // as after every check that finds one: filling the slot is a visit too
    public void StockSoldWhileAwayWithTheGilTakenByHandIsBookedFromTheWallet(bool theFreeSlotIsFilled)
    {
        using var run = Stocked();
        run.Game.PlayerWallet = 50_000;
        // What the plugin does after a full check.
        run.Bot.AllRetainersChecked += (listings, wallet) => run.Books!.PassCompleted(listings,
            run.Game.Listings.GroupBy(x => (x.ItemId, x.IsHighQuality))
                .ToDictionary(x => x.Key, x => new HeldStock("Popoto Potage", x.Sum(y => (long)y.Quantity))),
            new Dictionary<uint, (uint, uint)>(), wallet);
        run.Books!.TownFeesQuoted(new Dictionary<uint, decimal> { [1] = 5m }, null);
        run.Game.RetainerTowns[1] = 1;
        run.Bot.StartNow();
        run.CompletePass();
        run.Tick(600);
        run.CompletePass();

        // One stack sells overnight and the player takes all the gil off the retainer.
        run.Game.Listings.RemoveAt(0);
        run.Game.PlayerWallet += 1_000 + (uint)SaleReconciler.Proceeds(5_300, 99, 5m) - 600;
        run.Game.RetainerWallets[1] = 0;
        run.Tick(8 * 3_600);
        run.CompletePass();
        Assert.Empty(run.Books.Books.SalesSince(run.Now.AddDays(-1)));
        if (theFreeSlotIsFilled)
        {
            run.Game.RefillSlots.Enqueue(new(1, "Test Retainer", 3, 200, "Test Stew", 50, 2_400, true));
            run.Bot.StartBagListingNow();
            run.CompletePass();
            Assert.Equal(2, run.Game.Listings.Count);
        }
        run.Tick(600);
        run.CompletePass();

        var sale = Assert.Single(run.Books.Books.SalesSince(run.Now.AddDays(-1)));
        Assert.Equal((SaleEvidence.Wallet, 99u, 498_465UL), (sale.Evidence, sale.Quantity, sale.GilAfterFees));
        Assert.Contains(run.Log.Messages, x => x.StartsWith("SOLD WHILE AWAY Popoto Potage HQ x99 for") && x.Contains("your gil rose"));
        Assert.DoesNotContain(run.Log.Messages, x => x.Contains("left without a recorded sale"));
    }

    [Fact]
    public void WhatHappenedIsOnDiskSecondsLater()
    {
        var file = Path.Combine(directory, "trade-ledger-42.json");
        var clock = new Clock();
        // Never disposed: the game crashed.
        var books = new TradeLedgerService(directory, () => 42, new AutomationLog(), clock);
        books.Update(automationRunning: true);
        books.TownFeesQuoted(new Dictionary<uint, decimal> { [1] = 3m }, null);
        clock.Now += TimeSpan.FromSeconds(6);
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (Saved()?.TownFees.ContainsKey(1) != true)
        {
            Assert.True(wait.Elapsed < TimeSpan.FromSeconds(10), "It was not saved.");
            // It asks on every frame: while the first save still runs, the next one waits.
            books.Update(automationRunning: true);
            Thread.Sleep(5);
        }

        TradeLedgerData? Saved()
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return System.Text.Json.JsonSerializer.Deserialize<TradeLedgerData>(stream);
            }
            // For a moment there is none, while the new one takes the place of the old one.
            catch (IOException)
            {
                return null;
            }
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 25, 16, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void ASlotRefilledInTheSameVisitDoesNotHideTheSale()
    {
        using var run = Stocked();
        run.Bot.StartNow();
        run.CompletePass();

        run.Game.Listings.RemoveAt(0);
        run.Game.RetainerWallets[1] += (uint)SaleReconciler.Proceeds(5_300, 99, 5m);
        // An identical stack goes up in the freed slot before the visit is over.
        run.Game.RefillSlots.Enqueue(new(1, "Test Retainer", 3, Potage, "Popoto Potage", 99, 5_300, true));
        run.Tick(600);
        run.CompletePass();

        Assert.Single(run.Books!.Books.SalesSince(run.Now.AddDays(-1)));
        Assert.Equal(2, run.Game.Listings.Count);
        Assert.Contains(run.Books.Books.Listings, x => x.Slot == 3 && x.FirstSeenAt > run.Now.AddMinutes(-5));
    }

    [Fact]
    public void CollectingTheGilDoesNotStopTheNextSaleFromBeingProven()
    {
        using var run = Stocked();
        run.Config.Current.AutomaticallyCollectRetainerGil = true;
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(0u, run.Game.RetainerWallets[1]);
        // Two days, because midnight may pass on the way.
        Assert.Equal(1_000ul, run.Books!.Books.Totals(run.Now, 2).Collected);

        run.Game.Listings.RemoveAt(0);
        run.Game.RetainerWallets[1] = (uint)SaleReconciler.Proceeds(5_300, 99, 5m);
        run.Tick(600);
        run.CompletePass();

        var totals = run.Books.Books.Totals(run.Now, 2);
        Assert.Equal((1, 498_465ul), (totals.Sales, totals.Revenue));
        Assert.Equal(499_465ul, totals.Collected);
        Assert.Equal(0ul, totals.UnexplainedIncome);
    }

    [Fact]
    public void OneRetainerInAFullPriceCityKeepsPurchasesPlannedAtItsFee()
    {
        using var run = Stocked();
        run.Game.RetainerIds.Add(2);
        run.Game.RetainerWallets[2] = 0;
        run.Game.RetainerTowns[1] = 7;
        run.Game.RetainerTowns[2] = 1;
        run.Bot.StartNow();
        run.CompletePass();

        run.Books!.TownFeesQuoted(new Dictionary<uint, decimal> { [1] = 5m, [7] = 0m }, null);
        run.Bot.ApplySellerFees();
        Assert.Equal(5m, run.Config.Current.ObservedMarketTaxPercent);
        Assert.Equal(0m, run.Bot.PortfolioSnapshot().Retainers.Single(x => x.RetainerId == 1).SellerFeePercent);

        run.Books.TownFeesQuoted(new Dictionary<uint, decimal> { [1] = 3m, [7] = 0m }, null);
        run.Bot.ApplySellerFees();
        Assert.Equal(3m, run.Config.Current.ObservedMarketTaxPercent);
    }

    [Fact]
    public void ATripLeavesItsWorldsSpendingAndForecastOnRecord()
    {
        using var run = new Route(ledgerDirectory: directory);
        run.ReachPurchase();
        run.Game.Inventory += 99;
        run.Game.Gil -= 1_000 * 99 + 4_950 + 1_200; // the stack, and a teleport on the way
        run.Tick(1);
        FinishTrip(run);

        var trip = Assert.Single(run.Books!.Books.Trips);
        Assert.Equal(TripKind.Planned, trip.Kind);
        Assert.Equal(["Cactuar"], trip.Worlds);
        Assert.Equal((1, 99ul, 103_950ul, 1_200ul), (trip.Purchases, trip.UnitsBought, trip.Spent, trip.OtherGil));
        Assert.True(trip.ForecastProfit > 0 && trip.ExpectedProfit > 0);
        Assert.Equal(1_000_000ul, trip.GilAtStart);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("LEAVING with 1,000,000 gil"));
        Assert.NotNull(trip.EndedAt);
        Assert.Contains("1 confirmed purchase", trip.Outcome);
        Assert.Null(run.Controller.TripStartedAt);

        var held = Assert.Single(run.Books.Books.Positions());
        Assert.Equal((99ul, 103_950ul), (held.Units, held.Cost));
        // Sold later, the units carry their own cost and what was expected of them.
        var sale = run.Books.Sold(new(run.Now.AddDays(1), 1, true, 99, 188_100, 1, "Popcorn"))!;
        Assert.Equal(188_100 - 103_950, sale.Profit);
        Assert.True(sale is { ExpectedUnitPrice: > 1_000, ExpectedDaysToSell: > 0m });
        Assert.Equal(188_100ul, run.Books.Books.Trips[0].Revenue);
    }

    [Theory]
    [InlineData(1_200u, false)]
    [InlineData(103_950u, true)]
    public void GilThatWentFarBeyondTravelIsPointedOutWhenTheTripEnds(uint gone, bool reported)
    {
        // The larger one is a second stack whose answer came too late for anyone to count it.
        using var run = new Route(ledgerDirectory: directory);
        run.ReachPurchase();
        run.Game.Inventory += 99;
        run.Game.Gil -= 103_950 + gone;
        run.Tick(1);
        FinishTrip(run);

        Assert.Equal(gone, Assert.Single(run.Books!.Books.Trips).OtherGil);
        Assert.Equal(reported, run.Log.Messages.Any(x => x.StartsWith("GIL WITHOUT A PURCHASE")));
    }

    [Fact]
    public void AStoppedTripIsClosedWithTheReasonAndAReloadClosesACutOffOne()
    {
        using (var run = new Route(ledgerDirectory: directory))
        {
            run.ReachListings();
            run.Controller.Halt("Stopped by user.");
            Assert.Equal("Stopped by user.", run.Books!.Books.Trips[0].Outcome);
            // Stopping again, or finishing nothing, does not open or close another one.
            run.Controller.Halt("Stopped by user.");
            Assert.Single(run.Books.Books.Trips);
        }

        using var second = new Route(ledgerDirectory: directory);
        second.ReachListings();
        second.Books!.Dispose(); // saved mid-trip, as a crash a minute later would leave it
        // Disposed before the folder goes, so its background save has finished.
        using var reloaded = new TradeLedgerService(directory, () => 7, second.Log);
        reloaded.Update(false);
        Assert.Contains("Cut off", reloaded.Books.Trips[0].Outcome);
        Assert.NotNull(reloaded.Books.Trips[0].EndedAt);
    }

    [Fact]
    public void APurchaseConfirmedAfterAStopStillReachesTheBooks()
    {
        using var run = new Route(ledgerDirectory: directory);
        run.ReachPurchase();
        run.Controller.Halt();
        // Paid for but not confirmed yet: not a teleport.
        run.Game.Inventory += 99;
        run.Game.Gil -= 103_950;
        run.Tick(1);

        Assert.Equal(103_950ul, Assert.Single(run.Books!.Books.Positions()).Cost);
        var trip = Assert.Single(run.Books.Books.Trips);
        Assert.Equal((1, 0ul), (trip.Purchases, trip.OtherGil));
    }

    [Fact]
    public void HeldStockCountsListingsAndBagsButOnlyOfTradedLines()
    {
        using var run = new Route(ledgerDirectory: directory);
        run.Repricing.ListedStock = [new(1, true, 198, 2), new(77, false, 5, 1)];
        run.Game.Inventory = 40;
        run.Game.OtherBagItems.Add(new(FFXIVClientStructs.FFXIV.Client.Game.InventoryType.Inventory1, 11, 500, "Keepsake", 3, false, 99));

        var held = run.Controller.HeldTradeStock()!;

        Assert.Equal(238, held[(1, true)].Units);
        Assert.Equal(5, held[(77, false)].Units); // listed by hand, so it is for sale
        Assert.False(held.ContainsKey((500, false)));

        run.Repricing.LastKnownFreeSaleSlots = null;
        Assert.Null(run.Controller.HeldTradeStock());
    }

    [Fact]
    public void AnotherCharacterGetsItsOwnBooks()
    {
        ulong character = 1;
        var log = new AutomationLog();
        using var service = new TradeLedgerService(directory, () => character, log);
        service.Update(false);
        service.Sold(new(DateTimeOffset.UtcNow, 1, true, 10, 1_000, 0, "Popcorn"));

        // The first thing to happen on the new character is a sale, before any update.
        character = 2;
        service.Sold(new(DateTimeOffset.UtcNow, 2, true, 10, 9_999, 0, "Potage"));
        Assert.Equal(9_999ul, service.Books.Totals(DateTimeOffset.UtcNow, 1).Revenue);

        character = 0; // loading screen: the open books stay put
        service.Update(false);
        character = 1;
        service.Update(false);
        Assert.Equal(1_000ul, service.Books.Totals(DateTimeOffset.UtcNow, 1).Revenue);
    }

    [Fact]
    public void ASaleAtAPriceSetJustBeforeTheVisitBrokeOffIsStillProven()
    {
        using var run = Stocked();
        // The simulated competitor only sells normal quality.
        for (var i = 0; i < run.Game.Listings.Count; i++)
            run.Game.Listings[i] = run.Game.Listings[i] with { IsHighQuality = false };
        run.Config.Current.AllowAutomaticWrites = true;
        run.Bot.StartNow();
        for (var i = 0; i < 200 && !run.Log.Messages.Any(x => x.StartsWith("VERIFIED", StringComparison.Ordinal)); i++) run.Tick(1);
        var changed = Assert.Single(run.Game.Commits);

        // The visit ends in an error, so its closing look never happens. No message either.
        run.Game.FailingReads = 1;
        for (var i = 0; i < 20 && run.Game.FailingReads > 0; i++) run.Tick(1);
        var paid = SaleReconciler.Proceeds(changed.Price, 99, 5);
        run.Game.Listings.RemoveAll(x => x.Slot == changed.Slot);
        run.Game.RetainerWallets[1] += (uint)paid;
        run.CompletePass();

        var today = run.Books!.Books.Totals(run.Now, 1);
        Assert.Equal((1, paid, 0UL), (today.Sales, today.Revenue, today.UnexplainedIncome));
    }

    private Session Stocked()
    {
        var run = new Session(ledgerDirectory: directory);
        run.Config.Current.AllowAutomaticWrites = false;
        run.Config.Current.AutomaticallyCollectRetainerGil = false;
        run.Game.RetainerWallets[1] = 1_000;
        run.Game.Listings.Add(new(1, "Test Retainer", 3, Potage, "Popoto Potage", 99, 5_300, true));
        run.Game.Listings.Add(new(1, "Test Retainer", 4, Potage, "Popoto Potage", 99, 6_400, true));
        run.Game.LiveRepricing = true;
        return run;
    }

    private static void FinishTrip(Route run)
    {
        for (var i = 0; i < 200 && run.Controller.State != ProcurementState.Completed; i++)
        {
            if (run.Controller.State == ProcurementState.WaitingForHomeWorld)
                run.Game.World = "Siren";
            run.Tick(3);
        }
        Assert.Equal(ProcurementState.Completed, run.Controller.State);
    }

    public void Dispose()
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (DirectoryNotFoundException) { }
    }
}
