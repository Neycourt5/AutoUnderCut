using System.Text.Json;
using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// The cities a retainer can sell in. Each charges its own seller fee, from nothing to
/// 5%, and the game changes the rates every week. On thin margins the fee is a large part
/// of what a trade earns, so it is worth knowing what another city would charge.
/// </summary>
public static class SellerCities
{
    private static readonly (uint TownId, string Name)[] Cities =
    [
        (1, "Limsa Lominsa"), (2, "Gridania"), (3, "Ul'dah"), (4, "Ishgard"),
        (7, "Kugane"), (10, "Crystarium"), (12, "Old Sharlayan"), (14, "Tuliyollal"),
    ];

    public static string Name(uint townId) => Cities.FirstOrDefault(x => x.TownId == townId).Name ?? "an unknown city";

    /// <summary>Universalis' tax rates for one world: city names with a whole percentage each.</summary>
    public static IReadOnlyDictionary<uint, decimal> ParseRates(JsonElement root)
    {
        var rates = new Dictionary<uint, decimal>();
        if (root.ValueKind != JsonValueKind.Object)
            return rates;
        foreach (var (townId, name) in Cities)
            if (root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetDecimal(out var percent) && percent is >= 0m and <= 10m)
                rates[townId] = percent;
        return rates;
    }

    /// <summary>
    /// What the last seven days' sales would have kept in the cheapest city, or null when no
    /// retainer pays more than that, or not enough is known to say.
    /// </summary>
    /// <param name="retainers">Every retainer selling for us, with its proven fee where there is one.</param>
    /// <param name="weekRevenue">What the last seven days brought in after fees.</param>
    public static SellerFeeAdvice? Advise(
        IReadOnlyCollection<(ulong RetainerId, uint TownId, int Listings, decimal? FeePercent)> retainers,
        IReadOnlyDictionary<uint, decimal> rates, ulong weekRevenue)
    {
        ArgumentNullException.ThrowIfNull(retainers);
        ArgumentNullException.ThrowIfNull(rates);
        if (rates.Count == 0)
            return null;
        var paying = retainers.Select(x => (x.Listings, Fee: x.FeePercent ?? (rates.TryGetValue(x.TownId, out var rate) ? rate : null as decimal?)))
            .Where(x => x.Fee is not null).Select(x => (Listings: Math.Max(1, x.Listings), Fee: x.Fee!.Value)).ToArray();
        var best = rates.Values.Min();
        if (paying.All(x => x.Fee <= best))
            return null;
        var current = paying.Sum(x => x.Fee * x.Listings) / paying.Sum(x => x.Listings);
        var gross = weekRevenue / (1m - Math.Min(current, 50m) / 100m);
        return new(current, best, Cities.Where(x => rates.TryGetValue(x.TownId, out var rate) && rate == best).Select(x => x.Name).ToArray(),
            paying.Count(x => x.Fee > best), (ulong)Math.Max(0m, gross * (current - best) / 100m));
    }
}
