using Dalamud.Game.Chat;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using SmartUndercutBot.Core.Services;

namespace SmartUndercutBot.Services;

public interface IWorldVisitRefusals
{
    /// <summary>
    /// How often the game has turned a world visit down since the plugin was loaded. One refusal
    /// may count twice, so compare it with an earlier reading instead of adding it up.
    /// </summary>
    int Count { get; }

    /// <summary>The message the game last did so with, or zero.</summary>
    uint LastMessageId { get; }
}

/// <summary>
/// Hears the game turn a world visit down (see <see cref="WorldVisitRefusal"/>).
///
/// Lifestream keeps that to itself: it closes the world list and asks again every half minute,
/// and all the while it only says that it is busy. The game announces it twice, as a message by
/// number and as red text on the screen, and either one will do.
/// </summary>
public sealed class WorldVisitRefusalService : IWorldVisitRefusals, IDisposable
{
    private readonly IChatGui chat;
    private readonly IToastGui toasts;
    private readonly AutomationLog log;
    private readonly IReadOnlyDictionary<uint, string> texts;

    /// <param name="messageText">A row of the game's message list in the client's language, or nothing.</param>
    public WorldVisitRefusalService(IChatGui chat, IToastGui toasts, Func<uint, string> messageText, AutomationLog log)
    {
        this.chat = chat;
        this.toasts = toasts;
        this.log = log;
        texts = WorldVisitRefusal.MessageIds.ToDictionary(id => id, messageText);
        chat.LogMessage += OnLogMessage;
        toasts.ErrorToast += OnErrorToast;
    }

    public int Count { get; private set; }

    public uint LastMessageId { get; private set; }

    private void OnLogMessage(ILogMessage message)
    {
        if (WorldVisitRefusal.IsRefusal(message.LogMessageId))
            Note(message.LogMessageId, "by number");
    }

    private void OnErrorToast(ref SeString message, ref bool isHandled)
    {
        if (WorldVisitRefusal.Find(message.TextValue, texts) is { } id)
            Note(id, "on the screen");
    }

    private void Note(uint messageId, string how)
    {
        Count++;
        LastMessageId = messageId;
        log.Add(AutomationLogLevel.Debug, $"WORLD VISIT REFUSED: the game sent message {messageId} ({how}).");
    }

    public void Dispose()
    {
        chat.LogMessage -= OnLogMessage;
        toasts.ErrorToast -= OnErrorToast;
    }
}
