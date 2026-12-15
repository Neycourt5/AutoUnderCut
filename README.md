# Smart Undercutter

Smart Undercutter is a Dalamud SDK 15 plugin for guarded retainer-market repricing and opt-in procurement.

## Keep retainers stocked

1. Enable Lifestream and vnavmesh, and open the summoning-bell retainer list.
2. Open `/sub`. On **Home**, review reinvestment, travel gil, spare-stock limits,
   minimum expected return, and the quantity to keep in your bags.
3. Press **Start all automation** (or use `/sub start`). This enables
   automatic price changes, purchases, listing, gil collection, and repeat checks.

The loop checks every retainer, fills empty slots from eligible bag stock, searches
for profitable purchases when capacity remains, travels to buy them, then returns
home to list them. Retainer checks repeat every 5 minutes by default, so sold
slots are detected on the next check. Bag refills get priority before shopping.
The default priority shopper checks recent home-world sales, then live home
prices for every configured buyable flip with sufficient demand. Item priority
comes first, then observed sales volume. It visits the home data center first,
then the rest of the home region (Aether, Primal, Crystal and Dynamis for a North
American character), then the other region (Chaos and Light), buying qualifying
live deals during each visit. A home
bargain may be bought immediately when recent sales and another competing listing
support the resale price. One purchase per item per world favors variety.

Shopping returns to the bell after four away worlds or a 20-minute checkpoint
between item checks, or sooner when stock, spending or bag limits are reached.
Travel already in progress and a pending purchase finish before returning. Home
checks also have a 20-minute bound; home quotes older than 30 minutes trigger a
refresh trip. The saved next world/item resumes after the retainer pass and next
shopping interval. Retainer checks run while at home, and resume after each trip.

Nearby boards and bells are used first. Local travel defaults to Limsa Lower
Decks, replacing the old `/li mb` shortcut, which goes to Ul'dah. World travel
requests Limsa as Lifestream's gateway through its public IPC; older Lifestream
versions fall back to the world-name chat command and their configured gateway.
Custom local travel commands remain configurable.

At the board the shopper types the query, waits, submits Enter, waits for the exact
item row and opens it once. A visible results window is insufficient: the server
must declare its listing count, matching listing packets must arrive, and the
rows must settle. Every selected row, quantity, tax, budget and profit is checked
again before the purchase packet. Inventory must confirm receipt within 30 seconds;
explicit server rejection skips the order. A purchase that is never confirmed is
settled from the wallet (see **Running overnight** below).
**Shopping > Recent live price comparisons** and the session log record each
world's prices, quantities and decisions. Own retainers are excluded from resale
comparisons. The older cached-deal plan and full live tour remain optional tools.

By default **Reinvest available gil and sale income** is on, so each trip may spend
the whole balance apart from the travel reserve (5,000 gil, configurable to 0) and
sales compound into the next trip. Turn it off to fall back to the per-trip
maximum, which applies per trip and resets on the next one.

Starting from nothing works: at zero spendable gil no trip begins, and if the
wallet runs dry partway through a route the trip is abandoned and the character
returns to the home-world summoning bell rather than touring with no money. Start
keeps repeating retainer passes there, which collect gil from anything that sold
and notice freed sale slots, so shopping wakes as soon as new spendable income is detected.

How much of one item may be held is capped by **maximum stock to hold**, a share of
that item's observed weekly sales (25% by default). The cap counts stacks already
listed on the retainers plus everything held in the bags, so a cheap item is not
re-bought every trip until it crowds out everything else. One full target stack is
always allowed, so an item with no stock can always be restocked. Bag-space
reserves, per-item slot limits, minimum profit, and sale capacity still apply. If
no deal qualifies, slots stay empty and another search runs later.

### Running overnight (1.0.0.79)

The loop is meant to be left running. Three things changed for that.

**It recovers by itself.** These used to stop everything until Start was pressed;
with **Recover by itself when left running** on (Home, default on) they no longer do:
- The summoning-bell list closes while waiting for the next check: the bell is
  opened again and the check runs.
- A retainer pass hits an error, a menu stalls, or a price or gil request is never
  answered: the plugin goes back to the bell and starts a fresh pass. A fresh pass
  re-reads every listing, price, gil balance and bag count before acting, so a
  half-finished step is looked at again rather than assumed.
- A new listing is never confirmed, or a bag fill is aborted: bag filling waits
  (5 minutes, longer each time in a row), a full check runs, and filling resumes.
  The unconfirmed stack is counted as listed so the same quantity cannot go up
  twice; if it turns out to be still in the bags, list it by hand.
- The per-session update limit is reached: the pass returns to the bell and the
  next scheduled check runs, instead of ending with the sell list open.
- A purchase is never confirmed. If no gil left the wallet and nothing reached the
  bags, the request did not go through: that listing is skipped for the trip and
  shopping carries on, and a second one on the same trip sends the character home.
  If the wallet did change, nothing more is bought on that trip, the character
  goes home, and the next trip plans from the bags and wallet as they then are.

Recovery is bounded. After **Recovery attempts before stopping for good** (5) in a
row without a finished pass or a validated new listing, the old stop applies. After
that many unconfirmed purchases in a row with none going through, shopping stops
once the character is home, and the retainer checks carry on. Only a Start you
press gives the attempts back. **Stop all automation** and `/sub stop` always
stop; closing the bell list no longer does. Moving the character or logging out still stops the
retainer loop, and the plugin does not log back in after a disconnect or
maintenance.

**Europe is on the route.** Data Center Travel between North America and Europe
opened on 1 December 2026. With **Shop the other region too** on (Shopping, default
on), Chaos and Light join the full circuit, the targeted trips and the 30-minute
price scans, after the home region. Which worlds belong to which data center and
region is read from the game's own world list. Travel there goes through
Lifestream's data center visit, so Lifestream needs data center travel allowed.
If travel to the other region fails to start twice in a row, that region is left
out for 6 hours (configurable) and shopping continues at home. While a region is
left out or the setting is off, prices remembered from it are not bought either. A full circuit
still checkpoints after 31 worlds, so Europe is usually priced on the circuit
after the North American one; targeted trips go straight to whichever world the
price memory shows cheap, in either region.

**Every retainer is filled.** With **Fill every retainer I have** on (Shopping,
default on), the number of sale slots shopping keeps filled is what the last full
retainer check counted, 20 per retainer, instead of a fixed 60. A limit you had
set yourself is kept and this stays off; the untouched default of 60 switches over.

### The portfolio comes before the slot count

Filling retainer slots is not the objective; holding good stock is. Every
prospective purchase and every holding sits in one of three tiers:

- **Core / preferred** - the curated food and gemdraughts, plus anything automatic
  discovery finds that matches them. Targets **75%** of the portfolio by default.
- **Secondary** - not pinned by hand, but with real trading characteristics:
  meaningful value in the occupied sale slot, meaningful profit, and genuine sales
  velocity. It uses whatever capacity the core stock does not.
- **Opportunistic** - dyes, materia and one-off arbitrage. Capped at **10%** by
  default so a good-looking percentage cannot take over the retainers.

Stock already listed on the retainers counts toward these percentages, so a
backlog of listed dye actively blocks buying more of it and pushes the next
purchases back toward preferred stock. ROI stays a safety guard rather than the
objective: plans are compared by core deficit first, then the opportunistic cap,
then the profit velocity of the good stock, then absolute profit, and only last by
how many slots get filled. A 300% return on a stack worth two thousand gil loses
to a large, fast-moving stack of raid food, and **an empty slot is preferred to a
slot of junk**. The lower fill-up margin reaches preferred and high-liquidity
stock only, and is off by default since 1.0.0.77 (it equals the standard bar).

**Shopping > Why each item was chosen or skipped** and the session log show the
tier, units per day, expected profit, ROI, estimated turnover in days, and the
reason for every decision, with a portfolio summary line on Home.

### Price memory, market scans and sale tracking

The plugin keeps its own price memory per character
(`pluginConfigs/SmartUndercutBot/price-memory-<character>.json`, with a `.bak`):
- every live board it reads, on every world;
- the home market for each traded line: floor, depth, units per day, and the median sale price and size;
- every one of your sales;
- the latest sales ranking of the home world.

Readings older than seven days are dropped, and sales after thirty.

How it is used:
- After a reload, the away-world prices from the last circuit that are younger than
  "remember away-world prices" are restored instead of read again.
- Trips go to the worlds where memory shows cheap stock (see targeted trips below).
- Buying still needs a fresh live board read, a fresh home price and every profit
  guard. A remembered or cached price only decides where to look.

**Market scans** run without travelling. Turn them off or change the interval on the Market tab.
- Every 30 minutes, for each traded line, Universalis is asked:
  - for the cheapest listings across North America, and across Europe when the
    other region is shopped, each dated by its world's last upload;
  - for the home market.
- This costs about two small requests per twenty items, three with Europe.
- Once a day, Saddlebag Exchange is asked what sold on the home world over the
  last week, and Universalis where each of those items is cheapest elsewhere.

**Sale tracking** reads the game's own "has sold" message (LogMessage 745/748)
while you are logged in.
- Each sale is recorded with its quantity and the gil received after fees.
- The next retainer check is brought forward to about 30 seconds later, so a sold
  slot is refilled within a minute instead of waiting for the next scheduled pass.
- The first few sales of each session also log their raw message parameters, so a
  game patch that changes the message shows up in the session log.

The **Market** tab shows:
- your sales for the last day and week;
- where each traded line is cheapest, with the units buyable at a 15% margin;
- what sells on the home world, with its cheapest price elsewhere.

### Trading rules chosen on 2026-11-01 (1.0.0.77)

- **Stuck stock.** When the market falls below what stock cost, the listing goes to
  break-even straight away instead of holding an ask nobody pays. If the market
  stays below cost for 24 hours, the listing follows it down, never more than 5%
  under cost and never while the price-war guard sees a crash. New bag stacks get
  the same prices.
- **Raises.** A listing cheaper than it needs to be moves up to 1 gil under the
  cheapest competitor, capped at 110% of what the same quality recently sold for
  in game. No same-quality history means no raise; a lone seller is raised to the
  cap only when the board was read in full. Ties are undercut.
- **Spread.** At most 9 listings per item across the retainers (15% of 60).
  Holdings are sized on our share of each market: 30% until the sale tracker has
  measured the real one (12 hours of listening and 5 sales of that line).
- **Margins.** 20% net after both taxes for food and potions, 25% for everything
  else, never below 20%, and at least 25,000 gil profit per purchased lot.
- **Targeted trips.** A trip goes straight to up to 6 worlds that the price memory
  shows holding stock cheap enough to clear those margins, and is back within about
  40 minutes. A full circuit of every world runs only when memory knows fewer than
  3 such worlds, and at most every 6 hours. With nothing worth a trip, a scheduled
  trip stays home; **Shop now** still travels.
- **Listing sizes.** Listings come in the sizes home buyers take: gemdraughts in
  99s, Popcorn and Potage in 50s, Nachos in 20s. A line with a listing size is
  raised until one listing is worth about 100,000 gil. Each rule's size is the
  "Listing" column under Shopping.
- **Lines.** Nachos HQ, Mason's Abrasive and Multifaceted Alchemic are secondary
  lines. The daily home-world scan adds food and medicine that sell well at home
  with a 30%+ spread: at most 2 a scan and 6 in all, retired to sell-off after 3
  scans in a row without qualifying, and never pinned as core.
- **Old minimums.** Minimums older versions set automatically were cleared on
  update and kept; **Advanced > Pricing** can restore them.
- **Passes.** 2 minutes between retainer passes.

### Optional market discovery

Separately from the daily home-world scan above, a region-wide market-statistics
feed can suggest additional high-value, high-volume food and medicine. Candidates are validated against the game's own item data (the item
exists, is tradable, its high-quality capability, and its category) before a rule
is created, and results are cached for 24 hours. This is intelligence, not
authorization: a suggested item still has to pass fresh live market-board prices,
the live buyer tax, ROI, budget and every portfolio gate before anything is bought.
The six curated items stay pinned whether or not discovery is enabled or reachable,
and a discovery failure never interrupts normal shopping.

Scouting uses Universalis' cached aggregate endpoint
(`/api/v2/aggregated/{scope}/{ids}`, up to 100 items per request) to decide which
worlds and items deserve an expensive live scan. Cached observations are a
deliberately separate type from market listings, so they cannot be mistaken for
something the planner may buy. Detailed listings and sale history are still
requested for the home world, which is the resale anchor.

The default buying list contains HQ Grade 4 gemdraughts, HQ Caramel Popcorn and HQ Popoto Potage. Configurations created before Popoto Potage became a default get its rule added once on the first start after updating.
**Only buy high-quality stock** is on by default: wherever an item exists at both
qualities, only the high-quality form is bought. Categories that have no
high-quality form at all, such as dyes, stay tradeable. This applies to buying only
- sell-only stock is still listed from the bags whatever its quality.

**Keep a comfortable stock in bags** is on by default. It targets about 20% of
checked retainer capacity, bounded between 5 and 20 spare sale stacks: 60 sale
slots means a target of 12. Per-item targets range from 1 to 3 spare sale stacks,
based on how many of that item are listed. Stock gets topped up as it moves onto
retainers. Sales-volume, profit and budget checks can leave the target partly empty.
Preferred food and potion deals can exceed that small buffer when existing stock
still leaves room within their demand and concentration limits.

Non-preferred spare purchases use up to 20% of available capital by default, counting the saved
acquisition cost of trading stock already in bags. Repeated trips do not reset
that allowance. Sale-only backlog and personal reserves do not count as trading
stock. Real free bag space is always required. Open sale slots allow normal
shopping after the listing pass when spendable gil meets the trip minimum.
Full retainers with replacement stock hunt every six scan intervals (at least
60 minutes), while two-minute listing/undercut checks continue between trips.
New vacancies or missing preferred replacements lift the slower schedule.
Disable comfortable-stock mode to use the fixed spare-stack and vacancy targets.

**Bag slots** means actual occupied inventory slots. **Units** means individual
items. **Sale stacks** means future listings at each rule's selling quantity:
397 HQ potions in one inventory slot, with 100 reserved, make three sale stacks
of 99. Home and Stock show these separately instead of calling every small
future sale lot a physical bag stack.

Configure additional buying rules in **Shopping**. Dyes, materia and ethers are
seeded as **sell-only**: everything held is listed from the bags with nothing kept
back, and they are never bought as stock. The high-volume `General-purpose` and
`Wide Spectrum` dye lines (either spelling, with or without a hyphen) are the exception - those are traded like any other stock. Sell-only items are also left out of the
Universalis deal scan - asking about hundreds of items the plugin would never buy
is what made that scan time out with a 504.

Universalis requests retry transient failures (504, 502, 429, timeouts) up to three
times with a growing delay, and a scan keeps whatever batches did answer instead of
discarding all of them. A scan fails only when nothing answered at all, and then it
retries on the procurement interval. The **Stock** tab lists every bag item and marks
each row Sell or Ignored, so it is visible what automatic listing will and will not
touch - gear and anything without a rule is never listed.

Leave the game running and the retainer list open between trips. **Home** shows
the current action, last checked capacity, and next check. **Stock** shows bag
inventory, **Shopping** contains buying rules and manual routes, **Earnings**
shows valuation estimates, and **Advanced** contains pricing, individual switches,
timing, and the activity log. Settings save automatically.

**Stop all automation** or `/sub stop` stops every controller and disarms recurring
work, including after a plugin reload. To resume, return to the bell and press
Start. Initial retainer loading waits for the game data; transient menu failures
return to the bell and retry after a minute. Bag refills preserve the next full
retainer-check deadline. When a purchase or listing could not be verified, check it in the game
before restarting. Temporary failures while returning home schedule another home
attempt; they do not start another shopping route on the visited world.

## What is implemented

- Starts when the summoning-bell retainer list opens, or manually with `/sub`.
- Visits every available retainer and opens every occupied market listing.
- Uses the in-game Compare Prices request and Dalamud market-board events for live listings and sale history.
- Reuses a complete live result for matching same-item rows for 30 seconds; distinct-item requests are throttled and transient failures retry the same row with backoff.
- Resolves the stabilized Adjust Price item before every request and preserves duplicate-stack slot alignment even when market data fails.
- Excludes all of the player's retainers before choosing the lowest competitor.
- Defaults to undercutting the lowest real competitor by one gil with no tolerance band.
- Detects extreme crash listings (60% below recent history by default) and leaves the item unchanged without blocking normal market swings.
- Submits through the real Adjust Price numeric control and confirm callback, then verifies the server-updated retainer slot.
- Uses randomized 250-450 ms action delays and stops on movement, logout or changed listings. Menu and read failures, unanswered requests and errors have bounded recovery: the pass returns to the bell and starts again from a fresh read.
- Supports price floors, cost-basis margins, HQ/NQ filtering, match-lowest mode, optional tolerance bands, and 99/999 rounding.
- Provides an ImGui status dashboard, per-retainer progress, queue with live/target prices, configuration, and audit log.
- Saves retainer holdings and gil per character across bell closes, travel, and plugin restarts, refreshing each retainer when scanned. Earnings history uses atomic saves with backup recovery; frequent scans retain the graph's starting point, and even its first observation is visible.
- Includes eligible unlisted bag stock after reserves and sale tax in projected wealth. Home-price estimates take priority, paid cost is a labeled fallback, and unpriced units are reported separately. Unsold value is not earned gil.
- Automatically filters bag stock to HQ Grade 4 gemdraughts and HQ Caramel Popcorn, prices them from the current-world market, and fills free retainer slots with complete 99-stacks while preserving 100 of each item for personal use by default.
- Consolidates inventory stacks before bag filling, skips retainers already at 20/20 during fill-only runs, validates the exact visible safety-seeded row before every write, and returns to the main bell list before idling.
- Builds diversified purchase plans from home-world Universalis sale history and competing listings, constrained by gil, bag slots, confirmed retainer sale slots, weekly sales, ROI, and per-item limits.
- Searches the home region and, by default, the other one of North America and Europe; no other region is on a route. Oceania is excluded from saved search scopes, automatic plans, guided routes, live tours and outgoing shopping travel.
- Full live tours are limited to 8 low-stock items; regular automation uses targeted deal routes.
- Uses Lifestream for world and cross-data-center travel and vnavmesh for local approaches, then revalidates every candidate against the live in-game listing before submitting a purchase.
- Offers a guided deal route that prioritizes Universalis opportunities by world, travels to each market board, flashes the FFXIV taskbar icon, shows expected prices and guarded ceilings, and waits for a manual Done / Next command.
- Returns home, opens a summoning bell, distributes purchased stacks into open retainer slots, and feeds them through the normal live repricing pass.
- The curated procurement set is HQ Grade 4 gemdraughts plus HQ Caramel Popcorn and HQ Popoto Potage, each priced on every world of a circuit; legacy Grade 3 gemdraught and food defaults are removed during migration.
- Persists the landed unit cost of automatic purchases, including the buyer fee. Purchased stock can follow any competitive price that earns a profit after seller tax; older buying-margin targets no longer prevent profitable cuts. An optional explicit minimum-price override remains available.

Dry-run mode remains available. Repricing writes, purchases, automatic listing, and recurring procurement each have separate controls. Automatic curated bag refills are enabled during idle bell runs; market-board purchases remain separately armed.

## Projects

- `src/SmartUndercutBot.Core`: pure pricing, procurement, and portfolio valuation models and services.
- `src/SmartUndercutBot`: Dalamud plugin, automation controller, live market-data service, game UI adapter, and dashboard.
- `tests/SmartUndercutBot.Core.Tests`: pricing, procurement, portfolio valuation, Universalis parsing, and automation regression tests. The route tests run the production controller with simulated game services and a controllable clock.

## Build

Install the .NET 10 SDK and set up a normal Dalamud development environment, then run:

```powershell
dotnet restore SmartUndercutBot.sln
dotnet test SmartUndercutBot.sln -c Release
dotnet build SmartUndercutBot.sln -c Release
```

## Install through Dalamud

Add this URL under Dalamud Settings -> Experimental -> Custom Plugin Repositories:

```text
https://github.com/Neycourt5/AutoUnderCut/releases/latest/download/repo.json
```

Save it, then search for **Smart Undercutter** in the plugin installer.

Use `/sub guided` to start a fresh guided Universalis deal route, or launch it from **Shopping**. Guided routes wait for manual buying; they are separate from the automatic stocking loop.

## Operational notes

Game structures and UI callbacks can change after an FFXIV patch. Rebuild against the current Dalamud release after patches and test in dry-run mode first. Do not interact with the retainer UI while a run is active. Use `/sub stop` or the dashboard's Stop all automation button to abort. Automated tests simulate game services; a successful build does not verify travel plugins or native UI callbacks in a running game.

The procurement workflow expects Lifestream and vnavmesh to be installed. Its default Lifestream shortcut is `/li mb`; this can be changed in Shopping. Automatic procurement only starts while the character is idle at an open summoning-bell retainer list. A completed retainer pass supplies the current free-slot count; newly empty slots trigger a bag refill first, followed by a guarded deal scan if capacity remains. Shopping skips scans while no unreserved sale slots or bag space are available.

A user stop stays halted until explicitly started again, and closing and reopening the retainer window does not clear it. An uncertain purchase and an unverified listing are recovered from a bounded number of times (see **Running overnight**); with **Recover by itself when left running** off they stay halted as before. Passing procurement failures such as Lifestream being busy or a failed Universalis scan schedule a retry after the procurement interval. Failed returns home also retry the home journey while automatic procurement remains enabled. Stop all automation and `/sub stop` cancel owned Lifestream travel, vnavmesh movement/pathfinding, and pending bag-listing scans. Retainer, bag-listing, and procurement controllers coordinate access to the game UI. Purchases recheck the destination world, open board, purchase arming, inventory reserve, budget, and profit after live buyer tax immediately before submission.

World transfers wait for market windows to close and allow up to ten minutes for cross-data-center queues. Approach and interaction failures have bounded retries. The live tour includes larger home-world stacks when calculating the resale floor, even when those stacks exceed the configured purchase size.

The live hunt scans all worlds before starting its buying pass. Item searches ignore leftover manual category filters and retry timed-out searches up to three attempts, with 15 seconds per attempt plus up to 10 seconds for the server to answer once the result row is open.

Live listings are read from the game's own market board once it stops changing: every declared row on the board, a short final page, or a quiet period. Rows are accepted from every page stream the server sends for the request, and an empty board is only believed after 2.5 seconds of silence. An empty board never becomes a home resale price or marks a world as checked, so it is read again. Every read writes one `MARKET READ` line to the session log with the declared count, pages, request ids, rows and timing, so a change in the game's packet flow shows up in the log. Completion reports confirmed purchases and skipped orders; an empty plan distinguishes missing home-world resale data from deals rejected by the configured guards. The audit log records loaded listing counts, purchase requests sent, and inventory-confirmed purchases separately.

Automation may be restricted by the game's terms or server rules; the operator is responsible for checking those rules.
