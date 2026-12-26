using System.Globalization;
using SmartUndercutBot.Core.Models;

namespace SmartUndercutBot.Core.Services;

/// <summary>
/// The trading books: what was bought, what it cost, what sold, what is still held,
/// and what each shopping trip came to.
///
/// Three rules keep the figures honest:
/// <list type="bullet">
/// <item>Profit is claimed only on units whose cost is on record. Everything else that
/// sold is reported as income of unknown cost.</item>
/// <item>A sale needs proof: the game's own message, a vanished listing whose exact proceeds
/// turned up in its retainer's gil, or stock that is gone and was paid into the wallet.
/// Nothing is inferred from a missing slot.</item>
/// <item>Stock that disappears without a sale is written off visibly, not quietly
/// turned into profit or loss.</item>
/// </list>
/// Everything here is bookkeeping. It never decides to buy or sell anything.
/// </summary>
public sealed partial class TradeLedger
{
    /// <summary>How long individual sales are kept. Day totals are kept far longer.</summary>
    public static readonly TimeSpan SaleLife = TimeSpan.FromDays(35);
    /// <summary>How long a measured seller fee is believed when the game gave no end date. Rates move.</summary>
    public static readonly TimeSpan FeeLife = TimeSpan.FromDays(3);
    private const int MaximumSales = 6_000;
    private const int MaximumTrips = 150;
    private const int MaximumDays = 400;
    // Retainer checks after which gil and listings that still do not add up are
    // written off, rather than being held against the next sale for ever.
    private const int UnsettledVisitLimit = 3;
    private static readonly TimeSpan LateMessageWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan OpenMessageLife = TimeSpan.FromDays(3);
    // A complete check opens every retainer the character has. One that this many in a row did
    // not come by has been dismissed. A month away from the game has no checks and says nothing.
    private const int ChecksUntilRetainerIsGone = 10;
    // A retainer nobody has opened for this long is no longer selling for us.
    private static readonly TimeSpan RetainerInUse = TimeSpan.FromDays(3);

    private readonly object sync = new();
    private readonly TimeZoneInfo localTime;
    private readonly TradeLedgerData data;
    private DateTimeOffset? lastRunningAt;
    private double runningSeconds;

    public TradeLedger(TradeLedgerData? saved = null, TimeZoneInfo? localTime = null)
    {
        data = saved ?? new();
        data.Looks ??= [];
        FillInOlderFile();
        this.localTime = localTime ?? TimeZoneInfo.Local;
    }

    /// <summary>Changes whenever there is something new to save.</summary>
    public long Revision { get; private set; }

    public DateTimeOffset? StartedAt { get { lock (sync) return data.StartedAt; } }

    // ---- Purchases and stock -------------------------------------------------

    public void RecordPurchase(DateTimeOffset at, uint itemId, string itemName, bool highQuality, uint units, ulong cost,
        string world, uint expectedUnitPrice = 0, decimal expectedDaysToSell = 0m, ulong expectedProfit = 0, long tripId = 0)
    {
        if (itemId == 0 || units == 0)
            return;
        lock (sync)
        {
            data.Lots.Add(new()
            {
                ItemId = itemId, ItemName = itemName, IsHighQuality = highQuality, AcquiredAt = at, Units = units,
                Cost = cost, Source = CostSource.Purchase, World = world, ExpectedUnitPrice = expectedUnitPrice,
                ExpectedDaysToSell = Math.Max(0m, expectedDaysToSell), TripId = tripId,
            });
            var day = Day(at);
            day.Purchases++;
            day.UnitsBought += units;
            day.Spent += cost;
            Explain(-(long)cost);
            if (Trip(tripId) is { } trip)
            {
                trip.Purchases++;
                trip.UnitsBought += units;
                trip.Spent += cost;
                trip.ExpectedProfit += expectedProfit;
            }
            Changed(at);
        }
    }

    /// <summary>
    /// Bring the books in line with a complete count of what is held for trade.
    ///
    /// The first count opens the books: stock covered by an average cost saved earlier
    /// enters at that cost, the rest as stock of unknown cost. After that a difference
    /// has to show up in two counts running before it is believed, because a sale or a
    /// purchase in the middle of a count looks exactly like missing or extra stock.
    /// </summary>
    /// <param name="savedCosts">Average unit cost and the units it covers, by item.</param>
    /// <param name="wallet">The character's own gil, or zero when it cannot be read.</param>
    /// <param name="paid">Receives the sales the wallet proved.</param>
    /// <returns>Units written off because they left without a recorded sale.</returns>
    public long Reconcile(IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), HeldStock> held, DateTimeOffset now,
        IReadOnlyDictionary<uint, (uint UnitCost, uint Units)>? savedCosts = null, uint wallet = 0,
        List<LedgerSale>? paid = null)
    {
        ArgumentNullException.ThrowIfNull(held);
        lock (sync)
        {
            var money = CountMoney(wallet);
            if (!data.Opened)
            {
                Open(held, now, savedCosts);
                RememberMoney(money, now);
                return 0;
            }
            data.LastWriteOff = null;
            SettleTakenSales();
            var writtenOff = 0L;
            var tracked = data.Lots.GroupBy(x => (x.ItemId, x.IsHighQuality))
                .ToDictionary(x => x.Key, x => x.Sum(y => (long)y.Units));
            // What is about to be written off may have been sold, and paid into the wallet.
            var missing = tracked.Keys.Select(key => (key, Units: Math.Min(
                    tracked[key] - (held.GetValueOrDefault(key)?.Units ?? 0), -data.HoldingGaps.GetValueOrDefault(GapKey(key)))))
                .Where(x => x.Units > 0).ToDictionary(x => x.key, x => x.Units);
            var sold = money is var (total, retainers)
                ? ProveFromMoney(missing, Rises(total, retainers, now), retainers, now)
                : [];
            paid?.AddRange(sold);
            foreach (var line in sold.GroupBy(x => (x.ItemId, x.IsHighQuality)))
            {
                var units = line.Sum(x => (long)x.Quantity);
                tracked[line.Key] -= units;
                data.HoldingGaps[GapKey(line.Key)] += units;
            }
            foreach (var key in tracked.Keys.Union(held.Keys).ToArray())
            {
                var gap = (held.GetValueOrDefault(key)?.Units ?? 0) - tracked.GetValueOrDefault(key);
                var name = GapKey(key);
                var before = data.HoldingGaps.GetValueOrDefault(name);
                if (gap == before && gap == 0)
                {
                    data.HoldingGaps.Remove(name);
                    continue;
                }
                var confirmed = Math.Sign(gap) == Math.Sign(before) ? Math.Sign(gap) * Math.Min(Math.Abs(gap), Math.Abs(before)) : 0;
                if (confirmed > 0)
                    data.Lots.Add(UnknownLot(key, held[key].ItemName, (uint)Math.Min(uint.MaxValue, confirmed), now));
                else if (confirmed < 0)
                {
                    var taken = Take(key.ItemId, key.IsHighQuality, (uint)Math.Min(uint.MaxValue, -confirmed));
                    var day = Day(now);
                    day.UnitsGone += (ulong)taken.Sum(x => (long)x.Units);
                    day.CostGone += taken.Aggregate(0UL, (sum, x) => sum + x.Cost);
                    (data.LastWriteOff ??= new() { Day = DayKey(DateOf(now)) }).Lots.AddRange(taken);
                    writtenOff += -confirmed;
                }
                if (gap - confirmed == 0)
                    data.HoldingGaps.Remove(name);
                else
                    data.HoldingGaps[name] = gap - confirmed;
                Changed(now);
            }
            RememberMoney(money, now);
            return writtenOff;
        }
    }

    private void Open(IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), HeldStock> held, DateTimeOffset now,
        IReadOnlyDictionary<uint, (uint UnitCost, uint Units)>? savedCosts)
    {
        var opening = new List<CostLot>();
        // One average covers both qualities of an item, and the lines traded at a cost
        // are high-quality ones, so those units take it first.
        foreach (var item in held.GroupBy(x => x.Key.ItemId))
        {
            var saved = savedCosts?.GetValueOrDefault(item.Key) ?? default;
            var covered = (long)saved.Units;
            foreach (var (key, stock) in item.OrderByDescending(x => x.Key.IsHighQuality))
            {
                var recorded = data.Lots.Where(x => x.ItemId == key.ItemId && x.IsHighQuality == key.IsHighQuality)
                    .Sum(x => (long)x.Units);
                covered = Math.Max(0, covered - recorded);
                var older = Math.Max(0, stock.Units - recorded);
                var costed = saved.UnitCost == 0 ? 0 : Math.Min(older, covered);
                covered -= costed;
                if (older - costed > 0)
                    opening.Add(UnknownLot(key, stock.ItemName, (uint)Math.Min(uint.MaxValue, older - costed), now));
                if (costed > 0)
                    opening.Add(UnknownLot(key, stock.ItemName, (uint)costed, now) with
                    {
                        Cost = saved.UnitCost * (ulong)costed,
                        Source = CostSource.SavedAverage,
                    });
            }
        }
        // Whatever was here first sells first.
        data.Lots.InsertRange(0, opening);
        data.Opened = true;
        Changed(now);
    }

    public IReadOnlyList<HeldPosition> Positions()
    {
        lock (sync)
            return data.Lots.GroupBy(x => (x.ItemId, x.IsHighQuality)).Select(x => new HeldPosition(
                    x.Key.ItemId, x.Last().ItemName, x.Key.IsHighQuality,
                    x.Aggregate(0UL, (sum, y) => sum + y.Units),
                    x.Where(y => y.Source != CostSource.Unknown).Aggregate(0UL, (sum, y) => sum + y.Units),
                    x.Aggregate(0UL, (sum, y) => sum + y.Cost),
                    x.Min(y => y.AcquiredAt)))
                .OrderByDescending(x => x.Cost).ToArray();
    }

    // ---- Sales ---------------------------------------------------------------

    /// <summary>
    /// Book a sale the game announced. Returns null when the same sale had already been
    /// proven by its retainer's gil and this is only its message catching up.
    /// </summary>
    public LedgerSale? RecordSaleMessage(RetainerSale sale)
    {
        ArgumentNullException.ThrowIfNull(sale);
        if (sale.ItemId == 0 || sale.Quantity == 0)
            return null;
        lock (sync)
        {
            // A sale the wallet proved may have assumed an older fee, so any rate on its price is it.
            var known = data.Sales.FindLastIndex(x => !x.MessageSeen && x.ItemId == sale.ItemId &&
                x.IsHighQuality == sale.IsHighQuality && x.Quantity == sale.Quantity &&
                (x.GilAfterFees == sale.GilAfterFees || x.Evidence == SaleEvidence.Wallet &&
                    SaleReconciler.FeeFor(x.AskingUnitPrice, x.Quantity, sale.GilAfterFees) is not null) &&
                (sale.At - x.At).Duration() <= LateMessageWindow);
            if (known >= 0)
            {
                data.Sales[known] = data.Sales[known] with { MessageSeen = true };
                Changed(sale.At);
                return null;
            }

            // The listing it came from supplies the asking price, its age and the fee.
            // Which retainer it was only matters for the fee, so a town that is known
            // to be another one rules a retainer out and nothing else does.
            var stacks = data.Retainers
                .Where(x => sale.TownId == 0 || x.Value.TownId == 0 || x.Value.TownId == sale.TownId)
                .SelectMany(x => x.Value.Listings.Concat(x.Value.Unpaid).Select(y => (RetainerId: x.Key, Listing: y)))
                .Where(x => x.Listing.ItemId == sale.ItemId && x.Listing.IsHighQuality == sale.IsHighQuality &&
                            x.Listing.Quantity == sale.Quantity)
                .Select(x => (x.RetainerId, x.Listing, Fee: SaleReconciler.FeeFor(x.Listing.UnitPrice, sale.Quantity, sale.GilAfterFees),
                    Usual: ProvenFee(x.RetainerId, sale.At) is { } usual && x.Listing.UnitPrice > 0 &&
                           SaleReconciler.Proceeds(x.Listing.UnitPrice, sale.Quantity, usual) == sale.GilAfterFees ? usual : (decimal?)null))
                .ToArray();
            // Several retainers sell the same line at different prices, and what a cheaper stack
            // brings without a fee can be what the dearer one brings with it. The stack that fits
            // the fee already proven is the one, and only when none does can the fee have changed.
            var match = stacks.OrderByDescending(x => x.Usual.HasValue).ThenByDescending(x => x.Fee.HasValue)
                .ThenBy(x => x.Listing.FirstSeenAt).FirstOrDefault();
            var fee = match.Usual ?? match.Fee;
            var likely = stacks.Where(x => x.Usual.HasValue == match.Usual.HasValue && x.Fee.HasValue == match.Fee.HasValue);
            if (fee is { } percent && stacks.All(x => x.Usual is null) && stacks.All(x => x.Fee is null || x.Fee == percent))
            {
                if (sale.TownId != 0)
                    data.TownFees[sale.TownId] = new(percent, sale.At, sale.At + FeeLife);
                else
                    data.RetainerFees[match.RetainerId] = new(percent, sale.At, sale.At + FeeLife);
            }
            var owners = stacks.Select(x => x.RetainerId).Distinct().ToArray();
            data.OpenMessages.Add(new(sale.At, sale.ItemId, sale.IsHighQuality, sale.Quantity, sale.GilAfterFees,
                owners.Length == 1 ? owners[0] : 0, sale.TownId));
            return AddSale(sale.At, sale.ItemId, sale.ItemName, sale.IsHighQuality, sale.Quantity, sale.GilAfterFees,
                SaleEvidence.Message, fee.HasValue ? match.Listing : null, fee, sale.At,
                missedBefore: likely.All(x => x.Listing.CountsGone > 0));
        }
    }

    /// <summary>
    /// Compare a retainer with the last look at it. Listings that disappeared are matched to
    /// the retainer's gil first and to sale messages second; whatever cannot be proven stays
    /// open for a few more visits, because the list and the gil are not always refreshed at
    /// the same moment.
    /// </summary>
    /// <param name="newVisit">False when the retainer is looked at again before it was dismissed.</param>
    public RetainerFindings ObserveRetainer(ulong retainerId, uint townId, uint gil,
        IEnumerable<TrackedListing> listings, DateTimeOffset now, bool newVisit)
    {
        ArgumentNullException.ThrowIfNull(listings);
        if (retainerId == 0)
            return RetainerFindings.Nothing;
        lock (sync)
        {
            var current = listings.Select(x => x with { FirstSeenAt = now, AgeKnown = true, LastSeenAt = null }).ToList();
            if (!data.Retainers.TryGetValue(retainerId, out var state))
            {
                data.Retainers[retainerId] = new()
                {
                    At = now, OpenedAt = now, TownId = townId, ExplainedGil = gil, Gil = gil,
                    Listings = current.Select(x => x with { AgeKnown = false }).ToList(),
                };
                Changed(now);
                return RetainerFindings.Nothing;
            }

            if (newVisit)
                state.OpenedAt = now;
            var gone = CarryOver(state.Listings, current, out var added);
            // A stack that was missing for one look and is back at the same price, with no gil to
            // show for it, was probably only misread. It keeps its age instead of starting over.
            // It may also be the refill of a sale whose gil is late, so the proof stays open.
            if (gil <= state.ExplainedGil)
            {
                var missing = state.Unpaid.ToList();
                foreach (var listing in added)
                    if (missing.FindIndex(x => x.SameStack(listing) && x.UnitPrice == listing.UnitPrice) is >= 0 and var back)
                    {
                        listing.FirstSeenAt = missing[back].FirstSeenAt;
                        listing.AgeKnown = missing[back].AgeKnown;
                        missing.RemoveAt(back);
                    }
            }
            foreach (var listing in gone)
                listing.LastSeenAt = state.At;
            state.Unpaid.AddRange(gone);
            state.Listings = current;
            // One that has just moved still has sales open in the city it came from.
            uint[] towns = [state.TownId, townId];
            if (townId != 0)
                state.TownId = townId;

            // The gil speaks first. It names the stacks that sold and exactly what each brought,
            // so a message is only ever set against the sale it announced, and not against a
            // stack another retainer sells for almost the same.
            var found = new List<LedgerSale>();
            var confirmed = 0;
            var announced = 0L;
            // What may have come in: the rise over what the books expect, over what it held at the
            // last look when that was something else, or all of it if the player has emptied it
            // since. Gil taken out by hand leaves no other trace. An unchanged balance says that
            // nothing came in, however well a stack would fit it.
            var expected = state.ExplainedGil;
            var rises = gil == expected ? [] : new[]
            {
                gil - expected, state.SeenGil is { } seen ? gil - seen : 0, expected > 0 ? gil : 0,
            }.Where(x => x > 0).Distinct().ToArray();
            var usualFee = ProvenFee(retainerId, now);
            decimal? Prove()
            {
                // The likely case first: everything open was sold, or everything that has gone
                // since the last look. Only then a part of it, at the usual fee if at all possible.
                gone.RemoveAll(x => !state.Unpaid.Any(y => ReferenceEquals(x, y)));
                var open = rises.Where(x => x > announced).Select(x => (Rise: x, Gil: (ulong)(x - announced))).ToArray();
                foreach (var stacks in new[] { state.Unpaid, gone })
                    foreach (var (rise, amount) in open)
                        if (SaleReconciler.FeeForAll(stacks, amount) is { } all)
                            return Book(rise, stacks.ToArray(), all);
                foreach (var rate in new[] { usualFee, null }.Distinct())
                    foreach (var (rise, amount) in open)
                        if (SaleReconciler.Explain(state.Unpaid, amount, rate) is { } proof)
                            return Book(rise, proof.Sold, proof.FeePercent);
                return null;
            }

            decimal Book(long rise, IReadOnlyList<TrackedListing> sold, decimal rate)
            {
                BookProvenSales(retainerId, towns, state, sold, rate, now, found, ref confirmed);
                // What was already open at the last look stays open.
                state.ExplainedGil = state.SeenGil is { } seen && seen > expected && rise == gil - seen ? expected + rise : gil;
                return rate;
            }

            var fee = Prove();
            if (fee is null && rises.Length > 0 &&
                (announced = MatchMessages(retainerId, towns, state, rises[0], usualFee, ref confirmed)) > 0)
                fee = Prove();

            // Still at the lower figure at the next visit, or up from it by exactly the announced
            // sales: the gil was taken out and is not coming.
            if (gil < state.ExplainedGil && state.SeenGil is { } before && gil == before + announced && (newVisit || announced > 0))
                state.ExplainedGil = gil;
            var residual = gil - state.ExplainedGil;
            state.SeenGil = residual == 0 ? null : residual > 0 ? gil : Math.Min(gil, (state.SeenGil ?? gil) + announced);

            // Each stack gets its own few visits. While sales kept coming, one shared count wrote
            // off stacks that had only just gone.
            if (newVisit)
                foreach (var listing in state.Unpaid)
                    listing.VisitsUnpaid++;
            // Filling the slots a sale has freed is a visit as well, so they are used up before all
            // stock has been counted twice. Until then it stays open for the wallet, and for that alone.
            state.OpenForWallet.AddRange(state.Unpaid.Where(x => x.VisitsUnpaid >= UnsettledVisitLimit && x.CountsGone < CountsForWallet));
            var withdrawn = state.Unpaid.RemoveAll(x => x.VisitsUnpaid >= UnsettledVisitLimit);
            var unexplained = 0UL;
            if (residual == 0)
                state.UnsettledVisits = 0;
            else if (newVisit && ++state.UnsettledVisits >= UnsettledVisitLimit)
            {
                if (residual > 0)
                {
                    unexplained = (ulong)residual;
                    Day(now).UnexplainedIncome += unexplained;
                    Explain((long)unexplained);
                }
                state.ExplainedGil = gil;
                state.SeenGil = null;
                state.UnsettledVisits = 0;
            }
            state.At = now;
            state.Gil = gil;
            Changed(now);
            return new(found, confirmed, fee, unexplained, withdrawn);
        }
    }

    /// <summary>Gil taken from a retainer. It moves the money, it does not earn it.</summary>
    public void RecordCollected(ulong retainerId, uint amount, DateTimeOffset now)
    {
        if (amount == 0)
            return;
        lock (sync)
        {
            if (data.Retainers.TryGetValue(retainerId, out var state))
            {
                state.ExplainedGil -= amount;
                if (state.Gil is { } held)
                    state.Gil = held - Math.Min(held, amount);
                if (state.SeenGil is { } seen)
                    state.SeenGil = Math.Max(0, seen - amount);
            }
            Day(now).Collected += amount;
            Changed(now);
        }
    }

    /// <summary>
    /// Book vanished stacks that the gil proves were sold. One that a message had announced is
    /// in the books already and is only ticked off.
    /// </summary>
    private void BookProvenSales(ulong retainerId, uint[] towns, RetainerState state, IReadOnlyList<TrackedListing> proven, decimal fee,
        DateTimeOffset now, List<LedgerSale> found, ref int confirmed)
    {
        state.Unpaid.RemoveAll(x => proven.Any(y => ReferenceEquals(x, y)));
        ulong Paid(TrackedListing x) => SaleReconciler.Proceeds(x.UnitPrice, x.Quantity, fee);
        var messages = MessagesFor(retainerId, towns).ToList();
        var unannounced = new List<TrackedListing>();
        foreach (var listing in proven)
        {
            var paid = Paid(listing);
            if (messages.Find(x => x.ItemId == listing.ItemId && x.Quantity == listing.Quantity && x.GilAfterFees == paid) is { } message)
            {
                messages.Remove(message);
                data.OpenMessages.Remove(message);
                confirmed++;
            }
            else
                unannounced.Add(listing);
        }
        // Prices changed after the last look, by a visit that broke off, fit the gil too when
        // their sum is the same. The messages then name other amounts for the same stacks. Only
        // those that can be about no other retainer count here: several sell the same lines.
        if (unannounced.Count > 1)
        {
            var theirs = new List<OpenSaleMessage>();
            foreach (var listing in unannounced)
                if (messages.Find(x => x.RetainerId == retainerId && x.ItemId == listing.ItemId &&
                        x.Quantity == listing.Quantity && x.IsHighQuality == listing.IsHighQuality) is { } message)
                {
                    messages.Remove(message);
                    theirs.Add(message);
                }
            if (theirs.Count == unannounced.Count &&
                theirs.Sum(x => (decimal)x.GilAfterFees) == unannounced.Sum(x => (decimal)Paid(x)))
            {
                theirs.ForEach(x => data.OpenMessages.Remove(x));
                confirmed += theirs.Count;
                unannounced.Clear();
            }
        }
        foreach (var listing in unannounced)
        {
            // Sold at some point since the last look at it. The middle of that gap is the least
            // biased guess at how long it took.
            var seen = listing.LastSeenAt ?? state.At;
            found.Add(AddSale(now, listing.ItemId, listing.ItemName, listing.IsHighQuality, listing.Quantity, Paid(listing),
                SaleEvidence.RetainerGil, listing, fee, seen + (now - seen) / 2, messageSeen: false, missedBefore: listing.CountsGone > 0));
        }
        var reading = new SellerFeeReading(fee, now, now + FeeLife);
        if (state.TownId != 0)
            data.TownFees[state.TownId] = reading;
        else
            data.RetainerFees[retainerId] = reading;
    }

    /// <summary>
    /// Set announced sales against vanished stacks where the gil alone does not settle it.
    /// The certain ones first, so that a likely one never takes another message's stack.
    /// </summary>
    /// <param name="rise">
    /// What came in. No more messages are used than it can pay for: a stack may have been taken
    /// down, and the message be about one on another retainer.
    /// </param>
    /// <returns>What those sales brought.</returns>
    private long MatchMessages(ulong retainerId, uint[] towns, RetainerState state, long rise, decimal? usualFee, ref int confirmed)
    {
        var brought = 0L;
        foreach (var exactly in new[] { true, false })
            foreach (var message in MessagesFor(retainerId, towns))
            {
                var paid = brought + (long)message.GilAfterFees;
                var index = exactly
                    ? rise >= paid ? FindExactly(state.Unpaid, message, usualFee) : -1
                    : rise == paid || rise > paid && message.RetainerId == retainerId
                        ? state.Unpaid.FindIndex(x => x.ItemId == message.ItemId && x.Quantity == message.Quantity &&
                                                      x.IsHighQuality == message.IsHighQuality)
                        : -1;
                if (index < 0)
                    continue;
                state.Unpaid.RemoveAt(index);
                data.OpenMessages.Remove(message);
                state.ExplainedGil += (long)message.GilAfterFees;
                brought = paid;
                confirmed++;
            }
        return brought;
    }

    /// <summary>
    /// The messages that can be about this retainer, its own before those several could have
    /// caused. Taking one of the latter while its own is waiting leaves that one to nobody, and
    /// the retainer whose sale was really meant would have it booked again.
    ///
    /// A city rules a message out only while some retainer sells there. Should the game ever
    /// number them differently, no message would fit any retainer and every sale would count twice.
    /// </summary>
    private OpenSaleMessage[] MessagesFor(ulong retainerId, uint[] towns) => data.OpenMessages
        .Where(x => x.RetainerId == retainerId || x.RetainerId == 0 && (x.TownId == 0 || towns.Contains(0u) || towns.Contains(x.TownId) ||
                                                                       data.Retainers.Values.All(y => y.TownId != x.TownId)))
        .OrderByDescending(x => x.RetainerId == retainerId).ToArray();

    // The vanished stack whose price gives exactly this much at the retainer's fee, or at any fee
    // while that is not known. Where none does, the price was changed after the last look, and any
    // stack of that size will do if the sale cannot have been another retainer's.
    // Several of them sell the same line a gil apart. Taking the wrong one's message books its
    // sale a second time, from its gil, once it is looked at.
    private static int FindExactly(List<TrackedListing> unpaid, OpenSaleMessage message, decimal? knownFee) =>
        unpaid.FindIndex(x => x.ItemId == message.ItemId && x.Quantity == message.Quantity &&
            Enumerable.Range(0, SaleReconciler.MaximumFeePercent + 1).Any(fee => (knownFee ?? fee) == fee &&
                SaleReconciler.Proceeds(x.UnitPrice, x.Quantity, fee) == message.GilAfterFees));

    // Give every listing still there the age it already had. Twins keep their own
    // slot's age when they can. Returns the listings that are no longer there.
    private static List<TrackedListing> CarryOver(List<TrackedListing> before, List<TrackedListing> now,
        out IReadOnlyList<TrackedListing> added)
    {
        var left = new List<TrackedListing>(before);
        var known = new bool[now.Count];
        foreach (var sameSlot in new[] { true, false })
            for (var i = 0; i < now.Count; i++)
            {
                if (known[i])
                    continue;
                var index = left.FindIndex(x => x.SameStack(now[i]) && (!sameSlot || x.Slot == now[i].Slot));
                if (index < 0)
                    continue;
                now[i].FirstSeenAt = left[index].FirstSeenAt;
                now[i].AgeKnown = left[index].AgeKnown;
                left.RemoveAt(index);
                known[i] = true;
            }
        added = now.Where((_, i) => !known[i]).ToArray();
        return left;
    }

    private LedgerSale AddSale(DateTimeOffset at, uint itemId, string itemName, bool highQuality, uint quantity,
        ulong gilAfterFees, SaleEvidence evidence, TrackedListing? listing, decimal? fee, DateTimeOffset soldAround,
        bool messageSeen = true, bool missedBefore = true)
    {
        UndoWriteOff(listing);
        Explain((long)gilAfterFees);
        // A stack that was gone at the last look may be what that look saw come in. It pays only once.
        if (missedBefore && data.Looks.Count > 0)
            data.Looks[^1].Rise -= (long)gilAfterFees;
        var parts = Take(itemId, highQuality, quantity);
        var costed = parts.Where(x => x.Source != CostSource.Unknown).ToArray();
        var planned = parts.Where(x => x.ExpectedUnitPrice > 0).ToArray();
        decimal Weighted(IReadOnlyCollection<CostLot> lots, Func<CostLot, decimal> value) =>
            lots.Sum(x => value(x) * x.Units) / lots.Sum(x => (decimal)x.Units);

        var sale = new LedgerSale(at, itemId, itemName, highQuality, quantity, gilAfterFees, evidence,
            (uint)costed.Sum(x => (long)x.Units), costed.Aggregate(0UL, (sum, x) => sum + x.Cost),
            listing?.UnitPrice ?? 0, fee,
            listing is null ? null : Math.Max(0m, (decimal)(soldAround - listing.FirstSeenAt).TotalDays),
            listing?.AgeKnown ?? true,
            costed.Length == 0 ? null : Weighted(costed, x => Math.Max(0m, (decimal)(soldAround - x.AcquiredAt).TotalDays)),
            planned.Length == 0 ? 0 : (uint)Weighted(planned, x => x.ExpectedUnitPrice),
            planned.Length == 0 ? 0m : Weighted(planned, x => x.ExpectedDaysToSell),
            messageSeen);
        data.Sales.Add(sale);
        if (data.Sales.Count > 1 && data.Sales[^2].At > at)
            data.Sales.Sort((a, b) => a.At.CompareTo(b.At));

        var day = Day(at);
        day.Sales++;
        day.UnitsSold += quantity;
        day.Revenue += gilAfterFees;
        day.CostedRevenue += sale.CostedRevenue;
        day.CostOfSales += sale.Cost;
        if (listing is not null && (ulong)listing.UnitPrice * quantity is var gross && gross > gilAfterFees)
            day.SellerFees += gross - gilAfterFees;
        foreach (var part in costed)
            if (Trip(part.TripId) is { } trip)
            {
                trip.UnitsSold += part.Units;
                trip.Revenue += (ulong)((decimal)gilAfterFees * part.Units / quantity);
                trip.CostOfSold += part.Cost;
            }
        Changed(at);
        return sale;
    }

    // Take units out of the books, oldest first. Returns the parts taken, each with
    // its share of the cost.
    private List<CostLot> Take(uint itemId, bool highQuality, uint units)
    {
        var parts = new List<CostLot>();
        for (var i = 0; i < data.Lots.Count && units > 0;)
        {
            var lot = data.Lots[i];
            if (lot.ItemId != itemId || lot.IsHighQuality != highQuality)
            {
                i++;
                continue;
            }
            var taken = Math.Min(lot.Units, units);
            var cost = taken == lot.Units ? lot.Cost : (ulong)((decimal)lot.Cost * taken / lot.Units);
            parts.Add(lot with { Units = taken, Cost = cost });
            lot.Units -= taken;
            lot.Cost -= cost;
            units -= taken;
            if (lot.Units == 0)
                data.Lots.RemoveAt(i);
            else
                i++;
        }
        return parts;
    }

    // ---- Seller fees ---------------------------------------------------------

    /// <summary>The rates a retainer vocate quoted, by town.</summary>
    public void RecordTownFees(IEnumerable<KeyValuePair<uint, decimal>> rates, DateTimeOffset now, DateTimeOffset? validUntil)
    {
        ArgumentNullException.ThrowIfNull(rates);
        lock (sync)
        {
            foreach (var (town, percent) in rates)
                if (town != 0 && percent is >= 0m and < 100m)
                    data.TownFees[town] = new(percent, now, validUntil is { } until && until > now ? until : now + FeeLife);
            Changed(now);
        }
    }

    /// <summary>The seller fee proven for this retainer's market, or null when nothing recent proves one.</summary>
    public decimal? SellerFee(ulong retainerId, DateTimeOffset now)
    {
        lock (sync)
            return FeeReading(retainerId, now)?.Percent;
    }

    // What the last sales or a vocate said, not what the sell window shows.
    private decimal? ProvenFee(ulong retainerId, DateTimeOffset now) =>
        FeeReading(retainerId, now) is { FromWindow: false } known ? known.Percent : null;

    // The most trustworthy rate on record that still counts.
    private SellerFeeReading? FeeReading(ulong retainerId, DateTimeOffset now)
    {
        var town = data.Retainers.GetValueOrDefault(retainerId)?.TownId ?? 0;
        return new[]
            {
                town == 0 ? null : data.TownFees.GetValueOrDefault(town),
                data.RetainerFees.GetValueOrDefault(retainerId),
            }
            .Where(x => x is not null && now <= x.ValidUntil)
            .OrderBy(x => x!.FromWindow).ThenByDescending(x => x!.ObservedAt)
            .FirstOrDefault();
    }

    /// <summary>The rate the sell window showed for one retainer. Never replaces a proven one.</summary>
    public void RecordShownFee(ulong retainerId, decimal percent, DateTimeOffset now)
    {
        if (retainerId == 0 || percent is < 0m or >= 100m)
            return;
        lock (sync)
        {
            if (data.RetainerFees.GetValueOrDefault(retainerId) is { } known && now <= known.ValidUntil &&
                (!known.FromWindow || known.Percent == percent && now - known.ObservedAt < TimeSpan.FromHours(1)))
                return;
            data.RetainerFees[retainerId] = new(percent, now, now + FeeLife, FromWindow: true);
            Changed(now);
        }
    }

    /// <summary>
    /// The fee to plan purchases with: the highest among the retainers in use, and the
    /// full rate for any whose fee is not proven, because any of them may end up selling
    /// what is bought.
    /// </summary>
    public decimal PlanningFee(DateTimeOffset now, decimal unknown = 5m)
    {
        ulong[] inUse;
        lock (sync)
            inUse = data.Retainers.Where(x => x.Value.At >= now - RetainerInUse).Select(x => x.Key).ToArray();
        return inUse.Length == 0 ? unknown : inUse.Max(x => SellerFee(x, now) ?? unknown);
    }

    /// <summary>Retainers seen lately, with the town they sell in and the fee proven there.</summary>
    public IReadOnlyList<(ulong RetainerId, uint TownId, int Listings, decimal? FeePercent)> RetainersInUse(DateTimeOffset now)
    {
        lock (sync)
            return data.Retainers.Where(x => x.Value.At >= now - RetainerInUse)
                .Select(x => (x.Key, x.Value.TownId, x.Value.Listings.Count, SellerFee(x.Key, now))).ToArray();
    }

    public IReadOnlyDictionary<uint, SellerFeeReading> TownFees { get { lock (sync) return new Dictionary<uint, SellerFeeReading>(data.TownFees); } }

    // ---- Trips ---------------------------------------------------------------

    public long BeginTrip(TripKind kind, DateTimeOffset now, IEnumerable<string> worlds, ulong forecastProfit = 0, ulong gilAtStart = 0)
    {
        lock (sync)
        {
            CloseOpenTrips("Replaced by a new trip", now);
            var trip = new TripRecord
            {
                Id = data.NextTripId++, Kind = kind, StartedAt = now, Worlds = worlds?.ToList() ?? [],
                ForecastProfit = forecastProfit, GilAtStart = gilAtStart,
            };
            data.Trips.Add(trip);
            if (data.Trips.Count > MaximumTrips)
                data.Trips.RemoveRange(0, data.Trips.Count - MaximumTrips);
            Changed(now);
            return trip.Id;
        }
    }

    public void EndTrip(long tripId, string outcome, ulong otherGil, DateTimeOffset now, IEnumerable<string>? worldsVisited = null)
    {
        lock (sync)
        {
            if (Trip(tripId) is not { EndedAt: null } trip)
                return;
            trip.EndedAt = now;
            trip.Outcome = outcome;
            trip.OtherGil = otherGil;
            if (worldsVisited is not null)
                trip.Worlds = worldsVisited.ToList();
            var day = Day(now);
            day.Trips++;
            day.TripMinutes += (decimal)(now - trip.StartedAt).TotalMinutes;
            day.TripOtherGil += otherGil;
            Explain(-(long)otherGil);
            Changed(now);
        }
    }

    /// <summary>End trips that were cut off, for example by closing the game.</summary>
    public void CloseOpenTrips(string outcome, DateTimeOffset now)
    {
        lock (sync)
            foreach (var trip in data.Trips.Where(x => x.EndedAt is null))
            {
                // When it really ended is unknown, so no travel time is claimed for it.
                trip.EndedAt = trip.StartedAt;
                trip.Outcome = outcome;
                Changed(now);
            }
    }

    public IReadOnlyList<TripRecord> Trips { get { lock (sync) return data.Trips.Select(Copy).Reverse().ToArray(); } }

    /// <summary>When the newest trip left. Null before the first.</summary>
    public DateTimeOffset? LastTripAt { get { lock (sync) return data.Trips.Count == 0 ? null : data.Trips[^1].StartedAt; } }

    // ---- Time ----------------------------------------------------------------

    /// <summary>Count the time automation actually ran. Call often; gaps are not counted.</summary>
    public void MarkRunning(DateTimeOffset now, bool running)
    {
        lock (sync)
        {
            if (running && lastRunningAt is { } last && now > last && now - last < TimeSpan.FromMinutes(1))
                runningSeconds += (now - last).TotalSeconds;
            lastRunningAt = running ? now : null;
            if (runningSeconds < 60)
                return;
            Day(now).RunningMinutes += (decimal)(runningSeconds / 60);
            runningSeconds = 0;
            Changed(now);
        }
    }

    /// <summary>Note how many sale slots were in use after a complete retainer check.</summary>
    public void RecordPass(DateTimeOffset now, int occupiedSlots)
    {
        lock (sync)
        {
            foreach (var state in data.Retainers.Values)
                state.ChecksWithoutIt = state.At <= data.LastPassAt ? state.ChecksWithoutIt + 1 : 0;
            // Listings keep selling while the game is closed, so that time counts too,
            // up to a week: beyond that nobody knows what the slots held.
            if (data.LastPassAt is { } last && now > last && now - last <= TimeSpan.FromDays(7))
                for (var from = last; from < now;)
                {
                    var midnight = StartOfNextDay(from);
                    var to = midnight < now ? midnight : now;
                    Day(from).OccupiedSlotHours += (decimal)(to - from).TotalHours * data.LastOccupiedSlots;
                    from = to;
                }
            data.LastPassAt = now;
            data.LastOccupiedSlots = Math.Max(0, occupiedSlots);
            Changed(now);
        }
    }

    // ---- Reports -------------------------------------------------------------

    /// <summary>Totals of the last so many local calendar days, today included.</summary>
    public TradeTotals Totals(DateTimeOffset now, int days)
    {
        lock (sync)
        {
            var rows = RecentDays(now, days).Select(x => x.Record).Where(x => x is not null).Select(x => x!).ToArray();
            ulong Sum(Func<DayRecord, ulong> value) => rows.Aggregate(0UL, (sum, x) => sum + value(x));
            return new(rows.Sum(x => x.Sales), Sum(x => x.UnitsSold), Sum(x => x.Revenue), Sum(x => x.CostedRevenue),
                Sum(x => x.CostOfSales), Sum(x => x.SellerFees), rows.Sum(x => x.Purchases), Sum(x => x.UnitsBought),
                Sum(x => x.Spent), Sum(x => x.Collected), Sum(x => x.UnexplainedIncome), Sum(x => x.UnitsGone),
                Sum(x => x.CostGone), rows.Sum(x => x.Trips), rows.Sum(x => x.TripMinutes), Sum(x => x.TripOtherGil),
                rows.Sum(x => x.RunningMinutes) / 60m, rows.Sum(x => x.OccupiedSlotHours) / 24m, rows.Length);
        }
    }

    /// <summary>One row per local calendar day, oldest first. Days without a record are null.</summary>
    public IReadOnlyList<(DateOnly Date, DayRecord? Record)> Daily(DateTimeOffset now, int days)
    {
        lock (sync)
            return RecentDays(now, days).Select(x => (x.Date, x.Record is null ? null : x.Record with { })).ToArray();
    }

    public IReadOnlyList<LedgerSale> SalesSince(DateTimeOffset from)
    {
        lock (sync)
            return data.Sales.Where(x => x.At >= from).ToArray();
    }

    public IReadOnlyList<ItemPerformance> Performance(DateTimeOffset from)
    {
        lock (sync)
            return data.Sales.Where(x => x.At >= from).GroupBy(x => (x.ItemId, x.IsHighQuality)).Select(group =>
            {
                var listed = group.Where(x => x is { DaysListed: not null, ListedSinceKnown: true })
                    .Select(x => x.DaysListed!.Value).Order().ToArray();
                var priced = group.Where(x => x is { AskingUnitPrice: > 0, ExpectedUnitPrice: > 0 }).ToArray();
                var timed = group.Where(x => x is { DaysHeld: not null, ExpectedDaysToSell: > 0m }).ToArray();
                return new ItemPerformance(group.Key.ItemId, group.Last().ItemName, group.Key.IsHighQuality,
                    group.Count(), group.Aggregate(0UL, (sum, x) => sum + x.Quantity),
                    group.Aggregate(0UL, (sum, x) => sum + x.GilAfterFees),
                    group.Aggregate(0UL, (sum, x) => sum + x.CostedRevenue),
                    group.Aggregate(0UL, (sum, x) => sum + x.Cost),
                    listed.Length == 0 ? null : listed[listed.Length / 2],
                    priced.Length == 0 ? null : priced.Sum(x => (decimal)x.AskingUnitPrice * x.Quantity) /
                                                priced.Sum(x => (decimal)x.ExpectedUnitPrice * x.Quantity),
                    timed.Length == 0 ? null : timed.Sum(x => x.DaysHeld!.Value * x.Quantity) /
                                               timed.Sum(x => x.ExpectedDaysToSell * x.Quantity),
                    group.Max(x => x.At));
            }).OrderByDescending(x => x.Profit).ThenByDescending(x => x.Revenue).ToArray();
    }

    /// <summary>
    /// How long a line was on sale within the window and what that brought. Listings
    /// that have not sold count in full, so a line that sits is not mistaken for one
    /// nobody has tried yet.
    /// </summary>
    public ListingExposure Exposure(uint itemId, bool highQuality, DateTimeOffset now, TimeSpan window)
    {
        lock (sync)
        {
            var since = now - window;
            var sold = data.Sales.Where(x => x.ItemId == itemId && x.IsHighQuality == highQuality && x.At >= since &&
                                             x.DaysListed is not null).ToArray();
            var spans = sold.Select(x => (From: x.At.AddDays(-(double)x.DaysListed!.Value), To: x.At))
                .Concat(StillOurs().SelectMany(x => x.Listings)
                    .Where(x => x.ItemId == itemId && x.IsHighQuality == highQuality)
                    .Select(x => (From: x.FirstSeenAt, To: now)))
                .Select(x => (From: x.From < since ? since : x.From, x.To))
                .Where(x => x.To > x.From)
                .OrderBy(x => x.From).ToArray();
            var listed = TimeSpan.Zero;
            var until = since;
            foreach (var (from, to) in spans)
            {
                var start = from > until ? from : until;
                if (to <= start)
                    continue;
                listed += to - start;
                until = to;
            }
            return new(sold.Length, sold.Aggregate(0UL, (sum, x) => sum + x.Quantity), (decimal)listed.TotalDays,
                (decimal)spans.Sum(x => (x.To - x.From).TotalDays));
        }
    }

    /// <summary>Every listing now up, with when it was first seen.</summary>
    public IReadOnlyList<TrackedListing> Listings
    {
        get { lock (sync) return StillOurs().SelectMany(x => x.Listings).Select(x => x with { }).ToArray(); }
    }

    // ---- Storage -------------------------------------------------------------

    /// <summary>A copy that can be written on another thread while trading continues.</summary>
    public TradeLedgerData ToData()
    {
        lock (sync)
            return new()
            {
                Version = data.Version, StartedAt = data.StartedAt, Opened = data.Opened,
                Lots = data.Lots.Select(x => x with { }).ToList(),
                Sales = [.. data.Sales],
                Trips = data.Trips.Select(Copy).ToList(),
                Days = data.Days.ToDictionary(x => x.Key, x => x.Value with { }),
                Retainers = data.Retainers.ToDictionary(x => x.Key, x => x.Value with
                {
                    Listings = x.Value.Listings.Select(y => y with { }).ToList(),
                    Unpaid = x.Value.Unpaid.Select(y => y with { }).ToList(),
                    OpenForWallet = x.Value.OpenForWallet.Select(y => y with { }).ToList(),
                }),
                OpenMessages = [.. data.OpenMessages],
                RetainerFees = new(data.RetainerFees), TownFees = new(data.TownFees),
                HoldingGaps = new(data.HoldingGaps),
                Looks = data.Looks.Select(x => x with { Retainers = [.. x.Retainers] }).ToList(),
                LastWriteOff = data.LastWriteOff is { } off ? off with { Lots = off.Lots.Select(x => x with { }).ToList() } : null,
                LastPassAt = data.LastPassAt, LastOccupiedSlots = data.LastOccupiedSlots, NextTripId = data.NextTripId,
            };
    }

    public static bool IsUsable(TradeLedgerData? loaded) => loaded is
    {
        Lots: not null, Sales: not null, Trips: not null, Days: not null, Retainers: not null, OpenMessages: not null,
        RetainerFees: not null, TownFees: not null, HoldingGaps: not null,
    } && loaded.Lots.All(x => x is not null) && loaded.Sales.All(x => x is not null) &&
        loaded.Trips.All(x => x is { Worlds: not null }) && loaded.Days.Values.All(x => x is not null) &&
        loaded.Retainers.Values.All(x => x is { Listings: not null, Unpaid: not null, OpenForWallet: not null } &&
            x.Listings.Concat(x.Unpaid).Concat(x.OpenForWallet).All(y => y is not null));

    public void Prune(DateTimeOffset now)
    {
        lock (sync)
        {
            var before = data.Sales.Count + data.OpenMessages.Count + data.Days.Count;
            data.Sales.RemoveAll(x => x.At < now - SaleLife);
            if (data.Sales.Count > MaximumSales)
                data.Sales.RemoveRange(0, data.Sales.Count - MaximumSales);
            // A message stays until its retainer has been looked at, however long that takes.
            // Dropped earlier, the gil found there would book the same sale again.
            foreach (var sale in data.OpenMessages.Where(x => x.At < now - OpenMessageLife && (x.RetainerId == 0
                         ? StillOurs().All(y => y.At > x.At)
                         : data.Retainers.GetValueOrDefault(x.RetainerId) is not { } owner || owner.At > x.At)).ToArray())
                WaitNoLongerFor(sale);
            foreach (var day in data.Days.Keys.Order(StringComparer.Ordinal).Take(Math.Max(0, data.Days.Count - MaximumDays)).ToArray())
                data.Days.Remove(day);
            if (before != data.Sales.Count + data.OpenMessages.Count + data.Days.Count)
                Revision++;
        }
    }

    // ---- Helpers -------------------------------------------------------------

    private static CostLot UnknownLot((uint ItemId, bool IsHighQuality) key, string name, uint units, DateTimeOffset at) => new()
    {
        ItemId = key.ItemId, IsHighQuality = key.IsHighQuality, ItemName = name, Units = units, AcquiredAt = at,
    };

    private static TripRecord Copy(TripRecord trip) => trip with { Worlds = [.. trip.Worlds] };

    private static string GapKey((uint ItemId, bool IsHighQuality) key) => key.IsHighQuality ? $"{key.ItemId}H" : $"{key.ItemId}";

    /// <summary>
    /// The retainers that still sell for us. One that was dismissed is never opened again, and
    /// its last stacks would count as listed for ever.
    /// </summary>
    private IEnumerable<RetainerState> StillOurs() =>
        data.Retainers.Values.Where(x => x.ChecksWithoutIt < ChecksUntilRetainerIsGone);

    private TripRecord? Trip(long id) => id == 0 ? null : data.Trips.Find(x => x.Id == id);

    private void Changed(DateTimeOffset at)
    {
        data.StartedAt ??= at;
        Revision++;
    }

    private DateOnly DateOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, localTime).DateTime);

    private static string DayKey(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private DayRecord Day(DateTimeOffset at)
    {
        var key = DayKey(DateOf(at));
        if (!data.Days.TryGetValue(key, out var day))
            data.Days[key] = day = new();
        return day;
    }

    private DateTimeOffset StartOfNextDay(DateTimeOffset at)
    {
        var midnight = DateOf(at).AddDays(1).ToDateTime(TimeOnly.MinValue);
        // Midnight can fall in a clock change. The next valid hour is close enough.
        while (localTime.IsInvalidTime(midnight))
            midnight = midnight.AddHours(1);
        return new DateTimeOffset(midnight, localTime.GetUtcOffset(midnight));
    }

    private IEnumerable<(DateOnly Date, DayRecord? Record)> RecentDays(DateTimeOffset now, int days)
    {
        var today = DateOf(now);
        for (var i = Math.Max(1, days) - 1; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            yield return (date, data.Days.GetValueOrDefault(DayKey(date)));
        }
    }
}
