using System.Text.Json;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// Parses the sales of one world, <c>GET /api/v2/history/{world}/{itemIds}</c>. Several items
/// come wrapped in "items", a single one does not.
/// </summary>
public static class UniversalisHistoryParser
{
    /// <summary>
    /// The sales of each item in each quality. Sales from a mannequin are left out: that is a
    /// shop in somebody's house, and what it charges says nothing about the market board.
    /// </summary>
    public static IReadOnlyDictionary<(uint ItemId, bool HighQuality), IReadOnlyList<HomeSale>> Parse(JsonElement root)
    {
        var sales = new Dictionary<(uint, bool), List<HomeSale>>();
        if (root.ValueKind != JsonValueKind.Object)
            return new Dictionary<(uint, bool), IReadOnlyList<HomeSale>>();
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
            foreach (var item in items.EnumerateObject())
                Read(item.Value, sales);
        else
            Read(root, sales);
        return sales.ToDictionary(x => x.Key, x => (IReadOnlyList<HomeSale>)x.Value);
    }

    private static void Read(JsonElement item, Dictionary<(uint, bool), List<HomeSale>> sales)
    {
        if (item.ValueKind != JsonValueKind.Object || Number(item, "itemID") is not (> 0 and <= uint.MaxValue and var itemId) ||
            !item.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return;
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object ||
                entry.TryGetProperty("onMannequin", out var mannequin) && mannequin.ValueKind == JsonValueKind.True ||
                Number(entry, "pricePerUnit") is not (> 0 and <= uint.MaxValue and var price) ||
                Number(entry, "quantity") is not (> 0 and <= uint.MaxValue and var quantity) ||
                // Seconds. Anything outside the years a date can hold is not a time.
                Number(entry, "timestamp") is not (> 0 and < 253_402_300_800 and var at))
                continue;
            var quality = entry.TryGetProperty("hq", out var hq) && hq.ValueKind == JsonValueKind.True;
            var buyer = entry.TryGetProperty("buyerName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
            if (!sales.TryGetValue(((uint)itemId, quality), out var list))
                sales[((uint)itemId, quality)] = list = [];
            list.Add(new((uint)price, (uint)quantity, DateTimeOffset.FromUnixTimeSeconds(at), buyer ?? string.Empty));
        }
    }

    private static long? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number)
            ? number : null;
}
