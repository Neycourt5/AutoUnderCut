using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Services;
using Xunit;
using Game = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Game;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// Lifestream starts a visit from where the character stands when the crystal is close, and
/// teleports from anywhere else. Limsa's market boards are forty yalms away from it, so every
/// hop of a trip began with a teleport to a crystal in plain view.
/// </summary>
public sealed class AetheryteWalkTests
{
    private const float Board = 41;

    [Fact]
    public void EveryVisitBeginsAtTheCrystalWithoutATeleport()
    {
        using var trip = new Trip();
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal("Siren", trip.Run.Game.World);
        // Eight worlds and the way home, all begun within reach of the crystal.
        Assert.Equal(9, trip.Visits.Count);
        Assert.All(trip.Visits, x => Assert.InRange(x.Distance, 0f, 10f));
        // One order to walk each, to well within that reach, and six seconds on the way.
        Assert.Equal(9, trip.Run.Game.CrystalWalks);
        Assert.InRange(trip.Run.Game.CrystalTolerance, 3f, 9f);
        Assert.All(trip.Visits, x => Assert.InRange(x.Waited.TotalSeconds, 5, 10));
        Assert.Equal(9, trip.Run.Log.Messages.Count(x => x.StartsWith("Walked to the aetheryte in ")));
    }

    [Theory]
    [InlineData(5f)] // Close enough already.
    [InlineData(10f)]
    [InlineData(75.1f)] // So far that a teleport is as quick.
    [InlineData(400f)]
    [InlineData(null)] // A place without one, such as an inn room.
    public void WithoutAWalkWorthTakingTheVisitBeginsAtOnce(float? distance)
    {
        using var trip = new Trip { Start = distance };
        trip.Go();

        Assert.Equal(9, trip.Visits.Count);
        Assert.Equal(0, trip.Run.Game.CrystalWalks);
        Assert.All(trip.Visits, x => Assert.InRange(x.Waited.TotalSeconds, 0, 3));
    }

    [Fact]
    public void WhenTheWayIsBlockedLifestreamTeleportsAndTheTripStopsTrying()
    {
        using var trip = new Trip { Speed = 0 };
        trip.Go();

        Assert.Equal(ProcurementState.Completed, trip.Run.Controller.State);
        Assert.Equal(9, trip.Visits.Count);
        // Twenty seconds each for the first two, and no more of it for the rest of the trip.
        Assert.All(trip.Visits.Take(2), x => Assert.InRange(x.Waited.TotalSeconds, 20, 24));
        Assert.All(trip.Visits.Skip(2), x => Assert.InRange(x.Waited.TotalSeconds, 0, 3));
        Assert.Equal(2, trip.Run.Log.Messages.Count(x => x.StartsWith("The walk to the aetheryte did not get there")));
        // The character does not go on walking while Lifestream takes over.
        Assert.All(trip.Visits, x => Assert.False(x.StillWalking));

        // The next trip gives it another try.
        var walks = trip.Run.Game.CrystalWalks;
        trip.Speed = 6;
        trip.Run.Tick(7 * 3_600);
        trip.Go();
        Assert.Equal(18, trip.Visits.Count);
        Assert.Equal(walks + 9, trip.Run.Game.CrystalWalks);
    }

    [Fact]
    public void ASingleFailureDoesNotStopTheWalks()
    {
        using var trip = new Trip();
        // Every other time something is in the way.
        trip.BeforeEachStep = () => trip.Speed = trip.Visits.Count % 2 == 0 ? 6 : 0;
        trip.Go();

        Assert.Equal(9, trip.Visits.Count);
        Assert.Equal(5, trip.Visits.Count(x => x.Distance <= 10));
        Assert.Equal(4, trip.Run.Log.Messages.Count(x => x.StartsWith("The walk to the aetheryte did not get there")));
    }

    [Fact]
    public void AWalkThatVnavmeshRefusesIsAskedForOnceASecondAndThenGivenUp()
    {
        using var trip = new Trip();
        trip.Run.Game.WalkToCrystal = () => false;
        trip.Go();

        Assert.Equal(9, trip.Visits.Count);
        Assert.InRange(trip.Run.Game.CrystalWalks, 30, 42);
        Assert.All(trip.Visits.Skip(2), x => Assert.InRange(x.Waited.TotalSeconds, 0, 3));
    }

    [Fact]
    public void WithoutVnavmeshLifestreamTeleports()
    {
        using var trip = new Trip();
        // It was there when the trip left, and is being updated since.
        trip.BeforeEachStep = () => { if (trip.Visits.Count == 1 && trip.Run.Game.BoardOpen) trip.Run.Game.IsReady = false; };
        trip.Begin();
        for (var i = 0; i < 4_000 && trip.Visits.Count < 2; i++) trip.Step();

        Assert.InRange(trip.Visits[1].Waited.TotalSeconds, 0, 3);
        Assert.Equal(1, trip.Run.Game.CrystalWalks);
    }

    [Fact]
    public void StopEndsTheWalkAndTheVisitNeverBegins()
    {
        using var trip = new Trip();
        trip.Begin();
        for (var i = 0; i < 4_000 && trip.Run.Game.CrystalWalks == 0; i++) trip.Step();
        Assert.Equal(ProcurementState.WaitingBeforeWorldTravel, trip.Run.Controller.State);
        Assert.StartsWith("Walking to the aetheryte", trip.Run.Controller.Status.Detail);
        Assert.True(trip.Run.Game.IsRunning);
        trip.Run.Controller.Halt();
        Assert.False(trip.Run.Game.IsRunning);
        for (var i = 0; i < 600; i++) trip.Step();

        Assert.Empty(trip.Visits);
        Assert.Equal(1, trip.Run.Game.CrystalWalks);
    }

    [Fact]
    public void OnlyJourneysThatBeginAtAnAetheryteAreWalkedTo()
    {
        // From home to Europe the character logs out where it stands. From any other world it
        // goes home first, and that visit begins at the crystal like all others.
        using var fromHome = new Trip(europe: true);
        fromHome.Go(ticks: 40_000);
        Assert.Equal(48, fromHome.Visits.Count);
        var crossing = Assert.Single(fromHome.Visits, x => x.ThroughTheCharacterScreen && IsEuropean(x.World));
        Assert.NotEqual("Siren", crossing.From);
        Assert.InRange(crossing.Distance, 0f, 10f);
        // On the way back the character logs out in Europe.
        var back = Assert.Single(fromHome.Visits, x => x.ThroughTheCharacterScreen && !IsEuropean(x.World));
        Assert.Equal(("Siren", Board), (back.World, back.Distance));
        Assert.InRange(back.Waited.TotalSeconds, 0, 3);
        // Between two European worlds it is an ordinary visit.
        Assert.All(fromHome.Visits.Where(x => !x.ThroughTheCharacterScreen), x => Assert.InRange(x.Distance, 0f, 10f));

        using var direct = new Trip(europe: true);
        direct.Run.Config.Current.PriorityScoutRoute = ["Cerberus"];
        direct.Run.Config.Current.PriorityNextWorld = "Cerberus";
        direct.Run.Config.Current.PriorityWorldsPerTrip = 1;
        direct.Begin();
        for (var i = 0; i < 4_000 && direct.Visits.Count == 0; i++) direct.Step();
        Assert.Equal(("Siren", "Cerberus", Board), (direct.Visits[0].From, direct.Visits[0].World, direct.Visits[0].Distance));
        Assert.Equal(0, direct.Run.Game.CrystalWalks);
    }

    private static bool IsEuropean(string world) => WorldDirectory.Default.RegionOf(world) == WorldDirectory.Europe;

    /// <summary>A trip whose character walks at six yalms a second, seen once a second.</summary>
    private sealed class Trip : IDisposable
    {
        public sealed record Visit(string From, string World, float Distance, TimeSpan Waited, bool StillWalking, bool ThroughTheCharacterScreen);

        public Route Run { get; } = new(priority: true);
        public List<Visit> Visits { get; } = [];
        /// <summary>How far a market board is from the crystal, or null where there is none.</summary>
        public float? Start { get; init; } = Board;
        public float Speed { get; set; } = 6;
        public Action BeforeEachStep { get; set; } = () => { };
        private DateTimeOffset? readySince;

        public Trip(bool europe = false)
        {
            Run.Config.Current.CrossRegionShoppingEnabled = europe;
            Run.Config.Current.PriorityWorldsPerTrip = europe ? 64 : 8;
            Run.Config.Current.PriorityMinutesPerTrip = 480;
            Run.Game.AutomaticWorldArrival = Run.Game.GatewayTravel = true;
            Run.Game.LiveProvider = (_, item) => [new(0, item, 10, 20, 2_000, 99, true, 0)];
            Run.Game.WalkToCrystal = () => Run.Game.IsRunning = true;
            Run.Game.OrdinaryVisit = world => Travel(world, false);
            Run.Game.CharacterScreen = world => Travel(world, true);
        }

        private void Travel(string world, bool throughTheCharacterScreen)
        {
            Visits.Add(new(Run.Game.World, world, Run.Game.CrystalDistance ?? float.NaN,
                Run.Now - (readySince ?? Run.Now), Run.Game.IsRunning, throughTheCharacterScreen));
            Run.Game.World = world;
            readySince = null;
            Run.Game.CrystalDistance = Start;
        }

        /// <summary>Set off from the home bell, which is as far from the crystal as a board.</summary>
        public void Begin()
        {
            Run.Game.CrystalDistance = Start;
            Run.Repricing.IsActive = false;
            Run.Controller.RunNow();
        }

        public void Go(int ticks = 12_000)
        {
            Begin();
            for (var i = 0; i < ticks && Run.Controller.IsActive; i++) Step();
        }

        public void Step()
        {
            BeforeEachStep();
            if (Run.Game.IsRunning && Run.Game.CrystalDistance is { } distance)
            {
                // Vnavmesh stops by itself once it is within the distance it was asked for.
                Run.Game.CrystalDistance = Math.Max(8, distance - Speed);
                if (Run.Game.CrystalDistance <= 8) Run.Game.IsRunning = false;
            }
            Run.Tick(1);
            // The windows are closed and the journey could begin a second after this.
            if (Run.Controller.State is ProcurementState.WaitingBeforeWorldTravel or ProcurementState.WaitingBeforeHomeTravel)
                readySince ??= Run.Now.AddSeconds(1);
        }

        public void Dispose() => Run.Dispose();
    }
}
