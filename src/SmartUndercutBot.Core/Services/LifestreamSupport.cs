namespace SmartUndercutBot.Core.Services;

/// <summary>
/// What the installed Lifestream can still do in the current game. It works the game's own
/// travel windows, so a patch that rebuilds one of them needs a newer Lifestream. Nothing
/// refuses an older one: it loads, answers, and then misreads the window, or stops halfway
/// through a visit with the character logged out.
/// </summary>
public static class LifestreamSupport
{
    /// <summary>The first version that knows the world list as patch 7.58 (10 November 2026) rebuilt it.</summary>
    public static readonly Version VisitsWorlds = new(2, 6, 0, 13);

    /// <summary>
    /// The first version that gets a character into the other region for the first time.
    /// Before it, that ended in an error at the character screen.
    /// </summary>
    public static readonly Version VisitsOtherRegion = new(2, 6, 1, 7);

    /// <param name="installed">Null when it cannot be told, which holds nothing back.</param>
    public static bool CanVisitWorlds(Version? installed) => installed is null || installed >= VisitsWorlds;

    /// <param name="installed">Null when it cannot be told, which holds nothing back.</param>
    public static bool CanVisitOtherRegion(Version? installed) => installed is null || installed >= VisitsOtherRegion;
}
