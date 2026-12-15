using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class WorldDirectoryTests
{
    private static readonly WorldDirectory Worlds = WorldDirectory.Default;

    [Fact]
    public void EveryWorldBelongsToExactlyOneDataCenter()
    {
        var all = Worlds.DataCenters.SelectMany(dc => dc.Worlds).ToArray();

        Assert.Equal(48, all.Length);
        Assert.Equal(48, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(Worlds.DataCenters, dc => Assert.Equal(8, dc.Worlds.Count));
        Assert.Equal(["Aether", "Primal", "Crystal", "Dynamis", "Chaos", "Light"],
            Worlds.DataCenters.Select(dc => dc.Name));
    }

    [Theory]
    [InlineData("Siren", "Aether", WorldDirectory.NorthAmerica)]
    [InlineData("seraph", "Dynamis", WorldDirectory.NorthAmerica)]
    [InlineData("Phantom", "Chaos", WorldDirectory.Europe)]
    [InlineData(" Odin ", "Light", WorldDirectory.Europe)]
    public void AWorldResolvesToItsDataCenterAndRegion(string world, string dataCenter, string region)
    {
        Assert.Equal(dataCenter, Worlds.DataCenterOf(world)?.Name);
        Assert.Equal(region, Worlds.RegionOf(world));
    }

    [Fact]
    public void UnknownAndOceanianWorldsAreNotShoppingWorlds()
    {
        Assert.Null(Worlds.DataCenterOf("Ravana"));
        Assert.Null(Worlds.DataCenterOf("Tonberry"));
        Assert.Null(Worlds.DataCenterOf(""));
        Assert.False(Worlds.Contains(null));
    }

    [Theory]
    [InlineData("Siren", "Cactuar", false, false)]
    [InlineData("Siren", "Behemoth", true, false)]
    [InlineData("Siren", "Odin", true, true)]
    [InlineData("Odin", "Lich", false, false)]
    [InlineData("Odin", "Moogle", true, false)]
    [InlineData("Moogle", "Siren", true, true)]
    // An unknown world never claims the long trip through character selection.
    [InlineData("Siren", "Ravana", false, false)]
    public void TravelKnowsWhenItLeavesTheDataCenterOrTheRegion(string from, string to, bool crossDataCenter,
        bool crossRegion)
    {
        Assert.Equal(crossDataCenter, Worlds.IsCrossDataCenter(from, to));
        Assert.Equal(crossRegion, Worlds.IsCrossRegion(from, to));
    }

    [Fact]
    public void ShoppingStaysInTheHomeRegionUnlessCrossRegionIsOn()
    {
        var home = Worlds.ShoppingWorlds("Siren", crossRegion: false);
        var both = Worlds.ShoppingWorlds("Siren", crossRegion: true);

        Assert.Equal(32, home.Count);
        Assert.DoesNotContain("Odin", home);
        Assert.Equal(48, both.Count);
        // The home region's data centers stay in front of the other region's.
        Assert.Equal(home, both.Take(32));
        Assert.Equal([WorldDirectory.NorthAmerica], Worlds.ShoppingRegions("Siren", false));
        Assert.Equal([WorldDirectory.NorthAmerica, WorldDirectory.Europe], Worlds.ShoppingRegions("Siren", true));
    }

    [Fact]
    public void AEuropeanCharacterShopsEuropeFirstAndNorthAmericaAsTheOtherRegion()
    {
        Assert.Equal(16, Worlds.ShoppingWorlds("Odin", crossRegion: false).Count);
        Assert.Equal([WorldDirectory.Europe, WorldDirectory.NorthAmerica], Worlds.ShoppingRegions("Odin", true));
        Assert.Equal("Chaos", Worlds.ShoppingDataCenters("Odin", true)[0].Name);
    }

    [Fact]
    public void TheGamesOwnWorldSheetReplacesTheBuiltInTable()
    {
        // A patch that adds a world or a data center is picked up without a release.
        var directory = WorldDirectory.FromGameData(
        [
            ("Siren", "Aether", WorldDirectory.NorthAmerica),
            ("Cactuar", "Aether", WorldDirectory.NorthAmerica),
            ("Odin", "Light", WorldDirectory.Europe),
            ("Newworld", "Shadow", WorldDirectory.Europe),
            ("Tonberry", "Elemental", null),
            ("Ravana", "Materia", null),
        ]);

        Assert.Equal(["Aether", "Light", "Shadow"], directory.DataCenters.Select(dc => dc.Name));
        Assert.Equal("Shadow", directory.DataCenterOf("Newworld")?.Name);
        Assert.True(directory.IsCrossDataCenter("Odin", "Newworld"));
        Assert.False(directory.Contains("Tonberry"));
        Assert.Equal("Cactuar", directory.Canonical("cactuar"));
    }

    [Fact]
    public void AnUnreadableWorldSheetFallsBackToTheBuiltInTable()
    {
        var directory = WorldDirectory.FromGameData([("Tonberry", "Elemental", null)]);

        Assert.Same(WorldDirectory.Default, directory);
    }

    [Fact]
    public void ARouteFinishesTheHomeRegionBeforeAnyEuropeanDataCenter()
    {
        // Europe can score higher and still goes last: the home region must never
        // wait on a trip that may not be available tonight.
        var route = ShoppingScoutPolicy.BuildRoute(Worlds.ShoppingWorlds("Siren", true), "Siren",
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
            {
                ["Odin"] = 9_000m, ["Phantom"] = 100m, ["Seraph"] = 50m,
            });

        Assert.Equal(47, route.Count);
        Assert.Equal(47, route.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var regions = route.Select(w => Worlds.RegionOf(w)).ToArray();
        Assert.All(regions.Take(31), r => Assert.Equal(WorldDirectory.NorthAmerica, r));
        Assert.All(regions.Skip(31), r => Assert.Equal(WorldDirectory.Europe, r));
        // Inside Europe the better data center, and its best world, go first.
        Assert.Equal("Odin", route[31]);
        // Each data center is finished before the next: five transfers for six.
        var centres = route.Select(w => Worlds.DataCenterOf(w)!.Name).ToArray();
        Assert.Equal(5, centres.Zip(centres.Skip(1)).Count(x => x.First != x.Second));
        Assert.Equal("Aether", centres[0]);
    }
}
