using SmartUndercutBot.Automation;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// A trip belongs to the character it was planned for. After a lost connection somebody
/// else may log in, with other gil, other bags and perhaps another home world.
/// </summary>
public sealed class AnotherCharacterTests
{
    [Fact]
    public void ATripEndsWhenAnotherCharacterLogsInAndNothingIsBoughtForThem()
    {
        using var run = new Route();
        run.Config.Current.EnableStockAutomation();
        run.Begin();
        LogInAs(run, 8, "Cactuar");
        for (var i = 0; i < 200; i++) run.Tick(5);

        Assert.Equal(0, run.Game.Purchases);
        Assert.True(run.Controller.RequiresManualRestart);
        Assert.Contains("Another character", run.Controller.Status.Detail);
        Assert.False(run.Game.BoardOpen);
    }

    [Fact]
    public void TheSameCharacterComingBackGoesOnWithTheTrip()
    {
        using var run = new Route();
        run.Game.AutomaticPurchaseConfirmation = true;
        run.Begin();
        LogInAs(run, run.Character, "Cactuar");
        for (var i = 0; i < 60 && run.Game.Purchases == 0; i++) run.Tick(2);
        Assert.Equal(1, run.Game.Purchases);
    }

    [Fact]
    public void WhatOneCharacterBoughtIsNeverListedFromTheBagsOfAnother()
    {
        using var run = new Route();
        run.Game.AutomaticPurchaseConfirmation = true;
        run.Begin();
        run.Game.World = "Cactuar";
        for (var i = 0; i < 60 && run.Ledger.PendingSaleSlots == 0; i++) run.Tick(2);
        Assert.Equal(99u, Assert.Single(run.Ledger.Snapshot()).PendingQuantity);

        LogInAs(run, 8, "Siren");
        Assert.Empty(run.Ledger.Snapshot());
    }

    [Fact]
    public void ATripCutOffThatWayIsNotSettledWithTheGilOfTheOther()
    {
        var directory = Directory.CreateTempSubdirectory("sub-character-").FullName;
        try
        {
            using var run = new Route(ledgerDirectory: directory);
            run.Begin();
            LogInAs(run, 8, "Siren", gil: 5_000);
            Assert.Empty(run.Books!.Books.Trips);

            LogInAs(run, 7, "Siren", gil: 1_000_000);
            var trip = Assert.Single(run.Books.Books.Trips);
            Assert.Equal(0UL, trip.OtherGil);
            Assert.NotNull(trip.EndedAt);
            // Waits for the save under way.
            run.Books.Dispose();
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WhatTheFirstOneLeftOpenOnlyDelaysShoppingAndSaysSo()
    {
        using var run = new Route();
        run.ReachPurchase();
        LogInAs(run, 8, "Siren");
        run.Controller.ResumeAutomatic();
        run.Controller.RunNow();
        Assert.False(run.Controller.IsActive);
        Assert.StartsWith("Another character's last purchase", run.Controller.Status.Detail);

        for (var i = 0; i < 16; i++) run.Tick(60);
        run.Controller.RunNow();
        Assert.True(run.Controller.IsActive);
    }

    [Fact]
    public void HomePricesAreReadAgainForAnotherCharacter()
    {
        using var run = new Route(priority: true);
        run.Game.AutomaticWorldArrival = true;
        run.Controller.RunNow();
        for (var i = 0; i < 500 && run.Controller.HomePricesUpdatedAt is null; i++) run.Tick(2);
        for (var i = 0; i < 500 && run.Controller.IsActive; i++) run.Tick(2);
        Assert.NotEmpty(run.Controller.HomeReferencePrices);

        LogInAs(run, 8, "Siren");
        Assert.Empty(run.Controller.HomeReferencePrices);
        Assert.Null(run.Controller.HomePricesUpdatedAt);
    }

    private static void LogInAs(Route run, ulong character, string world, uint? gil = null)
    {
        run.Game.IsLoaded = false;
        run.Tick(30);
        run.Character = character;
        run.Game.World = world;
        run.Game.Gil = gil ?? run.Game.Gil;
        run.Game.IsLoaded = true;
        run.Tick(1);
        // The plugin does this on every frame, after the controllers.
        run.Books?.Update(automationRunning: false);
    }
}
