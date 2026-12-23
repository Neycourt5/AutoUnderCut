using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using SmartUndercutBot.Core.Services;
using SmartUndercutBot.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests.Automation;

public sealed class WorldVisitRefusalTests
{
    [Theory]
    [InlineData(9405u, true)]
    [InlineData(9408u, true)]
    [InlineData(9419u, true)]
    [InlineData(9420u, true)]
    [InlineData(9424u, true)]
    [InlineData(9425u, true)]
    [InlineData(9426u, true)]
    [InlineData(9427u, true)]
    // Passing errors, a visit that somebody cancelled and one about the account say nothing
    // about the world, and most messages have nothing to do with travel at all.
    [InlineData(9410u, false)]
    [InlineData(9411u, false)]
    [InlineData(9412u, false)]
    [InlineData(9413u, false)]
    [InlineData(0u, false)]
    [InlineData(1u, false)]
    public void OnlyAnAnswerAboutTheWorldItselfIsARefusal(uint message, bool refusal) =>
        Assert.Equal(refusal, WorldVisitRefusal.IsRefusal(message));

    // Not the game's own words: what counts is how the screen changes them.
    private static readonly Dictionary<uint, string> Texts = new()
    {
        [9405] = string.Empty, // A row that this version of the game does not have.
        [9419] = "Overcrowded world: no guests.",
        [9426] = "Überfüllte Welt – keine Besucher.",
        [9427] = "混雑しています。",
    };

    [Theory]
    [InlineData("Overcrowded world: no guests.", 9419u)]
    [InlineData("OVERCROWDED WORLD: NO GUESTS", 9419u)]
    [InlineData("Overcrowd-\r\ned world:\nno  guests.", 9419u)] // Broken into lines.
    [InlineData("Unable to go there. Overcrowded world: no guests.", 9419u)] // Part of a longer one.
    [InlineData("Überfüllte Welt – keine Be\u00ADsucher.", 9426u)]
    [InlineData("混雑し\nています。", 9427u)]
    public void TheScreenMayBreakLinesAndHyphenate(string shown, uint message) =>
        Assert.Equal(message, WorldVisitRefusal.Find(shown, Texts));

    [Theory]
    [InlineData("")]
    [InlineData("...")]
    [InlineData("Overcrowded world")] // Only the beginning of it.
    [InlineData("Unable to sell that item.")]
    public void AnythingElseOnTheScreenIsNoRefusal(string shown) => Assert.Null(WorldVisitRefusal.Find(shown, Texts));

    [Fact]
    public void AGameWithoutTheTextsHearsNothingOnTheScreen()
    {
        var none = WorldVisitRefusal.MessageIds.ToDictionary(id => id, _ => string.Empty);
        Assert.Null(WorldVisitRefusal.Find(string.Empty, none));
        Assert.Null(WorldVisitRefusal.Find("Overcrowded world: no guests.", none));
    }

    [Fact]
    public void EitherWayTheGameSaysItIsHeard()
    {
        var game = new GameMessages();
        using var refusals = Listen(game);
        Assert.Equal((0, 0u), (refusals.Count, refusals.LastMessageId));

        game.Send(9427);
        Assert.Equal((1, 9427u), (refusals.Count, refusals.LastMessageId));
        game.Show("Overcrowded world:\nno guests.");
        Assert.Equal((2, 9419u), (refusals.Count, refusals.LastMessageId));
        // The same refusal a second time is a new answer to a new question.
        game.Send(9419);
        Assert.Equal((3, 9419u), (refusals.Count, refusals.LastMessageId));

        game.Send(9412);
        game.Send(0);
        game.Show("Unable to sell that item.");
        game.Show(string.Empty);
        Assert.Equal((3, 9419u), (refusals.Count, refusals.LastMessageId));
    }

    [Fact]
    public void ListeningChangesNothingOnTheScreen()
    {
        var game = new GameMessages();
        using var refusals = Listen(game);
        Assert.Equal(("Overcrowded world: no guests.", false), game.Show("Overcrowded world: no guests."));
        Assert.Equal(("Unable to sell that item.", false), game.Show("Unable to sell that item."));
    }

    [Fact]
    public void AnUnloadedPluginStopsListening()
    {
        var game = new GameMessages();
        var refusals = Listen(game);
        Assert.Equal((1, 1), game.Listeners);
        refusals.Dispose();
        Assert.Equal((0, 0), game.Listeners);
        game.Send(9427);
        game.Show("Overcrowded world: no guests.");
        Assert.Equal(0, refusals.Count);
    }

    private static WorldVisitRefusalService Listen(GameMessages game) =>
        new(game, game, id => Texts.GetValueOrDefault(id, string.Empty), new AutomationLog());

    private sealed class GameMessages : IChatGui, IToastGui
    {
        private sealed record Message(uint LogMessageId) : ILogMessage;

        public event IChatGui.OnLogMessageDelegate? LogMessage;
        public event IToastGui.OnErrorToastDelegate? ErrorToast;

        public (int Numbers, int Texts) Listeners =>
            (LogMessage?.GetInvocationList().Length ?? 0, ErrorToast?.GetInvocationList().Length ?? 0);

        public void Send(uint id) => LogMessage?.Invoke(new Message(id));

        /// <returns>What the player gets to see, and whether somebody has taken it off the screen.</returns>
        public (string Text, bool Handled) Show(string text)
        {
            var (message, handled) = (new SeString(text), false);
            ErrorToast?.Invoke(ref message, ref handled);
            return (message.TextValue, handled);
        }
    }
}
