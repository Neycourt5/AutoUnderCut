# Trading simulation

An offline test of the trading rules. It runs the plugin's own pricing engine, purchase
planner, trip planner and listing sizes in made-up markets, and never talks to the game.

**Everything below is synthetic.** It shows whether one set of rules beats another under the
same conditions. It does not forecast what a real week will earn.

## What is simulated

- **34 markets**, and 180 slow ones in a [comparison of their own](#goods-that-sell-slowly-at-a-steady-price),
  at home and on 31 other worlds, in steps of five minutes, for 14 days after
  eight days of warming up. Prices, daily volume, sizes bought and sizes offered are those of the
  lines the plugin trades, from public market data of December 2026. Nine more situations add
  [Europe and the player's own state](#december-2026-with-europe).
- **Competitors** put up new stock, undercut the cheapest listing, and come back to retake the
  front. They have a lowest price of their own and do not react to who we are.
- **Buyers** come more often in the evening. Most take the cheapest listing of a size they can
  use, some take one close to it. They buy whole listings. Our listings get no advantage: at the
  same price the older listing is first.
- **Cheap stock elsewhere** appears at random and disappears again. A fifth is gone within the
  hour, half after six.
- **Public price reports** are minutes to hours old. The trader knows only those, its own reads
  and its own sales. It never sees the price behind a market or anything later than now.
- **Trips** take the time they took in the recorded September sessions, and those of December what
  they took then. Prices at home are not touched while the character is away.
- **Money**: 5% on purchases, 3% on sales (what the retainers paid in September).

Every random number depends only on the seed and on what it is for. Two versions of the rules
therefore meet exactly the same markets, and a difference between them is not luck of the draw.

## How well it matches the real markets

| | Simulated | Real |
|---|--:|--:|
| Units sold a day, all lines by value | 5% more than given | from public data |
| Sales a day of the cheapest listing | 3.0 | 1.3 to 1.7 |
| Sales a day of the next four | 1.1 | 0.4 to 0.5 |
| Our share of a line's sales while it is listed | 46 to 52% | 45 to 59% |

Volumes are right, but a listing sells about twice as fast as it does in reality. So profits a
day are too high and the slots look emptier than they would be. The real figures are small
samples: 137 sales watched during one afternoon, and 56 sales in September.

How the situations of December compare with what the game really did stands
[further down](#how-it-goes-about-it-against-the-game).

**Not simulated:** the repricing mistakes and dropped purchases that 1.0.0.77 made in the game
(fixed since), interrupted trips, and other traders with the same plugin. Being away costs less
here than it does in the game.

## December 2026, with Europe

Nine situations play the player's own game as it was on 24 December 2026. They have the prices and
buyers of that month and 16 more worlds, those of Chaos and Light. The other situations know
nothing of all this and meet the same markets as before.

- **Cheap stock in piles.** A seller of food, potions or Wide Spectrum dyes puts up one to sixteen
  lots at once, nine in ten of the same size. A pile stands whole until buyers get to it and then
  goes lot by lot. Materia, reagents and the other dyes mostly come as single lots.
- **Cheap worlds.** The sellers of one world ask about the same, and two fifths of what sells
  cheaply in a day comes from one world. A world stays cheap or dear for about two days. Only the
  very cheapest lots come from single sellers anywhere.
- **The better a lot, the sooner it is gone.** The very cheapest stay a quarter as long as an
  ordinary cheap one, so what is left standing is mostly thin.
- **Good and bad stretches.** The number of cheap lots goes up and down over days. The trader opens
  in what the last two days were like, and from there it goes back to the usual.
- **Home prices** of food and potions had fallen by up to 40% in the week before. The days before
  the opening follow the real prices, and chance only takes over at the start.
- **Travel**: 0.57 minutes to a world of the same data center, 0.56 to another one of the region and
  1.89 to the other region, medians of 130 hops on 22 to 24 December, the walk to the board included.
- **The player's state** in `snapshot`: 290,607 gil, 59 of 60 slots taken, 4,359 popcorn in the bags,
  what each line had cost, its own sales of the two days before, and the settings of that day (no
  sales fee, 100 of each food and potion kept back, a loss of 10% after an hour). The game runs from
  8:45 to 22:45.

| Situation | What differs from `snapshot` |
|---|---|
| `books` | Starts on 22 December and lasts the 1.92 days in which every gil of the game is known |
| `lean-europe` | 15% of Europe's stock. Two of the last six weeks were like that for popcorn |
| `rich` | 10 million gil |
| `september` | 60 listings of materia that hardly sells, 4 million gil, no food but the 100 kept back |
| `little-gil-europe` | 1.2 million gil, 18 open slots, empty bags |
| `holiday` | Demand doubled on 27 and 28 December and from 3 to 5 January |
| `price-fall` | Food and potions lose 20% after a day and stay there. They fell that much in a week on 8 to 20 of 49 days |
| `materia-fall` | Materia loses 28% from 26 December to New Year, as it did last winter |

### Where the numbers come from

Everything is in [December.cs](December.cs), written by a script from the market database of
23 December: sales of the home world and of 47 others, and their boards on that afternoon. Cheap
enough to buy at a margin of 20%, units a day:

| Line | North America, measured | here | Europe, measured | here | Lots up at one time in Europe | on worlds | most on one |
|---|--:|--:|--:|--:|--:|--:|--:|
| Caramel Popcorn | 2,312 | 2,224 | 8,581 | 8,065 | 62 | 5.0 | 31.4 |
| Strength | 574 | 1,252 | 1,690 | 2,399 | 1 | 0.3 | 1.3 |
| Dexterity | 566 | 880 | 3,666 | 2,905 | 37 | 4.7 | 18.1 |
| Mind | 619 | 352 | 91 | 68 | 0 | 0.1 | 0.1 |
| Intelligence | 536 | 762 | 2,678 | 2,773 | 41 | 4.3 | 22.7 |
| Popoto Potage | 93 | 95 | 2,151 | 1,773 | 6 | 1.5 | 4.8 |
| Nachos | 2,071 | 2,760 | 766 | 1,088 | 38 | 6.3 | 16.6 |
| The other 27 | 13,066 | 11,695 | 8,893 | 7,939 | | | |

Strength in America is too plentiful: there was next to none for two days, and here it starts to
come back at once.

- **Prices** are the lower of the last three days' and the last fortnight's median. Food and potions
  move as they did in those two weeks, the others as in the 90 days before.
- **What sellers at home ask** is up to 40% more than that. Their undercutting brings the front down
  to where the plugin found it in its own price checks: 100% of the measured price for popcorn, 101
  for Strength, 97 for Dexterity, 99 for Intelligence and potage, 108 for nachos and only 84 for
  Mind. Lines it hardly looked at get 98%, the middle of 34 lines. A quarter of Europe's popcorn
  costs 77 to 79% of the home price, so 2% there decide whether it is worth buying.
- **Cheap lots**: how many sold under 90% of that day's home price in the last fortnight (four weeks
  where those were fewer than 40), at which prices, in which sizes. Cheap stock comes in stretches
  of weeks: America had no cheap Dexterity for 16 days, and Europe's popcorn had 7 good days, 8 dry
  ones and 20 good ones. An average over more weeks fits none of them.
- **How alike the prices are**: over four weeks two popcorn lots of one world and day stood close
  together in price (rank correlation 0.69, potions 0.79 to 0.95, materia 0.6), those of two worlds
  did not (0.04, potions mostly 0.1 to 0.4). So each world has a price of its own here.
- **How lots come**: a seller's lots of food and potions were of one price always and of one size in
  87 to 96% of the cases. 69% of Europe's cheap popcorn lots stood in piles of five or more. Piles
  of five to nine were sold out in half of a single lot's usual stay, piles of twenty in twice of
  it. Of materia, reagents and most dyes eight in ten sold alone.
- **How much comes from one world**: of what sold cheaply in a day, the largest world had 30% on
  average over four weeks and all lines, and has 42% here. With less, the boards would be flatter
  than those of 23 December: 24 popcorn lots on one world, 34 and 33 of two potions.
- **What is left standing**: on the 68 boards of these lines stood 33 of the cheapest three lots in a
  hundred. If every lot stayed equally long, there would have been 180. Of the next seven it was half
  as many, of the dearer half one and a half times as many. One shape for all lines is an
  assumption, because each alone has too few lots. With it the cheapest lots standing in Europe cost
  71, 68 and 69% of the home price for popcorn, Dexterity and Intelligence. It was 69, 66 and 69%.
- **How long a lot stays**: the lots standing there against those sold in a day. That gives 11 hours
  for Europe's popcorn and 33 for its Dexterity. The database shows 60 lots of a line at the most,
  so where more stood it is too short.

### What is assumed

- Slow goods cost no less in Europe than elsewhere. They were often far cheaper there. The best of
  them go as fast as those of the other lines, whose boards alone were in the data.
- Strength is given a cost of 76% of its price. It had really cost 188%, but the game sold it at the
  market's price all the same, and the simulated retainers would not.
- `september` has five listings of 20 for each of twelve kinds of materia, with 30% of their usual
  demand. Only the slot count and the gil are known.
- Demand doubles for every line in `holiday`. That is a guess at what a patch or a holiday does.
- Fifteen slow goods the player had up are played by others of about the same cost.

### How it goes about it, against the game

`-- game --seeds 20` plays the two days of the books. The game's figures come from its trade ledger
and session logs: 20 trips, 146 lots, 86 sales. Two days are little. The range is that of 20 seeds.

| | Game | Simulator | 20 seeds, lowest to highest |
|---|--:|--:|--:|
| Spent a day | 11,200,000 | 13,300,000 | 11,400,000 to 14,700,000 |
| Income a day | 7,940,000 | 10,200,000 | 8,130,000 to 11,600,000 |
| Trips a day | 10.4 | 11.0 | 7.81 to 14.1 |
| Hours away a day | 2.5 | 2.18 | 1.73 to 2.67 |
| Minutes a trip | 14.6 | 12.0 | 9.57 to 13.5 |
| Worlds a trip | 3.8 | 3.96 | 2.96 to 4.6 |
| Lots a trip | 7.3 | 7.73 | 5.07 to 9.1 |
| Lots a day | 76.0 | 83.1 | 70.3 to 99.5 |
| Spent a trip that bought | 1,340,000 | 1,240,000 | 843,000 to 1,460,000 |
| Gil left by a trip that bought | 100,000 | 356,000 | 101,000 to 1,080,000 |
| Share of trips that left with open slots | 65% | 91% | 60% to 100% |
| Share of visits in Europe | 72% | 69% | 62% to 75% |
| Share of lots from Europe | 92% | 82% | 72% to 91% |
| Popcorn: share of boards with five lots or more | 70% | 22% | 9% to 50% |
| Margin expected when buying | 39% | 40% | 35% to 45% |
| Share of gil spent under 22% margin | 29% | 9% | 0% to 23% |
| Share of gil spent under 30% margin with 2 days held | 32% | 31% | 6% to 50% |
| Share of gil spent with 2 days held | 50% | 47% | 28% to 64% |
| Stock left at cost | 16,400,000 | 17,600,000 | 14,900,000 to 19,200,000 |
| Open slots at home | 1.08 | 4.83 | 0.42 to 11.9 |
| Popcorn: units in the bags at the end | 4,359 | 4,061 | 1,201 to 6,868 |
| Popcorn: spent a day | 3,750,000 | 4,570,000 | 2,540,000 to 6,600,000 |
| Dexterity: spent a day | 2,220,000 | 1,680,000 | 592,000 to 3,260,000 |
| Intelligence: spent a day | 1,380,000 | 1,280,000 | 399,000 to 2,960,000 |
| Strength: spent a day | 482,000 | 808,000 | 0 to 2,540,000 |
| Potage: spent a day | 645,000 | 707,000 | 0 to 1,700,000 |
| Mind: spent a day | 0 | 57,300 | 0 to 440,000 |
| Popcorn: units sold a day | 1,285 | 1,780 | 1,432 to 2,387 |
| Popcorn: sales a listing-day | 0.72 | 5.2 | 3.89 to 7.15 |
| Strength: units sold a day | 619 | 686 | 361 to 1,289 |
| Strength: sales a listing-day | 1.95 | 2.53 | 1.13 to 7.96 |
| Dexterity: units sold a day | 464 | 320 | 52.0 to 567 |
| Dexterity: sales a listing-day | 0.53 | 0.48 | 0.12 to 1.21 |
| Intelligence: units sold a day | 206 | 227 | 52.0 to 619 |
| Intelligence: sales a listing-day | 0.27 | 0.36 | 0.12 to 0.97 |
| Potage: units sold a day | 450 | 307 | 0 to 859 |
| Potage: sales a listing-day | 3.33 | 4.15 | 0 to 26.2 |

As in the game are what the gil goes into, the lots, worlds and gil of a trip, trips a day and hours
away, that most trips leave because sale slots are open, the margin when buying, that half of the
gil buys lines of which two days are held already and a third of it at a thin margin on top, the
stock at cost, the popcorn left in the bags, and how fast Dexterity and Intelligence sell. Not as in
the game:

- **It earns over a quarter more a day.** Popcorn sells 1,780 units a day against 1,285. In the game
  others were cheaper a third of the time. While its own was the cheapest it sold 1,940.
- **A popcorn listing sells five times a day and not once.** The game had about 19 listings of 95
  up, from a version without today's limit of nine, and here 6 or 7 of 50 share the same buyers.
  Compare units a day, not sales a listing.
- **Less is bought at the very lowest margins**: 9% of the gil at under 22% against 29%, which is more
  than any of the 20 seeds. Four in five popcorn lots of the game cost 78 to 79% of the home price.
- **Fewer deep piles of popcorn**: 22% of the boards gave five lots or more, against 7 of 10. The
  boards are as deep as the real ones, but it buys a few lots on more of them.
- **More open slots**, because it starts with 43 of 60 open. The game had 40 slots until the second
  morning.
- **Gil is left over**, 360,000 after a trip against 100,000.

Over a fortnight it grows rich, which the player has not: from `snapshot` it has more gil than it
can use after three to five days, 13 million on average, and its trips get smaller. A careful
reading of the real books gives about 1.35 million gil of profit a day, and here it is 2.3 million.
So compare rules with it, and do not forecast.

## Old rules against new ones

The rules that 1.0.0.84 changed stand in [Rules.cs](Rules.cs), each under the name it has in the
plugin's controllers, and behind these settings:

| Setting | 1.0.0.83 | 1.0.0.84 |
|---|--:|--:|
| `CoverageDays`: days of stock bought at the usual margin | 7 | 1.5 |
| `MarginPointsPerDay`: points of margin on top of it for every further day | 0 (none is bought) | 10 |
| `EnoughFillsOpenSlots`: there is enough stock when the bags can fill every open slot | no | yes |
| `StockedTripProfit`: gil a trip must promise while there is enough stock | as any other | 100,000 |
| `MinutesBetweenStockedTrips` | 60 | 60 |
| `GilToFillShelves`: gil that is enough for a trip while there is not enough stock | `TripMinimumGil` | 300,000 |
| `MostListingsToFillSlots`: listings of one item where a slot would stay empty | 0 (never past 9) | 20 |
| `SlotsKeptForWholeListings`: open slots not filled with less than a whole listing | 3 | 0 |
| `GoodDealRoiPercent`: margin from which other than pinned goods may take all the gil | 0 (never) | 45 |
| `GoodDealGilPerDay`: what such a lot also has to earn a day in each listing it fills | | 25,000 |
| `PinnedStockFillsSlots`: they also get it all only when nothing in the bags can fill the open slots | no | yes |

`Rules=old` and `Rules=new` set them all, and `Rules=now` those of 1.0.0.85
[on top](#what-100085-changed). `versus` plays both sides on the same markets, puts them
side by side and keeps the runs in `<name>.before.json` and `<name>.after.json`. It stops after 50
seconds (`--seconds`) and goes on where it was when the same command is given again. After a change
of the markets or of the rules themselves, take a new name:

```powershell
dotnet run --project tests/SmartUndercutBot.Simulation -c Release -- versus balance --before Rules=old --after Rules=new --only europe --seeds 8 --all
```

The margin that rises with the stock held and the good deals are part of the Core library. With one
that does not have them, `Rules=new` stops with a message instead of leaving them out. To judge a
branch from outside it, build against its Core:
`-p:Core=<path>/src/SmartUndercutBot.Core/SmartUndercutBot.Core.csproj -o <folder>`.
Any one of the settings can be tried alone, for example `--after EnoughFillsOpenSlots=true`, and
`"NotBought=Jet Black,Pure White"` leaves lines out, to see how much of a result hangs on them. The
defaults in [Settings.cs](Settings.cs) are still those of 1.0.0.83, which the older tables below were
made with. `Rules=now` is what ships.

### What came out on 25 December 2026

Eight seeds each, with the rules of 1.0.0.84. Two figures in one place are the old rules and the new
ones. "Without two dyes" leaves Jet Black and Pure White out on both sides:

| Situation | Profit a day, old rules | new | Change | Better, of 8 | Change without two dyes | Better, of 8 | Gil spent a day | Hours away a day | Open slots at home | Popcorn in the bags | Bought thin and deep | Average gil |
|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|
| The player's state of 24 December, today's settings | 2,266,612 | 2,697,060 | +19% | 8 | +10% | 7 | 7.0M / 6.2M | 2.0 / 1.4 | 1.3 / 0.0 | 3,214 / 1,686 | 15% / 0% | 12.7M / 20.3M |
| The two days its books cover, from 22 December | 2,267,201 | 2,684,123 | +18% | 8 | +17% | 8 | 13.0M / 13.7M | 2.1 / 2.4 | 5.5 / 0.1 | 3,333 / 2,084 | 10% / 1% | 1.4M / 3.4M |
| The same, with a seventh of Europe's stock | 2,045,292 | 2,204,699 | +8% | 5 | +6% | 7 | 5.8M / 5.0M | 1.4 / 1.1 | 3.1 / 0.7 | 1,094 / 702 | 10% / 0% | 15.0M / 20.3M |
| The same stock with 10 million gil | 2,321,378 | 2,710,670 | +17% | 8 | +8% | 7 | 7.3M / 6.3M | 2.2 / 1.5 | 1.2 / 0.1 | 3,649 / 1,817 | 15% / 0% | 21.8M / 29.5M |
| Every slot taken by materia that hardly sells, 4 million gil | 1,645,934 | 2,043,093 | +24% | 8 | +13% | 8 | 6.1M / 5.5M | 1.3 / 1.2 | 0.5 / 0.0 | 1,326 / 1,723 | 8% / 1% | 3.3M / 5.5M |
| 1.2 million gil, 18 open slots and empty bags | 2,465,845 | 2,950,822 | +20% | 8 | +16% | 8 | 7.9M / 7.5M | 1.9 / 1.7 | 1.9 / 0.1 | 1,972 / 1,376 | 10% / 0% | 8.3M / 14.3M |
| The same, demand doubled on 27-28 December and 3-5 January | 3,078,310 | 3,438,218 | +12% | 8 | +3% | 5 | 9.1M / 8.2M | 2.4 / 1.8 | 1.5 / 0.1 | 2,879 / 1,786 | 15% / 0% | 17.9M / 24.2M |
| The same, food and potions lose 20% after a day and stay there | 1,946,173 | 2,258,772 | +16% | 8 | +9% | 8 | 6.3M / 5.6M | 1.9 / 1.4 | 2.3 / 0.3 | 3,637 / 2,304 | 12% / 0% | 11.9M / 17.2M |
| The same, materia loses 28% from 26 December to New Year | 2,293,026 | 2,656,872 | +16% | 8 | +10% | 7 | 7.1M / 6.2M | 1.9 / 1.4 | 1.2 / 0.0 | 3,214 / 1,807 | 14% / 0% | 12.7M / 20.0M |

69 of the 72 pairs were better with the new rules, and 65 of 72 without the two dyes. Fewer slots stay
open everywhere. In eight of the nine situations less time is spent travelling and less popcorn waits
in the bags. Next to nothing thin is bought any more for lines it is deep in.

What each part does, in gil a day with two standard errors, over 16 pairs from `snapshot` and
`little-gil-europe`, with the rules as they were released:

| Part of the new rules | Alone, against the old rules | Left out of the new rules |
|---|--:|--:|
| All of them | +458,000 ±120,000 (+19%) | |
| Good deals may take all the gil | +294,000 ±80,000 | -341,000 ±123,000 |
| The margin rises with the days of stock held | +259,000 ±129,000 | -226,000 ±90,000 |
| Fewer trips while there is enough stock | +30,000 ±51,000 | -55,000 ±61,000 |
| 300,000 gil are enough while there is not | +19,000 ±94,000 | -48,000 ±54,000 |
| More listings of one item fill open slots | -237,000 ±93,000 | -89,000 ±58,000 |

- **Extra listings cost gil alone**: with every slot taken and a dozen listings in the bags, other goods
  are not bought at all. With the good deals beside them they bring some.
- **Most of what the good deals bring comes from two dyes**, Jet Black and Pure White at more than
  400,000 gil each. The game has bought neither. It read 138 boards of them in two days and saw no lot
  at a margin of 45%. With the two left out on both sides, 72 pairs lose 84,000 ±39,000 without the good
  deals (3 to 4%, 50 of 72 worse). That is why a good deal also has to earn 25,000 gil a day in each
  listing it fills: with the margin alone it brought nothing (-19,000 ±73,000).
- **Slow goods with 40% of the gil instead of 25%**: no difference (+8,000 ±30,000).
- **Other numbers**, against the new rules and without the dyes, 72 pairs each: 15 points with 1 day or
  1.5 days no difference, 1.5 days and 8 points -2%, 2 days and 5 points -3.5%, two hours between trips
  while there is enough stock -4%.
- **A trip that needs 10 million gil** (`TripMinimumGil`) never comes about in `little-gil-europe` and
  `september`, whose shelves then run empty. That is what `GilToFillShelves` is for.

### What the copies of the controllers leave out

The planner, the trip planner, prices, listing sizes and the learned share are the plugin's own
code. What is repeated in [Decisions.cs](Decisions.cs) and [Rules.cs](Rules.cs) was compared with
the controllers on 24 December 2026. It leaves out:

- buying more than planned on a board, unless `Sweeps=true` or `Rules=now` is set,
- looking at the home prices again on the way, which two of three real trips did and which costs
  two minutes and some thin lots,
- a smaller lot in the place of one that is gone, and lots that no longer pay by the time they are reached,
- the hour it waits after the game is started while there is enough stock,
- the loss clock, which 1.0.0.84 stops as soon as nothing of a line is on sale,
- taking a listing down again, and the minutes the retainers need for a visit.

### What 1.0.0.85 changed

`Rules=now` sets everything of `Rules=new` and these:

| Setting | 1.0.0.84 | 1.0.0.85 |
|---|--:|--:|
| `Sweeps`: pinned lines are bought past the plan on a board it was made for, up to the dearest price of the plan | yes | yes |
| `PlentyListings`: so many listings in the bags are plenty, though a slot in twenty is open that they may not fill | | 6 |
| `PlentyCoverageDays`: days of a pinned line bought at the usual margin while plenty waits | 1.5 | 0.5 |
| `ToursWithPlenty`: a tour that only reads prices leaves while plenty waits | yes | no |
| `GoodDealsNeedNoRoom`: really good deals are bought past the listings a trip may bring home | no | yes |
| `SlowFillerDays`: days in which more than one listing of a slow good has to sell to fill an empty slot | never | 7 |

The plugin always bought past the plan, but the simulator left it out until now, and `Rules=new` still
does. That was how the first real trip of 1.0.0.84 took 14 stacks of a potion at 24% where 8 were
planned, with 56 listings waiting in the bags. To compare with what 1.0.0.84 really does:

```powershell
dotnet run --project tests/SmartUndercutBot.Simulation -c Release -- versus plenty --before Rules=new --before Sweeps=true --after Rules=now --only europe --seeds 8 --all
```

Without the two dyes, 72 pairs, the average of each figure over all of them:

| | 1.0.0.84 | 1.0.0.85 |
|---|--:|--:|
| Profit | | +0.5% ±1.2, better in 36 |
| Popcorn in the bags | 1,789 | 1,135 |
| Gemdraughts in the bags | 2,312 | 1,929 |
| Gil spent a day | 6.9 million | 6.4 million |
| Gil at hand | 14.4 million | 16.4 million |
| Part of it spent under 30% with two days of the line held | 4.2% | 0.9% |
| Open slots | 0.10 | 0.06 |
| Listings of slow goods, on average and at most | 12, 15 | 13, 17 |

So it earns the same with smaller piles and more gil at hand for a good deal.

Until that afternoon the simulator counted what is left of food and potions as listings that wait. They
only go up in whole ones, and the plugin has counted only those since 1.0.0.84. Counting as it does
moved both versions by -0.4% ±0.8. The table of 1.0.0.84 [above](#what-came-out-on-25-december-2026) and
the list below are from before that. What else was tried, each against the same 1.0.0.84 on
`snapshot`, `books`, `rich` and `little-gil-europe`, 16 pairs:

- **A better margin instead of fewer days**: 5, 10 or 25 points more for every lot while plenty waits
  change the profit by -2, -4 and -11%. A line that had sold out stayed away. Asked only of a line of
  which half a day is held, it is +2, 0 and -4%.
- **One day instead of half a day**: +1%, and the piles shrink half as much. A quarter of a day: -1%.
- **Nothing past the plan while there is enough stock**: +1%, and the piles stay.
- **60 listings of one item instead of 20 where a slot would stay empty**: -1%.

All of these are within the noise except the ones that cost 4% or more.

## 1.0.0.77 against this version

All tables from here on are from before Europe, and from before the copies of the controllers were
compared with the plugin again on 24 December 2026. Bringing those up to date moved ten of the
situations by -3 to +4%, +1% on average.

20 seeds each. The range is about two standard errors around the average change.

| Situation | Profit a day, 1.0.0.77 | now | Change | Range | Better, of 20 | Hours away, 1.0.0.77 | now | Slots used, 1.0.0.77 | now |
|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|
| An ordinary fortnight | 620,710 | 696,193 | +12% | +58,099 to +92,867 | 19 | 194 | 17 | 24% | 34% |
| Hardly any cheap stock on other worlds, as in December 2026 | 191,171 | 213,683 | +12% | +12,776 to +32,248 | 17 | 110 | 4 | 11% | 13% |
| Steady prices and strong demand | 1,072,405 | 1,227,987 | +15% | +130,679 to +180,485 | 20 | 210 | 27 | 29% | 43% |
| Prices falling 5% a day | 514,450 | 606,097 | +18% | +68,772 to +114,523 | 20 | 208 | 24 | 40% | 52% |
| Many competitors who undercut constantly | 295,599 | 325,717 | +10% | +16,085 to +44,149 | 16 | 151 | 8 | 21% | 24% |
| Few competing listings at home | 758,740 | 867,077 | +14% | +80,579 to +136,094 | 20 | 221 | 21 | 26% | 39% |
| Strong demand, little stock to buy | 396,043 | 433,905 | +10% | +22,079 to +53,646 | 16 | 144 | 11 | 10% | 17% |
| Home prices jump by 80% for half a day, three times | 638,044 | 701,386 | +10% | +41,219 to +85,463 | 18 | 194 | 17 | 25% | 34% |
| Food and potions lose 40% on day four and stay there | 416,580 | 495,145 | +19% | +60,969 to +96,161 | 20 | 194 | 15 | 31% | 41% |
| Demand for food and potions halves on day five, dyes and materia double | 538,625 | 626,093 | +16% | +69,131 to +105,805 | 19 | 203 | 18 | 30% | 42% |
| Plenty of cheap stock that hardly anyone wants | 456,059 | 491,897 | +8% | +15,030 to +56,645 | 16 | 237 | 16 | 49% | 56% |
| Starting over with 1.2 million gil | 506,404 | 581,593 | +15% | +42,530 to +107,848 | 16 | 158 | 15 | 14% | 24% |
| 60 million gil to put to work | 620,710 | 696,193 | +12% | +58,099 to +92,867 | 19 | 194 | 17 | 24% | 34% |
| Every slot taken and bags full of spares | 649,833 | 705,725 | +9% | +37,944 to +73,841 | 18 | 196 | 16 | 39% | 47% |
| Nothing on sale, five million gil | 570,341 | 643,406 | +13% | +56,034 to +90,096 | 20 | 194 | 17 | 17% | 27% |
| Most of the money in popcorn | 622,396 | 687,371 | +10% | +46,519 to +83,431 | 19 | 193 | 17 | 19% | 29% |
| Price reports eight times older than usual | 573,103 | 591,091 | +3% | +3,803 to +32,175 | 14 | 182 | 46 | 22% | 29% |
| Every third world cannot be reached | 577,687 | 665,777 | +15% | +69,698 to +106,483 | 19 | 211 | 24 | 22% | 32% |
| The slots full of stock that hardly sells | 468,130 | 518,736 | +11% | +28,245 to +72,967 | 18 | 154 | 15 | 92% | 96% |
| Buyers want a third of the usual quantity | 103,039 | 129,214 | +25% | +14,932 to +37,420 | 16 | 234 | 9 | 74% | 80% |
| Stock elsewhere only comes in large lots | 698,168 | 971,216 | +39% | +224,144 to +321,951 | 20 | 217 | 19 | 30% | 45% |
| The game runs six hours a day | 392,614 | 438,994 | +12% | +30,139 to +62,622 | 18 | 52 | 9 | 19% | 23% |

The ordinary fortnight in full, with the optional quick-sale margin in the last column:

| | 1.0.0.77 | Now | Now, quick sales at 12% |
|---|--:|--:|--:|
| Realized profit | 8,689,947 | 9,746,708 | 11,485,545 |
| Profit a day | 620,710 | 696,193 | 820,396 |
| Gain in wealth | 7,206,839 | 8,478,326 | 10,345,408 |
| Revenue | 41,818,173 | 49,167,324 | 64,329,468 |
| Profit per slot-day | 43,880 | 35,115 | 37,263 |
| Slots in use | 24.3% | 33.9% | 37.5% |
| Sales | 234.2 | 305.5 | 372.6 |
| Hours to sell | 17.6 | 18.0 | 16.6 |
| Days to turn stock over | 1.2 | 1.1 | 1.0 |
| Wealth in stock | 21.3% | 23.1% | 25.8% |
| Most wealth in stock | 66.2% | 66.7% | 67.2% |
| Largest drop in wealth | 5.3% | 5.3% | 5.1% |
| Sold at a loss of | 6,964 | 13,430 | 14,276 |
| Stock left at cost | 1,786,443 | 2,283,250 | 2,830,161 |
| Stock left at today's price | 2,616,932 | 3,328,464 | 4,003,621 |
| Spent on stock | 26,437,344 | 33,006,098 | 46,521,484 |
| Trips | 706.9 | 172.4 | 216.7 |
| Trips that bought nothing | 594.5 | 9.0 | 11.8 |
| Hours away | 193.9 | 16.9 | 21.5 |
| Worlds visited | 2,971 | 186 | 236 |
| Lots bought | 147.1 | 180.9 | 233.4 |
| Lots gone on arrival | 5.9 | 1.1 | 1.1 |
| Profit offered elsewhere | 34,318,764 | 33,827,286 | 33,190,619 |
| Part of it bought | 24.1% | 26.4% | 27.9% |
| Part gone before anyone reported it | 23.8% | 29.6% | 29.4% |
| Share of sales while listed | 35.0% | 32.7% | 34.5% |

## The optional quick-sale margin

Off unless it is set under Settings > Money. It lets a lot that our own listings should sell
within a day be bought at 12% instead of 20 to 35%.

| Situation | Profit a day without | with | Change | Better, of 20 |
|---|--:|--:|--:|--:|
| An ordinary fortnight | 696,193 | 820,396 | +18% | 20 |
| Hardly any cheap stock on other worlds, as in December 2026 | 213,683 | 247,474 | +16% | 20 |
| Steady prices and strong demand | 1,227,987 | 1,471,001 | +20% | 20 |
| Prices falling 5% a day | 606,097 | 677,844 | +12% | 20 |
| Many competitors who undercut constantly | 325,717 | 426,713 | +31% | 20 |
| Few competing listings at home | 867,077 | 1,006,299 | +16% | 20 |
| Strong demand, little stock to buy | 433,905 | 512,978 | +18% | 20 |
| Home prices jump by 80% for half a day, three times | 701,386 | 830,900 | +18% | 20 |
| Food and potions lose 40% on day four and stay there | 495,145 | 591,159 | +19% | 20 |
| Demand for food and potions halves on day five, dyes and materia double | 626,093 | 723,167 | +16% | 20 |
| Plenty of cheap stock that hardly anyone wants | 491,897 | 508,520 | +3% | 17 |
| Starting over with 1.2 million gil | 581,593 | 712,996 | +23% | 20 |
| 60 million gil to put to work | 696,193 | 820,630 | +18% | 20 |
| Every slot taken and bags full of spares | 705,725 | 825,026 | +17% | 20 |
| Nothing on sale, five million gil | 643,406 | 783,531 | +22% | 20 |
| Most of the money in popcorn | 687,371 | 820,676 | +19% | 20 |
| Price reports eight times older than usual | 591,091 | 696,119 | +18% | 20 |
| Every third world cannot be reached | 665,777 | 788,393 | +18% | 20 |
| The slots full of stock that hardly sells | 518,736 | 584,561 | +13% | 18 |
| Buyers want a third of the usual quantity | 129,214 | 165,825 | +28% | 18 |
| Stock elsewhere only comes in large lots | 971,216 | 1,112,820 | +15% | 19 |
| The game runs six hours a day | 438,994 | 521,382 | +19% | 20 |

It accepts thinner margins than the approved ones, which is why it is not switched on. In 90
days of real sales on the home world, a lot bought at 12% and sold within a day would have
ended at a loss 10% of the time, against 6% at 20%.

## Goods that sell slowly at a steady price

Since 1.0.0.83 the plugin also buys goods that sell a few times a week, if their price has held for
weeks. The 34 markets above have none of those, so this comparison adds 180. They are 45 real ones,
four times over: price, units a day, sizes, listings, cheap lots on other worlds and price swings as
public data had them before 9 December 2026. They are an even sample of the 188 goods that passed
the plugin's own rule that day. Three more that cost millions were left out, because four of each
would have decided every result.

How often our single listing would win such a sale has not been measured in the game. So half of
the buyers never look at it here. That leaves us 15 to 30% of the sales, which is what single
listings of other sellers got. The last situation makes it nine in ten.

10 seeds each, without these goods (`--set SteadyPercent=0`) and with them. All other tables on
this page were made without them.

| Situation | Profit a day without | with | Change | Better, of 10 | Listings of these goods | Hours away without | with | Largest drop in wealth without | with |
|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|
| An ordinary fortnight | 723,039 | 1,207,994 | +67% | 10 | 12.0 | 17 | 26 | 4.7% | 4.2% |
| Hardly any cheap stock on other worlds, as in December 2026 | 231,431 | 382,121 | +65% | 10 | 4.4 | 4 | 7 | 6.0% | 5.1% |
| Steady prices and strong demand | 1,254,166 | 2,223,750 | +77% | 10 | 14.8 | 26 | 44 | 1.4% | 1.0% |
| Prices falling 5% a day | 636,416 | 922,160 | +45% | 10 | 14.0 | 25 | 33 | 6.6% | 4.8% |
| Many competitors who undercut constantly | 340,724 | 656,379 | +93% | 10 | 11.1 | 9 | 15 | 7.4% | 5.9% |
| Food and potions lose 40% on day four and stay there | 523,960 | 1,006,507 | +92% | 10 | 12.2 | 16 | 24 | 7.4% | 6.1% |
| Starting over with 1.2 million gil | 604,406 | 809,168 | +34% | 10 | 7.1 | 15 | 21 | 9.6% | 8.2% |
| 60 million gil to put to work | 723,039 | 1,199,852 | +66% | 10 | 12.1 | 17 | 26 | 1.1% | 1.0% |
| Every slot taken and bags full of spares | 739,416 | 1,237,185 | +67% | 10 | 12.2 | 16 | 25 | 5.9% | 4.3% |
| The game runs six hours a day | 465,538 | 770,206 | +65% | 10 | 9.6 | 9 | 14 | 5.2% | 4.8% |
| Slow goods lose 40% on day four and stay there | 723,039 | 952,918 | +32% | 10 | 13.4 | 17 | 24 | 4.7% | 9.3% |
| Nine in ten buyers of slow goods pass ours over | 723,039 | 834,739 | +15% | 10 | 13.9 | 17 | 21 | 4.7% | 4.5% |

- They never had more than 15 listings at a time, a quarter of 60. In the ordinary fortnight they
  earned 41% on their cost and sold after 38 hours on average.
- What the other goods earned changed by -5% to +1%. So these goods came on top and did not take
  the place of food and potions.
- The gain is larger here than it is likely to be in the game. Replaying 40 days of real sales with
  similar rules gave about a quarter to a third more.

## What the settings are worth

Average change of the profit a day over eight situations with 12 seeds each, one setting changed
at a time. Most settings hardly matter near their usual value.

| Setting | Tried instead | Change |
|---|---|---|
| Undercut by 1 gil | match the price / 50 gil | -14% / -28% |
| 100 of each pinned item kept back for own use | instead of none | -17%, nearly all of the profit when there is little gil |
| 25,000 gil of profit for a trip | 50,000 / 75,000 / 150,000 | -3% / -6% / -15% |
| 25,000 gil of profit for a lot | 10,000 / 50,000 | +3% / -24% |
| 20 / 25 / 25 / 35% margin | 15% / 10% for food only | +6% / +8%, but worse when prices fall |
| 7 days of stock | 2 / 3 / 5 / 10 | -4% / -2% / 0% / 0% |
| 9 listings of one item | 5 / 15 | -1% / 0% |
| 30% share of the home market | 20 / 45 / 60% | -1% / 0% / +1% |
| Listings worth an even share of the stock | always 200,000 / 350,000 | -3% / -4% |
| 1,000,000 gil needed for a trip | 100,000 / 3,000,000 | +1% / -19% |
| 5% loss on stuck stock after 24 h | 0% / 15%, 6 h / 72 h | 0% |
| Raise to 110% of recent sales | 100 / 130% | -1% / 0% |

Two ideas were tried and dropped: leaving small undercutters alone for a while (+1% for two
hours, -2% for four, -18% for sixteen) and asking a higher margin of slow sellers (-1 to -5%).

### More or fewer sale slots

Everything above has 60 sale slots, three retainers' worth. `--set SaleSlots=40` changes that. Ten
of the situations with 8 seeds each, compared with 40 slots and the usual 9 listings of one item:

| Sale slots | Listings of one item | Profit a day | Change | Slots used |
|--:|--:|--:|--:|--:|
| 20 | 9 | 456,400 | -20% | 89% |
| 40 | 5 | 562,029 | -2% | 62% |
| 40 | 6 | 566,097 | -1% | 64% |
| 40 | 9 | 571,310 | | 67% |
| 40 | 12 | 572,258 | 0% | 68% |
| 60 | 9 | 610,592 | +7% | 51% |
| 80 | 9 | 626,040 | +10% | 39% |

Listings sell twice as fast here as in the game, so in reality slots fill up sooner and one more
retainer is worth more than this shows.

## Figures

`--all` shows every figure. Beside profit and slots these tell how the trading goes:

- **Trips**: how many a day, hours away, minutes, worlds and lots a trip, gil spent and left, how
  many left with open slots and how many although there was enough stock.
- **Thin and deep buying**: the part of the gil spent at a margin under 22, 25 or 30%, and on lines
  of which two days or more were held already, by the planner's own reckoning.
- **Idle stock and slots**: units in the bags, those of items that have as many listings as they
  may, open slots, and open slots while such an item could fill them.
- **Gil**: the least and the average.
- With Europe also **line by line** for food and potions: units sold a day, sales a listing-day,
  listings, units in the bags, days of stock, gil spent, and boards that gave five lots or more.

## Running it

```powershell
dotnet run --project tests/SmartUndercutBot.Simulation -c Release -- run now.json
dotnet run --project tests/SmartUndercutBot.Simulation -c Release -- run quick.json --set QuickSaleRoiPercent=12
dotnet run --project tests/SmartUndercutBot.Simulation -c Release -- compare now.json quick.json --all
```

`--seeds`, `--days` and `--only ordinary,crash` narrow a run down; `--only europe` takes the
situations of December and `--only old` the others. The situations are in
[Scenarios.cs](Scenarios.cs), the settings that `--set` changes in [Settings.cs](Settings.cs).
A run stops after 50 seconds (`--seconds`) and goes on when the same command is given again. It
uses one core at the lowest priority unless `--threads` says otherwise.

| Command | Shows |
|---|---|
| `versus <name> --before ... --after ...` | [Two sets of rules](#old-rules-against-new-ones) on the same markets |
| `game` | The two days its books cover, beside what comes out here |
| `supply` | What the other worlds hold, line by line, beside what was measured |
| `trips` | Every trip of one run, as a log would show it |
| `lines`, `why` | Where the profit comes from, and why lots were passed over |
| `board` | How fast listings sell by their place on the board |

To compare with an older release, build the same source against that release's rules:

```powershell
git worktree add ../old v1.0.0.77
dotnet build tests/SmartUndercutBot.Simulation -c Release -p:OldCore=../old/src/SmartUndercutBot.Core/SmartUndercutBot.Core.csproj -o ../old-simulation
```
