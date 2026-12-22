using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests.Automation;

public sealed class TravelIpcTests
{
    [Fact]
    public void NavigationUsesPublishedEndpointsAndCountsPendingPathfindingAsRunning()
    {
        var ipc = new Ipc();
        var nav = new VnavmeshService(ipc);
        Assert.True(nav.IsReady);
        Assert.True(nav.MoveTo(Vector3.One));
        Assert.False(nav.IsRunning);
        ipc.Pathfinding = true;
        Assert.True(nav.IsRunning);
        nav.Stop();
        Assert.Equal(new[] { "vnavmesh.Nav.PathfindCancelAll", "vnavmesh.Path.Stop" }, ipc.Actions);
        Assert.All(ipc.Names, name => Assert.StartsWith("vnavmesh.", name));
    }

    [Fact]
    public void LifestreamAbortCallsPublishedAction()
    {
        var ipc = new Ipc();
        var travel = new LifestreamService(ipc);
        Assert.True(travel.IsAvailable);
        travel.Abort();
        Assert.Equal("Lifestream.Abort", Assert.Single(ipc.Actions));
    }

    private sealed class Ipc : IDalamudPluginInterface
    {
        public bool Pathfinding { get; set; }
        public List<string> Names { get; } = [];
        public List<string> Actions { get; } = [];
        public object?[]? TravelArguments { get; set; }
        public List<IExposedPlugin> Plugins { get; } = [];
        public IEnumerable<IExposedPlugin> InstalledPlugins => Plugins;
        // Which of the game's screens is showing decides which of the two calls acts.
        public string AnsweringCall { get; set; } = string.Empty;
        public List<(string Call, object?[] Arguments)> Logins { get; } = [];
        public ICallGateSubscriber<T1, T2, T3, T4, T> GetIpcSubscriber<T1, T2, T3, T4, T>(string name)
        {
            Names.Add(name);
            return new LoginGate<T1, T2, T3, T4, T>(this, name);
        }
        public bool GatewayAvailable { get; set; } = true;
        public ICallGateSubscriber<T1, T2, T3, T4, T5, T6, T7, T> GetIpcSubscriber<T1, T2, T3, T4, T5, T6, T7, T>(string name)
        {
            Names.Add(name);
            Assert.Equal("Lifestream.TPAndChangeWorld", name);
            return new Gateway<T1, T2, T3, T4, T5, T6, T7, T>(this);
        }
        public ICallGateSubscriber<T> GetIpcSubscriber<T>(string name)
        {
            Names.Add(name);
            return new Gate<T>(() => (T)(object)(name switch
            {
                "vnavmesh.Nav.IsReady" => true,
                "vnavmesh.SimpleMove.PathfindInProgress" => Pathfinding,
                _ => false,
            }), () => Actions.Add(name));
        }
        public ICallGateSubscriber<T1, T> GetIpcSubscriber<T1, T>(string name)
        {
            Names.Add(name);
            return new Gate<T1, T>();
        }
        public ICallGateSubscriber<T1, T2, T3, T> GetIpcSubscriber<T1, T2, T3, T>(string name)
        {
            Names.Add(name);
            Assert.Equal("vnavmesh.SimpleMove.PathfindAndMoveCloseTo", name);
            return new Gate<T1, T2, T3, T>();
        }
    }
    private sealed class Gateway<T1, T2, T3, T4, T5, T6, T7, T>(Ipc ipc) : ICallGateSubscriber<T1, T2, T3, T4, T5, T6, T7, T>
    {
        public bool HasAction => ipc.GatewayAvailable;
        public void InvokeAction(T1 a, T2 b, T3 c, T4 d, T5 e, T6 f, T7 g) => ipc.TravelArguments = [a, b, c, d, e, f, g];
    }

    private sealed class LoginGate<T1, T2, T3, T4, T>(Ipc ipc, string name) : ICallGateSubscriber<T1, T2, T3, T4, T>
    {
        public bool HasFunction => true;
        public T InvokeFunc(T1 a, T2 b, T3 c, T4 d)
        {
            ipc.Logins.Add((name, [a, b, c, d]));
            return (T)(object)(ipc.AnsweringCall == name);
        }
    }
    private sealed record Installed(string InternalName, string Number, bool IsLoaded = true, bool IsDev = false) : IExposedPlugin
    {
        public Version Version => Version.Parse(Number);
    }

    [Fact]
    public void TheVersionIsThatOfTheLoadedLifestream()
    {
        static Version? Read(params IExposedPlugin[] plugins)
        {
            var ipc = new Ipc();
            ipc.Plugins.AddRange(plugins);
            return new LifestreamService(ipc).InstalledVersion;
        }

        Assert.Equal(new Version(2, 5, 4, 23), Read(new Installed("vnavmesh", "1.2.3.15"),
            new Installed("Lifestream", "2.6.1.10", IsLoaded: false), new Installed("Lifestream", "2.5.4.23")));
        Assert.Null(Read(new Installed("vnavmesh", "1.2.3.15")));
        Assert.Null(Read(new Installed("Lifestream", "2.5.4.23", IsLoaded: false)));
        // The number of somebody's own build says nothing about what it can do.
        Assert.Null(Read(new Installed("Lifestream", "1.0.0.0", IsDev: true)));
    }

    [Theory]
    [InlineData("Lifestream.InitiateTravelFromCharaSelectScreen", 1)]
    [InlineData("Lifestream.ConnectAndTravel", 2)]
    [InlineData("", 2)]
    public void BringingHomeNamesWhoWasSentTravellingAndLogsInFromWhicheverScreenIsShowing(string screen, int calls)
    {
        var loaded = "Test Character";
        var ipc = new Ipc { AnsweringCall = screen };
        var travel = new LifestreamService(ipc, () => loaded);
        Assert.True(travel.TryChangeWorldViaLimsa("Cerberus", true));
        // At the character screen nobody is loaded.
        loaded = string.Empty;

        Assert.Equal(screen.Length > 0, travel.TryBringHome("Siren"));
        Assert.Equal(calls, ipc.Logins.Count);
        Assert.All(ipc.Logins, x => Assert.Equal(new object?[] { "Test Character", "Siren", "Siren", false }, x.Arguments));
    }

    [Fact]
    public void NobodyIsLoggedInWhoWasNotSentTravelling()
    {
        var ipc = new Ipc { AnsweringCall = "Lifestream.InitiateTravelFromCharaSelectScreen" };
        Assert.False(new LifestreamService(ipc, () => "Test Character").TryBringHome("Siren"));
        Assert.Empty(ipc.Logins);
    }

    [Fact]
    public void WorldTravelExplicitlyUsesLimsaAndReturnsToItsGateway()
    {
        var ipc = new Ipc();
        var travel = new LifestreamService(ipc);
        Assert.True(travel.TryChangeWorldViaLimsa("Behemoth", true));
        Assert.Equal(new object?[] { "Behemoth", true, "", true, 8, false, true }, ipc.TravelArguments);
        ipc.GatewayAvailable = false;
        Assert.False(travel.TryChangeWorldViaLimsa("Behemoth", true));
    }
    private sealed class Gate<T>(Func<T> function, Action action) : ICallGateSubscriber<T>
    {
        public bool HasFunction => true;
        public bool HasAction => true;
        public T InvokeFunc() => function();
        public void InvokeAction() => action();
    }
    private sealed class Gate<T1, T> : ICallGateSubscriber<T1, T>
    {
        public bool HasFunction => true;
        public T InvokeFunc(T1 arg) => (T)(object)true;
    }
    private sealed class Gate<T1, T2, T3, T> : ICallGateSubscriber<T1, T2, T3, T>
    {
        public bool HasFunction => true;
        public T InvokeFunc(T1 a, T2 b, T3 c) => (T)(object)true;
    }
}
