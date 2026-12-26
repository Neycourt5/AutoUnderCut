# How it buys and sells

The rules as of version 1.0.0.87, settings version 50. The code is the authority; the file
names are given so each rule can be checked there. Earlier versions of this document are in the
Git history.

Numbers marked † are settings, shown with their usual value.

## 1. The cycle

`StockAutomationController` runs one thing at a time, in this order:

1. **Retainer check** (`AutomationController`): open every retainer, read its listings, compare
   each with the live board, change prices, collect gil. It repeats 2 minutes† after the last.
2. **Listing** (`BagListingController`): fill open sale slots from the bags.
3. **Shopping** (`ProcurementController`): decide about a trip and make it.

A sale message from the game brings the next check forward to about 30 seconds later. Everything
pauses while the character is away on a trip.

## 2. What is known about prices

| Source | What it gives | How often | Used for |
|---|---|---|---|
| Live market board | Listings and recent sales | Every check, every trip | Every price and every purchase |
| Universalis, other worlds | Cheapest listings of each line, one request per region | 10 min† | Where to travel |
| Universalis, home world | Listings and a week of sales | 30 min | Resale price before a trip, sizes, stock levels |
| Universalis, home world | Eight weeks of sales of everything that could sell steadily | Daily | Steady sellers |
| Universalis, other worlds | Their cheapest price, one request per 100 items and region | Hourly | Which of them to look for |
| Universalis, tax rates | The fee of each retainer city | At start, then daily | Advice about the city |
| Saddlebag Exchange | What sold at home in a week | Daily† | Finding new lines |

Readings are kept in the price memory (`PriceMemory`) for seven days and own sales for thirty.
**No remembered or public price is ever bought on.** They only decide where to look.

A live board counts as read when every row the game announced has arrived and nothing has changed
for a moment (`MarketResponseTracker`). If some never come, three silent seconds end the wait. Rows
left from an earlier look and offers that stand on a mannequin are passed over. A retainer check only needs the cheapest rival, so it is
content with the first pages, unless nothing but your own listings or the other quality is on them
(`MarketReadPolicy`). An empty board is believed after 2.5 seconds of silence, is never used as a home
price, and is read again.

**Units sold a day** (`SalesVelocityPolicy`) come from the last 300 sales. If those cover less
than a week, the rate is measured over the days they do cover.

## 3. The resale price

`ProcurementPlannerService`, `HomePriceReference`. For each line and quality it is the lower of:

- the **median** price of the last seven days of sales at home, and
- 1 gil under the **cheapest real competitor**.

The cheapest real competitor is the first price that has more cheaper units in front of it than
the market buys in half a day†. In a market that buys 800 a day, two cheap potions in front change
nothing; five hundred do. Your own retainers are left out. This is how a purchase is judged. What is
already on sale follows the cheapest competitor, whatever its size (section 10).

## 4. What a lot has to earn

`PortfolioPolicy.RequiredRoiPercent`, `MarketEconomics`. A lot is one listing on another world. It is
bought whole or not at all, and never if it is larger than a full stack of 99.

```text
cost     = price x units + 5% buyer tax (rounded as the game does)
proceeds = resale price x units - your retainers' seller fee, rounded down
margin   = (proceeds - cost) / cost
```

The seller fee is what the retainers' city really takes. It is worked out exactly from completed
sales. Until one is known, 5% is assumed.

| Kind of stock | Smallest margin |
|---|--:|
| Preferred lines, food and potions that sell fast | 20%† |
| Other goods that sell fast | 25%† |
| Slower goods | 25%† |
| Low-value lots | 35%† |
| Steady sellers (section 12) | 25%†, or 20%† for food and potions that sell fast |
| Anything | never below 20%† |
| Lots that should sell within a day, if switched on | off† |

- **Sells fast** means 10 units a day† and at least 150,000 gil† for a full listing.
- Food and potions are judged by a full stack of 99, everything else by the lot itself.
- With fewer than three recent sales at home, a line has to clear at least the standard margin.
- Every lot must earn 25,000 gil† and every unit 100 gil†.
- Steady sellers are spared the 35%, which is there because low prices prove little. Theirs have held
  for weeks. Their margin is reckoned from the planned price in section 12, not from today's board.

The **quick-sale margin** is optional. If it is set, a lot that your own listings should sell
within a day†, counting everything of it already held, may be bought at that margin instead. The
20% floor does not apply to it, and it cannot be set under 8%.

## 5. How much to hold

`InventoryCoveragePolicy`, `ProcurementEconomicPolicy`, `CaptureShareEstimator`. Stock is counted in
days of what **your own listings** sell: units sold at home a day, times your share of that market.

- **Your share** starts at 30%† for every line. As a line gathers sales and time on sale, it moves
  to its own record. The assumption weighs as much as three sales.
- **At the usual margin**, the one a lot has to have in any case (section 4), preferred and secondary
  lines are bought up to a day and a half† of stock, opportunistic lines up to half a day†.
- **Every further day has to be paid for** with 10 points† of margin, up to 10 days† of stock. What is
  bought on top of a pile waits until all of it has sold. Its price can fall in that time, and its
  gil cannot buy anything better.
- **While plenty waits in the bags**, only a third of those days of a preferred line are bought at the
  usual margin: half a day. Plenty is half as many listings as are wanted in reserve (6 for 60 slots),
  with at most one slot in twenty open that they may not fill. A trip keeps to what was true when it
  left. Asking a better margin of every lot instead earned less in the simulator, because lines that
  were sold out then stayed away.
- The last lot may go over by one day†. Steady sellers keep to a limit of their own (section 12).
- **The first lot** of a line may be judged on the whole market's sales, or a thin market could
  never be entered. For lines that are not preferred it must still sell within ten days.
- **One single lot may take longer than those ten days** if nothing of a line that is not preferred is in
  stock. Ten days of your own sales then have to bring back three times what it costs, and earn the
  25,000 gil† a lot has to earn. What sells later counts for nothing, and for food and potions
  nothing after the end of their season does. The whole market has to buy as much within eleven days†,
  ten for a steady seller. While "Check every retainer" is off, and before the first check, no such lot
  is bought: nobody can tell what is still on sale.
- **Listings:** at most 9† of one item, or up to 20 where a sale slot would stay empty (section 9). A
  lot that makes more than its item may have up at once only uses that many sale slots of the plan,
  and the rest waits in the bags. Preferred lines may be bought beyond the limit, into the bags, as
  long as their days of stock allow it.

| Margin of a lot of popcorn | 20% | 30% | 45% | 60% | 105% |
|---|--:|--:|--:|--:|--:|
| Bought while less stock is held than | 1.5 days | 2.5 | 4 | 5.5 | 10 |
| The same while plenty waits in the bags | 0.5 days | 1.5 | 3 | 4.5 | 9 |

**Settings > Stock levels** has one choice for the two numbers of preferred lines. While plenty waits,
the first is a third of what stands here:

| | At the usual margin | For every further day |
|---|--:|--:|
| Careful | 1 day | 15 points |
| Balanced | 1.5 days | 10 points |
| Eager | 2 days | 8 points |

| Tier | What belongs to it | Weight in the ranking | Limit |
|---|---|--:|---|
| Core | Lines you marked as preferred | 1.25 | |
| Secondary | 10 units a day, 150,000 gil a listing, enough profit | 1.0 | |
| Opportunistic | Everything else | 0.6 | At most 10%† of slots and gil |
| Steady | What the daily look found (section 12) | 1.0 | At most 25%† of slots and gil, next to the others |

Once the bags can fill every open sale slot, at most 20%† of the gil goes into spare stock that is not
preferred. No more of it is bought at all while enough waits in the bags: a listing for every open
slot, and a fifth as many as there are slots on top (12 for 60). The comparison holds all purchases of
a trip to that at once, at the prices it saw.

**A really good deal** is exempt from that. It has a margin of 45%† or more, and earns at least 25,000
gil† a day in every sale slot it fills, with the stock held in front of it counted. Or it is the single
lot of section 5 that takes longer than ten days to sell, if those days earn 25,000 gil† for every sale
slot it fills, and for four of them at least.
A deal of a preferred or secondary line also comes along when a trip brings home as many listings as it
may already. All other limits still hold for it, such as the one of the opportunistic tier.

**What waits in the bags** is what is in them now. Bought stock that you use, or put on a retainer
yourself, stops counting within seconds, as soon as no trip or retainer check is running.

There are 20 sale slots for each retainer the last full check visited, unless you set a number
yourself†. A retainer that cannot be opened any more, because it was dismissed or the paid service
for it has ended, stops counting with that check, and so do its listings. One that the game shows
with goods on sale keeps counting.

**End of the season** (`ConsumableSeasonPolicy`). If a date is set, food and potions are only held
for the days that are left, and none are bought in the last three.

## 6. Choosing between lots

`ProcurementPlannerService`. Every lot that passes is scored by the gil it earns per day:

```text
score = profit / max(1 day, days until your own sales have cleared what you hold plus this lot)
        x the weight of its tier
```

The best is taken, everything it changes is counted again, and so on until the gil, the slots or
the demand is used up. The days grow with every lot of the same item, so the tenth stack of
popcorn is worth less than the first and other lines get their turn.

This is done in more than one way, and the plan with the highest total score is used:

- The lot with the best score each time.
- The lot with the best score **for each sale slot it takes**. One good lot that is sold in small
  listings can fill ten slots, where ten other lots would earn more.
- If the gil runs out, also the lot with the best score **for each gil it costs**. One expensive
  lot can use up the money for several cheaper ones that earn more together.

In each of them, if the gil was what ran out, a last pass looks for a swap that earns more.

## 7. Whether and where to travel

`TripPlanner`, `ProcurementController.Trips.cs`.

1. Everything remembered about other worlds goes through **the same planner with the same limits**
   as a real purchase. A trip never leaves for stock the buying rules would then refuse.
2. Each lot counts for the chance that it is still there: half after six hours. That was measured
   on 109 markets.
3. A world is a stop if it adds at least 25,000 gil. The trip must promise 25,000 gil† in all and
   visits at most 6 worlds†. A short trip takes spare worlds along, up to three stops.

| Decision | When |
|---|---|
| Stay home | Nothing known is worth it |
| Targeted trip | Known stock is worth it |
| Survey | Fewer than 3 worlds† known to hold stock, and some have had no price report lately |
| Full circuit | The same, and nearly every world is unknown |

Surveys and circuits run at most every six hours†, and never while plenty waits in the bags. The next
search starts 10 minutes† after a trip. After trips that bought nothing the pause grows to three, six
and twelve times that.

**While plenty waits in the bags** (section 5), only a good trip is worth the time: it has to promise
100,000 gil. If the bags can fill every open sale slot as well, there is enough stock, and it looks for
a trip only once an hour, counted from the last one. That a slot is open says nothing by itself. One
stayed open for days beside four thousand popcorn that had all its listings up, and every million gil
went into more of it.

**Gil and bag space.** A trip needs 1,000,000 gil† to spend, or the amount you set, and a free bag slot
beyond the 10† that are kept open. You save that gil up for good deals, so the amount only counts while
there is enough stock. Without it 300,000 is enough, or empty shelves would never bring the gil
together. A trip you start by hand waits for neither the hour nor the gil.

**Before leaving**, the home boards of the planned items are read live, and the decision is made
again with those prices. The log says `STAYING HOME` or `ROUTE CHANGED`. How many units make a listing
does not change with a board that asks more than the item has been selling for.

**On the way**, worlds are compared first and bought from afterwards, data center by data center,
the home one last. Before each hop of the buying part the plan is looked at again:

- A world is skipped once none of its purchases can still be made, because its home prices have
  expired or enough of the item is held by now.
- The trip turns for home once the gil is spent or the bags are down to the slots kept open.

**A world that is full** (`WorldVisitRefusal`, `ProcurementController.Visits.cs`). The game says so a
few seconds after the world was picked. Lifestream would ask again every half minute for five
minutes. The trip leaves instead, after three seconds. While worlds are compared, that is all, and
the deals remembered there do not count in the comparison. While buying, the world gets one more try
behind the others, if there are any. Trips leave it out for an hour, and it does not count as a sign
that travel itself is broken. The same goes for a world that is closed to visitors for another reason.

**Any other world** that cannot be reached is given up after a minute if Lifestream has stopped, and
after four minutes if it has not. It is tried once more behind the others and then left out for an
hour, like one whose board cannot be read. The Shopping tab lists the worlds that are left out.

**To the aetheryte.** Lifestream starts a visit from where the character stands if the crystal is
within 11 yalms, walks there from 30, and teleports from anywhere else. Limsa's market boards are
about 40 yalms away. So the character is walked to the crystal with vnavmesh from up to 75 yalms. If
it is not there after 20 seconds, Lifestream teleports, and after two such walks in a row the rest of
the trip does without them.

**The other region** (`WorldDirectory`, `ProcurementController.Regions.cs`). Worlds of North America
and Europe can visit each other, so both are read, planned and bought on like any others†. A trip
finishes one region before it crosses to the other. If two visits there in a row do not start, that
region is left out for 6 hours†, and prices remembered from it count for nothing until then.
Square Enix opened this travel on 1 December 2026 and calls it temporary, without naming an end.

**How the character gets there.** Since patch 7.58 (10 November 2026) every world of a region is
visited from the aetheryte, without logging out. Only the other region is reached through the
character screen. Any other visit that takes too long is cancelled and skipped, but cancelling this
one would leave the character logged out. So Lifestream, which keeps trying while a region is full,
gets 30 minutes. When it gives up or that time is over, it is asked to bring the character home and
log in, five times at most. The trip then goes on without that region. Nothing of this happens after
a lost connection or after Stop.

**Lifestream's version** (`LifestreamSupport`). It works the game's own travel windows, so a patch
that rebuilds one needs a newer Lifestream. Below 2.6.0.13 no trip starts. Below 2.6.1.7 the other
region is left out. Start and the Overview tab say which version is missing.

## 8. Buying

`ProcurementController.PollListings`, `MarketPurchaseService`. The board is read again on arrival.
Right before each purchase all of this is checked on the live listing:

- buying is switched on, and this is the right world with an open market board;
- the home price is younger than 30 minutes†;
- the rule still allows the item, quality, price and quantity;
- the item, quality and quantity are the intended ones, and the price is not above the ceiling;
- the listing is not one of your own, and has not been bought or refused before;
- the tier limit and number of listings leave room, and no more stock is held than this price is worth
  having in front of it (section 5);
- the margin, and the 25,000 gil† a lot has to earn, hold with the units that are really there and the
  tax the game shows for this very listing;
- the gil, the gil kept back and the free bag slots allow it.

If the item is fine and only this one listing is not, the next one on the board is tried: when its
profit is too small, when it would take too long to sell (section 5), or when it stands where a
really good deal of that kind was planned, is none by itself, and there is no room left for other goods.

**After it is sent**, the item has to arrive in the bags within 30 seconds.

- Refused by the server: the listing is crossed out and the next one is tried, three times at most.
- No answer, and neither the gil nor the bags have changed: the request most likely did not go
  through. That listing is left out and the trip goes on. Nothing else is bought on that world for
  two minutes, so that a late item is not taken for the next purchase. A second one ends the trip.
- No answer, and something did change: nothing more is bought on that trip.
- Nothing is ever sent twice. The purchase stays open for two more minutes, or until the character
  leaves that world with gil and bags unchanged. If the item does arrive, its cost is recorded.
- More than 5† unanswered purchases in a row end shopping, once the character is home. If the
  connection drops while a purchase is open, shopping ends at once. Both wait for Start.
- Every purchase is written to the settings file before it is sent, and not sent if that fails. One
  left open by a restart or a crash is looked for in the same way, on the character that made it.

Several lots from one read of the board are bought in a row, for 90 seconds or 25 lots at most. A
trip that buys nothing for 20 minutes goes home.

**More than planned.** On a board of a preferred line that sells fast, everything that still passes
the rules is bought, up to the dearest price planned for that world. It only gets the gil and the bag
slots that the other purchases of the trip leave over, unless those are not wanted any more. How many
listings the trip was to bring home does not count here. What ends it is the margin that more stock
takes (section 5).

## 9. Listing sizes

`ListingSizePolicy`, `BagListingPolicy`. A buyer always takes a whole listing, so its size decides
who can buy it.

| Goods | Units in a listing |
|---|---|
| Grade 4 Gemdraughts, Multifaceted Alchemic | 99 |
| Popcorn, Popoto Potage | 50 |
| Nachos | 20, or more until a listing is worth 100,000 gil |
| Dyes, materia, other goods | by worth |

**By worth:** the value of all your stock divided by your sale slots, between 50,000 and 400,000
gil, or the worth you set†. It is never larger than what buyers at home take: at least one purchase
every other day must have been half that size or more. Three lines have a least size: 4 for Command
Materia XI, 3 for Command Materia XII and 5 for Mason's Abrasive.

- The gemdraughts, Caramel Popcorn and Popoto Potage are only listed in full listings, and 100† of
  each stay in the bags.
- Lines that were added on their own never sell stock you already had.

**What goes into an open slot.** Every item first gets the full listings its limit allows, best earner
first. What is left over is one more if it is worth 50,000 gil, except of food and potions. Only slots
that would then stay empty take something else, whichever earns most a day:

- What is left of an item otherwise. The gemdraughts, Caramel Popcorn and Popoto Potage always wait
  for a full listing.
- One more listing of an item that already has its 9†, up to 20. Your own sales should clear it and
  everything of it that is up within two weeks, because it is not taken down again for something
  better. For steady sellers, which usually have one, it is within one week.

## 10. Prices

`PricingStrategyService`. The first rule that applies decides:

1. **The board could not be read:** change nothing.
2. **No competitor:** raise to 110%† of recent sales of the same quality, if the whole board was
   read. Otherwise change nothing.
3. **Usual case:** 1 gil† under the cheapest competitor on the board, however few units it has. Only
   a stack that goes up from the bags passes over small lots in front of it: what half a day of
   sales buys up, and at most half its own size.
4. **A price 60%† below recent sales** is taken for a mistake or a price war, and nothing changes.
   Stock that still earns a profit there may follow.
5. **Below cost:** go to break-even at once. If the market stays below cost for 24 hours†, follow it
   to at most 5%† under cost. Steady sellers wait for 72 hours, because one cheap listing in a slow
   market is usually bought within a day or two and the price is back. The clock stops when none of
   the item is on sale any more, so the next purchase does not inherit it.
6. **Lower than necessary:** raise to just under the cheapest competitor, at most 110%† of recent
   sales.
7. **Already the cheapest:** change nothing.
8. **Never below the floor:** what the stock cost plus one gil, after the seller fee, or your own
   minimum for the item.

**Taking the loss.** The button on the Stock tab takes what one item cost out of points 5 and 8. From
the next check on it follows the cheapest real competitor down, but not to a price that looks like a
mistake (point 4), and never under your own minimum for it. No trip buys it until none of it is left,
and then the choice is forgotten. Other items keep their limits.

HQ and NQ are separate markets. The general rule under **Settings > Pricing** applies to every item
unless you give an item its own. After a change, the price is read back from the retainer's list,
and only the row it was meant for is touched.

## 11. Costs and the books

`PositionCostPolicy` keeps one **average cost** per item, buyer tax included. New purchases are
averaged in, and it is cleared when the last tracked unit is sold.

`TradeLedger` keeps the results. They are on disk seconds after something happened. Its rules:

- Profit is counted only for units whose cost is on record. Other sales are shown as income of
  unknown cost.
- A sale needs proof: a listing that is gone and whose exact proceeds are in the retainer's gil
  (`SaleReconciler`), or the game's own message. Where both exist the gil decides which stack was
  meant, so two retainers selling the same line a gil apart are not mixed up.
- A listing that is gone gets three visits for its gil to show up on the retainer. After that only
  your wallet can still prove it, until all stock has been counted twice without it. Then it counts as
  taken down. One you take down yourself can very rarely pass for a sale, if another just like it sold.
- Gil you take out of a retainer yourself does not hide later sales. Sales whose gil you took before a
  check saw it are looked for in your wallet (below).
- Gil that no listing explains is shown as that after three visits, and does not hide the sales
  after it. It happens when a city changes its fee and sales from before and after the change are
  found at the same visit, or when a listing goes up and sells between two visits.
- Gil you took off a retainer before a check saw it is in your wallet. At the second count that
  finds stock gone, the books compare wallet and retainer gil with the count before the stock went
  missing, less their own purchases, travel and booked sales. A vanished listing is booked as sold
  if it was already missing at the count before, its units are gone from the bags too and the
  unexplained rise covers its price after the fee:
  all of them with at most 5,000 gil short (less than the cheapest stack) and 10% over, or some of
  them to the gil. Otherwise nothing is booked. Stock moved to a chest or saddlebag on the same
  evening that gil of about its value came from elsewhere would pass as sold.
- Stock that is gone without a sale is shown as that, not as profit or loss. A sale of it proven by
  the next count after all takes the write-off back.
- Unsold stock is shown at cost. What it might bring is a separate estimate at today's price.

Cash figures (income, spent on stock) and profit are therefore different numbers. Most of what is
spent comes back when the stock sells.

## 12. New lines

`MarketScanService`, `MarketDiscoveryPolicy`, `MarketReachPolicy`. Once a day the best sellers at
home are compared with their cheapest price elsewhere. What exists in high quality is judged by what
the high quality sells for.

- **Food and medicine** are added if they sell 50 units and five times a day, are worth 150,000 gil
  a stack and can be bought 30% cheaper after tax. Two at a time, six in all. They are never made
  preferred, and after three misses in a row only what is left of them is sold.
- **Everything else** goes through the real buying rules and is listed under **Markets > Other
  markets** with the profit in reach. It is only added on its own if **Other goods too** is on and
  at least 75,000 gil is in reach.
- A line you removed is not added again.

### Steady sellers

`SteadyGoodsPolicy`, `SteadyGoodsService`. A week of sales says little about goods that sell a few
times a week: one buyer can make most of them, and one good week looks like a trend. So these are
judged by eight weeks of sales at home, once a day, in the background. That takes about 130
requests, with a second between them. An item passes if

- it sold at least 10 times in the last 14 days, to at least 3 buyers, none of whom took over 35%;
- its median price was at least 85% of the planned price in 3 of the last 4 weeks;
- the median of its last 5 sales is at least 95% of the planned price;
- a full stack, or one piece of what does not stack, is worth at least 100,000 gil.

The **planned price** is what the cheaper sales of the last 14 days went for (the price that 30% of
the units stayed under), or the median of a poor week, the second poorest of eight, if that is lower.
Purchases are reckoned with it for three days at most, then the item has to have passed again.

**What is looked for.** Once an hour the cheapest price of each on the other worlds is read. The 60
that should earn the most a day become lines of their own, between trips. Their remembered prices
then go through the same planner as everything else, and every purchase through the same live checks
(section 8).

**How much of it.** Listings have the size that most units are bought in. One listing of each is up at
a time, unless a slot would stay empty (section 9). A second one may wait in the bags if buyers take
several at once, or if more than two a day are sold singly. What is left over of a lot follows its
listing, however little it is. For goods
that are bought singly, 20% of the sales are expected to be ours until our own record says otherwise:
that is what single listings of other sellers won. A first lot must sell within ten days, with the one
exception of section 5.
Together these goods take 25%† of a trip's gil, 25%† of all gil and stock taken together, and 25%† of
the sale slots, 15 of 60. Each of these goods counts once there, even if a second listing of it fills an
empty slot. Stock waiting in the bags does not count as slots.

**What is yours stays yours.** The plugin sells as many units as it has on record as bought. Any more
of that item in your bags are kept back, and the log says `KEPT FOR YOU`. That includes what turns up
between a login and the first check, when a bought piece may have sold unseen. With another character
than the one the purchases are on record for, or with **Check every retainer** off, none of these
goods are bought or listed, because it cannot be told whose they are.

**When it ends.** What no longer passes is not bought any more, and what is held is sold as usual. A
line that is already traded may slip further than a new one: the median of its last five sales may
be a fifth under the planned price, which then follows it down. All of them end when the switch is
turned off, and on 2 February 2027†. From that day on, materia XI and XII is not bought either, whether
the switch is on or off: it takes days to sell too, and after the last expansion the top grades lost
about half their price within a month.

**Left out:** gear, because the game puts it into the Armoury Chest and the plugin only sees the bags;
materials bought with tomestones; normal quality of goods that also come in high quality, while only
high quality is bought†.

## 13. When something goes wrong

| What happened | What it does |
|---|---|
| Purchase not answered | Leaves the listing out or goes home, as in section 8 |
| Much more gil gone on a trip than travel costs | Nothing changes, but the log says so: a stack may have arrived too late to be counted |
| New listing not confirmed | Counts it as listed, so it cannot go up twice, and starts a fresh check |
| Price or gil request not answered | Starts a fresh check, which sees whether it was done |
| An error in a check, the bell list closed | Returns to the bell and starts a fresh check, after 4 to 60 seconds |
| Listing from the bags broke off | A full check after 5 minutes, up to 30 when it keeps happening |
| Five fresh starts† without one finished check | Stops until you press Start |
| A menu closed, a board did not answer | Tries again with growing pauses, then moves on |
| A board or bell does not open | It is clicked from at most 3.5 yalms, or from where the walk to it ends. If it stays shut, the character steps up to 2 yalms and clicks again every four seconds, four times at most |
| The board at home stays shut or silent before the purchases | One second visit, then the trip ends without buying |
| Two searches in a row without an answer | Leaves that world |
| World cannot be reached | Skips it, comes back to it at the end, then avoids it for an hour |
| Stopped on another world | Tries to get home: after 30 seconds, one minute, two minutes and so on |
| Lifestream or vnavmesh missing, or Lifestream too old | Start asks for it. If it happens later: no trips, but prices and listings go on |
| Stuck at the character screen on the way to or from the other region | Asks Lifestream to bring the character home, five times at most, as in section 7. After that it waits for you to log in, and then goes home |
| Character moved, or logged out | The checks stop. It does not log back in after a lost connection |
| Another character logged in | The trip ends and shopping waits for Start. Nothing bought on it is listed out of the new character's bags, and the books of the two stay apart |
| Settings cannot be read | Nothing runs, the file is kept, and the backup is not overwritten |
| Settings cannot be saved | No trips and no purchases. The rest goes on, and saving is tried again |
| Stop pressed | Everything ends, travel included, and stays off after a restart, even if the settings could not be saved at that moment |

Fresh starts belong to **Settings > Automation > Recover on its own**†. With it off, each of them
stops and waits for you instead. A fresh check reads every listing, price and gil balance again and
trusts nothing from before.

## 14. The log

One file for each session in `pluginConfigs/SmartUndercutBot/logs`. Useful words to search for:

| Words | Meaning |
|---|---|
| `TARGETED TRIP`, `SURVEY`, `FULL CIRCUIT`, `STAYING HOME`, `ROUTE CHANGED` | Trip decisions and why |
| `SKIPPED BUY` | A planned purchase that was not made, with the reason |
| `PASSED OVER` | A listing that is not worth buying although its item is, with the reason. The next one on the board is tried |
| `PURCHASED`, `LISTING LOST`, `PURCHASE NOT COMPLETED`, `PURCHASE OUTCOME UNKNOWN` | What became of a purchase |
| `GIL WITHOUT A PURCHASE` | A trip on which more gil went than its purchases and travel explain |
| `UNATTENDED RECOVERY` | A fresh start after a problem, and which one |
| `CROSS-REGION TRAVEL UNAVAILABLE` | The other region is left out for a while |
| `STUCK AT THE CHARACTER SCREEN` | A visit to or from the other region did not come out on the other side |
| `NO TRIP YET` | Why no trip starts. Logged when the reason changes |
| `LEAVING with` | The gil a trip leaves with, the open sale slots, what waits in the bags, and how much ordinary goods may take that are not preferred |
| `LISTING CAP`, `BAG STOCK HELD` | Stock that stays in the bags for now, and why |
| `SOLD WHILE AWAY` | A sale booked because its gil turned up in your wallet |
| `Settings updated from version` | What an update changed in your settings, and the copy it kept |
| `SETTINGS NOT SAVED` | The settings file cannot be written |
| `MARKET READ` | One read of a live board: rows, pages, time |
| `BELOW COST`, `BACK ABOVE COST` | Stock whose market fell below its cost |
| `RETAINER SALE`, `SELLER FEE` | Sales and the fee they showed |
| `MARKET SCAN`, `MARKET DISCOVERY` | Reading public prices, and new lines |
| `STEADY GOODS` | The daily look for steady sellers, and which became lines |
| `KEPT FOR YOU` | Units the plugin did not buy and will not sell |
| `TAKING THE LOSS` | An item you chose to sell whatever it cost |
