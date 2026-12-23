namespace SmartUndercutBot.Core.Services;

/// <summary>
/// How the game says that a world takes no visitors at the moment: it is full, or closed to
/// them. The answer comes as soon as the world is picked from the list, it is about that world
/// alone, and it stays the same until the world empties. Asking again half a minute later only
/// costs time.
///
/// These are rows of the game's own message list, so an id means the same in every language.
/// Their neighbours are left out on purpose: 9410 and 9411 are passing errors that are worth
/// another try, 9412 is a visit that somebody cancelled, and 9413 is about the account.
/// </summary>
public static class WorldVisitRefusal
{
    public static IReadOnlyList<uint> MessageIds { get; } =
    [
        9405, // The world stopped taking visitors while this one was being processed.
        9408, // That world cannot be visited at the moment.
        9419, // Congested: closed to characters from other worlds.
        9420, // Congested: it cannot be picked as a destination.
        9424, // Closed to every traveller.
        9425, // Closed to characters from other worlds.
        9426, // Congested: closed to every traveller.
        9427, // Congested: closed to all but a few.
    ];

    public static bool IsRefusal(uint messageId) => MessageIds.Contains(messageId);

    /// <summary>
    /// Which refusal a message on the screen is, or null for any other message. Only letters and
    /// digits are compared: the screen breaks lines and hyphenates where the list does not.
    /// </summary>
    /// <param name="texts">The refusals in the language of the game client, by id.</param>
    public static uint? Find(string shown, IEnumerable<KeyValuePair<uint, string>> texts)
    {
        var said = Letters(shown);
        foreach (var (id, text) in texts)
            if (Letters(text) is { Length: > 0 } wanted && said.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                return id;
        return null;
    }

    private static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit));
}
