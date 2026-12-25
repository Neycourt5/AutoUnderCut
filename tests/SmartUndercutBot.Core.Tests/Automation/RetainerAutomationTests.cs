using Dalamud.Plugin.Services;
using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests.Automation;

public sealed class RetainerAutomationTests
{
    [Fact]
    public void VisibleBellWaitsForRetainerDataInsteadOfHaltingWithZeroRetainers()
    {
        using var run = new Session();
        run.Game.RetainerDataReady = false;
        run.Bot.StartNow();
        run.Tick(10);
        Assert.Equal(AutomationState.WaitingForAvailableRetainers, run.Bot.State);
        Assert.False(run.Bot.RequiresManualRestart);
        run.Game.RetainerDataReady = true;
        run.Tick();
        run.CompletePass();
        Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
    }

    [Fact]
    public void FailedSelectionRecoversAndRepeatsForThreeSimulatedDays()
    {
        using var run = new Session();
        run.Game.FailNextSelection = true;
        run.Bot.StartNow();
        run.Tick();
        run.Tick(); // ready list must remain stable before selection
        Assert.Equal(AutomationState.RecoveringRetainerInterface, run.Bot.State);
        run.Tick();
        Assert.Equal(AutomationState.WaitingToRetryRetainers, run.Bot.State);
        Assert.Null(run.Bot.LastKnownFreeSaleSlots);
        for (var i = 0; i < 3 * 24 * 60; i++) run.Tick(60);
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.True(run.Game.CompletedPasses > 150);
        Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
    }

    [Fact]
    public void BagFillDoesNotPostponeTheNextFullCheck()
    {
        using var run = new Session();
        run.Bot.StartNow();
        run.CompletePass();
        var next = run.Bot.Status.NextActionAt;
        Assert.NotNull(next);
        run.Tick(120);
        run.Bot.StartBagListingNow();
        run.CompletePass();
        Assert.Equal(next, run.Bot.Status.NextActionAt);
        run.Tick(300);
        Assert.True(run.Bot.IsActive);
    }

    [Fact]
    public void BagListingPassPreservesTheFullValuationAndItsMarketEstimates()
    {
        using var run = new Session();
        PrepareValuedStock(run);
        run.Bot.StartNow();
        run.CompletePass();
        var repriced = run.Bot.PortfolioSnapshot();
        Assert.True(repriced.IsFullBellRun);
        Assert.NotNull(WealthHistory.FromValuation(repriced, DateTimeOffset.UtcNow));

        run.Tick(120);
        run.Bot.StartBagListingNow();
        run.CompletePass();
        var filled = run.Bot.PortfolioSnapshot();
        Assert.True(filled.IsFullBellRun);
        Assert.True(filled.IsComplete);
        Assert.Equal(repriced.ProjectedWealthMarketAligned, filled.ProjectedWealthMarketAligned);
        Assert.Equal(repriced.LiveEstimatedListings, filled.LiveEstimatedListings);
        Assert.True(filled.EstimatedNetMarketAligned > 0);
        Assert.NotNull(WealthHistory.FromValuation(filled, DateTimeOffset.UtcNow));
        Assert.Empty(run.Game.Commits);
    }

    [Fact]
    public void ClosedBellRestartAndLoadingRetainLastObservedWalletRetainersAndBags()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SmartUndercutBot-ControllerPortfolio-" + Guid.NewGuid());
        try
        {
            PortfolioValuation before;
            using (var first = new Session(directory))
            {
                PrepareValuedStock(first);
                first.Bot.ReadBagPortfolio = () =>
                    [new(300, "Dye", false, 198, 4_700, BagValuationSource.HomeMarket, 5m)];
                first.Bot.StartNow();
                first.CompletePass();
                before = first.Bot.PortfolioSnapshot();
            }

            using var restarted = new Session(directory);
            restarted.Game.BellOpen = false;
            restarted.Game.InventoryReady = false;
            var restored = restarted.Bot.PortfolioSnapshot();
            Assert.Equal(before.ProjectedWealthMarketAligned, restored.ProjectedWealthMarketAligned);
            Assert.Equal(before.RetainerGil, restored.RetainerGil);
            Assert.Equal(before.BagUnits, restored.BagUnits);
            Assert.Equal(before.Listings, restored.Listings);
            Assert.True(restored.IsComplete);
            Assert.Equal(4_700u, restarted.Bot.LastEstimatedHomePrice(300, false));
            Assert.Null(restarted.Bot.LastEstimatedHomePrice(300, true));

            restarted.Game.CharacterId = 0;
            restarted.Tick(600);
            Assert.Equal(before.ProjectedWealthMarketAligned, restarted.Bot.PortfolioSnapshot().ProjectedWealthMarketAligned);
            restarted.Game.CharacterId = 123;
            restarted.Game.InventoryReady = true;
            restarted.Game.PlayerWallet = 900;
            restarted.Tick(10);
            var afterTravel = restarted.Bot.PortfolioSnapshot();
            Assert.Equal(900u, afterTravel.PlayerGil);
            Assert.Equal(before.EstimatedNetMarketAligned, afterTravel.EstimatedNetMarketAligned);
            Assert.Equal(before.EstimatedBagNetValue, afterTravel.EstimatedBagNetValue);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                foreach (var path in Directory.EnumerateFiles(directory)) File.Delete(path);
                Directory.Delete(directory);
            }
        }
    }

    [Fact]
    public void BagPurchaseCostAndUnknownPricesAreNeverReusedAsHomeMarketEstimates()
    {
        using var run = new Session();
        run.Bot.ReadBagPortfolio = () =>
        [
            new(300, "Dye", false, 5, 4_700, BagValuationSource.PurchaseCost, 5m),
            new(400, "Other Dye", false, 5, 2_000, BagValuationSource.Unknown, 5m),
        ];
        run.Bot.PortfolioSnapshot();

        Assert.Null(run.Bot.LastEstimatedHomePrice(300, false));
        Assert.Null(run.Bot.LastEstimatedHomePrice(400, false));
    }

    [Fact]
    public void PartialRefreshKeepsUnvisitedRetainersAndClearsOnlyVerifiedEmptyRetainer()
    {
        using var run = new Session();
        PrepareValuedStock(run);
        run.Game.RetainerIds.Add(2);
        run.Game.RetainerWallets[2] = 2_000;
        run.Game.Listings.Add(new(2, "Second Retainer", 0, 200, "Dye", 5, 1_000, false));
        run.Bot.StartNow();
        run.CompletePass();
        var complete = run.Bot.PortfolioSnapshot();
        Assert.Equal(2, complete.Listings);

        run.Game.Listings.RemoveAll(x => x.RetainerId == 1);
        run.Game.SellInventoryReady = false;
        run.Bot.StartNow();
        run.Tick(10);
        Assert.Equal(complete.EstimatedNetMarketAligned, run.Bot.PortfolioSnapshot().EstimatedNetMarketAligned);

        run.Game.SellInventoryReady = true;
        for (var i = 0; i < 50 && run.Bot.PortfolioSnapshot().Listings == 2; i++) run.Tick();
        var partial = run.Bot.PortfolioSnapshot();
        Assert.Equal(1, partial.Listings);
        Assert.Equal(2, partial.RetainersScanned);
        Assert.Equal(0, partial.Retainers.Single(x => x.RetainerId == 1).Listings);
        Assert.Equal(1, partial.Retainers.Single(x => x.RetainerId == 2).Listings);
        Assert.Equal(complete.Retainers.Single(x => x.RetainerId == 2).EstimatedNetMarketAligned,
            partial.Retainers.Single(x => x.RetainerId == 2).EstimatedNetMarketAligned);
        run.Bot.Halt();
        Assert.Equal(partial.ProjectedWealthMarketAligned, run.Bot.PortfolioSnapshot().ProjectedWealthMarketAligned);
    }

    private static void PrepareValuedStock(Session run)
    {
        run.Config.Current.AllowAutomaticWrites = false;
        run.Config.Current.AutomaticallyCollectRetainerGil = false;
        run.Game.LiveRepricing = true;
        run.Game.PlayerWallet = 500;
        run.Game.RetainerWallets[1] = 1_000;
        run.Game.Listings.Add(new(1, "Test Retainer", 3, 100, "Popoto Potage", 99, 5_300, true));
    }

    [Fact]
    public void StopDuringRecoveryNeverRetries()
    {
        using var run = new Session();
        run.Game.FailNextSelection = true;
        run.Bot.StartNow(); run.Tick(); run.Tick();
        run.Bot.Halt();
        for (var i = 0; i < 100; i++) run.Tick(600);
        Assert.Equal(AutomationState.Halted, run.Bot.State);
        Assert.True(run.Bot.RequiresManualRestart);
        Assert.Equal(0, run.Game.CompletedPasses);
    }

    [Fact]
    public void MissingBellSchedulesAutomaticRecoveryAfterTheDeadline()
    {
        using var run = new Session();
        run.Game.FailNextSelection = true;
        run.Bot.StartNow(); run.Tick(); run.Tick();
        run.Game.BellOpen = false;
        run.Tick(61);
        Assert.Equal(AutomationState.WaitingToRetryRetainers, run.Bot.State);
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.Contains("60 seconds", run.Bot.Status.Detail);
        Assert.Contains("retries automatically", run.Bot.Status.Detail);
    }

    [Fact]
    public void UnverifiedListingIsNeverRetriedByMenuRecovery()
    {
        using var run = new Session();
        // With unattended recovery off, the old stop-and-wait behaviour stands.
        run.Config.Current.UnattendedRecoveryEnabled = false;
        run.Game.UnverifiedListing = true;
        run.Bot.StartNow();
        for (var i = 0; i < 100 && !run.Bot.RequiresManualRestart; i++) run.Tick();
        Assert.True(run.Bot.RequiresManualRestart);
        var submissions = run.Game.ListingSubmissions;
        for (var i = 0; i < 100; i++) run.Tick(600);
        Assert.Equal(1, submissions);
        Assert.Equal(submissions, run.Game.ListingSubmissions);
    }

    [Fact]
    public void AListingThatAlwaysFailsIsDroppedInsteadOfBeingReopenedForever()
    {
        using var run = new Session();
        // Adjust Price never opens for this row, which sends the controller through
        // interface recovery. Recovery replays the whole pass from the bell, so
        // without a limit it reopens this same listing every retry, indefinitely.
        run.Game.AdjustPriceWorks = false;
        run.Game.Listings.Add(new(1, "Test Retainer", 3, 100, "Popoto Potage", 99, 5_000, true));
        run.Bot.StartNow();

        for (var i = 0; i < 4_000 && run.Bot.State != AutomationState.WaitingForScheduledRun; i++)
            run.Tick(2);

        // It gives up on the row and finishes the pass rather than cycling forever.
        Assert.Equal(AutomationState.WaitingForScheduledRun, run.Bot.State);
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.InRange(run.Game.ContextMenuOpens, 1, 6);
    }

    [Fact]
    public void ARowSetAsideAfterRepeatedFailuresIsTriedAgainOnceTheSkipLapses()
    {
        using var run = new Session();
        run.Game.AdjustPriceWorks = false;
        run.Game.Listings.Add(new(1, "Test Retainer", 3, 100, "Popoto Potage", 99, 5_000, true));
        run.Bot.StartNow();
        for (var i = 0; i < 4_000 && run.Bot.State != AutomationState.WaitingForScheduledRun; i++)
            run.Tick(2);
        Assert.Equal(AutomationState.WaitingForScheduledRun, run.Bot.State);
        var opensWhenSetAside = run.Game.ContextMenuOpens;

        // Scheduled passes inside the hour leave it alone...
        for (var i = 0; i < 20 * 30; i++) run.Tick(2);
        Assert.Equal(opensWhenSetAside, run.Game.ContextMenuOpens);
        // ...but it is not parked until someone presses Start again.
        for (var i = 0; i < 45 * 30; i++) run.Tick(2);
        Assert.True(run.Game.ContextMenuOpens > opensWhenSetAside);
        Assert.False(run.Bot.RequiresManualRestart);
    }

    [Fact]
    public void ANewListingInASlotThatWasSetAsideIsRepricedNormally()
    {
        using var run = new Session();
        run.Game.AdjustPriceWorks = false;
        run.Game.Listings.Add(new(1, "Test Retainer", 3, 100, "Popoto Potage", 99, 5_000, true));
        run.Bot.StartNow();
        for (var i = 0; i < 4_000 && run.Bot.State != AutomationState.WaitingForScheduledRun; i++)
            run.Tick(2);
        // The stack sold and the next listing landed in the same slot.
        run.Game.Listings[0] = new(1, "Test Retainer", 3, 200, "Caramel Popcorn", 99, 3_000, true);
        var opens = run.Game.ContextMenuOpens;
        for (var i = 0; i < 6 * 30; i++) run.Tick(2);
        Assert.True(run.Game.ContextMenuOpens > opens);
    }

    [Fact]
    public void ARareDyeAboveTheConsumableCeilingIsUndercutLikeAnyOtherListing()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 13114, "General-purpose Pure White Dye", 1, 1_500_000, false));
        run.Bot.StartNow();
        run.CompletePass();
        // The 1,000,000 gil ceiling is for the curated consumables. Applied here it
        // routed the dye into placeholder repair, which refused to undercut it.
        Assert.Equal(new[] { (13114u, (short)4, 1_499_998u) }, run.Game.Commits);
    }

    [Fact]
    public void ARareDyeThatIsAlreadyCheapestIsNotRewrittenToItsHistoryMedian()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.CompetitorOffset = 100_000;
        run.Game.HistoricalMedian = 900_000;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 13114, "General-purpose Pure White Dye", 1, 1_500_000, false));
        run.Bot.StartNow();
        run.CompletePass();
        // Already the cheapest listing, so nothing changes. Through placeholder
        // repair it was "fixed" to the 900,000 median: 600,000 gil given away.
        Assert.Empty(run.Game.Commits);
        Assert.Equal(1_500_000u, run.Game.Listings.Single().CurrentPrice);
    }

    [Fact]
    public void AListingTheMarketFellBelowGoesToBreakEvenAndStartsTheClock()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Config.Current.PerItemRules[200] = new PricingRule { CostBasis = 2_142, CostBasisUnits = 500 };
        run.Game.CompetitorOffset = -210;
        run.Game.HistoricalMedian = 2_400;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 200, "Test Stew", 50, 2_400, false));
        run.Bot.StartNow();
        run.CompletePass();
        // Held at 2,400 the stack never sold; at 2,256 it returns what it cost.
        Assert.Equal(new[] { (200u, (short)4, 2_256u) }, run.Game.Commits);
        Assert.True(run.Config.Current.BelowCostSince.ContainsKey("200:N"));
    }

    [Fact]
    public void StockAskingMoreThanTheMarketIsNotCountedAtItsAskingPrice()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Config.Current.PerItemRules[200] = new PricingRule { CostBasis = 2_142, CostBasisUnits = 500 };
        run.Game.CompetitorOffset = -210;
        run.Game.HistoricalMedian = 2_400;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 200, "Test Stew", 50, 2_400, false));
        run.Bot.StartNow();
        run.CompletePass();
        // It asks 2,256 to get its cost back, but a rival sells at 2,190.
        var value = run.Bot.PortfolioSnapshot();
        Assert.Equal(50UL * 2_256, value.GrossAskingValue);
        Assert.Equal(50UL * 2_190, value.EstimatedGrossValue);
    }

    [Fact]
    public void EveryPriceCheckLeavesARecordThatSaysWhy()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 200, "Test Stew", 50, 2_400, false));
        run.Bot.StartNow();
        run.CompletePass();
        var changed = Assert.Single(run.Bot.PriceChecks);
        Assert.Equal(("Changed", 2_400u, 2_398u, 2_399u, 50u), (changed.Outcome, changed.Before, changed.After, changed.LowestRival, changed.Quantity));
        Assert.Contains("1 gil under the cheapest rival", changed.Reason);

        // A rival far above: nothing to do, and it says so.
        run.Game.CompetitorOffset = 40;
        run.Tick(400);
        run.CompletePass();
        var checks = run.Bot.PriceChecks;
        Assert.Equal(2, checks.Count);
        Assert.Equal("Kept", checks[0].Outcome);
        Assert.Equal(checks[0].Before, checks[0].After);
        Assert.NotEmpty(checks[0].Reason);
        Assert.True(checks[0].At > checks[1].At);
    }

    [Fact]
    public void AfterADayBelowCostTheListingFollowsTheMarketWithinTheLossLimit()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Config.Current.PerItemRules[200] = new PricingRule { CostBasis = 2_142, CostBasisUnits = 500 };
        run.Config.Current.BelowCostSince["200:N"] = DateTimeOffset.UtcNow.AddHours(-25);
        run.Game.CompetitorOffset = -66;
        run.Game.HistoricalMedian = 2_400;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 200, "Test Stew", 50, 2_256, false));
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(new[] { (200u, (short)4, 2_189u) }, run.Game.Commits);
    }

    [Fact]
    public void AMarketBackAboveCostRaisesTheListingAndStopsTheClock()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Config.Current.PerItemRules[200] = new PricingRule { CostBasis = 2_142, CostBasisUnits = 500 };
        run.Config.Current.BelowCostSince["200:N"] = DateTimeOffset.UtcNow.AddHours(-3);
        run.Game.CompetitorOffset = 344;
        run.Game.HistoricalMedian = 2_400;
        run.Game.NqMedian = 2_400;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 200, "Test Stew", 50, 2_256, false));
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(new[] { (200u, (short)4, 2_599u) }, run.Game.Commits);
        Assert.Empty(run.Config.Current.BelowCostSince);
    }

    [Fact]
    public void TheClockOfStockThatIsNoLongerOnSaleStops()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Config.Current.PerItemRules[200] = new PricingRule { CostBasis = 2_142, CostBasisUnits = 500 };
        // All of 300 has sold but the units kept back, so its position never closed.
        run.Config.Current.PerItemRules[300] = new PricingRule { CostBasis = 2_000, CostBasisUnits = 71 };
        foreach (var key in new[] { "200:N", "200:H", "300:H" })
            run.Config.Current.BelowCostSince[key] = DateTimeOffset.UtcNow.AddHours(-3);
        run.Game.CompetitorOffset = -210;
        run.Game.HistoricalMedian = 2_400;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 200, "Test Stew", 50, 2_400, false));
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(["200:N"], run.Config.Current.BelowCostSince.Keys);
    }

    [Fact]
    public void ACheapListingIsRaisedToJustUnderTheCheapestCompetitor()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.CompetitorOffset = 402;
        run.Game.HistoricalMedian = 2_400;
        run.Game.NqMedian = 2_400;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 200, "Test Stew", 50, 2_098, false));
        run.Bot.StartNow();
        run.CompletePass();
        // 19 stacks of Potage sat at 2,098 while the next seller asked far more.
        Assert.Equal(new[] { (200u, (short)4, 2_499u) }, run.Game.Commits);
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public void NoItemIsListedPastItsShareOfTheRetainers(int alreadyListed, bool allowed)
    {
        using var run = new Session();
        for (short slot = 0; slot < alreadyListed; slot++)
            run.Game.Listings.Add(new(1, "Test Retainer", slot, 300, "Test Stew", 50, 2_000, false));
        run.Game.QueuedListingItem = 300;
        run.Bot.StartNow();
        for (var i = 0; i < 100 && run.Game.ListingCapAnswers.Count == 0; i++)
            run.Tick();
        // Nine of sixty slots is the most one item gets, unless a visit for that fills slots nothing else can.
        Assert.Equal(allowed, run.Game.ListingCapAnswers.First());
    }

    [Fact]
    public void ADismissedRetainersListingsStopCountingOnceEveryOtherWasSeen()
    {
        using var run = new Session();
        run.Config.Current.AllowAutomaticWrites = false;
        run.Game.LiveRepricing = true;
        run.Game.RetainerIds.Add(2);
        for (short slot = 0; slot < 9; slot++)
            run.Game.Listings.Add(new(2, "Second Retainer", slot, 300, "Test Stew", 50, 2_000, false));
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal((9, 2), (run.Bot.PortfolioSnapshot().Listings, run.Bot.PortfolioSnapshot().ExpectedRetainers));

        run.Game.Listings.RemoveAll(x => x.RetainerId == 2);
        run.Game.RetainerIds.Remove(2);
        run.Tick(400);
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal((0, 1), (run.Bot.PortfolioSnapshot().Listings, run.Bot.PortfolioSnapshot().ExpectedRetainers));

        // Its nine stacks no longer keep the item from being listed anywhere else.
        run.Game.QueuedListingItem = 300;
        run.Tick(400);
        run.Bot.StartNow();
        run.CompletePass();
        Assert.All(run.Game.ListingCapAnswers, Assert.True);
        Assert.NotEmpty(run.Game.ListingCapAnswers);
    }

    [Fact]
    public void ARetainerTheGameWillNotOpenKeepsCountingWhatItSells()
    {
        using var run = new Session();
        run.Config.Current.AllowAutomaticWrites = false;
        run.Game.LiveRepricing = true;
        run.Game.RetainerIds.Add(2);
        for (short slot = 0; slot < 9; slot++)
            run.Game.Listings.Add(new(2, "Second Retainer", slot, 300, "Test Stew", 50, 2_000, false));
        run.Bot.StartNow();
        run.CompletePass();

        run.Game.UnavailableRetainers.Add(2);
        run.Tick(400);
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal((9, 2), (run.Bot.PortfolioSnapshot().Listings, run.Bot.PortfolioSnapshot().ExpectedRetainers));
        // Only the slots of the one that opens can be filled.
        Assert.Equal((0, 20), run.Bot.SaleSlots);
    }

    [Fact]
    public void APaidRetainerThatRanOutIsNoLongerCounted()
    {
        using var run = new Session();
        run.Config.Current.AllowAutomaticWrites = false;
        run.Game.LiveRepricing = true;
        run.Game.RetainerIds.Add(2);
        run.Game.Listings.Add(new(1, "Test Retainer", 0, 100, "Test Potage", 99, 5_000, true));
        for (short slot = 0; slot < 9; slot++)
            run.Game.Listings.Add(new(2, "Second Retainer", slot, 300, "Test Stew", 50, 2_000, false));
        run.Bot.StartNow();
        run.CompletePass(200);
        Assert.Equal((10, 40), run.Bot.SaleSlots);

        // The service that paid for the second one ends. The game still lists it, greyed out
        // and with nothing for sale: its stacks are back in its own bags, out of reach.
        run.Game.Listings.RemoveAll(x => x.RetainerId == 2);
        run.Game.UnavailableRetainers.Add(2);
        run.Game.LockedRetainers.Add(2);
        run.Tick(400);
        run.Bot.StartNow();
        run.CompletePass(200);
        var seen = run.Bot.PortfolioSnapshot();
        Assert.Equal((1, 20), run.Bot.SaleSlots);
        Assert.Equal((1, 1, 1), (seen.Listings, seen.ExpectedRetainers, seen.Retainers.Count));
        Assert.DoesNotContain(run.Bot.KnownListings, x => x.RetainerId == 2);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("RETAINERS: 1 that can no longer be opened, with 9 old listing(s)"));

        // Its nine old stacks no longer use up the most listings the item may have.
        run.Game.QueuedListingItem = 300;
        run.Tick(400);
        run.Bot.StartNow();
        run.CompletePass(200);
        Assert.NotEmpty(run.Game.ListingCapAnswers);
        Assert.All(run.Game.ListingCapAnswers, Assert.True);
        // Said once, not at every check from then on.
        Assert.Single(run.Log.Messages, x => x.StartsWith("RETAINERS:"));

        // Paid for again, it counts again.
        run.Game.UnavailableRetainers.Clear();
        run.Game.LockedRetainers.Clear();
        run.Tick(400);
        run.Bot.StartNow();
        run.CompletePass(200);
        Assert.Equal((1, 40), run.Bot.SaleSlots);
    }

    [Fact]
    public void AnotherCharacterIsNotShownTheSaleSlotsOfTheLastOne()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SmartUndercutBot-SaleSlots-" + Guid.NewGuid());
        try
        {
            using var run = new Session(directory);
            PrepareValuedStock(run);
            run.Game.RetainerIds.Add(2);
            run.Bot.StartNow();
            run.CompletePass(200);
            Assert.Equal((1, 40), run.Bot.SaleSlots);

            run.Game.CharacterId = 456;
            run.Game.InventoryReady = false;
            Assert.Equal(0, run.Bot.PortfolioSnapshot().Listings);
            Assert.Equal((0, 0), run.Bot.SaleSlots);

            // Back on the first one, what its last check left behind counts until the next.
            run.Game.CharacterId = 123;
            Assert.Equal(1, run.Bot.PortfolioSnapshot().Listings);
            Assert.Equal((1, 40), run.Bot.SaleSlots);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ALockedRetainerIsOnlyForgottenOnceEveryOtherWasSeen()
    {
        using var run = new Session();
        run.Config.Current.AllowAutomaticWrites = false;
        run.Game.LiveRepricing = true;
        run.Game.RetainerIds.Add(2);
        for (short slot = 0; slot < 9; slot++)
            run.Game.Listings.Add(new(2, "Second Retainer", slot, 300, "Test Stew", 50, 2_000, false));
        run.Bot.StartNow();
        run.CompletePass();

        // One retainer at a time says nothing about the others.
        run.Config.Current.ProcessAllRetainers = false;
        run.Game.UnavailableRetainers.Add(2);
        run.Game.LockedRetainers.Add(2);
        run.Tick(400);
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(9, run.Bot.PortfolioSnapshot().Listings);
    }

    [Fact]
    public void AHealthyListingIsStillOpenedNormally()
    {
        using var run = new Session();
        run.Game.Listings.Add(new(1, "Test Retainer", 3, 100, "Popoto Potage", 99, 5_000, true));
        run.Bot.StartNow();
        for (var i = 0; i < 200 && run.Game.ContextMenuOpens == 0; i++)
            run.Tick(2);
        Assert.Equal(1, run.Game.ContextMenuOpens);
    }

    [Fact]
    public void UnmappedWrappedDyeUsesTheReplyItemAndWritesOnlyTheMatchingSlot()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.Listings.AddRange([
            new(1, "Test Retainer", 2, 41760, "Savage Might Materia XI", 1, 9000, false),
            new(1, "Test Retainer", 7, 13721, "General-purpose Metallic Sky Blue Dye", 5, 6598, false),
        ]);
        // Visible order is the reverse of inventory order; the name becomes
        // available only after Compare Prices, with the wrap in the screenshot.
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(new[] { 0u, 0u }, run.Game.RequestedItems);
        Assert.Equal(new[] { (13721u, (short)7, 6596u), (41760u, (short)2, 8998u) }, run.Game.Commits);
        Assert.Equal(6596u, run.Game.Listings.Single(x => x.ItemId == 13721).CurrentPrice);
    }

    [Fact]
    public void DroppedSelectionIsRetriedOnceAfterTheFreshBellSettles()
    {
        using var run = new Session();
        run.Game.DropSelections = 1;
        run.Bot.StartNow();
        run.Tick();
        Assert.Equal(0, run.Game.Selections);
        run.Tick();
        Assert.Equal(1, run.Game.Selections);
        run.Tick(4);
        Assert.Equal(1, run.Game.Selections);
        run.Tick(1);
        Assert.Equal(2, run.Game.Selections);
        run.CompletePass();
        Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
        Assert.False(run.Bot.RequiresManualRestart);
    }

    [Fact]
    public void AMenuThatDisappearsAfterSelectionReopensTheNearbyBellAndFinishes()
    {
        using var run = new Session();
        run.Game.DropSelections = 1;
        run.Game.CloseBellWhenSelectionDrops = true;
        run.Game.CanReopenBell = true;
        run.Bot.StartNow(); run.Tick(); run.Tick();
        run.Tick(21);
        Assert.Equal(AutomationState.RecoveringRetainerInterface, run.Bot.State);
        run.Tick();
        Assert.Equal(1, run.Game.BellInteractions);
        Assert.True(run.Game.BellOpen);
        for (var i = 0; i < 100 && run.Bot.State != AutomationState.WaitingForScheduledRun; i++) run.Tick();
        Assert.Equal(AutomationState.WaitingForScheduledRun, run.Bot.State);
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
        Assert.Equal(2, run.Game.Selections);
    }

    [Fact]
    public void RecoveryAcceptsAReadyBellEvenWhenTheNextFrameArrivesAfterTheDeadline()
    {
        using var run = new Session();
        run.Game.FailNextSelection = true;
        run.Bot.StartNow(); run.Tick(); run.Tick();
        run.Tick(61);
        Assert.Equal(AutomationState.WaitingToRetryRetainers, run.Bot.State);
        Assert.True(run.Game.BellOpen);
        Assert.Equal(0, run.Game.BellCloses);
    }

    [Fact]
    public void ProlongedMenuOutageBacksOffThenRecoversWhenTheBellReturns()
    {
        using var run = new Session();
        run.Game.DropSelections = 1;
        run.Game.CloseBellWhenSelectionDrops = true;
        run.Bot.StartNow(); run.Tick(); run.Tick(); run.Tick(21);
        // Six hours with no usable bell. Recovery must not click every frame or
        // permanently latch after its fourth attempt.
        for (var i = 0; i < 6 * 60 * 60; i++) run.Tick(1);
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.Null(run.Bot.LastKnownFreeSaleSlots);
        Assert.InRange(run.Game.BellInteractions, 12, 900);
        var before = run.Game.BellInteractions;
        run.Game.CanReopenBell = true;
        for (var i = 0; i < 200 && run.Bot.State != AutomationState.WaitingForScheduledRun; i++) run.Tick(5);
        Assert.Equal(AutomationState.WaitingForScheduledRun, run.Bot.State);
        Assert.Equal(before + 1, run.Game.BellInteractions);
        Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
        Assert.Equal(0, run.Game.ListingSubmissions);
    }

    [Fact]
    public void AnUninitialisedVisibleBellIsReopenedInsteadOfSelected()
    {
        using var run = new Session();
        run.Game.BellReady = false;
        run.Game.CanReopenBell = true;
        run.Bot.StartNow(); run.Tick(31);
        Assert.Equal(AutomationState.RecoveringRetainerInterface, run.Bot.State);
        run.Tick(61);
        Assert.Equal(1, run.Game.BellCloses);
        Assert.Equal(0, run.Game.Selections);
        for (var i = 0; i < 100 && run.Bot.State != AutomationState.WaitingForScheduledRun; i++) run.Tick(2);
        Assert.Equal(AutomationState.WaitingForScheduledRun, run.Bot.State);
        Assert.Equal(1, run.Game.BellInteractions);
    }

    [Fact]
    public void DisablingAutomationDuringRecoveryPreventsAnotherBellInteraction()
    {
        using var run = new Session();
        run.Game.DropSelections = 1;
        run.Game.CloseBellWhenSelectionDrops = true;
        run.Bot.StartNow(); run.Tick(); run.Tick(); run.Tick(21);
        run.Config.Current.DisableStockAutomation();
        run.Game.CanReopenBell = true;
        for (var i = 0; i < 100; i++) run.Tick(30);
        Assert.Equal(0, run.Game.BellInteractions);
        Assert.Equal(AutomationState.Completed, run.Bot.State);
    }

    private static RetainerListing Stack(short slot, uint item, uint price, uint quantity = 5) =>
        new(1, "Test Retainer", slot, item, $"Dye {item}", quantity, price, false);

    [Fact]
    public void OlderStacksAreRepricedInThePassThatListsNewOnes()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        // Two stacks were up already. The bags add two more, and the game shows all four
        // in an order of its own.
        run.Game.Listings = [Stack(0, 10, 1_000), Stack(1, 20, 2_000)];
        run.Game.RefillSlots = new([Stack(2, 30, 3_000), Stack(3, 40, 4_000)]);
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(new[] { 10u, 20u, 30u, 40u }, run.Game.Commits.Select(x => x.Item).Order());
        Assert.All(run.Game.Commits, x => Assert.Equal(x.Item * 100 - 2, x.Price));
    }

    [Fact]
    public void AnIdenticalStackThatTookThePriceIsNotAFailedWrite()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.Listings = [Stack(0, 10, 1_000), Stack(1, 10, 1_000), Stack(2, 10, 1_000)];
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(new short[] { 0, 1, 2 }, run.Game.Commits.Select(x => x.Slot).Order());
        Assert.All(run.Game.Listings, x => Assert.Equal(998u, x.CurrentPrice));
        Assert.DoesNotContain(run.Log.Messages, x => x.Contains("server verification did not reach"));
        Assert.Equal(3, run.Log.Messages.Count(x => x.StartsWith("VERIFIED", StringComparison.Ordinal)));
    }

    [Fact]
    public void AListingTheGameRefusesIsSetAsideWithoutLosingItsNeighbour()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.Listings = [Stack(0, 10, 1_000), Stack(1, 20, 2_000)];
        run.Game.RefusedWrites = [10];
        run.Bot.StartNow();
        for (var pass = 0; pass < 4; pass++)
        {
            run.CompletePass();
            run.Tick(301);
        }
        Assert.Equal(2, run.Game.RefusedAttempts);
        Assert.Equal(4, run.Game.Commits.Count(x => x.Item == 20));
    }

    [Fact]
    public void TheUpdateLimitStopsWritingButNotTheSession()
    {
        using var run = new Session();
        run.Config.Current.MaximumUpdatesPerSession = 1;
        run.Game.LiveRepricing = true;
        run.Game.Listings = [Stack(0, 10, 1_000), Stack(1, 20, 2_000), Stack(2, 30, 3_000)];
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Single(run.Game.Commits);
        Assert.Equal(1, run.Log.Messages.Count(x => x.Contains("Reached the limit of 1 price update")));
        Assert.False(run.Bot.RequiresManualRestart);
        run.Tick(301);
        run.CompletePass();
        Assert.Equal(2, run.Game.Commits.Count);
    }

    [Fact]
    public void RowsOfTheSameItemShareOneBoardReadEvenWhenTheyAreMixed()
    {
        using var run = new Session();
        run.Game.LiveRepricing = run.Game.EditorNamesTheRowAtOnce = true;
        run.Game.Listings = [Stack(0, 10, 1_000, 1), Stack(1, 20, 2_000, 1), Stack(2, 10, 1_000, 2), Stack(3, 20, 2_000, 2)];
        run.Game.BoardClock = () => run.Now;
        run.Bot.StartNow();
        for (var i = 0; i < 200 && run.Bot.State != AutomationState.WaitingForScheduledRun; i++) run.Tick(1);
        Assert.Equal(4, run.Game.Commits.Count);
        Assert.Equal(new[] { 10u, 20u }, run.Game.RequestedItems.Order());
        // The read is told whom to look for, so that a page full of our own does not end it.
        Assert.NotNull(run.Game.IsRival);
        Assert.False(run.Game.IsRival(new(900, 5, false, "Test Retainer", 1, 1)));
        Assert.True(run.Game.IsRival(new(900, 5, false, "Somebody", 99, 2)));
    }

    [Fact]
    public void AListThatCannotBeReadOnceIsReadAgainAndItsStacksStillPriced()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.Listings = [Stack(0, 10, 1_000)];
        run.Game.FailingReads = 1;
        run.Bot.StartNow();
        run.CompletePass();
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.Contains(run.Log.Messages, x => x.Contains("UNATTENDED RECOVERY"));
        Assert.Single(run.Game.Commits);

        // With recovery switched off, the same error waits for the player.
        run.Config.Current.UnattendedRecoveryEnabled = false;
        run.Game.FailingReads = 1;
        run.Tick(301);
        for (var i = 0; i < 40 && run.Bot.State != AutomationState.Faulted; i++) run.Tick();
        Assert.Equal(AutomationState.Faulted, run.Bot.State);
        Assert.True(run.Bot.RequiresManualRestart);
        for (var i = 0; i < 200; i++) run.Tick(60);
        Assert.Equal(AutomationState.Faulted, run.Bot.State);
    }

    [Fact]
    public void AFreeSlotIsWorthMoreUnderAnItemThatIsNotUpYet()
    {
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Game.Listings = [Stack(0, 10, 1_000, 99), Stack(1, 10, 1_000, 99)];
        run.Bot.StartNow();
        run.CompletePass();
        ProcurementLedgerEntry Queued(uint item, uint price, decimal perDay) =>
            new(item, $"Dye {item}", 99, 0, price, 99, false, OwnUnitsPerDay: perDay);
        // Both sell 99 a day. Item 10 has two days of sales listed ahead of a third stack.
        var another = run.Game.WorthOfListing!(Queued(10, 1_000, 99m), 99);
        var first = run.Game.WorthOfListing!(Queued(20, 500, 99m), 99);
        Assert.Equal(new(33_000m), another);
        Assert.Equal(new(49_500m), first);
    }

    [Fact]
    public void ASteadyLineNeverHasTwoListingsUp()
    {
        using var run = new Session();
        run.Config.Current.ProcurementRules.Add(new() { ItemId = 10, ItemName = "Mount", Steady = true });
        run.Config.Current.ProcurementRules.Add(new() { ItemId = 20, ItemName = "Other Mount", Steady = true });
        run.Game.LiveRepricing = true;
        run.Game.Listings = [Stack(0, 10, 1_000, 1)];
        run.Bot.StartNow();
        run.CompletePass();
        ProcurementLedgerEntry Queued(uint item) => new(item, $"Mount {item}", 1, 0, 1_000, 1, false, OwnUnitsPerDay: 1m);
        Assert.Null(run.Game.WorthOfListing!(Queued(10), 1));
        Assert.Equal(new(decimal.MaxValue), run.Game.WorthOfListing!(Queued(20), 1));
    }

    [Fact]
    public void ASaleBringsTheNextCheckForwardButNeverStartsOneMidPass()
    {
        using var run = new Session();
        // Mid-pass a request is refused: a pass is already running.
        run.Bot.StartNow(); run.Tick();
        Assert.False(run.Bot.RequestEarlyCheck("Sold Popcorn x99."));
        run.CompletePass();
        var scheduled = run.Bot.Status.NextActionAt!.Value;
        Assert.True(run.Bot.RequestEarlyCheck("Sold Popcorn x99."));
        var early = run.Bot.Status.NextActionAt!.Value;
        Assert.True(early < scheduled);
        // A second sale inside the window does not keep pushing it around.
        Assert.False(run.Bot.RequestEarlyCheck("Sold Popcorn x50."));
        Assert.Equal(early, run.Bot.Status.NextActionAt!.Value);
        // The early check really starts a pass.
        run.Tick((int)AutomationController.EarlyCheckDelay.TotalSeconds + 1);
        Assert.NotEqual(AutomationState.WaitingForScheduledRun, run.Bot.State);
        // A stopped loop is never restarted by a sale.
        run.Bot.Halt("Stopped by user.");
        Assert.False(run.Bot.RequestEarlyCheck("Sold Popcorn x99."));
    }

    [Fact]
    public void AClosedBellIsReopenedOvernightInsteadOfEndingScheduledRuns()
    {
        // The reported overnight failure: the retainer list closed between two
        // checks, the loop halted, and nothing ran again until morning.
        using var run = new Session();
        run.Bot.StartNow();
        run.CompletePass();
        run.Game.BellOpen = false;
        run.Game.CanReopenBell = true;
        run.Tick();
        Assert.Equal(AutomationState.RecoveringRetainerInterface, run.Bot.State);
        Assert.False(run.Bot.RequiresManualRestart);
        var passes = run.Game.CompletedPasses;
        for (var i = 0; i < 60; i++) run.Tick(10);
        Assert.True(run.Game.BellInteractions > 0);
        Assert.True(run.Game.CompletedPasses > passes);
        Assert.False(run.Bot.RequiresManualRestart);
        // A pass that finished clears the recovery count again.
        Assert.Equal(0, run.Bot.UnattendedRecoveries);
    }

    [Fact]
    public void WithUnattendedRecoveryOffAClosedBellStillStopsScheduledRuns()
    {
        using var run = new Session();
        run.Config.Current.UnattendedRecoveryEnabled = false;
        run.Bot.StartNow();
        run.CompletePass();
        run.Game.BellOpen = false;
        run.Game.CanReopenBell = true;
        run.Tick();
        Assert.Equal(AutomationState.Halted, run.Bot.State);
        Assert.True(run.Bot.RequiresManualRestart);
        Assert.Equal(0, run.Game.BellInteractions);
    }

    [Fact]
    public void AnErrorDuringAPassIsRecoveredFromAndThePassRunsAgain()
    {
        using var run = new Session();
        run.Game.ThrowOnNextSellListOpen = true;
        run.Bot.StartNow();
        for (var i = 0; i < 20 && run.Bot.State != AutomationState.RecoveringRetainerInterface; i++) run.Tick();
        Assert.Equal(AutomationState.RecoveringRetainerInterface, run.Bot.State);
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.Contains("Recovering automatically (attempt 1 of 5)", run.Bot.Status.Detail);
        run.CompletePass();
        // The sell list opened twice: the attempt that failed and the one that worked.
        Assert.Equal(2, run.Game.SellListOpens);
        Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
        Assert.Equal(0, run.Bot.UnattendedRecoveries);
    }

    [Fact]
    public void AnErrorThrownEveryFrameDoesNotUseUpEveryAttemptAtOnce()
    {
        // A window that is not ready for a second or two throws on every frame.
        using var run = new Session();
        run.Game.ThrowOnEverySellListOpen = true;
        run.Bot.StartNow();
        for (var i = 0; i < 20 && run.Bot.UnattendedRecoveries == 0; i++) run.Tick();
        Assert.Equal(1, run.Bot.UnattendedRecoveries);
        // Sixty frames inside the same second: still one attempt, not five.
        for (var i = 0; i < 60; i++) run.Tick(0);
        Assert.Equal(1, run.Bot.UnattendedRecoveries);
        Assert.False(run.Bot.RequiresManualRestart);
        // It clears, and the pass then runs to the end.
        run.Game.ThrowOnEverySellListOpen = false;
        run.CompletePass();
        Assert.Equal(0, run.Bot.UnattendedRecoveries);
    }

    [Fact]
    public void AnErrorThatNeverClearsStillEndsInAStop()
    {
        using var run = new Session();
        run.Game.ThrowOnEverySellListOpen = true;
        run.Bot.StartNow();
        for (var i = 0; i < 2000 && !run.Bot.RequiresManualRestart; i++) run.Tick(10);
        Assert.True(run.Bot.RequiresManualRestart);
        Assert.Equal(AutomationState.Faulted, run.Bot.State);
        Assert.Equal(run.Config.Current.UnattendedRecoveryAttempts, run.Bot.UnattendedRecoveries);
        // The first attempt and one per recovery, and then no more.
        Assert.Equal(run.Config.Current.UnattendedRecoveryAttempts + 1, run.Game.SellListOpens);
        var opens = run.Game.SellListOpens;
        for (var i = 0; i < 100; i++) run.Tick(600);
        Assert.Equal(opens, run.Game.SellListOpens);
    }

    [Fact]
    public void AnUnconfirmedListingIsRetriedAFewTimesAndThenStops()
    {
        using var run = new Session();
        run.Game.UnverifiedListing = true;
        run.Bot.StartNow();
        for (var i = 0; i < 4000 && !run.Bot.RequiresManualRestart; i++) run.Tick(10);
        Assert.True(run.Bot.RequiresManualRestart);
        // One attempt, one more per recovery, never an unbounded stream of listings.
        Assert.Equal(run.Config.Current.UnattendedRecoveryAttempts + 1, run.Game.ListingSubmissions);
        var submissions = run.Game.ListingSubmissions;
        for (var i = 0; i < 100; i++) run.Tick(600);
        Assert.Equal(submissions, run.Game.ListingSubmissions);
    }

    [Fact]
    public void AnAbortedBagFillWaitsAndThenRunsAFullCheckInsteadOfStopping()
    {
        using var run = new Session();
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
        run.Game.UnverifiedListing = true;
        run.Bot.StartBagListingNow();
        run.CompletePass();
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.Equal(1, run.Game.ListingSubmissions);
        Assert.Contains("Bag filling stopped safely", run.Bot.Status.Detail);
        // Unknown until a full check counts the slots, so no fill starts straight away.
        Assert.Null(run.Bot.LastKnownFreeSaleSlots);
        run.Game.UnverifiedListing = false;
        for (var i = 0; i < 40 && run.Bot.LastKnownFreeSaleSlots is null; i++) run.Tick(30);
        Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
        Assert.False(run.Bot.RequiresManualRestart);
    }

    [Fact]
    public void BagFillsThatKeepFailingStopEvenWhenFullChecksSucceedInBetween()
    {
        using var run = new Session();
        var attempts = run.Config.Current.UnattendedRecoveryAttempts;
        run.Bot.StartNow();
        run.CompletePass();
        for (var round = 0; round < 20 && !run.Bot.RequiresManualRestart; round++)
        {
            run.Game.UnverifiedListing = true;
            run.Bot.StartBagListingNow();
            for (var i = 0; i < 100 && run.Bot.IsActive; i++) run.Tick();
            if (run.Bot.RequiresManualRestart) break;
            // The full check in between succeeds, and must not reset the count. On
            // odd rounds it is the restart shopping makes after a trip, which goes
            // through StartNow just as a scheduled check does not.
            run.Game.UnverifiedListing = false;
            if (round % 2 == 1) run.Bot.StartNow();
            for (var i = 0; i < 200 && run.Bot.LastKnownFreeSaleSlots is null; i++) run.Tick(30);
            Assert.Equal(20, run.Bot.LastKnownFreeSaleSlots);
        }
        Assert.True(run.Bot.RequiresManualRestart);
        Assert.Equal(attempts + 1, run.Game.ListingSubmissions);
    }

    [Fact]
    public void OnlyAStartTheUserPressedGivesTheAttemptsBack()
    {
        using var run = new Session();
        run.Game.ThrowOnEverySellListOpen = true;
        run.Bot.StartNow();
        for (var i = 0; i < 20 && run.Bot.UnattendedRecoveries == 0; i++) run.Tick();
        Assert.Equal(1, run.Bot.UnattendedRecoveries);
        run.Bot.ResetRecoveryBudget();
        Assert.Equal(0, run.Bot.UnattendedRecoveries);
    }

    [Fact]
    public void AnUnconfirmedListingIsCountedAsListedSoItCannotGoUpTwice()
    {
        // Five were bought for resale. One listing goes unconfirmed: if it did land,
        // listing five more would take stock that was never meant for sale.
        using var run = new Session();
        run.Ledger.RecordPurchase(new ProcurementOrder(1, "Test Dye", 1, 2, "Cactuar", 2, 500, 5, false,
            1_000, 1_000, 2_500, 5), 1);
        Assert.Equal(5u, Assert.Single(run.Ledger.Snapshot()).PendingQuantity);
        run.Game.UnverifiedListing = true;
        run.Bot.StartNow();
        for (var i = 0; i < 400 && run.Bot.UnattendedRecoveries == 0; i++) run.Tick();
        Assert.Equal(1, run.Bot.UnattendedRecoveries);
        Assert.Equal(1, run.Game.ListingSubmissions);
        Assert.Equal(4u, Assert.Single(run.Ledger.Snapshot()).PendingQuantity);
        Assert.Contains(run.Log.Messages, x => x.Contains("counted as listed"));
    }

    [Fact]
    public void AnErrorBeforeAListingIsConfirmedCountsItAsListedToo()
    {
        // The recovery that follows looks at everything afresh, but nothing told it that
        // this stack may already be up.
        using var run = new Session();
        run.Ledger.RecordPurchase(new ProcurementOrder(1, "Test Dye", 1, 2, "Cactuar", 2, 500, 5, false,
            1_000, 1_000, 2_500, 5), 1);
        run.Game.UnverifiedListing = run.Game.ThrowOnNextVerification = true;
        run.Bot.StartNow();
        for (var i = 0; i < 400 && run.Bot.UnattendedRecoveries == 0; i++) run.Tick();
        Assert.Equal((1, 1), (run.Bot.UnattendedRecoveries, run.Game.ListingSubmissions));
        Assert.Equal(4u, Assert.Single(run.Ledger.Snapshot()).PendingQuantity);
        Assert.Contains(run.Log.Messages, x => x.Contains("counted as listed"));
    }

    [Fact]
    public void WithRecoveryOffAnUnconfirmedListingLeavesTheLedgerAsItWas()
    {
        using var run = new Session();
        run.Config.Current.UnattendedRecoveryEnabled = false;
        run.Ledger.RecordPurchase(new ProcurementOrder(1, "Test Dye", 1, 2, "Cactuar", 2, 500, 5, false,
            1_000, 1_000, 2_500, 5), 1);
        run.Game.UnverifiedListing = true;
        run.Bot.StartNow();
        for (var i = 0; i < 400 && !run.Bot.RequiresManualRestart; i++) run.Tick();
        Assert.True(run.Bot.RequiresManualRestart);
        Assert.Equal(5u, Assert.Single(run.Ledger.Snapshot()).PendingQuantity);
    }

    [Fact]
    public void ADeliberateStopIsNeverUndoneByRecovery()
    {
        using var run = new Session();
        run.Bot.StartNow();
        run.CompletePass();
        run.Bot.Halt();
        run.Game.BellOpen = false;
        run.Game.CanReopenBell = true;
        for (var i = 0; i < 100; i++) run.Tick(600);
        Assert.Equal(AutomationState.Halted, run.Bot.State);
        Assert.True(run.Bot.RequiresManualRestart);
        Assert.Equal(0, run.Game.BellInteractions);
    }

    [Fact]
    public void ReachingTheUpdateLimitReturnsToTheBellAndKeepsTheSchedule()
    {
        // Completing at the limit left the sell list open with nothing scheduled.
        using var run = new Session();
        run.Game.LiveRepricing = true;
        run.Config.Current.MaximumUpdatesPerSession = 1;
        run.Config.Current.PerItemRules[200] = new PricingRule { CostBasis = 2_142, CostBasisUnits = 500 };
        run.Config.Current.PerItemRules[201] = new PricingRule { CostBasis = 2_142, CostBasisUnits = 500 };
        run.Game.CompetitorOffset = -210;
        run.Game.HistoricalMedian = 2_400;
        run.Game.Listings.Add(new(1, "Test Retainer", 4, 200, "Test Stew", 50, 2_400, false));
        run.Game.Listings.Add(new(1, "Test Retainer", 5, 201, "Test Soup", 50, 2_400, false));
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Single(run.Game.Commits);
        Assert.False(run.Bot.RequiresManualRestart);
        Assert.Contains("session limit", run.Bot.Status.Detail);
        // And the next scheduled check does run.
        var passes = run.Game.CompletedPasses;
        for (var i = 0; i < 60 && run.Game.CompletedPasses == passes; i++) run.Tick(30);
        Assert.True(run.Game.CompletedPasses > passes);
    }

    [Fact]
    public void SaleSlotCapacityFollowsTheNumberOfRetainers()
    {
        using var run = new Session();
        Assert.Null(run.Bot.LastKnownSaleSlotCapacity);
        run.Game.RetainerIds = [1, 2, 3, 4];
        run.Bot.StartNow();
        run.CompletePass();
        Assert.Equal(80, run.Bot.LastKnownSaleSlotCapacity);
        Assert.Equal(80, run.Bot.LastKnownFreeSaleSlots);
    }

    internal sealed class Session : IDisposable
    {
        public Game Game { get; } = new();
        public AutomationController Bot { get; }
        public ConfigurationService Config { get; } = new();
        public ProcurementLedger Ledger { get; } = new();
        public AutomationLog Log { get; } = new();
        public TradeLedgerService? Books { get; }
        private readonly Clock clock = new();
        public DateTimeOffset Now => clock.GetUtcNow();
        public Session(string? cacheDirectory = null, string? ledgerDirectory = null)
        {
            if (ledgerDirectory is not null)
                Books = new(ledgerDirectory, () => Game.CharacterId, Log, clock);
            var config = Config;
            config.Current.EnableStockAutomation();
            config.Current.RepeatMinimumMinutes = config.Current.RepeatMaximumMinutes = 5;
            Bot = new(Game, Game, Game, new PricingStrategyService(), new PortfolioValuationService(),
                config, Ledger, Log, clock,
                cacheDirectory is null ? null : new PortfolioCacheService(cacheDirectory, () => Game.CharacterId, new AutomationLog()),
                Books);
        }
        public void Tick(int seconds = 2) { clock.Advance(seconds); Game.Tick(); }
        public void CompletePass(int ticks = 100)
        {
            for (var i = 0; i < ticks && Bot.State != AutomationState.WaitingForScheduledRun; i++) Tick();
            Assert.Equal(AutomationState.WaitingForScheduledRun, Bot.State);
        }
        public void Dispose() => Bot.Dispose();
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(int seconds) => now = now.AddSeconds(seconds);
    }

    internal sealed class Game : FakeRetainerService, IFramework, IMarketDataService
    {
        public event Action<IFramework>? Update;
        public void Tick() => Update?.Invoke(this);
        public bool BellOpen = true;
        private bool menuOpen;
        private bool sellOpen;
        public bool FailNextSelection;
        public int DropSelections;
        public bool CloseBellWhenSelectionDrops;
        public bool BellReady = true;
        public bool CanReopenBell;
        public int Selections;
        public int BellInteractions;
        public int BellCloses;
        public bool RetainerDataReady = true;
        public bool UnverifiedListing;
        public ulong CharacterId = 123;
        public uint PlayerWallet;
        public Dictionary<ulong, uint> RetainerWallets = [];
        public bool InventoryReady = true;
        public bool SellInventoryReady = true;
        public List<ulong> RetainerIds = [1];
        private int selectedRetainer;
        public int CompletedPasses;
        public int ListingSubmissions;
        public override bool IsRetainerListOpen => BellOpen;
        public override bool IsRetainerListReady => BellOpen && BellReady && RetainerDataReady;
        public override bool TryReopenRetainerList()
        {
            BellInteractions++;
            if (!CanReopenBell) return false;
            BellOpen = BellReady = true;
            return true;
        }
        public override void CloseRetainerList() { BellCloses++; BellOpen = false; }
        public override bool IsRetainerMenuOpen => menuOpen;
        public override bool IsSellListOpen => sellOpen;
        // Still the player's, but the game does not let anyone open them at the bell.
        public HashSet<ulong> UnavailableRetainers = [];
        // Of those, the ones the game shows with nothing for sale.
        public HashSet<ulong> LockedRetainers = [];
        public override IReadOnlySet<ulong> LockedRetainerIds => LockedRetainers;
        public override IReadOnlyList<int> AvailableRetainerIndices => RetainerDataReady
            ? Enumerable.Range(0, RetainerIds.Count).Where(x => !UnavailableRetainers.Contains(RetainerIds[x])).ToArray() : [];
        public override IReadOnlySet<ulong> OwnedRetainerIds => RetainerIds.ToHashSet();
        public override ulong ActiveRetainerId => RetainerIds[selectedRetainer];
        public override string ActiveRetainerName => ActiveRetainerId == 1 ? "Test Retainer" : "Second Retainer";
        public override uint PlayerGil => PlayerWallet;
        public override uint ActiveRetainerGil => RetainerWallets.GetValueOrDefault(ActiveRetainerId);
        public override bool IsPlayerInventoryReady => InventoryReady;
        public Dictionary<ulong, uint> RetainerTowns = [];
        public override uint ActiveRetainerTown => RetainerTowns.GetValueOrDefault(ActiveRetainerId);
        private bool bankOpen;
        public override bool IsBankOpen => bankOpen;
        public override bool SelectEntrustGil(out string message)
        { message = string.Empty; menuOpen = false; return bankOpen = true; }
        public override bool SetWithdrawAllRetainerGil(out uint amount, out string message)
        { message = string.Empty; amount = ActiveRetainerGil; return true; }
        public override bool ConfirmGilWithdrawal()
        {
            PlayerWallet += ActiveRetainerGil;
            RetainerWallets[ActiveRetainerId] = 0;
            bankOpen = false;
            return menuOpen = true;
        }
        public override bool IsSellListInventoryReady => sellOpen && SellInventoryReady;
        public override bool SelectRetainer(int index)
        {
            Selections++;
            if (FailNextSelection) { FailNextSelection = false; return false; }
            if (DropSelections > 0)
            {
                DropSelections--;
                if (CloseBellWhenSelectionDrops) BellOpen = false;
                return true;
            }
            selectedRetainer = index;
            BellOpen = false; menuOpen = true; return true;
        }
        public bool ThrowOnNextSellListOpen;
        public bool ThrowOnEverySellListOpen;
        public int SellListOpens;
        public override bool SelectSellItems()
        {
            SellListOpens++;
            if (ThrowOnNextSellListOpen || ThrowOnEverySellListOpen)
            {
                ThrowOnNextSellListOpen = false;
                throw new InvalidOperationException("The retainer menu was not ready.");
            }
            menuOpen = false; sellOpen = true; return true;
        }
        public override bool CloseSellList() { sellOpen = false; menuOpen = true; return true; }
        public override bool CloseRetainerMenu() { menuOpen = false; BellOpen = true; CompletedPasses++; return true; }
        // An item queued for listing: each attempt records whether the cap allowed it.
        public uint QueuedListingItem;
        public List<bool> ListingCapAnswers = [];
        public Func<ProcurementLedgerEntry, uint, ListingWorth?>? WorthOfListing;
        public override bool TryAutoListPurchase(
            ProcurementLedger ledger, Func<ProcurementLedgerEntry, uint, ListingWorth?>? worthOfListing, out PendingAutoListing? pending)
        {
            WorthOfListing = worthOfListing;
            if (QueuedListingItem != 0 && worthOfListing is not null)
                ListingCapAnswers.Add(worthOfListing(new(QueuedListingItem, "Queued", 1, 0, 1_000, 1, false), 1) is not null);
            if (Bags.Count > 0)
                return ListFromBags(ledger, worthOfListing, out pending);
            if (RefillSlots.TryDequeue(out var refill))
            {
                Listings.Add(refill);
                pending = new(refill.ItemId, refill.ItemName, refill.Quantity, refill.CurrentPrice, refill.Slot, refill.IsHighQuality);
                return true;
            }
            pending = UnverifiedListing ? new(1, "Test Dye", 1, 1000, 0, false) : null;
            if (pending is not null) ListingSubmissions++;
            return pending is not null;
        }
        // What is in the player's bags. While there is anything, the plugin's own choice decides what goes up.
        public List<BagSlot> Bags = [];
        public Dictionary<uint, string> ItemNames = [];
        public override IReadOnlyList<BagListingCandidate> ReadBagListingCandidates() => Bags
            .Select(x => new BagListingCandidate(x.Type, x.Slot, x.ItemId, ItemNames[x.ItemId], x.Quantity, x.IsHighQuality, 999)).ToArray();
        private bool ListFromBags(ProcurementLedger ledger, Func<ProcurementLedgerEntry, uint, ListingWorth?>? worthOfListing, out PendingAutoListing? pending)
        {
            pending = null;
            var taken = ReadCurrentListings().Select(x => x.Slot).ToHashSet();
            var open = Enumerable.Range(0, 20).Select(x => (short)x).Where(x => !taken.Contains(x)).DefaultIfEmpty((short)-1).First();
            if (open < 0 || NextBagListing.Choose(Bags, ledger, worthOfListing) is not { } next)
                return false;
            Bags[Bags.IndexOf(next.From)] = next.From with { Quantity = next.From.Quantity - next.Quantity };
            Bags.RemoveAll(x => x.Quantity == 0);
            Listings.Add(new(ActiveRetainerId, ActiveRetainerName, open, next.Entry.ItemId, next.Entry.ItemName, next.Quantity,
                next.Entry.TargetSalePrice, next.Entry.IsHighQuality));
            pending = new(next.Entry.ItemId, next.Entry.ItemName, next.Quantity, next.Entry.TargetSalePrice, open, next.Entry.IsHighQuality);
            return true;
        }
        // Stacks the bags put into free slots as soon as a retainer is opened.
        public Queue<RetainerListing> RefillSlots = [];
        public bool ThrowOnNextVerification;
        public override bool VerifyAutoListing(PendingAutoListing pending)
        {
            if (!ThrowOnNextVerification)
                return !UnverifiedListing;
            ThrowOnNextVerification = false;
            throw new InvalidOperationException("The sell list was gone.");
        }
        public List<RetainerListing> Listings = [];
        public bool AdjustPriceWorks = true;
        public int ContextMenuOpens;
        private bool contextOpen;
        public bool LiveRepricing;
        private bool editorOpen;
        // The game can name the open row before any price arrived; the default is the slow case.
        public bool EditorNamesTheRowAtOnce;
        public Func<DateTimeOffset> BoardClock = () => DateTimeOffset.UtcNow;
        // Items whose price change the game turns down.
        public HashSet<uint> RefusedWrites = [];
        public int RefusedAttempts;
        // Unexpected failures of the game's memory, one per read of the listings.
        public int FailingReads;
        private int visibleIndex;
        private bool pricesReturned;
        private uint requestedItem;
        private TaskCompletionSource<MarketSnapshot>? request;
        public List<uint> RequestedItems = [];
        public List<(uint Item, short Slot, uint Price)> Commits = [];
        private RetainerListing Editor => ReadCurrentListings().Reverse().ElementAt(visibleIndex);
        public override bool IsPriceEditorOpen => editorOpen;
        public override bool IsContextMenuOpen => contextOpen;
        public override IReadOnlyList<RetainerListing> ReadCurrentListings()
        {
            if (FailingReads > 0 && sellOpen)
            {
                FailingReads--;
                throw new InvalidOperationException("Simulated unreadable game memory.");
            }
            return Listings.Where(x => x.RetainerId == ActiveRetainerId).OrderBy(x => x.Slot).ToArray();
        }
        public override bool OpenListingContextMenu(int index)
        {
            ContextMenuOpens++;
            visibleIndex = index;
            contextOpen = true;
            return true;
        }
        public override bool SelectAdjustPrice()
        {
            contextOpen = false;
            editorOpen = LiveRepricing && AdjustPriceWorks;
            pricesReturned = EditorNamesTheRowAtOnce;
            return AdjustPriceWorks;
        }
        public override void CloseContextMenu() => contextOpen = false;
        public override void CancelPriceEditor() => editorOpen = false;
        public override bool TryResolveOpenPriceEditor(uint id, IReadOnlySet<short> slots, out RetainerListing? listing)
        {
            listing = pricesReturned ? RetainerEditorMatcher.Resolve(ReadCurrentListings(), slots, id,
                Editor.ItemName.Replace("Blue Dye", "Blue\nDye"), Editor.Quantity, Editor.CurrentPrice, Editor.IsHighQuality) : null;
            return listing is not null;
        }
        public override bool IsOpenPriceEditorFor(RetainerListing listing, bool requirePriceMatch) =>
            editorOpen && listing.ItemId == Editor.ItemId && listing.Slot == Editor.Slot &&
            (!requirePriceMatch || listing.CurrentPrice == Editor.CurrentPrice);
        // Where the competitor sits relative to the open listing, and the sale
        // history median the reply carries (the listing's own price by default).
        public long CompetitorOffset = -1;
        public uint? HistoricalMedian;
        // What NQ alone sold for; null leaves a raise without a same-quality cap.
        public uint? NqMedian;
        public override bool RequestComparePrices()
        {
            pricesReturned = true;
            if (requestedItem != 0 && requestedItem != Editor.ItemId)
                request!.SetException(new TimeoutException("Wrong provisional inventory item filtered out the actual reply."));
            else request!.SetResult(new(Editor.ItemId, BoardClock(),
                [new((uint)(Editor.CurrentPrice + CompetitorOffset), 2, false, "Competitor", 99)],
                HistoricalMedian ?? Editor.CurrentPrice, HistoricalMedianNormalQuality: NqMedian));
            return true;
        }
        public override PriceUpdateResult CommitPrice(RetainerListing expected, uint price)
        {
            // The game changes the row that is open. The caller may only be wrong about
            // the slot, and only between stacks that are identical.
            var open = Editor;
            Assert.True(IsOpenPriceEditorFor(expected, true) || expected with { Slot = open.Slot } == open);
            if (RefusedWrites.Contains(open.ItemId))
            {
                RefusedAttempts++;
                return new(false, "Simulated refusal.");
            }
            Commits.Add((open.ItemId, open.Slot, price));
            var index = Listings.FindIndex(x => x.Slot == open.Slot && x.RetainerId == open.RetainerId);
            Listings[index] = open with { CurrentPrice = price };
            editorOpen = false;
            return new(true, "Simulated server accepted price.");
        }
        public override bool TryReadListing(short slot, out RetainerListing? listing)
        { listing = ReadCurrentListings().FirstOrDefault(x => x.Slot == slot); return listing is not null; }
        public Func<MarketListing, bool>? IsRival { get; private set; }
        public Task<MarketSnapshot> GetSnapshotAsync(uint id, Func<MarketListing, bool>? isRival, CancellationToken token)
        {
            IsRival = isRival;
            RequestedItems.Add(id);
            requestedItem = id;
            request = new();
            return request.Task;
        }
        public void ClearCache() { }
    }
}
