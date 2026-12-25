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
    // After longer away than this, too much else can have happened to the gil.
    private static readonly TimeSpan MoneyLookLife = TimeSpan.FromDays(7);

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
        var more = retainers.Any(id => data.Retainers[id].Unpaid.Any(x => x.LastSeenAt > data.Looks[^2].At));
        return new[] { data.Looks[^1].Rise, more ? 0 : money - data.Looks[^2].Money - data.Looks[^2].Explained }
            .Where(x => x > 0).Distinct().ToArray();
    }

    private void RememberMoney((long Money, List<ulong> Retainers)? count, DateTimeOffset now)
    {
        if (count is not var (money, retainers))
        {
            data.Looks.Clear();
            return;
        }
        var rise = data.Looks.Count > 0 && Comparable(data.Looks[^1], retainers, now)
            ? money - data.Looks[^1].Money - data.Looks[^1].Explained
            : 0;
        data.Looks.Add(new()
        {
            At = now, Money = money, Retainers = retainers, Rise = rise,
            // Announced sales whose gil may not have been seen yet must not look like new gil later.
            Explained = data.OpenMessages.Sum(x => (long)x.GilAfterFees),
        });
        if (data.Looks.Count > 2)
            data.Looks.RemoveRange(0, data.Looks.Count - 2);
        Revision++;
    }

    // Money the books moved themselves. What is left of a rise after this is unexplained.
    private void Explain(long gil)
    {
        foreach (var look in data.Looks)
            look.Explained += gil;
        // A sale booked after the last look may be what that look saw come in. It pays only once.
        if (gil > 0 && data.Looks.Count > 0)
            data.Looks[^1].Rise -= gil;
    }

    /// <summary>
    /// Book vanished stacks whose units are confirmed gone and whose price came into the wallet.
    /// All of them within a small margin, or a part of them to the gil, or nothing.
    /// </summary>
    private List<LedgerSale> ProveFromMoney(IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), long> missing,
        IReadOnlyList<long> rises, List<ulong> retainers, DateTimeOffset now)
    {
        // Only stacks that were already missing at the last count: what went since is not yet
        // confirmed gone, and must not take the place of one that is.
        var sold = new List<LedgerSale>();
        if (rises.Count == 0 || missing.Count == 0)
            return sold;
        var gone = retainers.SelectMany(id => data.Retainers[id].Unpaid.Select(x => new Gone(id, data.Retainers[id], x, ProvenFee(id, now))))
            .Where(x => x.Listing.UnitPrice > 0 && x.Listing.LastSeenAt <= data.Looks[^2].At).ToList();
        // An announced sale is in the books already, although its gil never showed on a retainer.
        foreach (var message in data.OpenMessages)
        {
            var theirs = gone.Where(x => (message.RetainerId == 0 || message.RetainerId == x.RetainerId) &&
                    x.Listing.ItemId == message.ItemId && x.Listing.IsHighQuality == message.IsHighQuality &&
                    x.Listing.Quantity == message.Quantity)
                .OrderByDescending(x => SaleReconciler.FeeFor(x.Listing.UnitPrice, message.Quantity, message.GilAfterFees) is not null)
                .FirstOrDefault();
            if (theirs is not null)
                gone.Remove(theirs);
        }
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
                    return Book(whole.Select(x => (x, x.Fee!.Value)));
            }
            // To the gil, which needs no margin, and at one rate, or it cannot be worked out.
            if (rates.Length <= 1 &&
                SaleReconciler.Explain(gone.Select(x => x.Listing).ToArray(), (ulong)rise, rates.Length == 0 ? null : rates[0]) is { } proof &&
                (rates.Length == 0 || proof.FeePercent == rates[0]))
            {
                var stacks = gone.Where(x => proof.Sold.Any(y => ReferenceEquals(x.Listing, y))).ToArray();
                if (Left(stacks))
                    return Book(stacks.Select(x => (x, proof.FeePercent)));
            }
        }
        return sold;

        List<LedgerSale> Book(IEnumerable<(Gone Stack, decimal Fee)> stacks)
        {
            foreach (var ((_, state, listing, _), fee) in stacks.ToArray())
            {
                var paid = SaleReconciler.Proceeds(listing.UnitPrice, listing.Quantity, fee);
                state.Unpaid.RemoveAll(x => ReferenceEquals(x, listing));
                var seen = listing.LastSeenAt ?? state.At;
                sold.Add(AddSale(now, listing.ItemId, listing.ItemName, listing.IsHighQuality, listing.Quantity, paid,
                    SaleEvidence.Wallet, listing, fee, seen + (now - seen) / 2, messageSeen: false));
            }
            return sold;
        }
    }

    // A stack written off at the last count and proven sold after all: its units come back to be sold.
    private void UndoWriteOff(TrackedListing? listing)
    {
        if (listing?.LastSeenAt is not { } seen || data.LastWriteOff is not { } off || seen > off.LastThere)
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
