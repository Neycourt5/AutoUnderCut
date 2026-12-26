namespace SmartUndercutBot.Core.Services;

/// <summary>Stock of one item and quality in the bags that may be put on sale.</summary>
/// <param name="BagStacks">Units in each bag slot. One listing is taken from one of them.</param>
/// <param name="Surplus">Units above the personal reserve.</param>
/// <param name="Size">Units a listing should hold.</param>
/// <param name="SlotsLeft">Listings this item may still add under its usual limit.</param>
/// <param name="FullOnly">Food and potions: only whole listings, the rest waits for more.</param>
/// <param name="ListsLeftovers">Whatever there is goes up, however little (<see cref="ResaleStockPolicy.ListsLeftovers"/>).</param>
/// <param name="ListingsUp">Listings the item has on all retainers together.</param>
/// <param name="FillerDays">
/// The days within which a listing past the usual ones has to sell (<see cref="ResaleStockPolicy.FillerDays"/>). Zero for no such listing.
/// </param>
/// <param name="WaitsForMore">Food and potions, those without whole listings too: a leftover only goes where a slot would stay empty.</param>
public sealed record BagLine(
    uint ItemId, bool IsHighQuality, IReadOnlyList<uint> BagStacks, uint Surplus, int Size, int SlotsLeft,
    uint UnitPrice, decimal OwnUnitsPerDay, ulong UnitsListed, bool FullOnly, bool ListsLeftovers,
    int ListingsUp = 0, decimal FillerDays = 0m, bool WaitsForMore = false);

/// <param name="Listings">Listings to make, the last of them smaller when units are left over.</param>
/// <param name="Units">Units in them together.</param>
/// <param name="Rest">Units too few for a listing that is worth its slot. They stay in the bags.</param>
/// <param name="PastLimit">How many of the listings are past the item's usual limit.</param>
public sealed record BagListings(BagLine Line, int Listings, uint Units, uint Rest, int PastLimit = 0);

/// <summary>How the stock in the bags is divided into retainer listings.</summary>
public static class BagListingPolicy
{
    /// <summary>
    /// The most listings one item may have when nothing else can fill the slots. Without any
    /// limit one deep holding once took 28 of 51 slots, and what a trip brought home had to wait.
    /// </summary>
    public const int MostListingsToFillSlots = 20;

    /// <summary>
    /// The listings that go up now. Every item first gets the whole listings its usual limit allows, and
    /// one more of what is left when that is worth a slot by itself (not of food and potions). Slots that
    /// would then still stand empty take whatever brings in most a day: a smaller leftover, or one more
    /// listing of an item that already has its usual number.
    /// </summary>
    public static IReadOnlyList<BagListings> Choose(IReadOnlyList<BagLine> lines, int freeSlots)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var piles = lines.Select(line => new Pile(line)).ToArray();
        foreach (var pile in piles)
            pile.TakeUsual();
        for (var open = freeSlots - piles.Sum(x => (long)x.Listings); open > 0; open--)
        {
            var best = piles.Where(x => x.Filler > 0).OrderByDescending(x => x.FillerGilPerDay).ThenBy(x => x.Line.ItemId).FirstOrDefault();
            if (best is null)
                break;
            best.TakeFiller();
        }
        return piles.Select(x => new BagListings(x.Line, x.Listings, x.Units, x.Rest, x.PastLimit)).ToArray();
    }

    /// <summary>
    /// Whole listings of an item past its usual limit that could fill slots nothing else can.
    /// </summary>
    /// <param name="listingsUp">Listings it has, those its usual limit still allows included.</param>
    /// <param name="unitsUp">Units in them.</param>
    /// <param name="unitsLeft">Units that wait in the bags after those.</param>
    /// <param name="days">The time within which our own sales should clear them all.</param>
    public static int FillersFor(int listingsUp, ulong unitsUp, ulong unitsLeft, int size, decimal ownUnitsPerDay, decimal days)
    {
        if (size <= 0 || ownUnitsPerDay <= 0)
            return 0;
        var soon = decimal.Floor((days * ownUnitsPerDay - unitsUp) / size);
        return (int)Math.Clamp(Math.Min(soon, unitsLeft / (ulong)size), 0m, Math.Max(0, MostListingsToFillSlots - listingsUp));
    }

    /// <summary>One item's stock while it is divided.</summary>
    private sealed class Pile(BagLine line)
    {
        private readonly uint[] stacks = [.. line.BagStacks];
        private readonly uint size = (uint)Math.Clamp(line.Size, 1, ListingSizePolicy.GameMaximum);
        private uint left = line.Surplus;

        public readonly BagLine Line = line;
        public int Listings;
        public uint Units;
        public int PastLimit;

        // Every listing comes out of one bag slot: the one that holds the most.
        private uint Available => stacks.Length == 0 ? 0 : Math.Min(stacks.Max(), left);
        private bool AtLimit => Listings >= Line.SlotsLeft;

        /// <summary>Units that are too few for a whole listing, while the item could still have one.</summary>
        public uint Rest => !AtLimit && Available < size ? Available : 0;

        /// <summary>Units of the listing it could fill an empty slot with, or zero.</summary>
        public uint Filler
        {
            get
            {
                if (!AtLimit)
                    return Line.FullOnly || Line.ListsLeftovers ? 0 : Rest;
                return Available >= size && FillersFor(Line.ListingsUp + Listings, Line.UnitsListed + Units,
                    Available, (int)size, Line.OwnUnitsPerDay, Line.FillerDays) > 0 ? NextWhole : 0;
            }
        }

        public decimal FillerGilPerDay => SaleSlotPolicy.GilPerDay(Line.UnitPrice, Filler, Line.UnitsListed + Units, Line.OwnUnitsPerDay);

        private uint NextWhole => Line.FullOnly ? size : ListingSizePolicy.Next(Available, Line.Size);

        public void TakeUsual()
        {
            while (!AtLimit && Available >= size)
                Take(NextWhole);
            // What is worth a slot by itself does not wait for one that nothing else wants: the second half of a
            // lot, once a restart has made nobody remember that it was bought as one. Food and potions wait for more.
            if (Rest is > 0 and var rest && (Line.ListsLeftovers ||
                    !Line.FullOnly && !Line.WaitsForMore && (ulong)rest * Line.UnitPrice >= ListingSizePolicy.MinimumTargetValue))
                Take(rest);
        }

        public void TakeFiller()
        {
            var past = AtLimit;
            Take(Filler);
            if (past)
                PastLimit++;
        }

        private void Take(uint units)
        {
            stacks[Array.IndexOf(stacks, stacks.Max())] -= units;
            left -= units;
            Units += units;
            Listings++;
        }
    }
}
