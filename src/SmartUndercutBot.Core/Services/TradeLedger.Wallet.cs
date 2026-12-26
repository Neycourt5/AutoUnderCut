using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

// The last witness. Gil taken off the retainers by hand leaves them nothing to prove a sale
// with, but it is in the wallet. Wallet and retainer gil are counted together, so moving gil
// between them changes nothing, and only a rise the books cannot explain pays for a stack.
// Gil a retainer holds that the books cannot account for is left out: no vanished stack there
// came to it, so it must not pay for one somewhere else.
public sealed partial class TradeLedger
{
    // What a few teleports by hand cost. Never as much as a stack that is being paid for.
    private const ulong MostShortfall = 5_000;
    // Other gil may have come in too, but a rise far beyond the stacks says nothing about them.
    private const ulong MostExcessShare = 10;
    // A stack is judged at the second count without it: at the first it may still turn up in the bags.
    private const int CountsForWallet = 2;
    // After longer away than this, too much else can have happened to the gil.
    private static readonly TimeSpan MoneyLookLife = TimeSpan.FromDays(7);
    // The game may show a sale's gil a little after its message, but not longer than this.
    private static readonly TimeSpan GilFollowsWithin = TimeSpan.FromMinutes(5);
    // No complete check of all retainers takes longer.
    private static readonly TimeSpan LongestCheck = TimeSpan.FromMinutes(30);

    private static IEnumerable<TrackedListing> Open(RetainerState retainer) => retainer.Unpaid.Concat(retainer.OpenForWallet);

    private void Close(TrackedListing stack)
    {
        foreach (var retainer in data.Retainers.Values)
        {
            retainer.Unpaid.RemoveAll(x => ReferenceEquals(x, stack));
            retainer.OpenForWallet.RemoveAll(x => ReferenceEquals(x, stack));
            retainer.Listings.RemoveAll(x => ReferenceEquals(x, stack));
        }
    }

    /// <summary>
    /// Files from before v1.0.0.86 say neither which stacks the last count did without, nor which announced
    /// sales it found nothing of. Without this, nothing sold on the night after the update could be proven.
    /// </summary>
    private void FillInOlderFile()
    {
        if (data.Looks.Count == 0 || data.Retainers.Values.Any(x => x.OpenedAt != default))
            return;
        var last = data.Looks[^1].At;
        foreach (var retainer in data.Retainers.Values)
            foreach (var stack in retainer.Unpaid.Where(x => retainer.At <= last || last - x.LastSeenAt > LongestCheck))
                stack.CountsGone = WasWrittenOff(stack) ? CountsForWallet : CountsForWallet - 1;
        data.OpenMessages = data.OpenMessages.Select(sale => sale with
        {
            MissedAt = data.Looks.FirstOrDefault(x => x.At - sale.At > LongestCheck)?.At,
        }).ToList();

        // One that the last count was the first to miss is still to be judged, whatever else of its line it wrote off.
        bool WasWrittenOff(TrackedListing stack) => data.LastWriteOff is { } off && !(stack.LastSeenAt > off.LastThere) &&
            off.Lots.Any(x => x.ItemId == stack.ItemId && x.IsHighQuality == stack.IsHighQuality);
    }

    private static bool CanBe(OpenSaleMessage sale, ulong retainerId, TrackedListing stack) =>
        (sale.RetainerId == 0 || sale.RetainerId == retainerId) && sale.ItemId == stack.ItemId &&
        sale.IsHighQuality == stack.IsHighQuality && sale.Quantity == stack.Quantity;

    /// <summary>
    /// The stack an announced sale was about: one that can have brought as much, or whose price was changed
    /// since, and of several the one that was there until the sale. One gone at a look before it is another.
    /// </summary>
    /// <param name="orListed">Also one that is still listed as far as the books know, because its retainer was not seen since the sale.</param>
    private TrackedListing? StackOf(OpenSaleMessage sale, IReadOnlyList<TrackedListing>? taken = null, bool orListed = false) => data.Retainers
        // One that was put up by hand and sold at once was never on a list seen here.
        .SelectMany(x => Open(x.Value).Where(y => y.LastSeenAt - sale.At <= GilFollowsWithin)
            .Concat(orListed && x.Value.At < sale.At ? x.Value.Listings.Where(y => FitsThePrice(sale, y)) : [])
            .Where(y => CanBe(sale, x.Key, y)).Select(y => (Stack: y, Until: y.LastSeenAt ?? x.Value.At)))
        .Where(x => taken?.Any(y => ReferenceEquals(x.Stack, y)) != true)
        .OrderByDescending(x => FitsThePrice(sale, x.Stack)).ThenByDescending(x => x.Until).Select(x => x.Stack).FirstOrDefault();

    private static bool FitsThePrice(OpenSaleMessage sale, TrackedListing stack) =>
        SaleReconciler.FeeFor(stack.UnitPrice, sale.Quantity, sale.GilAfterFees) is not null;

    private sealed record Gone(ulong RetainerId, RetainerState State, TrackedListing Listing, decimal? Fee);

    /// <summary>The character's gil and the accounted gil of its retainers, or null while part of it is unknown.</summary>
    private (long Money, List<ulong> Retainers)? CountMoney(uint wallet)
    {
        var seen = data.Retainers.Where(x => x.Value.ChecksWithoutIt == 0).OrderBy(x => x.Key).ToArray();
        if (wallet == 0 || seen.Length == 0 || seen.Any(x => x.Value.Gil is null))
            return null;
        return (wallet + seen.Sum(x => Math.Clamp(x.Value.ExplainedGil, 0L, x.Value.Gil!.Value)),
            seen.Select(x => x.Key).ToList());
    }

    // A retainer more or less brings or takes its own gil, so such looks are not comparable.
    private static bool Comparable(MoneyLook look, List<ulong> retainers, DateTimeOffset now) =>
        now - look.At <= MoneyLookLife && look.Retainers.SequenceEqual(retainers);

    /// <summary>
    /// What came in unexplained: first at the look that found the stock missing, then over both
    /// looks, for gil that was a check late. Not if more has vanished since: the later gil is
    /// then more likely to be for that.
    /// </summary>
    private long[] Rises(long money, List<ulong> retainers, DateTimeOffset now)
    {
        if (data.Looks.Count < 2 || !Comparable(data.Looks[^1], retainers, now) || !Comparable(data.Looks[^2], retainers, now))
            return [];
        var more = retainers.Any(id => Open(data.Retainers[id]).Any(x => x.CountsGone == 0));
        return new[] { data.Looks[^1].Rise, more ? 0 : money - data.Looks[^2].Money - data.Looks[^2].Explained }
            .Where(x => x > 0).Distinct().ToArray();
    }

    private void RememberMoney((long Money, List<ulong> Retainers)? count, DateTimeOffset now)
    {
        foreach (var retainer in data.Retainers.Values)
        {
            foreach (var listing in Open(retainer))
                listing.CountsGone++;
            retainer.OpenForWallet.RemoveAll(x => x.CountsGone >= CountsForWallet);
        }
        if (count is not var (money, retainers))
        {
            data.Looks.Clear();
            return;
        }
        var rise = data.Looks.Count > 0 && Comparable(data.Looks[^1], retainers, now)
            ? money - data.Looks[^1].Money - data.Looks[^1].Explained
            : 0;
        data.OpenMessages = data.OpenMessages.Select(x => x.MissedAt is null && FoundNothingOf(x, TimeSpan.Zero) ? x with { MissedAt = now } : x).ToList();
        data.Looks.Add(new()
        {
            At = now, Money = money, Retainers = retainers, Rise = rise,
            // Announced sales whose gil has not been seen yet must not look like new gil later.
            Explained = data.OpenMessages.Sum(x => (long)x.GilAfterFees),
        });
        if (data.Looks.Count > 2)
            data.Looks.RemoveRange(0, data.Looks.Count - 2);
        Revision++;
    }

    // Every retainer that may have made the sale was opened at least this long after it, and holds nothing for it.
    // Where other gil was taken by hand before, as much as that can be the sale's, although the books expect it to
    // be there. The message then stays while another stack is open that could be booked with it once more.
    private bool FoundNothingOf(OpenSaleMessage sale, TimeSpan after)
    {
        var own = StackOf(sale);
        return data.Retainers
            .Where(x => x.Value.ChecksWithoutIt < ChecksUntilRetainerIsGone && (sale.RetainerId == 0 || sale.RetainerId == x.Key))
            .All(x => x.Value.OpenedAt - sale.At >= after && x.Value.Gil - x.Value.ExplainedGil < (long)sale.GilAfterFees &&
                      (x.Value.Gil < (long)sale.GilAfterFees ||
                       !Open(x.Value).Any(y => CanBe(sale, x.Key, y) && !ReferenceEquals(y, own))));
    }

    /// <summary>
    /// Announced sales whose gil the player has taken off the retainer. They are in the books, the gil is in
    /// the wallet, and nothing more is to come of them. Left open, they would be missed in every rise from
    /// then on, and stand in for the next sale of the same line.
    /// </summary>
    private void SettleTakenSales()
    {
        foreach (var sale in data.OpenMessages.Where(x => FoundNothingOf(x, GilFollowsWithin)).ToArray())
            WaitNoLongerFor(sale);
    }

    private void WaitNoLongerFor(OpenSaleMessage sale)
    {
        data.OpenMessages.Remove(sale);
        // Left open, its stack would take the place of one that is still to be proven.
        if (StackOf(sale, orListed: true) is { } stack)
        {
            // Should a retainer that no check has come by for long be back one day, the gil it brings is in the books.
            if (data.Retainers.Values.FirstOrDefault(x => x.Listings.Any(y => ReferenceEquals(y, stack))) is { } unseen)
                unseen.ExplainedGil += (long)sale.GilAfterFees;
            Close(stack);
        }
        // Looks that had missed it waited for gil that was in the wallet already.
        if (data.Looks.Count > 1 && data.Looks[^2].At >= sale.MissedAt)
            data.Looks[^1].Rise += (long)sale.GilAfterFees;
        foreach (var look in data.Looks.Where(x => x.At >= sale.MissedAt))
            look.Explained -= (long)sale.GilAfterFees;
    }

    // Money the books moved themselves. What is left of a rise after this is unexplained.
    private void Explain(long gil)
    {
        foreach (var look in data.Looks)
            look.Explained += gil;
    }

    /// <summary>
    /// Book vanished stacks whose units are confirmed gone and whose price came into the wallet.
    /// All of them within a small margin, or a part of them to the gil, or nothing.
    /// </summary>
    private List<LedgerSale> ProveFromMoney(IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), long> missing,
        IReadOnlyList<long> rises, List<ulong> retainers, DateTimeOffset now)
    {
        var sold = new List<LedgerSale>();
        if (rises.Count == 0 || missing.Count == 0)
            return sold;
        // Only stacks that were missing at the last count for the first time. What went since is not
        // yet confirmed gone, and what was judged before is written off: neither must take the place
        // of one that is due.
        var gone = retainers.SelectMany(id => Open(data.Retainers[id]).Select(x => new Gone(id, data.Retainers[id], x, ProvenFee(id, now))))
            .Where(x => x.Listing is { UnitPrice: > 0, CountsGone: CountsForWallet - 1 }).ToList();
        // An announced sale is in the books already, although its gil has not shown on a retainer yet.
        var announced = new List<TrackedListing>();
        foreach (var message in data.OpenMessages)
            if (StackOf(message, announced) is { } stack)
                announced.Add(stack);
        gone.RemoveAll(x => announced.Any(y => ReferenceEquals(x.Listing, y)));
        static (uint, bool) Line(Gone x) => (x.Listing.ItemId, x.Listing.IsHighQuality);
        bool Left(IEnumerable<Gone> stacks) => stacks.GroupBy(Line)
            .All(x => x.Sum(y => (long)y.Listing.Quantity) <= missing.GetValueOrDefault(x.Key));
        gone.RemoveAll(x => !Left([x]));

        // Where more stacks of a line vanished than units are gone, some came back to the bags.
        var whole = gone.GroupBy(Line).Where(x => Left(x)).SelectMany(x => x).ToList();
        var rates = gone.Select(x => x.Fee).OfType<decimal>().Distinct().ToArray();
        foreach (var rise in rises)
        {
            if (whole.Count > 0 && whole.All(x => x.Fee is not null))
            {
                var paid = whole.Select(x => SaleReconciler.Proceeds(x.Listing.UnitPrice, x.Listing.Quantity, x.Fee!.Value)).ToArray();
                var expected = paid.Aggregate(0UL, (sum, x) => sum + x);
                var shortfall = Math.Min(MostShortfall, paid.Min() - 1);
                if ((ulong)rise >= expected - shortfall && (ulong)rise <= expected + expected / MostExcessShare)
                    return Book(rise, whole.Select(x => (x, x.Fee!.Value)));
            }
            // To the gil, which needs no margin, and at one rate, or it cannot be worked out.
            if (rates.Length <= 1 &&
                SaleReconciler.Explain(gone.Select(x => x.Listing).ToArray(), (ulong)rise, rates.Length == 0 ? null : rates[0]) is { } proof &&
                (rates.Length == 0 || proof.FeePercent == rates[0]))
            {
                var stacks = gone.Where(x => proof.Sold.Any(y => ReferenceEquals(x.Listing, y))).ToArray();
                if (Left(stacks))
                    return Book(rise, stacks.Select(x => (x, proof.FeePercent)));
            }
        }
        return sold;

        List<LedgerSale> Book(long rise, IEnumerable<(Gone Stack, decimal Fee)> stacks)
        {
            var inTheLastLook = rise == data.Looks[^1].Rise;
            foreach (var ((_, state, listing, _), fee) in stacks.ToArray())
            {
                var paid = SaleReconciler.Proceeds(listing.UnitPrice, listing.Quantity, fee);
                Close(listing);
                var seen = listing.LastSeenAt ?? state.At;
                sold.Add(AddSale(now, listing.ItemId, listing.ItemName, listing.IsHighQuality, listing.Quantity, paid,
                    SaleEvidence.Wallet, listing, fee, seen + (now - seen) / 2, messageSeen: false));
            }
            // Gil the last look held already does not come in again after it.
            if (inTheLastLook)
                data.Looks[^1].Explained -= sold.Sum(x => (long)x.GilAfterFees);
            return sold;
        }
    }

    // A stack written off at the last count and proven sold after all: its units come back to be sold.
    private void UndoWriteOff(TrackedListing? listing)
    {
        // One that was there at the count before is not among them.
        if (listing is not { CountsGone: CountsForWallet } || data.LastWriteOff is not { } off)
            return;
        var wanted = listing.Quantity;
        var back = new List<CostLot>();
        foreach (var lot in off.Lots.Where(x => x.ItemId == listing.ItemId && x.IsHighQuality == listing.IsHighQuality).ToArray())
        {
            if (wanted == 0)
                break;
            var units = Math.Min(lot.Units, wanted);
            var cost = units == lot.Units ? lot.Cost : (ulong)((decimal)lot.Cost * units / lot.Units);
            back.Add(lot with { Units = units, Cost = cost });
            lot.Units -= units;
            lot.Cost -= cost;
            wanted -= units;
            if (lot.Units == 0)
                off.Lots.Remove(lot);
            if (data.Days.TryGetValue(off.Day, out var day))
            {
                day.UnitsGone -= Math.Min(day.UnitsGone, units);
                day.CostGone -= Math.Min(day.CostGone, cost);
            }
        }
        data.Lots.InsertRange(0, back);
    }
}
