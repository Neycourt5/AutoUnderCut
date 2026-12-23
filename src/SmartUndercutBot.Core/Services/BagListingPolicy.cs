namespace SmartUndercutBot.Core.Services;

/// <summary>Stock of one item and quality in the bags that may be put on sale.</summary>
/// <param name="BagStacks">Units in each bag slot. One listing is taken from one of them.</param>
/// <param name="Surplus">Units above the personal reserve.</param>
/// <param name="Size">Units a listing should hold.</param>
/// <param name="SlotsLeft">Listings this item may still add.</param>
/// <param name="FullOnly">Food and potions: only whole listings, the rest waits for more.</param>
/// <param name="SellOff">Whatever there is goes up, however little (<see cref="ResaleStockPolicy.ListsLeftovers"/>).</param>
public sealed record BagLine(
    uint ItemId, bool IsHighQuality, IReadOnlyList<uint> BagStacks, uint Surplus, int Size, int SlotsLeft,
    uint UnitPrice, decimal OwnUnitsPerDay, ulong UnitsListed, bool FullOnly, bool SellOff);

/// <param name="Listings">Listings to make, the last of them smaller when units are left over.</param>
/// <param name="Units">Units in them together.</param>
/// <param name="Rest">Units too few for a listing that is worth its slot. They stay in the bags.</param>
public sealed record BagListings(BagLine Line, int Listings, uint Units, uint Rest);

/// <summary>How the stock in the bags is divided into retainer listings.</summary>
public static class BagListingPolicy
{
    /// <summary>Open slots kept for full listings that turn up later instead of being filled with leftovers.</summary>
    public const int SlotsKeptForFullListings = 3;

    /// <summary>
    /// Full listings first. What is left over makes a listing that is worth less than a
    /// slot should be, so it only goes up while slots would otherwise stand empty, the
    /// ones that bring in most first.
    /// </summary>
    public static IReadOnlyList<BagListings> Choose(IReadOnlyList<BagLine> lines, int freeSlots)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var cut = lines.Select(line => Divide(line)).ToArray();
        var idle = freeSlots - SlotsKeptForFullListings -
                   cut.Sum(x => (long)x.Full + (x.Line.SellOff && x.Over > 0 ? 1 : 0));
        var small = cut.Where(x => x.Over > 0 && !x.Line.FullOnly && !x.Line.SellOff)
            .OrderByDescending(x => SaleSlotPolicy.GilPerDay(x.Line.UnitPrice, x.Over, x.Line.UnitsListed + x.Units, x.Line.OwnUnitsPerDay))
            .ThenBy(x => x.Line.ItemId)
            .Take((int)Math.Clamp(idle, 0, int.MaxValue)).Select(x => x.Line).ToHashSet(ReferenceEqualityComparer.Instance);
        return cut.Select(x =>
        {
            var withRest = x.Over > 0 && (x.Line.SellOff || small.Contains(x.Line));
            return new BagListings(x.Line, x.Full + (withRest ? 1 : 0), x.Units + (withRest ? x.Over : 0), withRest ? 0 : x.Over);
        }).ToArray();
    }

    private static (BagLine Line, int Full, uint Units, uint Over) Divide(BagLine line)
    {
        var size = (uint)Math.Clamp(line.Size, 1, ListingSizePolicy.GameMaximum);
        var stacks = line.BagStacks.ToArray();
        var left = line.Surplus;
        var full = 0;
        var units = 0u;
        while (true)
        {
            // Every listing comes out of one bag slot: the one that holds the most.
            var from = stacks.Length == 0 ? -1 : Array.IndexOf(stacks, stacks.Max());
            var available = from < 0 ? 0 : Math.Min(stacks[from], left);
            if (full >= line.SlotsLeft)
                return (line, full, units, 0);
            if (available < size)
                return (line, full, units, available);
            var next = line.FullOnly ? size : ListingSizePolicy.Next(available, line.Size);
            stacks[from] -= next;
            left -= next;
            units += next;
            full++;
        }
    }
}
