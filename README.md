# Smart Undercutter

A Dalamud plugin (SDK 15, .NET 10) that runs a retainer trading business: it keeps your sale
slots listed and competitively priced, finds stock that is cheaper on other worlds, travels to
buy it, and lists it at home. Buying is opt-in, and every limit is yours to set.

## Quick start

1. Install **Lifestream** and **vnavmesh**, which do the travelling, and keep them up to date. Since
   patch 7.58 trips need Lifestream 2.6.0.13 or newer, and visits to the other region 2.6.1.7.
2. Open a summoning bell, so the retainer list is showing.
3. Type `/sub` and look through **Settings > Money**: how much gil may be spent, how much is
   never touched, and the smallest margin and profit a purchase needs.
4. Press **Start** and leave your character at the bell.

**Stop** or `/sub stop` stops everything at once and keeps it off, also after a restart.
`/sub start` does the same as the button. `/sub guided` leads you from deal to deal on other
worlds and leaves the buying to you.

## What it does

Start repeats this until you stop it:

1. **Check prices.** Every listing is compared with the live market board, about every two
   minutes. Your own retainers never count as competition.
2. **List stock.** Open slots are filled from your bags, on every retainer you can open. A sale is
   noticed from the game's own message, and its slot is refilled within about a minute. A paid
   retainer whose service has ended does not count any more, and what it holds stays with it.
3. **Collect gil** from the retainers, so it can be spent again.
4. **Decide about a trip.** If the prices it remembers promise enough profit, it reads the home
   prices again, leaves, compares the worlds it planned, buys the best lots and returns.

### Pricing

- The usual price is 1 gil under the cheapest real competitor.
- When stock goes up from the bags, a few cheap units that the market buys up within half a day are
  passed over. What is on sale already follows the cheapest one.
- A price that is lower than it needs to be is raised, to at most 110% of recent sales.
- Stock whose cost is known is not sold at a loss, with two exceptions. If the market stays below
  its cost for 24 hours, it may go down to 5% under cost. And if you press **Take the loss** on the
  Stock tab, that one item follows the market down whatever it cost. It is not bought again until
  none of it is left, and you can change your mind at any time.
- A price 60% below recent sales is treated as a mistake or a price war and not followed.

### Buying

- A lot must keep a margin after the 5% buyer tax and your retainers' own seller fee: 20% on
  food and potions that sell fast, 25% on other goods, 35% on low-value lots.
- It must also earn at least 25,000 gil.
- How much is held depends on what your own listings sell, not on what the whole market sells. A
  day and a half of stock is bought at the usual margin, and only half a day while plenty waits in
  your bags. Every further day takes 10 points more, and nothing is bought past ten days. So the
  fuller your bags are, the better an offer has to be.
- There is one exception to the ten days. Of an item that is not one of your preferred lines, and
  that you have none of, a single lot may take longer to sell if ten days of sales bring back at
  least three times what it cost, and earn the 25,000 gil of a lot. It is then paid for even if the
  price falls to a third. Once so much waits in your bags that only really good deals of other goods
  are bought, those days have to earn at least 100,000 gil, or 25,000 for every listing it fills if
  that is more, because its slots would earn something with that too. Steady sellers have sale slots
  of their own, so for them the 25,000 gil of a lot are always enough.
- Your share of each market is measured from your sales. Until then 30% is assumed.
- At most 9 listings of one item are up, or as many as 20 where a sale slot would stay empty.
- Once your bags can fill every open slot, other goods than your preferred lines get little of your
  gil. A really good deal still gets what it needs: a margin of 45% or more on something that sells
  soon, or the single lot described above. The limits for goods that sell little and for steady
  sellers still hold.
- Lots are ranked by the gil they should earn per day, so a quick modest sale beats a slow
  large one.

### Trips

- A trip goes straight to the few worlds where known prices show enough profit. It has to
  promise at least 25,000 gil, and should be back within 40 minutes.
- If there is nothing worth a trip, it stays at the bell and keeps your prices up to date.
- While plenty waits in your bags, a trip has to promise 100,000 gil. If your bags can fill every
  open slot as well, it looks for one only once an hour. The Overview says what it is waiting for.
- A longer circuit only visits worlds without a recent price report, at most every six hours, and
  not while plenty waits in your bags.
- If a world is full, the trip goes on within seconds of the game saying so. Trips then leave that
  world out for an hour. The Shopping tab shows which ones are left out and until when.
- Between two worlds the character walks to the aetheryte when it is close, as it is from the market
  boards in Limsa, instead of teleporting there. If something is in the way, it teleports after all.
- North America and Europe can visit each other, so both are searched and shopped. The way there
  logs the character out for a few minutes. If it gets stuck at the character screen, Lifestream is
  asked to bring the character home. After that, or after two visits in a row that did not start,
  the other region is left out for six hours. Square Enix calls this travel temporary; when it
  ends, the plugin carries on with the home region.
- A trip waits until there is a million gil to spend, or the amount you set. That is for good deals.
  When your bags can no longer keep the sale slots full, 300,000 is enough.
- **Buy the plan** and **Tour every world** on the Shopping tab travel whenever you press them.
  The tour only reads boards and buys nothing. Oceania is never visited.

### Listing sizes

- Gemdraughts are sold in 99s, Popcorn and Potage in 50s, Nachos in 20s.
- Dyes, materia and other goods are sized by worth: your stock is spread evenly over the sale
  slots, between 50,000 and 400,000 gil a listing unless you set a worth yourself, and never in
  larger stacks than buyers take.

### New lines

Once a day it looks at what sells well at home and is cheaper elsewhere. Food and medicine are
added on their own, two at a time and six at most, and dropped again when they stop qualifying.
Everything else is only suggested, under **Markets > Other markets**.

### Steady sellers

Many goods sell only a few times a week, but at a price that holds: hairstyles, mounts, furniture,
crafting materials, rare fish. Once a day the plugin goes through everything that is sold at home
and picks the ones that

- sold at least ten times in two weeks, to three buyers or more, none of whom took over 35%;
- held their price in three of the last four weeks, with no drop in the latest sales;
- are worth at least 100,000 gil a stack, or a piece if they do not stack.

The best 60 that are cheap enough somewhere are looked for on trips, for the same margin and profit
as other goods. The plan counts on a price from their poorer weeks, not on what the board happens
to ask that day. Each of them gets one listing, and together they may take 25% of your gil and 25%
of your sale slots. More of one goes up only where a slot would stay empty, and if all of it sells
within a week. If you got something of that kind yourself, it is never sold.

**Markets > Steady sellers** shows what was found and why each one is bought or not. Gear is left
out: the game puts it into the Armoury Chest, where the plugin cannot see it.

### Left running overnight

It is meant to be left alone, so it recovers from most trouble by itself:

- It walks right up to a market board or a bell before clicking it. If one does not open all the
  same, it steps closer and clicks again, four times at most. If the board at home stays shut before
  the purchases, the trip goes back to it once more before it gives up what it found.
- If the bell list closes, a menu stalls or a check runs into an error, it returns to the bell
  and starts a fresh check. That check reads every listing, price and gil balance again.
- If the game never confirms a new listing, the stack is counted as listed, so it cannot go up
  twice, and listing goes on after a full check.
- If the game never answers a purchase and neither your gil nor your bags have changed, that
  listing is left out and the trip goes on. On that world it first waits two minutes, in case the
  item is only late. After a second one, or if anything did change, it buys nothing more on that
  trip and goes home.

After five recoveries in a row without a finished check it stops and waits for you. The same
goes for shopping, at home, after more than five purchases in a row without an answer. It also
stops when you move the character or log out, and it does not log back in after a lost connection.
If you log in with another character, the trip of the first one ends there and shopping waits for
**Start**.

## The dashboard

| Tab | What it answers |
|---|---|
| **Overview** | Am I getting richer, what did I earn, where is my gil, what happens next, does anything need me? |
| **Stock** | What do I hold, what did it cost, how long will it last, what may be sold? |
| **Shopping** | Where does the next trip go, and why was each item bought or skipped? |
| **Markets** | What do my lines cost elsewhere, and what else sells well or steadily? |
| **Results** | Which items, trips and days earned the most? |
| **Settings** | Every limit, with an explanation when you point at it. |
| **Activity** | What did the last price checks decide, and why? |

### How profit is counted

**Net profit** is what your sales brought in after the seller fee, minus what those items cost
with the buyer tax, minus teleport fees. Only sales of stock whose cost is known count. Unsold
stock is shown at what it cost, and what it might bring is a separate, clearly marked estimate.

The books begin when this version first runs. Nothing from before is guessed. If you take gil off a
retainer yourself before the plugin has seen a sale, the next checks look for it in your wallet and
book the sales it paid for.

**Net worth** is your gil plus your stock at what it cost. Buying stock leaves it as it is, and a sale
moves it by what it earned. Gil you spend on anything else lowers it. So the graph on the Overview goes
up when you have really got richer, and not when the bags get fuller. Days from before the graph existed
are worked out from the books. The thin gray line under **Results > Wealth** is the same stock at
today's prices.

## Settings worth knowing

- **How much to stock up** (Stock levels): Careful keeps more gil in your wallet, Eager fills your
  bags. It starts on Balanced.
- **Gil needed for a trip** (Money): the more you ask for, the fewer and larger the trips. It only
  counts while your bags can keep the sale slots full.
- **Food and potions you keep** (Listing): 100 of each stay in your bags. If you do not use
  them yourself, lower this, because it is gil that earns nothing.
- **Margin for quick sales** (Money, off): a thinner margin for lots that should sell within a
  day. It earned more in every simulated situation, and carries more risk.
- **Food and potions are used until** (Stock levels): enter the date of the next expansion, and
  stock of current food and potions runs down in time.
- **Other goods too** (Markets, off): lets the daily look add dyes, materials and gear as well.
- **Buy steady sellers** (Markets, on): with how much of your gil and sale slots they may take, and
  their last day. That is 2 February 2027, three weeks before the next expansion, when many of these
  prices are expected to fall. Materia XI and XII is not bought from that day on either. Whatever is
  left then is sold off.
- **Shop in the other region too** (Trips), **Fill every retainer** (Stock levels) and **Recover
  on its own** (Automation) are on. Each can be switched off.
- **Your retainers' city** is not a setting here, but it matters a great deal: each city takes
  its own fee, from 0 to 5%. The Overview tells you when another city would save you gil.

## Safety

- Every purchase is decided on a live, complete read of the board, seconds before it is made.
  Item, quality, quantity, price, tax, profit, budget and bag space are all checked again.
  Remembered and public prices only decide where to look.
- A purchase the game never answered is never repeated. If the item still arrives, it is
  recorded at what it cost.
- An empty or incomplete board is never taken for an empty market.
- Only items with a rule are ever listed. Gear and everything without a rule is left alone, and
  so is the amount you keep for yourself.
- **Stop** always stops everything, and it stays stopped after a restart. Recovery is limited,
  and never undoes a stop of yours.
- If your settings cannot be read, nothing runs and nothing is overwritten.

Automation may be restricted by the game's terms or server rules; the operator is responsible
for checking those rules.

## Data

**Sent out:** item numbers and world names to [Universalis](https://universalis.app), and your
home world to [Saddlebag Exchange](https://saddlebagexchange.com) for its sales ranking. Nothing
about your character, retainers, gil or sales leaves your computer.

**Kept on your computer**, in `pluginConfigs`:

| File | Contents |
|---|---|
| `SmartUndercutBot.json` | Settings, rules and what your stock cost |
| `SmartUndercutBot.json.version-*` | Your settings from before an update that changed some |
| `SmartUndercutBot/trade-ledger-*.json` | Purchases, sales, trips and daily results |
| `SmartUndercutBot/price-memory-*.json` | Prices seen in the last seven days |
| `SmartUndercutBot/portfolio-*.json` | What is on your retainers and in your bags |
| `SmartUndercutBot/steady-goods-*.json` | The steady sellers found by the last look |
| `SmartUndercutBot/wealth-history-*.json` | The net worth graph |
| `SmartUndercutBot/logs` | One log for each session |

Each has a `.bak` copy, except the logs.

## Install

Add this address in the Dalamud settings under **Experimental > Custom Plugin Repositories**:

```text
https://github.com/Neycourt5/AutoUnderCut/releases/latest/download/repo.json
```

Save, then search for **Smart Undercutter** in the plugin installer.

## Development

- `src/SmartUndercutBot.Core`: the rules (pricing, purchases, trips, books), without the game.
- `src/SmartUndercutBot`: the plugin itself (automation, game access, web services, dashboard).
- `tests/SmartUndercutBot.Core.Tests`: tests of the rules, and of the real controllers against a
  simulated game with a controllable clock.
- `tests/SmartUndercutBot.Simulation`: [an offline trading simulation](tests/SmartUndercutBot.Simulation/README.md)
  that compares two versions of the rules on made-up markets.

With the .NET 10 SDK and a normal Dalamud development environment:

```powershell
dotnet restore SmartUndercutBot.sln
dotnet test SmartUndercutBot.sln -c Release
dotnet build SmartUndercutBot.sln -c Release
```

[PURCHASING_RESALE_LOGIC.md](PURCHASING_RESALE_LOGIC.md) describes every rule in detail, and
[PLAN.md](PLAN.md) the state of the work.

Automated tests simulate game services; a successful build does not verify travel plugins or
native UI callbacks in a running game. After a game patch, rebuild against the current Dalamud
release and try it first with **Change prices** and **Buy** switched off under
**Settings > Automation**.
