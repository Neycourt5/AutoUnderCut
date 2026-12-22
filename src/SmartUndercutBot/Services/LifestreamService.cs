using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;

namespace SmartUndercutBot.Services;

public interface ILifestreamService
{
    bool IsAvailable { get; }
    bool IsBusy { get; }

    /// <summary>The loaded version, or null when it cannot be told.</summary>
    Version? InstalledVersion => null;

    bool ChangeWorld(string worldName);

    /// <param name="throughCharacterScreen">Whether the visit has to log the character out.</param>
    bool TryChangeWorldViaLimsa(string worldName, bool throughCharacterScreen) => false;

    /// <summary>
    /// Bring the character that was last sent travelling home and back into the game, from
    /// the character list or the title screen.
    /// </summary>
    /// <returns>Whether Lifestream took it on.</returns>
    bool TryBringHome(string homeWorld) => false;

    void Abort();
}

public sealed class LifestreamService : ILifestreamService
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly Func<string>? characterName;
    private readonly ICallGateSubscriber<bool> isBusy;
    private readonly ICallGateSubscriber<string, bool> changeWorld;
    private readonly ICallGateSubscriber<object> abort;
    private readonly ICallGateSubscriber<string, bool, string, bool, int?, bool?, bool?, object> travelViaGateway;
    private readonly ICallGateSubscriber<string, string, string, bool, bool> travelFromCharacterList;
    private readonly ICallGateSubscriber<string, string, string, bool, bool> travelFromTitleScreen;
    // Who was sent travelling. At the character list nobody is loaded to ask.
    private string traveller = string.Empty;
    private Version? installedVersion;
    private long? versionReadAt;

    /// <param name="characterName">The loaded character's name. It is only ever handed to Lifestream.</param>
    public LifestreamService(IDalamudPluginInterface pluginInterface, Func<string>? characterName = null)
    {
        this.pluginInterface = pluginInterface;
        this.characterName = characterName;
        isBusy = pluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy");
        changeWorld = pluginInterface.GetIpcSubscriber<string, bool>("Lifestream.ChangeWorld");
        abort = pluginInterface.GetIpcSubscriber<object>("Lifestream.Abort");
        travelViaGateway = pluginInterface.GetIpcSubscriber<string, bool, string, bool, int?, bool?, bool?, object>("Lifestream.TPAndChangeWorld");
        travelFromCharacterList = pluginInterface.GetIpcSubscriber<string, string, string, bool, bool>("Lifestream.InitiateTravelFromCharaSelectScreen");
        travelFromTitleScreen = pluginInterface.GetIpcSubscriber<string, string, string, bool, bool>("Lifestream.ConnectAndTravel");
    }

    public bool IsAvailable => isBusy.HasFunction && changeWorld.HasFunction;

    /// <summary>
    /// Asked on every frame, so it is read again only every ten seconds. An update while the
    /// game runs is noticed without a restart. A developer's own build says nothing by its number.
    /// </summary>
    public Version? InstalledVersion
    {
        get
        {
            var now = Environment.TickCount64;
            if (versionReadAt is { } read && now - read < 10_000) return installedVersion;
            versionReadAt = now;
            try
            {
                installedVersion = pluginInterface.InstalledPlugins
                    .FirstOrDefault(x => x is { InternalName: "Lifestream", IsLoaded: true }) is { IsDev: false } plugin
                    ? plugin.Version : null;
            }
            catch { installedVersion = null; }
            return installedVersion;
        }
    }

    public bool TryChangeWorldViaLimsa(string worldName, bool throughCharacterScreen)
    {
        if (!travelViaGateway.HasAction || IsBusy || string.IsNullOrWhiteSpace(worldName)) return false;
        try
        {
            if (characterName?.Invoke() is { Length: > 0 } name) traveller = name;
            // Lifestream's public gateway argument: Limsa aetheryte ID 8.
            // Explicitly return to the gateway after a login elsewhere.
            travelViaGateway.InvokeAction(worldName, throughCharacterScreen, string.Empty, true, 8, false, true);
            return true;
        }
        catch { return false; }
    }

    public bool TryBringHome(string homeWorld)
    {
        if (IsBusy || traveller.Length == 0 || string.IsNullOrWhiteSpace(homeWorld)) return false;
        try
        {
            // Each call answers false unless its own screen is showing, so whichever applies
            // is the one that acts. The last argument would stop it short of logging in.
            return travelFromCharacterList.HasFunction && travelFromCharacterList.InvokeFunc(traveller, homeWorld, homeWorld, false) ||
                   travelFromTitleScreen.HasFunction && travelFromTitleScreen.InvokeFunc(traveller, homeWorld, homeWorld, false);
        }
        catch { return false; }
    }

    public bool IsBusy
    {
        get
        {
            try
            {
                return isBusy.HasFunction && isBusy.InvokeFunc();
            }
            catch
            {
                return false;
            }
        }
    }

    public bool ChangeWorld(string worldName)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(worldName) && changeWorld.HasFunction &&
                   !IsBusy && changeWorld.InvokeFunc(worldName);
        }
        catch
        {
            return false;
        }
    }

    public void Abort()
    {
        try
        {
            if (abort.HasAction)
                abort.InvokeAction();
        }
        catch
        {
            // The optional plugin may have been unloaded.
        }
    }

}
