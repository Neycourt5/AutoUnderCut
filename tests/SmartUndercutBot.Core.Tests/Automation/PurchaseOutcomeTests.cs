using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// A purchase request leaves the plugin a few seconds before the game confirms it.
/// Whatever interrupts those seconds, the purchase is never repeated and its cost is
/// never lost.
/// </summary>
public sealed class PurchaseOutcomeTests
{
    private const uint Cost = 1_000 * 99 + 4_950;

    [Fact]
    public void ADisconnectWhileAPurchaseIsPendingStaysStopped()
    {
        using var run = new Route();
        run.Config.Current.EnableStockAutomation();
        run.ReachPurchase();
        run.Game.IsLoaded = false;
        run.Tick(40);
        Assert.Contains("OUTCOME UNKNOWN", run.Controller.Status.Detail);
        Assert.True(run.Controller.RequiresManualRestart);

        run.Game.IsLoaded = run.Game.BellOpen = true;
        for (var i = 0; i < 20; i++) run.Tick(600);
        Assert.Equal(ProcurementState.Halted, run.Controller.State);
        Assert.Equal(1, run.Game.Purchases);
    }

    [Fact]
    public void AStackThatArrivesAfterAStopIsRecordedAtItsRealCost()
    {
        using var run = new Route();
        run.ReachPurchase();
        run.Controller.Halt();
        Arrive(run);
        run.Tick(1);

        Assert.Equal(1_050u, run.Config.Current.PerItemRules[1].CostBasis);
        Assert.Equal(99u, run.Config.Current.PerItemRules[1].CostBasisUnits);
        Assert.Equal(99u, run.Ledger.Snapshot().Single().PendingQuantity);
        Assert.Equal(ProcurementState.Halted, run.Controller.State);
        Assert.Equal(1, run.Game.Purchases);
    }

    [Fact]
    public void AStackThatArrivesAfterADisconnectIsRecordedButDoesNotRestartShopping()
    {
        using var run = new Route();
        run.Config.Current.EnableStockAutomation();
        run.ReachPurchase();
        run.Game.IsLoaded = false;
        run.Tick(40);
        Arrive(run);
        run.Game.IsLoaded = run.Game.BellOpen = true;
        run.Tick(1);

        Assert.Equal(1_050u, run.Config.Current.PerItemRules[1].CostBasis);
        Assert.Contains("did arrive", run.Controller.Status.Detail);
        run.Tick(3_600);
        Assert.True(run.Controller.RequiresManualRestart);
        Assert.Equal(1, run.Game.Purchases);
    }

    [Fact]
    public void StockMovedIntoTheBagsAfterAStopIsNotMistakenForThePurchase()
    {
        using var run = new Route();
        run.ReachPurchase();
        run.Controller.Halt();
        run.Game.Inventory += 99; // the same item from a retainer: no gil left the wallet
        for (var i = 0; i < 5; i++) run.Tick(60);

        Assert.False(run.Config.Current.PerItemRules.ContainsKey(1));
        Assert.Contains(run.Log.Messages, x => x.StartsWith("PURCHASE NOT CONFIRMED"));
    }

    [Fact]
    public void NothingNewIsBoughtUntilThePurchaseIsSettled()
    {
        using var run = new Route();
        run.ReachPurchase();
        run.Controller.Halt();
        run.Controller.ResumeAutomatic();
        run.Controller.RunNow();
        Assert.False(run.Controller.IsActive);
        Assert.Contains("last purchase", run.Controller.Status.Detail);

        run.Tick();
        run.Tick(121); // never arrived: reported, dropped, and shopping may start again
        run.Controller.RunNow();
        Assert.True(run.Controller.IsActive);
    }

    [Theory]
    [InlineData("nothing happened")]
    [InlineData("paid")]
    [InlineData("arrived")]
    public void LeavingTheWorldSettlesAPurchaseThatNeverWentThrough(string result)
    {
        // No answer can come any more, so only one the wallet or the bags still speak for is watched on.
        using var run = new Route();
        run.ReachPurchase();
        run.Controller.Halt();
        run.Tick(5);
        Assert.NotNull(run.Config.Current.UnconfirmedPurchase);
        run.Game.World = "Siren";
        if (result == "paid") run.Game.Gil -= Cost;
        if (result == "arrived") Arrive(run);
        run.Tick(1);
        Assert.Equal(result == "paid", run.Config.Current.UnconfirmedPurchase is not null);
        Assert.Equal(result == "arrived", run.Config.Current.PerItemRules.ContainsKey(1));
        run.Controller.RunNow();
        Assert.Equal(result != "paid", run.Controller.IsActive);
        Assert.Equal(1, run.Game.Purchases);
    }

    [Fact]
    public void AStackThatComesAfterItsListingWasSkippedStillCountsAndIsNotBoughtAgain()
    {
        using var run = new Route();
        run.ReachPurchase();
        run.Tick(31);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("PURCHASE NOT COMPLETED"));
        Assert.Equal(0u, run.Controller.Status.GilSpent);
        // The trip is still on that world when the answer comes after all.
        Arrive(run);
        run.Tick(2);

        Assert.Contains(run.Log.Messages, x => x.Contains("confirmed late"));
        Assert.Equal(Cost, run.Controller.Status.GilSpent);
        Assert.Equal((1_050u, 99u), (run.Config.Current.PerItemRules[1].CostBasis, run.Config.Current.PerItemRules[1].CostBasisUnits));
        Assert.Equal(99u, run.Ledger.Snapshot().Single().PendingQuantity);
        Assert.Null(run.Config.Current.UnconfirmedPurchase);
        for (var i = 0; i < 40; i++) run.Tick(5);
        Assert.Equal(1, run.Game.Purchases);
        Assert.DoesNotContain(run.Log.Messages, x => x.StartsWith("PURCHASE NOT CONFIRMED"));
    }

    [Fact]
    public void ALateStackIsNotTakenForTheNextPurchaseOnThatWorld()
    {
        // Three equal lots on the board. The first request goes unanswered and its stack comes
        // half a minute later than usual. With a second request open by then, that stack
        // counted as the second one, and the second one then came in with nobody expecting it.
        using var run = new Route();
        run.Game.ExtraBuyListings = 2;
        run.ReachPurchase();
        run.Tick(31);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("PURCHASE NOT COMPLETED"));
        for (var i = 0; i < 20; i++) run.Tick(2);
        Assert.Equal(1, run.Game.Purchases);
        Assert.Contains("before buying more here", run.Controller.Status.Detail);

        Arrive(run);
        for (var i = 0; i < 40 && run.Game.Purchases < 2; i++) run.Tick(2);
        Assert.Equal(2, run.Game.Purchases);
        Assert.Equal(Cost, run.Controller.Status.GilSpent);
        Arrive(run);
        run.Tick(1);

        Assert.Equal(2 * Cost, run.Controller.Status.GilSpent);
        Assert.Equal(198, run.Ledger.Snapshot().Sum(x => x.PendingQuantity));
        Assert.Equal((1_050u, 198u), (run.Config.Current.PerItemRules[1].CostBasis, run.Config.Current.PerItemRules[1].CostBasisUnits));
        Assert.Equal(2, run.Game.BoughtListingIds.Distinct().Count());
    }

    [Fact]
    public void AfterTwoMinutesWithoutAnAnswerTheNextLotOnThatWorldIsBought()
    {
        using var run = new Route();
        run.Game.ExtraBuyListings = 2;
        run.ReachPurchase();
        run.Tick(31);
        var skipped = run.Game.Clock.GetUtcNow();
        for (var i = 0; i < 400 && run.Game.Purchases < 2; i++) run.Tick(1);

        Assert.Equal(2, run.Game.Purchases);
        Assert.InRange((run.Game.Clock.GetUtcNow() - skipped).TotalSeconds, 115, 180);
        Assert.Equal(2, run.Game.BoughtListingIds.Distinct().Count());
        Assert.DoesNotContain(run.Log.Messages, x => x.StartsWith("PURCHASE NOT CONFIRMED"));
        Arrive(run);
        run.Tick(1);
        Assert.Equal(Cost, run.Controller.Status.GilSpent);
    }

    [Fact]
    public void AReloadRightAfterAPurchaseStillFindsIt()
    {
        using var run = new Route();
        run.ReachPurchase();
        run.Controller.Dispose();
        Assert.NotNull(run.Config.Current.UnconfirmedPurchase);
        Arrive(run);

        using var reloaded = Reload(run);
        run.Tick(5);
        Assert.Equal(1_050u, run.Config.Current.PerItemRules[1].CostBasis);
        Assert.Null(run.Config.Current.UnconfirmedPurchase);
        Assert.Equal(1, run.Game.Purchases);
        Assert.False(reloaded.IsActive);
    }

    [Fact]
    public void ACrashWhileAPurchaseIsOpenDoesNotLoseIt()
    {
        using var run = new Route();
        run.ReachPurchase();
        // The game is gone before anything else could be written.
        var onDisk = run.Config.SavedPurchase;
        Assert.Equal((1u, 99u), (onDisk!.ItemId, onDisk.Quantity));

        using var after = new Route();
        after.Game.World = "Cactuar";
        after.Controller.Dispose();
        after.Config.Current.UnconfirmedPurchase = onDisk;
        using var restarted = Reload(after);
        after.Tick(5);
        // Not settled yet, so a second crash would not lose it either.
        after.Config.Save();
        Assert.NotNull(after.Config.SavedPurchase);
        Arrive(after);
        after.Tick(5);
        Assert.Equal(1_050u, after.Config.Current.PerItemRules[1].CostBasis);
        Assert.Null(after.Config.SavedPurchase);
        Assert.Equal(0, after.Game.Purchases);
    }

    [Fact]
    public void APurchaseThatCouldNotBeNotedDownFirstIsNeverSent()
    {
        using var run = new Route();
        run.ReachListings();
        run.Config.SaveProblem = "There is not enough space on the disk.";
        run.Tick();
        Assert.Equal(0, run.Game.Purchases);
        // Nothing went out, so nothing is looked for or reported as lost.
        Assert.Null(run.Config.Current.UnconfirmedPurchase);
        Assert.Contains("settings file", run.Controller.ShoppingWaitReason);
        run.Config.SaveProblem = null;
        for (var i = 0; i < 5; i++) run.Tick(60);
        Assert.DoesNotContain(run.Log.Messages, x => x.StartsWith("PURCHASE NOT CONFIRMED"));
    }

    [Fact]
    public void AFullDiskDoesNotTurnAnArrivedStackIntoAnUnknownPurchase()
    {
        using var run = new Route();
        run.ReachPurchase();
        run.Config.SaveProblem = "There is not enough space on the disk.";
        Arrive(run);
        run.Tick();
        Assert.Equal(1_050u, run.Config.Current.PerItemRules[1].CostBasis);
        Assert.Equal(103_950u, run.Controller.Status.GilSpent);
        Assert.Null(run.Config.Current.UnconfirmedPurchase);
        Assert.DoesNotContain(run.Log.Messages, x => x.Contains("OUTCOME UNKNOWN"));
    }

    [Theory]
    [InlineData("confirmed")]
    [InlineData("refused")]
    [InlineData("rejected")]
    public void ASettledPurchaseIsNotLookedForAgain(string outcome)
    {
        using var run = new Route();
        if (outcome == "rejected") run.Game.RefusesPurchaseRequests = true;
        run.ReachPurchase();
        if (outcome == "confirmed") Arrive(run);
        if (outcome == "refused") run.Game.PurchaseError = 1;
        run.Tick();
        Assert.Null(run.Config.SavedPurchase);
        Assert.Equal(outcome == "confirmed", run.Config.Current.PerItemRules.ContainsKey(1));
    }

    [Fact]
    public void AnotherCharactersBagsNeverProveAPurchase()
    {
        using var run = new Route();
        run.Controller.Dispose();
        run.Config.Current.UnconfirmedPurchase = new()
        {
            ItemId = 1, ItemName = "Popcorn", IsHighQuality = true, Quantity = 99, UnitPrice = 1_000, BuyerTax = 4_950,
            GilBefore = run.Game.Gil, SubmittedAt = run.Game.Clock.GetUtcNow(), CharacterId = 7,
        };
        Arrive(run);
        using (Reload(run, character: 8))
        {
            run.Tick(5);
            Assert.False(run.Config.Current.PerItemRules.ContainsKey(1));
            Assert.NotNull(run.Config.Current.UnconfirmedPurchase);
        }
        // Back on the one that bought it.
        using (Reload(run))
        {
            run.Tick(5);
            Assert.Equal(1_050u, run.Config.Current.PerItemRules[1].CostBasis);
        }

        // Nobody comes back: after a quarter of an hour it is reported, and never counted.
        run.Config.Current.PerItemRules.Clear();
        run.Config.Current.UnconfirmedPurchase = new()
        {
            ItemId = 1, ItemName = "Popcorn", IsHighQuality = true, Quantity = 1, UnitPrice = 1, GilBefore = run.Game.Gil + 1,
            SubmittedAt = run.Game.Clock.GetUtcNow(), CharacterId = 7,
        };
        using var other = Reload(run, character: 8);
        run.Tick(16 * 60);
        Assert.False(run.Config.Current.PerItemRules.ContainsKey(1));
        Assert.Null(run.Config.SavedPurchase);
        Assert.Contains(run.Log.Messages, x => x.StartsWith("PURCHASE NOT CONFIRMED"));
    }

    [Fact]
    public void AnOldOpenPurchaseIsReportedRatherThanGuessedAt()
    {
        using var run = new Route();
        run.ReachPurchase();
        run.Controller.Dispose();
        Arrive(run);
        run.Tick(3_600);
        using var reloaded = Reload(run);
        run.Tick(5);

        Assert.False(run.Config.Current.PerItemRules.ContainsKey(1));
        Assert.Contains(run.Log.Messages, x => x.StartsWith("PURCHASE NOT CONFIRMED"));
    }

    [Theory]
    [InlineData("disabled")]
    [InlineData("sell off")]
    public void SwitchingALineOffKeepsTheCostOfTheStockStillInTheBags(string change)
    {
        using var run = new Route();
        run.Game.Inventory = 300;
        run.Config.Current.PerItemRules[1] = new() { CostBasis = 1_500, CostBasisUnits = 200, AcquisitionFloor = 1_579 };
        run.Config.Current.ProcurementRules.Add(new() { ItemId = 2, ItemName = "Something else" });
        var rule = run.Config.Current.ProcurementRules.Single(x => x.ItemId == 1);
        if (change == "disabled") rule.Enabled = false; else rule.LiquidateOnly = true;
        run.Controller.RunNow();

        Assert.Equal(1_500u, run.Config.Current.PerItemRules[1].CostBasis);
        Assert.Equal(200u, run.Config.Current.PerItemRules[1].CostBasisUnits);
    }

    [Fact]
    public void StockThatReallyLeftStillRetiresItsCost()
    {
        using var run = new Route();
        run.Config.Current.PerItemRules[1] = new() { CostBasis = 1_500, CostBasisUnits = 200 };
        run.Controller.RunNow();
        Assert.Equal(0u, run.Config.Current.PerItemRules[1].CostBasis);
    }

    [Fact]
    public void AnotherCharactersEmptyBagsDoNotClearTheTrackedCosts()
    {
        using var run = new Route();
        run.Config.Current.PerItemRules[1] = new() { CostBasis = 1_500, CostBasisUnits = 200 };
        run.Config.Current.PositionCostCharacter = 7;
        run.Controller.Dispose();
        using var other = Reload(run, character: 8);
        other.RunNow();
        Assert.Equal(1_500u, run.Config.Current.PerItemRules[1].CostBasis);
    }

    private static void Arrive(Route run)
    {
        run.Game.Inventory += 99;
        run.Game.Gil -= Cost;
    }

    private static ProcurementController Reload(Route run, ulong character = 7) => new(
        run.Game, run.Game, run.Game, run.Game, run.Game, new ProcurementPlannerService(), run.Game, run.Game,
        run.Game, run.Game, run.Ledger, run.Repricing, run.Config, run.Log, run.Game.Clock, characterId: () => character);
}
