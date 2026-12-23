using SmartUndercutBot.Automation;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;
using Route = SmartUndercutBot.Core.Tests.Automation.ProcurementControllerTests.Route;

namespace SmartUndercutBot.Core.Tests.Automation;

/// <summary>
/// Half a day of shopping in which travel goes wrong at random: full worlds, visits that
/// stall, end in the wrong world or never end, walks that get stuck, lost connections,
/// purchases without an answer, plugins that vanish, and a player who presses Stop or comes
/// back after hours. Whatever happens, some promises hold on every tick, and once the trouble
/// is over everything goes on by itself.
/// </summary>
public sealed class TravelChaosTests
{
    private const string Home = "Siren";
    private const int Lot = 20;
    private const uint LotPrice = 900, LotTax = 900;

    // Few enough worlds that a trip crosses the ocean every few minutes.
    private static readonly WorldDirectory Worlds = WorldDirectory.FromGameData(
        new[] { Home, "Cactuar", "Faerie" }.Select(x => (x, "Aether", (string?)WorldDirectory.NorthAmerica))
            .Concat(new[] { "Cerberus", "Lich" }.Select(x => (x, "Chaos", (string?)WorldDirectory.Europe))));

    public static TheoryData<int> Seeds => new(Enumerable.Range(1, 40));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void WhateverGoesWrongOnTheWayThePromisesHoldAndTheCharacterEndsAtItsBell(int seed)
    {
        using var day = new Day(seed);
        day.Live(TimeSpan.FromHours(12), trouble: true);
        day.ExpectItGoesOn(TimeSpan.FromHours(10));
        day.ExpectBackAtTheBell();
    }

    private sealed class Day : IDisposable
    {
        private readonly PriceMemory memory = new();
        private readonly Route run;
        private readonly Random random;
        private readonly int seed;
        private readonly List<(DateTimeOffset At, int Journey, Action Happens)> plans = [];
        private readonly HashSet<ulong> bought = [];
        private DateTimeOffset checkEnds = DateTimeOffset.MinValue;
        private DateTimeOffset nextReports = DateTimeOffset.MinValue;
        private int journey, walk;
        private bool trouble;
        private bool stopped;
        private bool playerIsComing;
        private string? broken;

        public Day(int seed)
        {
            this.seed = seed;
            random = new(seed);
            run = new(priority: true, memory: memory, worlds: Worlds);
            var config = run.Config.Current;
            config.EnableStockAutomation();
            config.ProcurementRules[0].PreferredStock = true;
            // Half of the days go where the reports promise most, as shipped. The others go
            // round every world, which crosses the ocean on every trip.
            config.TargetedTripsEnabled = seed % 2 == 0;
            config.CrossRegionShoppingEnabled = true;
            config.CrossRegionRetryHours = 1;
            config.ProcurementIntervalMinutes = 10;
            run.Game.AutomaticWorldArrival = true;
            run.Game.GatewayTravel = true;
            run.Game.AutomaticPurchaseConfirmation = true;
            run.Game.LiveProvider = Board;
            run.Game.CharacterScreen = world => { MayTravel(world, true); ThroughTheCharacterScreen(world); };
            run.Game.OrdinaryVisit = world => { MayTravel(world, false); FromTheAetheryte(world); };
            run.Game.BringHome = BringHome;
            run.Game.Walk = Walk;
            run.Game.WalkToCrystal = WalkToTheCrystal;
            run.Game.CrystalDistance = 45; // The bell at home.
        }

        public void Dispose() => run.Dispose();

        public void Live(TimeSpan time, bool trouble)
        {
            this.trouble = trouble;
            for (var end = run.Now + time; run.Now < end;)
            {
                foreach (var plan in plans.Where(x => x.At <= run.Now).ToArray())
                {
                    plans.Remove(plan);
                    // Cancelled with the journey it belonged to.
                    if (plan.Journey == 0 || plan.Journey == journey) plan.Happens();
                }
                if (trouble) Disturb();
                ReadThePublicReports();
                LookAfterTheRetainers();
                var (aborts, purchases, requests) = (run.Game.Aborts, run.Game.Purchases, run.Game.GatewayRequests.Count);
                var wasStopped = stopped;
                run.Tick(5);
                if (broken is not null) Assert.Fail(broken);
                if (run.Game.Aborts != aborts) journey++;
                if (wasStopped)
                    Require(run.Game.Purchases == purchases && run.Game.GatewayRequests.Count == requests, "acted after Stop");
                foreach (var listing in run.Game.BoughtListingIds.Skip(bought.Count).ToArray())
                {
                    Require(bought.Add(listing), $"bought listing {listing} twice");
                    Require(run.Game.IsLoaded && run.Game.World != Home, $"bought on {run.Game.World}, logged in: {run.Game.IsLoaded}");
                    if (!run.Game.AutomaticPurchaseConfirmation && random.Next(3) == 0) // It went through after all.
                        plans.Add((run.Now.AddSeconds(Seconds(5, 200)), 0, () => (run.Game.Inventory, run.Game.Gil) =
                            (run.Game.Inventory + Lot, run.Game.Gil - LotPrice * Lot - LotTax)));
                }
            }
        }

        public void ExpectItGoesOn(TimeSpan time)
        {
            (run.Game.AutomaticPurchaseConfirmation, run.Game.IgnoredClicks) = (true, 0);
            var (purchases, requests) = (run.Game.Purchases, run.Game.GatewayRequests.Count);
            Live(time, trouble: false);
            Require(run.Game.Purchases > purchases, "never bought again");
            Require(run.Game.GatewayRequests.Skip(requests).Any(x => x.CrossDataCenter), "never crossed the ocean again");
        }

        public void ExpectBackAtTheBell()
        {
            // A trip may be under way at the very moment the day ends.
            for (var i = 0; i < 4_000 && (run.Controller.IsActive || !run.Game.BellOpen); i++) Live(TimeSpan.FromSeconds(5), false);
            Require(run.Game.IsLoaded && run.Game.World == Home && run.Game.BellOpen,
                $"ended on {run.Game.World}, logged in: {run.Game.IsLoaded}, bell open: {run.Game.BellOpen}");
            Require(run.Repricing.Starts > 0, "the retainers were never checked again");
        }

        private void MayTravel(string world, bool logsOut)
        {
            Require(run.Game.IsLoaded, "travelled while logged out");
            Require(!stopped, "travelled after Stop");
            Require(!run.Game.IsRunning, "travelled while still walking");
            Require(!run.Game.WorldListOpen, "travelled with the list of worlds still open from the last visit");
            Require(logsOut == Worlds.IsCrossRegion(run.Game.World, world), $"{run.Game.World} to {world}: logs out {logsOut}");
        }

        private void ThroughTheCharacterScreen(string world)
        {
            var chance = trouble ? random.Next(100) : 0;
            if (chance >= 95) return; // Refused before it began.
            journey++;
            run.Game.IsBusy = true;
            var gone = Seconds(10, 40);
            Later(gone, () => run.Game.IsLoaded = false);
            if (chance < 55) Later(gone + Seconds(60, 200), () => Arrive(world, Seconds(5, 60)));
            else if (chance < 65) Later(gone + Seconds(300, 7_200), () => Arrive(world, 20)); // A full region, tried over and over.
            else if (chance < 78) Later(gone + Seconds(30, 360), () => run.Game.IsBusy = false); // It gave up.
            else if (chance < 85) Later(gone + 120, () => Arrive(Worlds.DataCenterOf(world)!.Worlds.First(x => x != world), 10)); // Another world over there.
            else if (chance < 90) Later(gone + 120, () => { Arrive(world, 0); Later(20, () => run.Game.IsLoaded = false); }); // Lost on arrival.
            // Otherwise it never ends by itself.
        }

        private void FromTheAetheryte(string world)
        {
            var chance = trouble ? random.Next(100) : 0;
            journey++;
            run.Game.IsBusy = true;
            if (chance < 80) Later(Seconds(20, 60), () => Arrive(world, 0));
            else if (chance < 88 && world != Home) Later(Seconds(5, 12), () => TurnAway(world, 8));
            else if (chance < 94) Later(20, () => run.Game.IsBusy = false); // It gave up without a word.
            else if (chance < 97) Later(15, () => (run.Game.IsLoaded, run.Game.IsBusy) = (false, false)); // Connection lost.
        }

        // A full world. The game says so, and Lifestream asks again every half minute.
        private void TurnAway(string world, int again)
        {
            run.Game.RefuseVisit();
            run.Game.WorldListOpen = random.Next(2) == 0;
            Later(20, () => Require(false, $"went on waiting for {world}, which had turned the character away"));
            if (again > 0) Later(35, () => TurnAway(world, again - 1));
            else Later(35, () => run.Game.IsBusy = false);
        }

        private void Arrive(string world, int settle)
        {
            run.Game.CrystalDistance = 41; // The nearest board in Limsa.
            (run.Game.World, run.Game.IsLoaded) = (world, true);
            // Lifestream may end its way to the market right at the board, or some steps away.
            (run.Game.ObjectDistance, run.Game.OpenBoardOnLocalTravel) = (30, random.Next(2) == 0);
            Later(settle, () => run.Game.IsBusy = false);
        }

        private bool Walk()
        {
            if (!run.Game.IsReady) return false;
            run.Game.IsRunning = true;
            var (world, thisWalk) = (run.Game.World, ++walk);
            // Some walks to a board or a bell end out of its reach, and the first click does nothing.
            var tooFar = trouble && random.Next(5) == 0;
            plans.Add((run.Now.AddSeconds(5), 0, () =>
            {
                if (run.Game.World != world || !run.Game.IsRunning || walk != thisWalk) return;
                (run.Game.ObjectDistance, run.Game.IsRunning) = (tooFar ? 4.2f : 1, false);
                if (tooFar) run.Game.IgnoredClicks = Math.Max(run.Game.IgnoredClicks, 1);
            }));
            return true;
        }

        private bool WalkToTheCrystal()
        {
            var chance = trouble ? random.Next(100) : 50;
            if (!run.Game.IsReady || chance < 5) return false;
            run.Game.IsRunning = true;
            walk++;
            if (chance < 15) return true; // Stuck behind something.
            var (world, thisWalk) = (run.Game.World, walk);
            plans.Add((run.Now.AddSeconds(5), 0, () =>
            {
                if (run.Game.World == world && run.Game.IsRunning && walk == thisWalk) (run.Game.CrystalDistance, run.Game.IsRunning) = (8, false);
            }));
            return true;
        }

        private bool BringHome(string home)
        {
            Require(!run.Game.IsLoaded, "asked to log in a character that is in the world");
            Require(!stopped, "logged in after Stop");
            Require(run.Game.GatewayRequests[^1].CrossDataCenter, "answered a lost connection with a login");
            Require(home == Home, $"asked to bring the character to {home}");
            var chance = trouble ? random.Next(100) : 50;
            if (chance < 30 || run.Game.IsBusy || !run.Game.IsAvailable) return false;
            journey++;
            run.Game.IsBusy = true;
            if (chance < 80) Later(Seconds(30, 120), () => Arrive(home, 0));
            else if (chance < 90) // Done as far as Lifestream goes, and a login queue follows.
            {
                Later(20, () => run.Game.IsBusy = false);
                Later(Seconds(60, 1_200), () => { if (!run.Game.IsLoaded) Arrive(home, 0); });
            }
            else Later(60, () => run.Game.IsBusy = false);
            return true;
        }

        private void Disturb()
        {
            run.Game.AutomaticPurchaseConfirmation = random.Next(8) != 0;
            if (random.Next(150) == 0) run.Game.IgnoredClicks = random.Next(1, 9); // Boards and bells that stay shut.
            if (random.Next(1_500) == 0) // Unloaded, for an update or for good while the player is away.
            {
                (run.Game.IsAvailable, run.Game.IsBusy) = (false, false);
                journey++;
                plans.Add((run.Now.AddSeconds(Seconds(30, 1_800)), 0, () => run.Game.IsAvailable = true));
            }
            if (random.Next(1_500) == 0)
            {
                (run.Game.IsReady, run.Game.IsRunning) = (false, false);
                plans.Add((run.Now.AddSeconds(Seconds(30, 1_800)), 0, () => run.Game.IsReady = true));
            }
            if (random.Next(4_000) == 0)
            {
                (run.Game.IsLoaded, run.Game.IsBusy, run.Game.IsRunning, run.Game.WorldListOpen) = (false, false, false, false);
                journey++;
            }
            if (!stopped && random.Next(4_000) == 0)
            {
                run.Controller.Halt("Stopped by user.");
                run.Config.Current.DisableStockAutomation();
                run.Repricing.Halt("Stopped by user.");
                stopped = true;
                journey++;
            }
        }

        private void ReadThePublicReports()
        {
            if (run.Now < nextReports) return;
            nextReports = run.Now.AddMinutes(30);
            foreach (var world in Worlds.ShoppingWorlds(Home, true).Where(x => x != Home))
            {
                var lots = Board(world, 1).Select(x => new RememberedListing(x.ListingId, x.RetainerId, x.PricePerUnit, x.Quantity)).ToArray();
                memory.RecordWorld(new WorldPriceSnapshot(world, 1, true, PriceSource.Universalis, run.Now, lots.Length, (ulong)(lots.Length * Lot), lots));
            }
            memory.RecordHome(new HomeMarketSnapshot(1, true, PriceSource.Universalis, run.Now, 2_000, 5, 495, 100m, 3m, 2_000, 99));
        }

        // The rest of the plugin, and the player: checks end after two minutes, and somebody
        // looks in within a few hours when the character is logged out or shopping is stopped.
        private void LookAfterTheRetainers()
        {
            if (run.Repricing.IsActive && checkEnds == DateTimeOffset.MinValue) checkEnds = run.Now.AddMinutes(2);
            if (checkEnds != DateTimeOffset.MinValue && run.Now >= checkEnds)
            {
                (run.Repricing.IsActive, run.Repricing.LastKnownFreeSaleSlots) = (false, 5);
                // Everything is listed, and sold by the next trip.
                run.Game.Inventory = 0;
                foreach (var lot in run.Ledger.Snapshot()) run.Ledger.MarkListed(lot.ItemId, lot.IsHighQuality, lot.PendingQuantity);
                run.Ledger.ClearCompleted();
                run.Game.Gil = Math.Max(run.Game.Gil, 1_000_000);
                checkEnds = DateTimeOffset.MinValue;
            }
            var needsSomebody = stopped || run.Controller.RequiresManualRestart || !run.Game.IsLoaded && !run.Game.IsBusy && !run.Controller.IsActive;
            if (!needsSomebody || playerIsComing) return;
            playerIsComing = true;
            plans.Add((run.Now.AddSeconds(Seconds(600, 14_400)), 0, () =>
            {
                playerIsComing = false;
                if (!run.Game.IsLoaded) (run.Game.IsLoaded, run.Game.IsBusy) = (true, false);
                if (!stopped && !run.Controller.RequiresManualRestart) return;
                // Start is pressed at the bell, where Go home takes the character first.
                (run.Game.World, run.Game.BellOpen, run.Game.BoardOpen, run.Game.WorldListOpen) = (Home, true, false, false);
                run.Game.CrystalDistance = 45;
                stopped = false;
                run.Config.Current.EnableStockAutomation();
                run.Controller.ResumeAutomatic();
                run.Repricing.StartNow();
            }));
        }

        private IReadOnlyList<LivePurchaseListing> Board(string world, uint item)
        {
            if (world == Home) return [new(0, item, 1, 1, 2_000, 99, true, 0)];
            // Every world gets a few new lots an hour, and what was bought is gone.
            var hour = (ulong)(run.Now.ToUnixTimeSeconds() / 3_600);
            var place = (ulong)Worlds.ShoppingWorlds(Home, true).ToList().IndexOf(world) + 2;
            return Enumerable.Range(0, 3).Select(i => new LivePurchaseListing(i, item, hour * 1_000 + place * 10 + (ulong)i, 500 + place, LotPrice, Lot, true, LotTax))
                .Where(x => !run.Game.BoughtListingIds.Contains(x.ListingId)).ToArray();
        }

        private int Seconds(int from, int to) => random.Next(from, to + 1);
        private void Later(int seconds, Action happens) => plans.Add((run.Now.AddSeconds(seconds), journey, happens));
        private void Require(bool holds, string what)
        {
            if (holds) return;
            // The game's side is asked in the middle of the plugin's tick, which catches every
            // error. So the first broken promise is kept, and ends the test after that tick.
            broken ??= $"Seed {seed}, {run.Now:HH:mm:ss}, {run.Controller.State}: {what}. " +
                $"{run.Controller.Status.Detail}\n{string.Join('\n', run.Log.Messages.TakeLast(14))}";
            Assert.Fail(broken);
        }
    }
}
