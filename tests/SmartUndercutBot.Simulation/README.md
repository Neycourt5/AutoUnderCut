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
