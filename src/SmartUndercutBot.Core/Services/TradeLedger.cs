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
/// <item>A sale needs proof: the game's own message, or a vanished listing whose exact
/// proceeds turned up in its retainer's gil. Nothing is inferred from a missing slot.</item>
/// <item>Stock that disappears without a sale is written off visibly, not quietly
/// turned into profit or loss.</item>
/// </list>
/// Everything here is bookkeeping. It never decides to buy or sell anything.
/// </summary>
public sealed class TradeLedger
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
    /// <returns>Units written off because they left without a recorded sale.</returns>
    public long Reconcile(IReadOnlyDictionary<(uint ItemId, bool IsHighQuality), HeldStock> held, DateTimeOffset now,
        IReadOnlyDictionary<uint, (uint UnitCost, uint Units)>? savedCosts = null)
    {
        ArgumentNullException.ThrowIfNull(held);
        lock (sync)
        {
            if (!data.Opened)
            {
                Open(held, now, savedCosts);
                return 0;
            }
            var writtenOff = 0L;
            var tracked = data.Lots.GroupBy(x => (x.ItemId, x.IsHighQuality))
                .ToDictionary(x => x.Key, x => x.Sum(y => (long)y.Units));
            foreach (var key in tracked.Keys.Union(held.Keys).ToArray())
            {
                var gap = (held.GetValueOrDefault(key)?.Units ?? 0) - tracked.GetValueOrDefault(key);
                var name = GapKey(key);
                var before = data.HoldingGaps.GetValueOrDefault(name);
                if (gap == before && gap == 0)
                    continue;
                var confirmed = Math.Sign(gap) == Math.Sign(before) ? Math.Sign(gap) * Math.Min(Math.Abs(gap), Math.Abs(before)) : 0;
                if (confirmed > 0)
                    data.Lots.Add(UnknownLot(key, held[key].ItemName, (uint)Math.Min(uint.MaxValue, confirmed), now));
                else if (confirmed < 0)
                {
                    var taken = Take(key.ItemId, key.IsHighQuality, (uint)Math.Min(uint.MaxValue, -confirmed));
                    var day = Day(now);
                    day.UnitsGone += (ulong)taken.Sum(x => (long)x.Units);
                    day.CostGone += taken.Aggregate(0UL, (sum, x) => sum + x.Cost);
                    writtenOff += -confirmed;
                }
                if (gap - confirmed == 0)
                    data.HoldingGaps.Remove(name);
                else
                    data.HoldingGaps[name] = gap - confirmed;
                Changed(now);
            }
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
            var known = data.Sales.FindLastIndex(x => !x.MessageSeen && x.ItemId == sale.ItemId &&
                x.IsHighQuality == sale.IsHighQuality && x.Quantity == sale.Quantity && x.GilAfterFees == sale.GilAfterFees &&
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
            var match = data.Retainers
                .Where(x => sale.TownId == 0 || x.Value.TownId == 0 || x.Value.TownId == sale.TownId)
                .SelectMany(x => x.Value.Listings.Concat(x.Value.Unpaid).Select(y => (RetainerId: x.Key, Listing: y)))
                .Where(x => x.Listing.ItemId == sale.ItemId && x.Listing.IsHighQuality == sale.IsHighQuality &&
                            x.Listing.Quantity == sale.Quantity)
                .Select(x => (x.RetainerId, x.Listing, Fee: SaleReconciler.FeeFor(x.Listing.UnitPrice, sale.Quantity, sale.GilAfterFees)))
                .OrderByDescending(x => x.Fee.HasValue).ThenBy(x => x.Listing.FirstSeenAt)
                .FirstOrDefault();
            if (match.Fee is { } fee)
            {
                if (sale.TownId != 0)
                    data.TownFees[sale.TownId] = new(fee, sale.At, sale.At + FeeLife);
                else
                    data.RetainerFees[match.RetainerId] = new(fee, sale.At, sale.At + FeeLife);
            }
            data.OpenMessages.Add(new(sale.At, sale.ItemId, sale.IsHighQuality, sale.Quantity, sale.GilAfterFees));
            return AddSale(sale.At, sale.ItemId, sale.ItemName, sale.IsHighQuality, sale.Quantity, sale.GilAfterFees,
                SaleEvidence.Message, match.Fee.HasValue ? match.Listing : null, match.Fee, sale.At);
        }
    }

    /// <summary>
    /// Compare a retainer with the last look at it. Listings that disappeared are
    /// matched to sale messages first and to the retainer's gil second; whatever cannot
    /// be proven stays open for a few more checks, because the two are not always
    /// refreshed at the same moment.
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
                    At = now, TownId = townId, ExplainedGil = gil,
                    Listings = current.Select(x => x with { AgeKnown = false }).ToList(),
                };
                Changed(now);
                return RetainerFindings.Nothing;
            }

            var gone = CarryOver(state.Listings, current, out var added);
            // A stack that was missing for one look and is back, with no gil to show for
            // it, was only misread. It keeps its age instead of starting over.
            if (gil <= state.ExplainedGil)
                foreach (var listing in added)
                    if (state.Unpaid.FindIndex(x => x.SameStack(listing)) is >= 0 and var back)
                    {
                        listing.FirstSeenAt = state.Unpaid[back].FirstSeenAt;
                        listing.AgeKnown = state.Unpaid[back].AgeKnown;
                        state.Unpaid.RemoveAt(back);
                    }
            foreach (var listing in gone)
                listing.LastSeenAt = state.At;
            state.Unpaid.AddRange(gone);
            state.Listings = current;
            if (townId != 0)
                state.TownId = townId;

            var confirmed = 0;
            foreach (var message in data.OpenMessages.ToArray())
            {
                if (state.Unpaid.Count == 0)
                    break;
                var index = FindSold(state.Unpaid, message, gil - state.ExplainedGil);
                if (index < 0)
                    continue;
                state.Unpaid.RemoveAt(index);
                data.OpenMessages.Remove(message);
                state.ExplainedGil += (long)message.GilAfterFees;
                confirmed++;
            }

            var found = new List<LedgerSale>();
            decimal? fee = null;
            var residual = gil - state.ExplainedGil;
            if (residual > 0 && SaleReconciler.Explain(state.Unpaid, (ulong)residual) is { } proof)
            {
                fee = proof.FeePercent;
                foreach (var listing in proof.Sold)
                {
                    // Sold at some point since the last look at it. The middle of that gap
                    // is the least biased guess at how long it took.
                    var seen = listing.LastSeenAt ?? state.At;
                    found.Add(AddSale(now, listing.ItemId, listing.ItemName, listing.IsHighQuality, listing.Quantity,
                        SaleReconciler.Proceeds(listing.UnitPrice, listing.Quantity, proof.FeePercent),
                        SaleEvidence.RetainerGil, listing, proof.FeePercent, seen + (now - seen) / 2, messageSeen: false));
                    state.Unpaid.RemoveAll(x => ReferenceEquals(x, listing));
                }
                state.ExplainedGil = gil;
                residual = 0;
                var reading = new SellerFeeReading(proof.FeePercent, now, now + FeeLife);
                if (state.TownId != 0)
                    data.TownFees[state.TownId] = reading;
                else
                    data.RetainerFees[retainerId] = reading;
            }

            var unexplained = 0UL;
            var withdrawn = 0;
            if (residual == 0 && state.Unpaid.Count == 0)
                state.UnsettledVisits = 0;
            else if (newVisit && ++state.UnsettledVisits >= UnsettledVisitLimit)
            {
                if (residual > 0)
                {
                    unexplained = (ulong)residual;
                    Day(now).UnexplainedIncome += unexplained;
                }
                withdrawn = state.Unpaid.Count;
                state.Unpaid.Clear();
                state.ExplainedGil = gil;
                state.UnsettledVisits = 0;
            }
            state.At = now;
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
                state.ExplainedGil -= amount;
            Day(now).Collected += amount;
            Changed(now);
        }
    }

    // The vanished listing a message belongs to: one whose price gives exactly this
    // much at some fee, otherwise any stack of that size the retainer was paid for.
    private static int FindSold(List<TrackedListing> unpaid, OpenSaleMessage message, long unexplainedGil)
    {
        bool Same(TrackedListing x) => x.ItemId == message.ItemId && x.Quantity == message.Quantity;
        var exact = unpaid.FindIndex(x => Same(x) &&
            Enumerable.Range(0, SaleReconciler.MaximumFeePercent + 1).Any(fee =>
                SaleReconciler.Proceeds(x.UnitPrice, x.Quantity, fee) == message.GilAfterFees));
        return exact >= 0 || unexplainedGil < (long)message.GilAfterFees
            ? exact
            : unpaid.FindIndex(x => Same(x) && x.IsHighQuality == message.IsHighQuality);
    }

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
        bool messageSeen = true)
    {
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
        {
            var town = data.Retainers.GetValueOrDefault(retainerId)?.TownId ?? 0;
            return new[]
                {
                    town == 0 ? null : data.TownFees.GetValueOrDefault(town),
                    data.RetainerFees.GetValueOrDefault(retainerId),
                }
                .Where(x => x is not null && now <= x.ValidUntil)
                .OrderBy(x => x!.FromWindow).ThenByDescending(x => x!.ObservedAt)
                .FirstOrDefault()?.Percent;
        }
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

    public long BeginTrip(TripKind kind, DateTimeOffset now, IEnumerable<string> worlds, ulong forecastProfit = 0)
    {
        lock (sync)
        {
            CloseOpenTrips("Replaced by a new trip", now);
            var trip = new TripRecord
            {
                Id = data.NextTripId++, Kind = kind, StartedAt = now, Worlds = worlds?.ToList() ?? [],
                ForecastProfit = forecastProfit,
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
                .Concat(data.Retainers.Values.SelectMany(x => x.Listings)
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
        get { lock (sync) return data.Retainers.Values.SelectMany(x => x.Listings).Select(x => x with { }).ToArray(); }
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
                }),
                OpenMessages = [.. data.OpenMessages],
                RetainerFees = new(data.RetainerFees), TownFees = new(data.TownFees),
                HoldingGaps = new(data.HoldingGaps),
                LastPassAt = data.LastPassAt, LastOccupiedSlots = data.LastOccupiedSlots, NextTripId = data.NextTripId,
            };
    }

    public static bool IsUsable(TradeLedgerData? loaded) => loaded is
    {
        Lots: not null, Sales: not null, Trips: not null, Days: not null, Retainers: not null, OpenMessages: not null,
        RetainerFees: not null, TownFees: not null, HoldingGaps: not null,
    } && loaded.Lots.All(x => x is not null) && loaded.Sales.All(x => x is not null) &&
        loaded.Trips.All(x => x is { Worlds: not null }) && loaded.Days.Values.All(x => x is not null) &&
        loaded.Retainers.Values.All(x => x is { Listings: not null, Unpaid: not null });

    public void Prune(DateTimeOffset now)
    {
        lock (sync)
        {
            var before = data.Sales.Count + data.OpenMessages.Count + data.Days.Count;
            data.Sales.RemoveAll(x => x.At < now - SaleLife);
            if (data.Sales.Count > MaximumSales)
                data.Sales.RemoveRange(0, data.Sales.Count - MaximumSales);
            data.OpenMessages.RemoveAll(x => x.At < now - OpenMessageLife);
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
