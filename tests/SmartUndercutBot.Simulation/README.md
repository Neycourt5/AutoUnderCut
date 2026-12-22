# Trading simulation

An offline test of the trading rules. It runs the plugin's own pricing engine, purchase
planner, trip planner and listing sizes in made-up markets, and never talks to the game.

**Everything below is synthetic.** It shows whether one set of rules beats another under the
same conditions. It does not forecast what a real week will earn.

## What is simulated

- **34 markets** at home and on 31 other worlds, in steps of five minutes, for 14 days after
  eight days of warming up. Prices, daily volume, sizes bought and sizes offered are those of the
  lines the plugin trades, from public market data of December 2026.
- **Competitors** put up new stock, undercut the cheapest listing, and come back to retake the
  front. They have a lowest price of their own and do not react to who we are.
- **Buyers** come more often in the evening. Most take the cheapest listing of a size they can
  use, some take one close to it. They buy whole listings. Our listings get no advantage: at the
  same price the older listing is first.
- **Cheap stock elsewhere** appears at random and disappears again. A fifth is gone within the
  hour, half after six.
- **Public price reports** are minutes to hours old. The trader knows only those, its own reads
  and its own sales. It never sees the price behind a market or anything later than now.
- **Trips** take the time they took in the recorded September sessions. Prices at home are not
  touched while the character is away.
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

**Not simulated:** the repricing mistakes and dropped purchases that 1.0.0.77 made in the game
(fixed since), interrupted trips, and other traders with the same plugin. Being away costs less
here than it does in the game.

## 1.0.0.77 against this version

20 seeds each. The range is about two standard errors around the average change.

| Situation | Profit a day, 1.0.0.77 | now | Change | Range | Better, of 20 | Hours away, 1.0.0.77 | now | Slots used, 1.0.0.77 | now |
|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|
| An ordinary fortnight | 620,710 | 697,451 | +12% | +58,114 to +95,367 | 19 | 194 | 17 | 24% | 34% |
| Hardly any cheap stock on other worlds, as in December 2026 | 191,171 | 213,683 | +12% | +12,776 to +32,248 | 17 | 110 | 4 | 11% | 13% |
| Steady prices and strong demand | 1,072,405 | 1,225,966 | +14% | +128,878 to +178,245 | 20 | 210 | 26 | 29% | 43% |
| Prices falling 5% a day | 514,450 | 606,122 | +18% | +68,786 to +114,556 | 20 | 208 | 24 | 40% | 52% |
| Many competitors who undercut constantly | 295,599 | 325,717 | +10% | +16,085 to +44,149 | 16 | 151 | 8 | 21% | 24% |
| Few competing listings at home | 758,740 | 867,512 | +14% | +80,688 to +136,856 | 20 | 221 | 21 | 26% | 39% |
| Strong demand, little stock to buy | 396,043 | 433,905 | +10% | +22,079 to +53,646 | 16 | 144 | 11 | 10% | 17% |
| Home prices jump by 80% for half a day, three times | 638,044 | 700,861 | +10% | +41,401 to +84,232 | 18 | 194 | 17 | 25% | 34% |
| Food and potions lose 40% on day four and stay there | 416,580 | 495,876 | +19% | +61,291 to +97,302 | 20 | 194 | 15 | 31% | 41% |
| Demand for food and potions halves on day five, dyes and materia double | 538,625 | 626,137 | +16% | +69,134 to +105,890 | 19 | 203 | 18 | 30% | 42% |
| Plenty of cheap stock that hardly anyone wants | 456,059 | 492,063 | +8% | +15,306 to +56,702 | 16 | 237 | 16 | 49% | 56% |
| Starting over with 1.2 million gil | 506,404 | 582,141 | +15% | +43,367 to +108,106 | 16 | 158 | 15 | 14% | 24% |
| 60 million gil to put to work | 620,710 | 697,451 | +12% | +58,114 to +95,367 | 19 | 194 | 17 | 24% | 34% |
| Every slot taken and bags full of spares | 649,833 | 705,636 | +9% | +37,918 to +73,687 | 18 | 196 | 16 | 39% | 47% |
| Nothing on sale, five million gil | 570,341 | 643,406 | +13% | +56,034 to +90,096 | 20 | 194 | 17 | 17% | 27% |
| Most of the money in popcorn | 622,396 | 687,371 | +10% | +46,519 to +83,431 | 19 | 193 | 17 | 19% | 29% |
| Price reports eight times older than usual | 573,103 | 588,878 | +3% | +2,342 to +29,209 | 14 | 182 | 46 | 22% | 28% |
| Every third world cannot be reached | 577,687 | 667,236 | +16% | +70,610 to +108,488 | 19 | 211 | 24 | 22% | 32% |
| The slots full of stock that hardly sells | 468,130 | 519,509 | +11% | +28,792 to +73,967 | 18 | 154 | 15 | 92% | 96% |
| Buyers want a third of the usual quantity | 103,039 | 129,214 | +25% | +14,932 to +37,420 | 16 | 234 | 9 | 74% | 80% |
| Stock elsewhere only comes in large lots | 698,168 | 972,350 | +39% | +224,740 to +323,624 | 20 | 217 | 19 | 30% | 45% |
| The game runs six hours a day | 392,614 | 439,345 | +12% | +30,422 to +63,040 | 18 | 52 | 9 | 19% | 23% |

The ordinary fortnight in full, with the optional quick-sale margin in the last column:

| | 1.0.0.77 | Now | Now, quick sales at 12% |
|---|--:|--:|--:|
| Realized profit | 8,689,947 | 9,764,309 | 11,500,242 |
| Profit a day | 620,710 | 697,451 | 821,446 |
| Gain in wealth | 7,206,839 | 8,524,362 | 10,369,010 |
| Revenue | 41,818,173 | 49,212,766 | 64,362,218 |
| Profit per slot-day | 43,880 | 34,946 | 37,304 |
| Slots in use | 24.3% | 34.2% | 37.5% |
| Sales | 234.2 | 305.1 | 373.2 |
| Hours to sell | 17.6 | 18.0 | 16.6 |
| Days to turn stock over | 1.2 | 1.1 | 1.0 |
| Wealth in stock | 21.3% | 23.2% | 25.7% |
| Most wealth in stock | 66.2% | 66.7% | 67.3% |
| Largest drop in wealth | 5.3% | 5.3% | 5.1% |
| Sold at a loss of | 6,964 | 13,047 | 14,276 |
| Stock left at cost | 1,786,443 | 2,365,123 | 2,854,278 |
| Stock left at today's price | 2,616,932 | 3,438,773 | 4,036,643 |
| Spent on stock | 26,437,344 | 33,114,448 | 46,562,672 |
| Trips | 706.9 | 172.7 | 217.1 |
| Trips that bought nothing | 594.5 | 9.1 | 11.8 |
| Hours away | 193.9 | 16.9 | 21.5 |
| Worlds visited | 2,971 | 186 | 237 |
| Lots bought | 147.1 | 181.2 | 233.8 |
| Lots gone on arrival | 5.9 | 1.1 | 1.1 |
| Profit offered elsewhere | 34,318,764 | 33,862,581 | 33,191,036 |
| Part of it bought | 24.1% | 26.5% | 27.9% |
| Part gone before anyone reported it | 23.8% | 29.6% | 29.4% |
| Share of sales while listed | 35.0% | 32.2% | 34.5% |

## The optional quick-sale margin

Off unless it is set under Settings > Money. It lets a lot that our own listings should sell
within a day be bought at 12% instead of 20 to 35%.

| Situation | Profit a day without | with | Change | Better, of 20 |
|---|--:|--:|--:|--:|
| An ordinary fortnight | 697,451 | 821,446 | +18% | 20 |
| Hardly any cheap stock on other worlds, as in December 2026 | 213,683 | 247,474 | +16% | 20 |
| Steady prices and strong demand | 1,225,966 | 1,468,679 | +20% | 20 |
| Prices falling 5% a day | 606,122 | 676,941 | +12% | 20 |
| Many competitors who undercut constantly | 325,717 | 426,713 | +31% | 20 |
| Few competing listings at home | 867,512 | 1,007,716 | +16% | 20 |
| Strong demand, little stock to buy | 433,905 | 512,978 | +18% | 20 |
| Home prices jump by 80% for half a day, three times | 700,861 | 830,988 | +19% | 20 |
| Food and potions lose 40% on day four and stay there | 495,876 | 591,653 | +19% | 20 |
| Demand for food and potions halves on day five, dyes and materia double | 626,137 | 722,202 | +15% | 20 |
| Plenty of cheap stock that hardly anyone wants | 492,063 | 508,808 | +3% | 18 |
| Starting over with 1.2 million gil | 582,141 | 705,433 | +21% | 20 |
| 60 million gil to put to work | 697,451 | 821,883 | +18% | 20 |
| Every slot taken and bags full of spares | 705,636 | 823,796 | +17% | 20 |
| Nothing on sale, five million gil | 643,406 | 783,531 | +22% | 20 |
| Most of the money in popcorn | 687,371 | 820,676 | +19% | 20 |
| Price reports eight times older than usual | 588,878 | 697,882 | +19% | 20 |
| Every third world cannot be reached | 667,236 | 788,704 | +18% | 20 |
| The slots full of stock that hardly sells | 519,509 | 585,282 | +13% | 18 |
| Buyers want a third of the usual quantity | 129,214 | 165,825 | +28% | 18 |
| Stock elsewhere only comes in large lots | 972,350 | 1,110,807 | +14% | 19 |
| The game runs six hours a day | 439,345 | 522,272 | +19% | 20 |

It accepts thinner margins than the approved ones, which is why it is not switched on. In 90
days of real sales on the home world, a lot bought at 12% and sold within a day would have
ended at a loss 10% of the time, against 6% at 20%.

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

## Running it

```powershell
dotnet run --project tests/SmartUndercutBot.Simulation -c Release -- run now.json
dotnet run --project tests/SmartUndercutBot.Simulation -c Release -- run quick.json --set QuickSaleRoiPercent=12
dotnet run --project tests/SmartUndercutBot.Simulation -c Release -- compare now.json quick.json --all
```

`--seeds`, `--days` and `--only ordinary,crash` narrow a run down. The situations are in
[Scenarios.cs](Scenarios.cs), the settings that `--set` changes in [Settings.cs](Settings.cs).
`lines`, `why` and `board` show where the profit comes from, why lots were passed over, and how
fast listings sell by their place on the board.

To compare with an older release, build the same source against that release's rules:

```powershell
git worktree add ../old v1.0.0.77
dotnet build tests/SmartUndercutBot.Simulation -c Release -p:OldCore=../old/src/SmartUndercutBot.Core/SmartUndercutBot.Core.csproj -o ../old-simulation
```
