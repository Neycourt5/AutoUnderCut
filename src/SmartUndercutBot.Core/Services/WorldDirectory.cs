namespace SmartUndercutBot.Core.Services;

/// <summary>One data center the character can shop on, and the region it belongs to.</summary>
public sealed record ShoppingDataCenter(string Name, string Region, IReadOnlyList<string> Worlds);

/// <summary>
/// Which worlds exist, which data center each belongs to and which region that data
/// center is in. Everything that used to assume "the 32 North American worlds, eight
/// to a data center" asks this instead, so a European destination is a matter of
/// data rather than of code.
///
/// Region names are the ones Universalis uses for a regional request.
///
/// The plugin builds the directory from the game's own world sheet at start-up, so
/// a world added or moved by a patch is picked up without a release. The built-in
/// table is the fallback, and what the tests run against.
/// </summary>
public sealed class WorldDirectory
{
    public const string NorthAmerica = "North-America";
    public const string Europe = "Europe";

    private readonly Dictionary<string, ShoppingDataCenter> byWorld = new(StringComparer.OrdinalIgnoreCase);

    public WorldDirectory(IEnumerable<ShoppingDataCenter> dataCenters)
    {
        ArgumentNullException.ThrowIfNull(dataCenters);
        DataCenters = dataCenters
            .Where(dc => dc.Worlds.Count > 0 && !string.IsNullOrWhiteSpace(dc.Name))
            .Select(dc => dc with { Worlds = dc.Worlds.Where(ProcurementTravelPolicy.CanShopOnWorld).ToArray() })
            .ToArray();
        foreach (var dc in DataCenters)
            foreach (var world in dc.Worlds)
                byWorld.TryAdd(world, dc);
    }

    public IReadOnlyList<ShoppingDataCenter> DataCenters { get; }

    /// <summary>
    /// The built-in table: North America and Europe by the data centers players know. The
    /// game's own sheet has kept each region as one data center since patch 7.58, when every
    /// world of a region became an ordinary world visit. Both groupings make the same trips.
    /// </summary>
    public static WorldDirectory Default { get; } = new(
    [
        new("Aether", NorthAmerica,
            ["Adamantoise", "Cactuar", "Faerie", "Gilgamesh", "Jenova", "Midgardsormr", "Sargatanas", "Siren"]),
        new("Primal", NorthAmerica,
            ["Behemoth", "Excalibur", "Exodus", "Famfrit", "Hyperion", "Lamia", "Leviathan", "Ultros"]),
        new("Crystal", NorthAmerica,
            ["Balmung", "Brynhildr", "Coeurl", "Diabolos", "Goblin", "Malboro", "Mateus", "Zalera"]),
        new("Dynamis", NorthAmerica,
            ["Cuchulainn", "Golem", "Halicarnassus", "Kraken", "Maduin", "Marilith", "Rafflesia", "Seraph"]),
        new("Chaos", Europe,
            ["Cerberus", "Louisoix", "Moogle", "Omega", "Phantom", "Ragnarok", "Sagittarius", "Spriggan"]),
        new("Light", Europe,
            ["Alpha", "Lich", "Odin", "Phoenix", "Raiden", "Shiva", "Twintania", "Zodiark"]),
    ]);

    /// <summary>
    /// A directory from the game's world sheet. Rows that are not North American or
    /// European are ignored; if nothing usable is left the built-in table stands in,
    /// so a failed read can never leave the bot with nowhere to shop.
    /// </summary>
    public static WorldDirectory FromGameData(IEnumerable<(string World, string DataCenter, string? Region)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var centers = rows
            .Where(x => !string.IsNullOrWhiteSpace(x.World) && !string.IsNullOrWhiteSpace(x.DataCenter) &&
                        x.Region is NorthAmerica or Europe)
            .GroupBy(x => x.DataCenter.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new ShoppingDataCenter(g.Key, g.First().Region!,
                g.Select(x => x.World.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase).ToArray()))
            .OrderBy(dc => dc.Region == NorthAmerica ? 0 : 1)
            .ThenBy(dc => Default.DataCenters.Select(x => x.Name).ToList().IndexOf(dc.Name) is var i and >= 0 ? i : int.MaxValue)
            .ThenBy(dc => dc.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var directory = new WorldDirectory(centers);
        return directory.DataCenters.Count == 0 ? Default : directory;
    }

    public ShoppingDataCenter? DataCenterOf(string? world) =>
        !string.IsNullOrWhiteSpace(world) && byWorld.TryGetValue(world.Trim(), out var dc) ? dc : null;

    public string? RegionOf(string? world) => DataCenterOf(world)?.Region;

    public bool Contains(string? world) => DataCenterOf(world) is not null;

    /// <summary>The directory's own spelling of a world name, or null when unknown.</summary>
    public string? Canonical(string? world) => DataCenterOf(world)?.Worlds
        .FirstOrDefault(w => w.Equals(world!.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether two worlds belong to different data centers here. This only groups and times
    /// a route. What has to go out through the character screen is a change of region: see
    /// <see cref="IsCrossRegion"/>. Unknown worlds count as the same data center.
    /// </summary>
    public bool IsCrossDataCenter(string? from, string? to) =>
        DataCenterOf(from) is { } source && DataCenterOf(to) is { } target &&
        !source.Name.Equals(target.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether travelling between two worlds changes the region, which logs the character out
    /// and goes through the character screen. Any other world is visited from an aetheryte.
    /// Unknown worlds count as the same region: the short way fails quickly and visibly, the
    /// long one logs the character out first.
    /// </summary>
    public bool IsCrossRegion(string? from, string? to) =>
        RegionOf(from) is { } source && RegionOf(to) is { } target &&
        !source.Equals(target, StringComparison.OrdinalIgnoreCase);

    /// <summary>The home world's region; North America when the world is unknown.</summary>
    public string HomeRegion(string? homeWorld) => RegionOf(homeWorld) ?? NorthAmerica;

    /// <summary>
    /// Regions worth asking Universalis about: the home region, then the others when
    /// cross-region shopping is on.
    /// </summary>
    public IReadOnlyList<string> ShoppingRegions(string? homeWorld, bool crossRegion)
    {
        var home = HomeRegion(homeWorld);
        var regions = DataCenters.Select(dc => dc.Region).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(region => crossRegion || region.Equals(home, StringComparison.OrdinalIgnoreCase))
            .OrderBy(region => region.Equals(home, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToArray();
        return regions.Length == 0 ? [home] : regions;
    }

    /// <summary>
    /// The data centers a shopping route may use, the home region's first. Each
    /// keeps its worlds together, which is what lets a route finish one data center
    /// before paying for the transfer to the next.
    /// </summary>
    public IReadOnlyList<ShoppingDataCenter> ShoppingDataCenters(string? homeWorld, bool crossRegion)
    {
        var home = HomeRegion(homeWorld);
        return DataCenters
            .Where(dc => crossRegion || dc.Region.Equals(home, StringComparison.OrdinalIgnoreCase))
            .OrderBy(dc => dc.Region.Equals(home, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ToArray();
    }

    /// <summary>Every world a shopping route may visit, grouped by data center.</summary>
    public IReadOnlyList<string> ShoppingWorlds(string? homeWorld, bool crossRegion) =>
        ShoppingDataCenters(homeWorld, crossRegion).SelectMany(dc => dc.Worlds).ToArray();
}
