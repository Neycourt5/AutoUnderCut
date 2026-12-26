# Completed: trips see every offer on a market board (v1.0.0.87)

2026-12-26. Both trips of that morning bought nothing. One of them took 574,998 gil for the lowest price of Jet Black Dye at home, where the cheapest offer stood at 449,976. Trips have left out some of the offers on every board since v1.0.0.49. The user asked to have the repair published and installed.

## What was wrong

- **A mark the game never writes.** A row of the market board carries a byte that was read as "stands on a mannequin" (`MarketBoardListing.IsMannequin`). Such an offer cannot be bought at the board, so those rows were left out. But the game never writes that byte. It holds whatever was in that memory before, so other rows of every board were missing after each start of the game, and always the same ones until the next start.
- **How many:** of 100 rows, 4 on 23 December, 17 on the 24th and 25th, 10 in the first session of the 26th, and since 09:03 that day the 51 cheapest. Goods with no more offers than that looked as if nobody sold them.
- **What it did.** Trips passed over cheap offers, and home prices could look higher than they were. The checks at the retainers read their prices in another way, so undercutting was right all the time.
- **What it cost** in the days before cannot be told from the logs. On 23 to 25 December the two cheapest offers of normal quality were never among the missing ones, so it was probably little.

## What was done

- [x] A. **The page the server sends decides.** It says of every listing whether it stands on a mannequin, and that is what reading, choosing and buying go by now (`MarketResponseTracker.IsOffered`).
- [x] B. **Prices read with offers missing are left out once.** They would have steered trips for up to a day after the update. The price memory is version 2 now. From an older file the readings taken at market boards are not taken over, the log says so once, and the boards are read again. Sales, public prices and the goods found by the daily look stay. v1.0.0.86 can still read the file.
- [x] C. **Rows left from an earlier look are no offers.** The game sets the number of rows before the first page is there and does not clear the old ones, which can be from another world. So a full board could be taken for finished before its last page: 18 of 1,553 reads ended with 70 to 90 of 100 rows received. Now it is finished when that many listings have arrived. If a page never comes, three silent seconds end the wait, and the read counts as incomplete. Rows no page described are neither read nor bought.
- [x] D. **A lot too small for a sale slot does not bring a trip back.** One cheap single unit kept a cleared market on the list of places to return to. Only lots that earn the least profit of a lot count now.
- [x] E. The retainer price check takes no offer on a mannequin for a rival. Nobody can buy that at the board either.
- [x] F. `MARKET READ` says how many rows the server marks as standing on a mannequin.
- [x] G. **A board of which not every offer arrived sets no home price.** The cheapest may be the missing ones. Such a board is not remembered and is read again before buying, and a market swept on it does not count as cleared (the first half of P6 below).

Settings stay at version 50.

## The crash of that night has a cause now

It was put down to the change of the data center under v1.0.0.86. That was only the moment. ReShade's add-on "Generic Depth" does not survive a change of the size of the game window, such as Windows makes when all monitors are switched off. The game then crashes the next time its connection goes quiet, seconds or hours later, and a change of the data center is such a moment. A small test program with the same ReShade crashed the same way in three of three runs, and in none of two with that add-on switched off. This plugin has no part in it. By its source, the standard version of ReShade 6.9.1 still has the fault. The version with full add-on support does not, and it came through the same test. With an affected version, leave the monitors on while the game runs.

## Validation

- [x] 1,650 tests pass, 20 more than for v1.0.0.86. The Release build has no warnings.
- [x] Reviewed for the cause, for what it had done to the trips, for the reading of boards (all 1,553 logged reads played again) and for the price memory (with a copy of the player's own). Nothing serious. G comes from there.
- [x] Simulator with December's markets, with the rows that were missing on 25 December against all of them: 2.3% (±1.1) more profit a day without the two dearest dyes, and 8.6% fewer worlds visited. That compares two ways of reading and is no forecast.
- [ ] Not run in the game yet.

## Left out, and why

- **Rare dyes in the bags are put up for sale, also those the player bought for themselves.** Kept back are only 100 of each food and potion, and what was in the bags when the plugin took up a line by itself.
- **A board whose pages never come at all** is still read from the rows the game has. That was so before and never happened in the logs. It counts as incomplete, so it sets no home price.

## Publication

- [x] Released on 2026-12-26 and verified from the public download URLs. Commit d55e3b0 pushed to origin/main, annotated tag v1.0.0.87 on it. Release workflow 51985128770 and Build 51985124264 both succeeded on that commit, at 17:50 UTC.
- The public latest `repo.json` and the ZIP manifest report 1.0.0.87 / API 15. The SHA-256 of the ZIP matches GitHub's digest: 4921A8050CC9180BA337EB9E55E213E9FCD2BB259F1BCAA016C82BB4B620ED50.

# Completed: one lot may take longer than ten days to sell, and the sales of a night away (v1.0.0.86)

2026-12-26. On 25 December the plugin refused the same 96 Craftsman's Cunning Materia XII for 42,840 gil on five trips, because all of them would take longer to sell than the ten days a first lot may take. Ten days of sales would have brought back more than six times that. Asked whether one lot may take longer if it pays for itself three times over by then, the user said yes. The first hour of v1.0.0.85 in the game then showed that the books still wrote off what had sold while the game was closed, so the repair of that is in this release as well.

## What the first hour of v1.0.0.85 in the game showed

- **The slots.** After an evening away 48 of 60 were taken. Two and a half minutes later it was 60 of 60.
- **Eleven sales were written off.** They were made while the game was closed, for 1,547,036 gil, and the player took the gil off the retainers by hand. The wallet was to prove them (v1.0.0.84, G) and did not. 465 units count as used up, and the profit of that day stays 427,442 gil too low. The net worth is right, because it counts gil and stock.
- **The first trip** left with 2.85 million gil, no open slot and 68 listings waiting, for five worlds that promised 689,446 gil. It compared prices on three of them and left a full one out within seconds. It had bought nothing yet when the game crashed on the way to the next data center.
- **The crash** is the one of the evening of 23 December, down to the address: DirectX read from nowhere, called through ReShade, during a change of the data center. Nothing of this plugin was on the stack. The books were four seconds old. What causes it is under v1.0.0.87 above.

## What was done

- [x] A. **A first lot may take longer than ten days to sell if ten days of our own sales bring back at least three times what it costs** (`LongLot`), buyer tax and seller fee included. It is then still paid for if the price falls to a third, as the price of this materia did within two weeks in December. The usual least profit of a lot has to come in within those days too, and what sells later counts for nothing.
- [x] B. **Such a lot counts as a really good deal if the ten days earn 25,000 gil for every listing it fills, and 100,000 at least**, so it is bought when enough waits in the bags and only really good deals of other goods come along. Without that the lot this is about would still have been refused: its 96 units fill two or three listings at 8,000 to 15,000 gil a day each, and a really good deal has to earn 25,000 in each. It earns 235,676 in the ten days. Without the 100,000 small lots of 2,500 to 8,600 gil a day came along, took slots from better goods and cost 0.7% of the profit in 40 simulated fortnights. Those are bought only where other goods have room. While there is room, A is all that is asked: for a time every listing had to earn 25,000 gil then too, which was more than the user had set.
- [x] C. Only one of an item, and only while nothing of it is in stock, whatever the settings allow of other lots. None is bought while "Check every retainer" is off, or before the first check: nobody knows then what is still on sale, and every trip would have brought one more. Never more than the whole market buys in eleven days. Preferred lines are not affected. Near the end of a season only the days that are left count.
- [x] D. At the board the lot that is really there is measured the same way. If the planned one is gone and a dearer one stands there, that is passed over and the next one looked at. The same goes, while only really good deals are bought, for a small one in front that is none by itself: bought, it would have kept the equal one behind it away.
- [x] E. The log says how long such a lot takes and, when it is bought or does not pay for itself in time, what ten days bring back. Otherwise it names the other reason. The settings page and the README describe the exception. `SKIPPED BUY` no longer points at a listing that was just bought or passed over as if it had not matched the plan.
- [x] F. **Sales made while the game was closed are found the way the plugin really checks.** A stack that is gone is judged when all stock has been counted twice without it. But it was forgotten after three visits to its retainer, and the pass that fills the freed slots between the two counts is a visit too. So after a night away it was dropped just before the count that would have proven it. Now it waits for the two counts, however many visits lie between them (`RetainerState.OpenForWallet`). A stack last seen after the last count, as when the game is closed right after the slots were filled, can be proven too.
- [x] G. **An announced sale whose gil was taken by hand is settled at the next check**, once its retainer was opened well after the sale and holds nothing for it. It used to be waited for until three days had passed. All that time it was missed in every rise of the wallet, so nothing else could be proven either, and it stood in for the next sale of the same item and size. One that is forgotten after three days takes its stack and what was expected of it along, or nothing sold in more than three days away could be proven. Nobody waits any more for a sale of a retainer that no check has come by for long, because it was dismissed. Should it come back after all, its gil does not book that sale again.
- [x] H. Gil that was already there at the last count is not expected once more after it. A second night right after the first could not be proven for that. The same goes for an announced sale whose gil was in the wallet when a count still waited for it (`OpenSaleMessage.MissedAt`), and books saved by an older version are put right when they are loaded. This player's still waited for 100,600 gil of popcorn from the evening before.
- [x] I. **An announced sale is set against its own stack**, the one that can have brought as much and was there until then. It was set against any stack of the item and size that had gone, so what had sold while the game was closed was left without its gil, or that gil paid for a stack the player had used. And one sold between the two counts no longer lowers what the first of them saw come in, when it was still on sale at that count. That lost the whole night before.
- [x] J. **What is left of a lot goes up when it is worth a slot by itself**, 50,000 gil or more. After a restart nobody remembers which goods were bought as one lot, and the second half of such materia, worth 218,000 gil, lay in the bags for as long as anything else waited. Food and potions still wait for more, those the plugin has found by itself too.

Settings stay at version 50.

## Validation

- [x] 1,630 tests pass, 154 more than for v1.0.0.85. The Release build has no warnings.
- [x] **The night of 26 December played again** on a copy of the player's own books: 11 sales for 1,547,036 gil and 427,442 of profit are booked, and 3 units written off instead of 465. The next start was played too, with seven made-up sales for 1,986,686 gil. Whether the player takes all the gil by hand, only that of one retainer or none, all seven are booked. v1.0.0.85 books none, three and seven of them.
- [x] **82,800 random weeks with 7.8 million sales** in 29 settings and 400 mixtures of them: late messages, gil taken or put on by hand, crashes, checks broken off, stacks used and put up by hand. The books now find 94% of the true profit instead of 88%, and 86 instead of 79% in the mixtures. Sales that never were stay as rare as before, about 3 in 10,000 booked ones. Only where messages come 10 to 100 minutes late are 6 in 100 booked twice, as before. In the six plainer settings that are part of the tests there is none.
- [x] **36 harsher settings** with 673,000 sales: two prices for one item, a retainer that cannot be opened for a while, one that was dismissed, prices changed by hand. The books find 90% of the sales instead of 72%. Of those they book, 1,016 are not right, 21 with v1.0.0.85. All but 12 of them are real sales booked at the price from before the player changed it by hand.
- [x] **1,500 courses from the old version to the new one**: books written by v1.0.0.85, cut off anywhere, and carried on by this version after a night away. 1,490 are right to the gil, 752 when v1.0.0.85 goes on by itself. None has a sale too many.
- [x] **Nights with the real controller**: 514 of 517 random courses of three nights come out right to the gil, with sales and gil taken by hand between the counts. The other three miss sales, and none has one too many. Of a sample of 128, v1.0.0.85 got 21 right.
- [x] **The evening of 25 December played again** with the player's stock and the prices known then: the 96 materia for 42,840 gil come along on the first trip, and the other lots stay the same. Of 9,529 offers it is the only one the exception lets through.
- [x] Simulator with December's markets, nine situations with eight seeds each, against v1.0.0.85: no difference that can be measured (+0.2% ±0.6, 64 of 72 runs the same), because such lots are rare.
- [x] **432 long evenings of 14 hours** with crashes, refusals and a player who meddles, 192 of them with goods the exception is made for. No fault of this version was found. In three of them, with six to nine retainers, slots stayed open for two hours or more, just as with v1.0.0.85 (see below). Four more alarms came from the check itself, which took the units that are kept back for stock or did not know the measured share of the sales.
- [x] Twenty reviewers in five rounds, two of them only to prove the others wrong: seven on the exception, five on the books, and eight who had seen neither on the finished whole and its last repairs. They replayed trips, whole months and nights, ran thousands of random trips and weeks, and read every text against the code. What held up is in A to J, and what did not is below.
- [x] Each condition and number of the change was taken out or turned round once, 105 in all. A test noticed every time but for three that make no difference.
- [ ] Not run in the game yet.

## Left out, and why

- **Lots that sell within ten days, triple their money and earn less than 25,000 gil a day in a listing** are still refused while plenty waits. Of the offers known on 25 December that were 10 lots of four dyes, at 3,900 to 9,900 gil a day, and 26 small lots of the materia this is about, the best of them at 23,762. The slots they would take earn more with what is waiting.
- **The promise of a trip counts the whole lot**, also what sells after the ten days.
- **A small cheap lot can keep such a lot away while other goods have room.** It is bought first, and then something of the item is in stock. Small lots that sell at once earned about as much for each day in a slot, so it makes no difference worth a rule.
- **A second listing of such a lot does not wait for better goods.** Every item gets its usual listings before another one goes past nine. Our sales only reach that listing after ten days, and the slot would earn more with a tenth stack of a potion. Letting it wait earned 0.8% more in the simulator in this player's state and made no measurable difference in eight others. It changes what is listed of everything, so it is for a version of its own.
- **One sale of a night can still be missed** if the same item in the same size sells once more during the second check, from a retainer that check has already read. The books then count the stack that is still on the list as held. It takes several things at once, and it loses a sale rather than inventing one.
- **Gil that arrives after the count that missed it** is taken for new gil. If the player takes it by hand and uses up a stack of the same worth on the same night, that stack counts as sold. Waiting longer before judging would have avoided one such sale among 400,000 proven by the wallet, and lost 2,100 to 2,700 real ones.
- **A second such lot of a food or potion after a restart.** 100 units of each are kept back as the player's own. When the first lot was bought and the game restarts before it is put up, its 99 units count as those, and the next trip may buy another. It takes a line that is not preferred, and the second lot has to pay for itself three times over as well.
- **A pass that fills the slots and is broken off** only comes again after the next full check. With three retainers that takes two and a half minutes, and four checks were broken off in the ten sessions whose logs are kept. With six to nine it takes up to half an hour, and longer if it is broken off again.
- **Two older gaps:** a stack put up by hand that sells before any check has seen it, with its gil left on the retainer, hides the night after it. And a sale whose gil only comes in after the three days its message is kept is booked twice if its stack was still on the list at the last look, seconds after the sale. If the stack was gone by then, the gil now counts as income of unknown origin.
- **A repair of the books for 24 and 26 December.** Those days stay 370,990 and 427,442 gil of profit too low. The file is the player's.

## Publication

- [x] Released on 2026-12-26 and verified from the public download URLs. Commit 0555dbd pushed to origin/main, annotated tag v1.0.0.86 on it. Release workflow 51954141274 and Build 51954141323 both succeeded on that commit, at 13:27 UTC.
- The public latest `repo.json` and the ZIP manifest report 1.0.0.86 / API 15. The SHA-256 of the ZIP matches GitHub's digest: 4C8A730EF45DEA11A8F1345037B9C3570F3ABB77749D11C44C1B6D32C29BC5B3.

# Completed: little at a thin margin while plenty waits, and what the first day in the game showed (v1.0.0.85)

2026-12-25, the day v1.0.0.84 was released. The user left the house with it running and asked that the review go on and a patched version follow the same day. So this one is about what the release really did in its first hours, checked against its log, its books and its saved files.

## What the first live session showed

- **The slots.** The first check recorded 18 sales, collected 2.26 million gil and filled all 60 from the bags. Until two o'clock it was 60 of 60 except for three minutes in which one buyer took five listings, one slot that nothing was allowed to fill for a quarter of an hour, and 14 seconds at noon. In the afternoon ten slots stood open for up to three minutes after a sale, and one for a quarter of an hour while a trip was out.
- **The first trip bought too much at a thin margin.** Popcorn had its 20 listings, and nothing else in the bags could take the one open slot. That switched "enough stock" off although 56 listings waited. The plan had chosen 8 stacks of a potion at 24%, and on that board 14 were bought, because buying past the plan only asks how many days of stock are held. 55 Command Materia XI at 81% were refused in the same plan, since the potions had filled the listings of the trip, with four million gil left over.
- **The second trip** left with 4.0 million gil, took three really good deals for 433,860 and came home. That is what was wanted.
- **Three more in the afternoon.** One toured four worlds for their prices, with 76 listings waiting, and brought one lot of a dye for 259,875 gil. The next took two good deals for 335,816 in six minutes. On the last the player pressed Stop and went on by hand.
- **The game crashed** seconds after the slots were full, in the graphics driver through ReShade and not through the plugin, as on 23 December. The books on disk were up to a minute old, and two sales worth 474,784 gil could not be told any more. They stay gil that no listing explains, and that day's profit stays 170,389 too low.
- **The net worth graph** rose by 868,000 in the evening of 24 December, and 474,702 of that never happened. Stock whose cost is not on record had sold unseen, and the points before counted it for nothing.
- Every other gil of the day has its place, no price went under its cost, the settings upgrade changed what it was meant to, and the plugin logged no warning and no error.

## What was done

- [x] A. **Little at a thin margin while plenty waits.** With six listings or more in the bags (for 60 slots) a preferred line is bought at the usual margin only up to half a day of stock, a third of what is usual. Every further day takes ten points more, as before. Up to three open slots that the bags may not fill do not change that, and a trip keeps to what was true when it left (`PlentyWaits`, `ProcurementEconomicPolicy.WhilePlentyWaits`).
- [x] B. Such a slot is also no reason any more to leave for less than 100,000 gil. No world is toured for its prices alone while plenty waits.
- [x] C. **Really good deals of preferred and ordinary lines come along** when a trip has filled its listings.
- [x] D. **Slow goods may fill a slot that would stay empty** with more than their one listing, if all of it sells within a week.
- [x] E. A small cheap lot in front no longer hides the full one behind it: a lot that earns less than 25,000 gil is passed over by itself.
- [x] F. What the player adds to a stack that was just bought is kept back for them, like the rest of their own.
- [x] G. **The books are on disk five seconds after something happened.**
- [x] H. **Net worth.** Stock of unknown cost that sold unseen counts, in the points before, at what so many units brought that day at most. What the player keeps of a potion gets no price from the first purchase of it. No point is taken between a new listing and the next full check, when it is in neither count. The points worked out by v1.0.0.84 are worked out again in the first five days, while the books still hold every trip since, and `NET WORTH` in the log says how far that moved them.
- [x] I. The log and the window say why an open slot stays empty, whether the gil or the listings for other goods ran out, and what `LEAVING with` really allows.
- [x] J. The simulator buys past the plan as the plugin does, which it had left out, and plays all of this as `Rules=now`.
- [x] K. Two settings of the old live tour, which no window showed any more, are gone with their code.
- [x] L. **Bought stock the player used or put up by hand** no longer counts as waiting. It did until the plugin was restarted: with fourteen stacks gone, six slots stood open and no trip left.
- [x] M. What a trip has chosen is bought as far as gil and bags reach. Gil stayed set aside for lots of a line whose board was already done, and without any preferred line really good deals past the trip's listings were turned down at the board.
- [x] N. **A dearer board at home no longer calls off a trip for one good deal.** How many units make a listing was worked out from what the item sells for when the trip was chosen, and from the board once that was read. In a replay of the trip at 14:01 the lot of 99 counted as two listings for that, and the trip as not worth it. Now both use what it sells for, or the board where that asks less.
- [x] O. The hour between two looks for deals counts from the last trip, also when the game was started since. The log says when the next one is due.
- [x] P. A listing that an earlier look had queued, and that nothing allows any more, is forgotten. It went on counting as one that fills an open slot, and trips waited for it.
- [x] Q. The net worth graph also gets its points where retainers are checked one at a time.
- [x] R. A plan of more than 24 lots, or than the trip has listings for where that is more, is no longer tried again without each of them. With everything abroad a third cheaper that took half a second of the game's own thread, every minute. At the player's prices a plan takes 11 to 49 milliseconds, as before.
- [x] S. **Our share of a market is worked out again as soon as the retainers were read.** For up to five minutes after a start it went by listings half as large as ours are, and came out up to twice too high. In a replay the first trip then took four lots of a dye where one is right. And on the way to another world, where the bags cannot be read, the size of our listings stays what it was. It used to be worked out without them, for up to a minute after arriving.
- [x] T. **What lies in the bags is valued at what it sells for**, also where few others are up. Half a day of sales is passed over when stock is valued, and with fewer than that on the board only the dear offers were left: 963 potions stood at 3,446 gil each that sell at 2,077. "Should bring" and the gray line were 1.3 million gil too high.
- [x] U. **The number of units you keep counts at once.** Listings that an earlier look had prepared still went by the old one, so after it was raised some of what was to be kept went up. The same goes for a line that is added while the bags hold some of it.

Settings stay at version 50. None of the player's settings for margins, limits and prices changed.

## Validation

- [x] 1,476 tests pass, 67 more than for v1.0.0.84. The Release build has no warnings.
- [x] Three readers went through the log, books and saved files of that session, and a fourth tried to prove them wrong.
- [x] Simulator with December's markets, nine situations with eight seeds each, against v1.0.0.84 as it really buys: the same profit (+0.5% ±1.2, better in 36 of 72 pairs), with 37% less popcorn and 17% fewer potions in the bags, and 16.4 instead of 14.4 million gil at hand. Of the gil spent, 0.9 instead of 4.2% went into more of the same at a thin margin.
- [x] Seven reviewers went over the changes while they were made. Five fresh ones then took the finished commit apart, and a sixth tried to prove them wrong. They replayed that day's trips, played 244 long evenings with crashes, refusals and a player who meddles, changed 36 single things to see whether a test notices, read every changed line and checked every text against the log. What held up is S to U, the net worth in the minutes after a sale, and tests for what no test had noticed.
- [x] After those repairs 96 more such evenings, with 1,472 trips and 246 crashes, went without a fault. Each repair was taken out once, and a test noticed every time.
- [x] The rebuilt net worth was tried on a copy of the player's own books. The points up to 21:36 on 24 December rise by 474,702, no other point changes, and the step at 21:49 shrinks from 868,000 to 393,000, which is what sold while the game was off.
- [x] The changed parts of the dashboard were drawn without the game.
- [x] Run in the game for its first quarter of an hour on 26 December. What it showed is under v1.0.0.86 above, and what is still open under "To look at in the first live session" below.

## Left out, and why

- **A better margin for every lot while plenty waits**, instead of fewer days: 10 points cost 2 to 4% of the profit in the simulator and 25 points 8 to 11%, because a line that had sold out stayed away.
- **One lot that takes longer than ten days to sell** when what sells by then pays for it several times over. 96 Craftsman's Cunning Materia XII for 42,840 gil were refused five times that day, and ten days of sales would have brought back about 278,000 gil. The ten days are the player's own limit, so the choice is theirs. (They allowed it that evening: v1.0.0.86.)
- **Good deals without a single preferred or slow line that may be bought.** With full shelves and a dozen listings waiting the plan has no room at all then, and nothing is bought until fewer wait. That is as before, and it is not this player's setup.
- **Holding the extra listings back while a trip is out**, so that better goods find an open slot at once: 35,000 to 40,000 gil, once, and nothing in the simulator. Slots would stand open for it.
- **Booking the two lost sales by guesswork.** The books only take what the gil proves.
- **Which units a sale takes first.** The books take the oldest, which are the player's own when they held some of a potion before the first purchase. The bought ones then count as those that are kept, so the first sale of such a line shows too little profit, once: about 45,000 gil for one stack.

## Publication

- [x] Released on 2026-12-25 and verified from the public download URLs. Commit f72af8f pushed to origin/main, annotated tag v1.0.0.85 on it. Release workflow 51868761703 and Build 51868762015 both succeeded on that commit, at 00:10 UTC on 26 December.
- The public latest `repo.json` and the ZIP manifest report 1.0.0.85 / API 15. The SHA-256 of the ZIP matches GitHub's digest: AAAAE3405D03D903FC1C4DFB1AE0CFFCDED9AE8B1E93968C8DB51302AB7731E2.

# Completed: full slots first, gil kept for good deals, and a net worth graph (v1.0.0.84)

Started 2026-12-24. The user saw 600 Dexterity potions and 3,000 popcorn in their bags, three empty sale slots and a wallet that was spent whenever it reached a million. They asked that all 60 slots be kept filled from the bags, that gil be kept, and that really good deals come before more of the same, and had it researched by more than 50 independent agents. While that was going on they asked for a clear graph of their net worth on the Overview.

## What the research found

Read from the player's own log, books and settings of 22 to 24 December, and then given to readers whose job was to prove it wrong:

- **A loop.** One item may have nine listings. Popcorn and two potions had theirs, so a few slots stayed open beside four thousand popcorn in the bags. "There is enough stock" asked for no open slot at all, so one open slot switched it off, sent a trip out with the whole wallet and lifted the limit on other spare stock. The trip bought popcorn at 20 to 22%, which could not be listed either, and the slot stayed open. 13 of 20 trips left for that reason.
- **Depth, not price, was the mistake.** 7.15 of the 7.20 million gil that went into popcorn bought more of it while two days or more were held already.
- **Limits refused the good offers, not a lack of gil.** Intelligence potions at 134% were turned down in the plan that bought popcorn at 22%.
- 200 of 2,451 slot hours stood empty. Four fifths of them were one night, after the game had crashed in the graphics driver.
- The old wealth graph counted stock at the prices asked for it, so it rose with every purchase.
- On the evening of 24 December nine stacks sold while the plugin was stopped, and their gil was taken off the retainers by hand. The books wrote off 773 units instead of booking 1,716,366 gil. Every one of the nine is in the home world's public sales history.

## What was done

- [x] A. **Slots are filled from the bags.** Every item first gets its usual listings, nine at most. A slot that would stay empty then takes whatever earns most a day: what is left of an item, or one more listing of an item that has its nine, up to 20, if all of it should sell within two weeks (`BagListingPolicy`). Stock bought on a trip no longer blocks the rest of that item in the bags.
- [x] B. **More of the same only at a better margin.** A preferred line is bought up to a day and a half of stock at the usual margin, not a week. Every further day takes ten points more, and ten days are the most (`ProcurementEconomicPolicy.CoverageDaysFor`). The plan, the sweep, the look before a world is visited and the last check at the board all ask the same question. "How much to stock up" under Settings > Stock levels is the one choice for it.
- [x] C. **"Enough stock" asks what the bags can fill**, not whether a slot is open. While there is enough, a trip is looked for once an hour and has to promise 100,000 gil.
- [x] D. **The gil a trip needs** counts while there is enough stock. Without it 300,000 is enough, so a high number can no longer keep the shelves empty. A trip started by hand waits for neither.
- [x] E. **Really good deals** may use all the gil: a margin of 45% or more on something that earns the least profit of a lot every day in each slot it fills. Before, no other good was bought at all while twelve listings waited in the bags, and all of them were as soon as one slot was open.
- [x] F. **Net worth over time** on the Overview: gil plus stock at what it cost. Days before the update are worked out once from the books (`WealthRebuild`). Results > Wealth shows the same stock at today's prices beside it.
- [x] G. **Sales while the plugin was stopped** are booked when wallet and retainers together hold their gil, instead of being written off.
- [x] H. **Prices.** A read of the board that saw none but our own listings waits for the next page. The rival was often on it, and the price was left alone as if nobody else sold the item (780 times in two days).
- [x] I. The 25,000 gil a lot has to earn are checked again at the board, on the units that are really there.
- [x] J. **Materia XI and XII** is not bought from the last day of the slow goods on, 2 February 2027. At the last expansion the best grades held their price until the launch and lost 28 to 47% in the four weeks after it.
- [x] K. **Settings version 50.** An untouched "7 days" for preferred lines becomes 1.5; a number the player chose stays. The first start after an update keeps a dated copy of the old settings and says in the log and on the Overview what changed. "Goal for preferred lines" and "Shop by world tour" are gone: the first did nothing, the second stopped all buying.
- [x] L. The window says what is waiting in the bags and why, which margin more of an item takes and what the best offer is, why gil is waiting, and what the last trip left with, spent and hoped for.
- [x] M. The log keeps warnings, actions and details apart, so fifteen minutes of board reads no longer push the warnings out. The wealth history is written in the background, and the two game hooks and five regular updates catch their own exceptions.
- [x] N. Two readings of the market: a list of sales that was cut off on a busy day is noticed, and a slow line is no longer given up over a dip of a few percent.
- [x] O. The simulator has December's 16 European worlds, their lots and prices, and plays old rules against new ones with the same luck.

## Validation

- [x] 1,409 tests pass, 154 more than for v1.0.0.83. The Release build has no warnings.
- [x] The loop of 24 December is a test: the player's bags, listings, settings and the offers of that hour, from the saved settings of version 49 on. The old rules buy the popcorn, the new ones do not, fill all 60 slots and still buy what is really good.
- [x] Seven rival designs were replayed on 36 days of real sales by a referee that none of them had written. All of them beat the old rules, by 9 to 17%, and by 4 to 9% without two dear dyes the game never sold us that cheaply. What was built is what they agree on, because none could be told from the next. With little gil the gain shrinks to about nothing.
- [x] Simulator with December's markets, nine situations with eight seeds each: better in all nine, by 3 to 17% (65 of 72 pairs) without the two dyes, by 8 to 24% (69 of 72) with them.
- [x] The settings upgrade was rehearsed on a copy of the live file.
- [x] The changed parts of the dashboard were drawn without the game.
- [x] A last review by four agents before the release found nothing serious. What it and the rounds after it did find is in v1.0.0.85 above.
- [x] Run in the game from 09:41 on the day of the release. What it showed is under v1.0.0.85 above.

None of this is a forecast. The replay and the simulator earn more than the game does, so they only say which rule is better.

## Left out, and why

- **A repair of the books for 24 December.** Net profit of that day stays 370,990 gil too low. Putting one player's sales into the plugin's code would be wrong, and the file is theirs.
- **Other pricing for listings that are up.** Passing over small lots in front gained 1% at two hours of sales in the simulator and lost 2% at four and 18% at sixteen.
- **A fixed amount of gil that is never spent.** It made every plan poorer and changed nothing the player had complained about.
- **Gear.** Still the best next project, and still blocked by the Armoury Chest (see v1.0.0.83 below).
- **Reading more into the learned share** (hours in which the cost floor held the price above the market; stock that sold unseen): within the noise, and it fades within a week.
- **Popcorn in 99s instead of 50s.** No difference could be proven, and 50 was the player's choice.
- **An end date for food and potions.** The next expansion opens on 19 February 2027. The setting exists and is empty, because the day is the player's to choose.
- **Trips every two hours instead of every hour** while there is enough stock. One referee gained a little by it, the other lost 4%.

## Publication

- [x] Released on 2026-12-25 and verified from the public download URLs. Commit 97233d4 pushed to origin/main, annotated tag v1.0.0.84 on it. The Release workflow and Build both succeeded on that commit, at 15:21 UTC.
- The public latest `repo.json` and the ZIP manifest report 1.0.0.84 / API 15. The SHA-256 of the ZIP matches GitHub's digest: B197729A01FA0CE504B9A5131A00C5210B166596728EB06BB254918CBC6D223E.
- The text of its tag names the release before it. The tag stands on the right commit, and a published tag is not replaced.

# Completed: steady sellers, taking a loss, and boards that ignore a click (v1.0.0.83)

Started 2026-12-23. The user asked whether the plugin trades the best goods for making gil, had it researched by independent agents who then argued over each other's results, and answered the proposal with "Build it". While it was being built they added that old, dear stock should be sellable at a loss, so that its gil can go into something better.

## What the research found

Everything below is public sales history of the home world, replayed. It is not a forecast, and how often our own listings win a slow sale has never been measured in the game.

- Of the 57 goods the plugin may buy, 13 earned practically everything in 40 replayed days.
- It passed over goods that sell fewer than 20 times a week. About 80 of those sold steadily, at a price that held for weeks, and could be bought much cheaper elsewhere. With them the replay earned about a third more. An outside critic put the gain anywhere between 5 and 60%.
- Prices of slow goods jump. Buying whatever looked cheap against last week lost most of that gain again. What helped was to judge each market by weeks, by several buyers, and by its poorer weeks.
- Gear looked best of all, but the game puts bought gear into the Armoury Chest, where the plugin cannot see it.

## What was done

- [x] A. **Steady sellers.** Once a day everything sold at home is gone through in the background, and the goods that pass are bought on trips like any other line: one listing each, at most 25% of the gil and of the sale slots together (`SteadyGoodsPolicy`, `SteadyGoodsService`). Margin, profit per lot, the ten-day limit and the live check before every purchase are the same as before. The rules are in section 12 of [PURCHASING_RESALE_LOGIC.md](PURCHASING_RESALE_LOGIC.md).
- [x] B. Only units the plugin bought are ever sold of them. What the player got themself stays in the bags. Where that cannot be told, with another character or with "Check every retainer" off, none of them are bought or listed.
- [x] C. Buying them ends on 2 February 2027, three weeks before patch 8.0. The day is a setting.
- [x] D. **Take the loss**, a button for each item on the Stock tab that is worth less than it cost. That item follows the market down, is not bought again until none is left, and can be taken back. The Overview says when old stock is what trips are waiting for.
- [x] E. **Market boards that stayed shut.** The plugin stopped the walk to a board as soon as it was within 4.5 yalms and clicked from there. Now it clicks from 3.5, or from where the walk ends by itself. If a board or bell still does not open, it steps closer and clicks again, four times at most. The home board gets a second visit before a trip gives up what it found.
- [x] F. Two explanations were wrong: "Already first in line" for a listing under its floor, and "Nobody else sells it" when only our own listings were among those read. The second one appeared 317 times in the log of one morning.
- [x] G. The dashboard has a list of the steady sellers with the reason why each one is bought or not, and their settings under Settings > Markets.

Settings stay at version 49; the new ones have defaults. **No existing margin, limit or tier rule changed.** In 22 simulated situations with 20 seeds each, this version without steady sellers traded exactly like v1.0.0.82.

Three known limits, left as they are:

- If a bought piece sells and the player finds the same item, both during one trip or one round of the retainers, the found one can be taken for the bought one.
- How often our single listing wins a slow sale is assumed (20%) until our own record has enough sales of an item.
- The daily look needs Universalis. When it does not answer, the lines of the last look stay for three days, then nothing steady is bought.

## Seen in the game with v1.0.0.82

- The walk to the aetheryte works, and all three retainers' 60 slots were in use again.
- **Four of 18 market boards stayed shut** on 2026-12-23. For ten of these visits the game's log tells where the character stood: the three that failed were clicked from 4.06 to 4.12 yalms, the seven that opened from 2.90 to 3.33. Having just logged in is not the reason, as six of nine boards clicked seconds after a login opened. One was the home board at the end of a trip of nine minutes, which then bought nothing. Two cost another trip its look at one world and five of its six purchases, most of what it was expected to earn. The last was on the only world its trip was made for. E is about that.

## Validation

- [x] 1,255 tests pass, 118 more than for v1.0.0.82. The Release build has no warnings.
- [x] Two rounds of review by independent readers. Everything they found is fixed, and so are two defects the simulator showed: more than 15 listings when the bags were full, or when a line stopped passing before its goods were listed. 23 of these fixes were taken out again, one at a time, and at least one test failed every time.
- [x] `TravelChaosTests` now has boards and bells that ignore clicks, and walks that end out of their reach. In 3,000 random half days with 689,783 clicks, 182,094 of them repeated, nothing was bought twice or after Stop, and every day ended at the bell.
- [x] The daily look was tried with real prices, the last time with the final code: 131 requests in under six minutes, none failed. Of 8,816 goods 176 passed, and 49 of them were cheap enough somewhere.
- [x] The same rule was replayed on real sales, on 18 days from 20 November to 7 December 2026, each judged only by what had been sold until then: 15 listings, 1.25 million gil, one round of buying. It ended 711,000 gil up on average after writing off what was left, and 89% had sold within two weeks. Buying what looked cheap against last week's average ended 431,000 up. With half as many sales going to us it was 592,000 against 368,000.
- [x] Simulator, 12 situations with 10 seeds each: better in every one of them, by 15 to 93%. The other goods earned 95 to 101% of what they did without them. Never more than 15 listings. These are synthetic markets, and the gain in the game will be smaller. Details are in the [README](tests/SmartUndercutBot.Simulation/README.md).
- [x] The settings upgrade was rehearsed on a copy of the live file: all 272 lines and every value kept, only the new fields added.
- [x] The changed parts of the dashboard were drawn without the game.
- [ ] Not run in the game. What to look for is under "To look at in the first live session" below.

## Left out, and why

- **Gear.** Two ways were looked at. Moving pieces out of the Armoury Chest is a new kind of game action that cannot be tried without the game. The game's own option to put new gear into the bags was not found among the settings a plugin can read reliably. Until one of them is proven, no gear is bought.
- **Fewer searches for lines that never pay.** The time saved looked too small for the risk of missing a good day.

## Publication

- [x] Released on 2026-12-23 and verified from the public download URLs. Commit e807993 pushed to origin/main, annotated tag v1.0.0.83 on it. Release workflow 51427564722 and Build 51427549191 both succeeded on that commit.
- The latest release is v1.0.0.83, published 20:12 UTC, not a draft or prerelease. The public latest `repo.json` and the ZIP manifest report 1.0.0.83 / API 15, with the install and update URLs unchanged.
- Both DLLs and the manifest are at the ZIP root. The ZIP is 1,296,088 bytes, and its SHA-256 matches GitHub's digest: 8084F6DF23FB5C8CE6E1A686447DFD4091AE6E9400A9FD59B7A3F2FE59035A19.
- Ready through the Dalamud installer. Nothing new in this version has run in the game yet.

# Completed: full worlds, walks to the aetheryte, and retainers that are closed (v1.0.0.82)

Started 2026-12-22, during the first live session of v1.0.0.81. The user saw a trip stand still in front of a full world, saw the character teleport to an aetheryte ten steps away, and pointed out that the dashboard counted the sale slots of a retainer that cannot be opened. The log of that session showed a fourth thing.

## What the log showed

- **Balmung was full.** The game says so a few seconds after the world is picked, as message 9427 and in red on the screen. Lifestream closes the list and asks again every half minute, for five minutes, and all that time it only reports that it is busy. So the trip waited for its own limit: 4 minutes the first time. The second try followed a journey back from Europe and inherited what was left of the time for that journey, so it lasted 10 minutes.
- **Every hop began with a teleport.** Lifestream starts a visit from where the character stands within 11 yalms of the crystal and walks there from 30. Limsa's nearest market board is 41 yalms away, the bell 45. By the length of the path that is a walk of about six seconds.
- **A paid retainer whose service has ended** is still listed by the game, greyed out and with nothing on sale. The plugin took it for one that is closed for the moment, so its old listings and its 20 sale slots kept counting.
- **Planned purchases of materia were refused at their boards**, two of them on worlds visited for nothing else: "non-preferred spare-stock allowance is full". A sweep of potions on an earlier world had bought far more than planned, and what it had spent and filled was counted against them.

## What was done

- [x] A. The plugin hears the refusal itself, by its number and by the red text, whichever comes first (`WorldVisitRefusal`, `WorldVisitRefusalService`). After three seconds the trip goes on. Eight messages count: the ones that say a world is full or closed to visitors. Errors in passing, a cancelled visit and one about the account do not.
- [x] B. A full world is left out of trips for an hour. Its remembered deals do not take part in the comparison, so they do not hold gil and slots that other deals could use. While buying it gets one more try behind the other worlds. It counts neither towards the six unreachable worlds that end a trip nor as a failed journey to Europe.
- [x] C. A visit after the way back from Europe gets the four minutes of any other visit, also when the game says nothing.
- [x] D. The character is walked to the crystal with vnavmesh from up to 75 yalms, for 20 seconds at most. After that Lifestream teleports as before, and after two such walks in a row the rest of the trip does without them.
- [x] E. Once every retainer has been checked, one that is locked and has nothing on sale stops counting, like a dismissed one. The slot figure on the dashboard comes from that same check.
- [x] F. The spare-stock limit is applied once, in the comparison, to all purchases of the trip together. It is not asked again at the board. A sweep leaves the gil and the bag slots for the other purchases that are still wanted.
- [x] G. Before each hop of the buying part, a world is skipped if none of its purchases can still be made, and the trip turns for home once the gil or the bag space is used up.
- [x] H. The Shopping tab lists the worlds that are left out, why, and until when.

No setting was added and settings stay at version 49. No margin, price or tier rule changed. F changes where a limit is applied, not how high it is.

## Proven in the game by that session (v1.0.0.81)

- The settings upgrade, repricing, gil collection, and refilling the slots after a trip.
- 87 market reads, every one of them complete at the first try. That confirms the rewrite of v1.0.0.74, which had only been inferred from logs.
- A targeted trip with the way to Europe and back twice, two to two and a half minutes for each crossing. The home prices were read again before the comparison.
- Purchases, each confirmed by the server and recorded at the price paid.
- The first sale message. Its layout is the expected one, and the seller fee was worked out from it.

## Validation

- [x] 1,137 tests pass, 72 more than for v1.0.0.81. The Release build has no warnings.
- [x] The new code was broken on purpose in 44 ways, one at a time. Those that went unnoticed at first got tests of their own. Now at least one test fails for each.
- [x] `TravelChaosTests` ran 3,000 random half days with full worlds, a world list left open, and walks that get stuck or are turned down: 440,480 visits, 5,176 full worlds, 280,274 walks that arrived and 8,799 that were given up. Nothing was bought twice or after Stop, no journey began while the character was still walking or behind an open list, and no world that refused cost more than 20 seconds.
- [x] The Shopping tab was drawn without the game, with two worlds left out.
- [x] Ran in the game on 2026-12-23. What it showed is under v1.0.0.83 above.

## Forty sale slots instead of sixty

Every setting that depends on the number of slots follows the last full check, so none has to be changed by hand. The simulator now takes `--set SaleSlots=40`. Ten situations with 8 seeds each, in full in its [README](tests/SmartUndercutBot.Simulation/README.md):

- The most listings of one item hardly matter with 40 slots: 5 made 2% less than the usual 9, 6 made 1% less, and 12 made the same.
- 60 slots made 7% more than 40, 80 made 10% more and 20 made 20% less. Listings sell about twice as fast in the simulator as in the game, so slots are scarcer in reality than there.

## Seen in that session, not changed

- **The ten-day limit refused the best offer of the trip**, by half a day (`InventoryCoveragePolicy.FirstLotMaximumDays`, added in v1.0.0.80 for lines that are not preferred). The lot cost about a twentieth of what it would bring at home, so a day of sales would have paid for it. The proposal was to let a lot through when the part that sells within ten days already pays for all of it, with the required margin and the minimum profit on top. **Decided by the user on 2026-12-22: the limit stays as it is.**
- **A wrong explanation.** When a listing lies under its own floor and the market is lower still, `RaiseTowardFront` says "Already first in line." The price is right, only the text is not. It shows up when the city raises its seller fee on stock listed at break-even. Fixed in v1.0.0.83.
- **Stock that cost twice today's price** is best left alone. In the simulator, where a fallen price stays down, selling it off or taking it off the board was clearly better. The public history says otherwise: the price of Strength gemdraughts at Siren went from about 2,000 to 4,000 on 1 December and again on 8 December, and came back down each time. So the limit of 5% under cost stays. The simulator's prices swing too little to answer that question.

## Publication

- [x] Released on 2026-12-22 and verified from the public download URLs. Commit 74d16ae pushed to origin/main, annotated tag v1.0.0.82 on it. Release workflow 51215922238 and Build 51215916492 both succeeded on that commit.
- The latest release is v1.0.0.82, published 2026-12-23 01:13 UTC, not a draft or prerelease. The public latest `repo.json` and the ZIP manifest report 1.0.0.82 / API 15, with the install and update URLs unchanged.
- Both DLLs and the manifest are at the ZIP root. The ZIP is 1,223,403 bytes, and its SHA-256 matches GitHub's digest: A3C5C5C2DDF959DF0271DB462386FE884630134773CB37152F01D9ECCFF7B8EE.
- Ready through the Dalamud installer. Nothing new in this version has run in the game yet.

# Completed: travel as patch 7.58 left it (v1.0.0.81)

Started 2026-12-22. The user asked to check the first session log of v1.0.0.80. There is none yet, so what its first run will meet was checked instead: the current game, the plugins it travels with, and what happens when the longest journey goes wrong.

## What had changed around the plugin

- **Patch 7.58 (10 November 2026)** lets a character visit [every world of its region from the aetheryte](https://na.finalfantasyxiv.com/lodestone/topics/detail/50458eeb98ca9466c69b85074f5326be0b3f3a94), without logging out. Transfers between data centers of one region are gone. Only [the other region](https://na.finalfantasyxiv.com/lodestone/topics/detail/3e0f3cebb70090699b4e20503d5494d8e33e7df5) is still reached through the character screen.
- The game's own world table now names one data center for all 32 worlds of North America and one for all 16 of Europe.
- **Lifestream** works the game's travel windows, so it needs a version made for them: [2.6.0.13](https://github.com/NightmareXIV/Lifestream/releases) is the first for 7.58, 2.6.1.7 the first without the error on a first visit to the other region.

## Findings and what was done

- [x] A. With a Lifestream from before 7.58 every visit would fail, one world after the other, and nothing would say why. No trip starts below 2.6.0.13, and the other region is left out below 2.6.1.7. Start, the Overview tab and the Trips page name the installed version and the one that is needed. An unknown version, such as a development build, holds nothing back (`LifestreamSupport`).
- [x] B. A journey to the other region that took longer than ten minutes was cancelled like any other visit. That leaves the character logged out, and nothing is repriced until somebody comes by. Now Lifestream may keep trying for 30 minutes. When it gives up or the time is over, it is asked to bring the character home and log in, five times at most. Then the trip goes on without that region, which is left out for six hours at once instead of after a second failure (`WaitsAtCharacterScreen`).
- [x] C. That applies only to a journey the trip itself began. A lost connection on any other visit is still not answered with a login, and nothing happens after Stop.
- [x] D. Visits asked for a data center transfer by comparing data centers. Now only a change of region does, whatever the world table says.
- [x] E. A trip could leave while vnavmesh was not loaded. The character then reached the world but not its board, and at home not the bell. Trips now wait for both plugins, and so do the buttons. The way home never waits.
- [x] F. The log says `NO TRIP YET` with the reason, once each time it changes, and names the Lifestream version at the start of a trip.

No setting was added and settings stay at version 49. No buying, pricing or margin rule changed.

## Validation

- 1,065 of 1,065 tests, Release build with 0 warnings and 0 errors. 73 tests are new. One assertion changed because the game did: a visit from one European data center to the other is no longer a transfer.
- 40 of the new tests are random half days on the real shopping controller (`TravelChaosTests`): visits that stall, end in another world or never end, lost connections, login queues, plugins that vanish, purchases without an answer or with a late one, and Stop at any moment. On every tick nothing may be bought twice, while logged out or after Stop, and no journey may begin after Stop. Afterwards buying and visits to Europe have to resume by themselves. Run once with 3,000 days: 467,822 visits, 204,466 of them across the ocean, and 430,968 purchases, no promise broken.
- Ten deliberate breakages of the travel code were each caught by a test.
- Not proven: nothing of this has run in the game. Lifestream's public source ends with the code of 2.6.0.13, so newer versions are known from their release notes only. Whether it can bring the character home while a world list is still open on the character screen is unknown. If it cannot, the trip stops after five attempts and says to log in.

## Publication

- [x] Released on 2026-12-22 and verified from the public download URLs. Commit 942178d pushed to origin/main, annotated tag v1.0.0.81 on it. Release workflow 51098576507 and Build 51098569032 both succeeded on that commit.
- The latest release is v1.0.0.81, published 15:41 UTC, not a draft or prerelease. The public latest `repo.json` and the ZIP manifest report 1.0.0.81 / API 15, with the install and update URLs unchanged.
- Both DLLs and the manifest are at the ZIP root. The ZIP is 1,211,631 bytes, and its SHA-256 matches GitHub's digest: 8F6CF12E30D68CCE6F5BCC0B1881F86D63F6F7B7452662F71542AD201F330EA6.
- Ready through the Dalamud installer. Nothing in this version has run in the game yet. What to look at in its first log is listed under v1.0.0.80 below.

# Completed: independent review, realized profit and trip economics (v1.0.0.80)

Started 2026-12-21 on branch `feat/realized-profit-and-trip-economics`. The user asked for an independent engineering and economic review of v1.0.0.77, the worthwhile improvements implemented and tested, and a release. Rules for this pass: preserve the financial safeguards and approved trading rules; anything that would relax one ships switched off, with its evidence; keep logs, prices paid, character and retainer names out of the repository; never run live game actions during development.

## Baseline

- v1.0.0.77 at 49eab01: 629 of 629 tests pass, Release build has 0 warnings and 0 errors.
- v1.0.0.79 (recovery overnight, Europe, every retainer) was published on 2026-12-15 from another session, without reaching the checkout this branch started from. It was found by a `git fetch` before the release and merged in (item L). Its buying and pricing rules are those of v77.
- The newest session logs come from v1.0.0.73. v74 to v79 have never run in game, so sale tracking, price memory, targeted trips, the 9-listing cap and the v45/v46 migrations are all unproven live. "Before" in every comparison means v77 code, not v73 logs.

## What the evidence says

Historical (v73 session logs, aggregates only):

- Retainer gil collected matches the asking prices exactly at a 3% seller fee and at no other whole percentage. The plugin assumed 5% throughout: `TryReadSellerFeePercent` has never read a value.
- Repricing was paused for 59 to 91% of the time by eight full circuits of 61 to 134 minutes, 9 to 12 of them spent on the home scan alone.
- A listing at the front was undercut about once an hour and sold about once a day; a listing behind sold about half as often (small samples).
- Realized profit per item cannot be recovered from those logs. No sale carries its cost, and offline sales leave no line at all. Only cash totals can be reported.

Public market data (Universalis, 2026-12-21, and its 90-day Siren history):

- The six core lines have no listing in North America that clears 20% net right now. The margin bars are not what limits profit; the narrow list of traded lines is.
- The resale anchor on the main planning path is close to unbiased (median error +0.1% over three days). It needs a guard on thin boards, not a redesign.
- Current seller fees by city: Limsa, Gridania and Ul'dah 5%, Ishgard and Tuliyollal 3%, Kugane, Crystarium and Old Sharlayan 0%.
- Seeded dyes and materia buy lots of at most 20 units, yet a lot must earn 25,000 gil. For cheap units both cannot be true. The lot limit was the part that hurt: with any lot allowed and the 25,000 gil kept, the materia lines had 414,000 gil of profit in reach instead of 224,000 (one snapshot, one line at a time). Dropping the 25,000 instead would have added about 100,000.
- Listing sizes, measured on 657 boards of the 32 North American worlds as sales per listing on offer: listings worth 200,000 gil brought in 30% more a slot than listings worth 100,000, and 300,000 another 18%, while the stock turned over more slowly. That ends at the size buyers take: hardly anyone buys twenty of a dye.
- Dyes were listed in the twenties they were bought in. Twenty Jet Black would lock 8.7 million gil in one slot; buyers take one or two.
- On the Siren board the cheapest listing sold 1.34 times a day, the second 0.59, the third to sixth 0.35 to 0.59, the seventh to tenth 0.28 and the rest 0.05 (109 items, five hours of quarter-hour snapshots, 137 sales).
- Europe multiplies what is in reach. Four readings of the public boards of both regions within three hours on 22 December, the real planner with the approved margins, one trip of up to six worlds at a 5% fee: 452,000, 755,000, 734,000 and 495,000 gil of expected profit in America alone against 1,751,000, 1,945,000, 2,089,000 and 1,795,000 with Europe. Between 200,000 and 300,000 of each figure is one materia whose home price had jumped fifteenfold two days before, so it will not last. The rest is mostly Popoto Potage, Intelligence gemdraughts and Nachos.
- Since travel to Europe opened on 1 December, Siren prices of those three fell by 22 to 28%, most of it in the first week; Potage has stayed at about 2,400 since. The median of all 16 lines measured fell 9% (90-day public history). The gap is still wide, but it can close further.
- From about 6 million gil on, open slots and offers set the limit, not money: on the first three of these boards a trip through both regions was worth 595,000 to 787,000 with 1 million gil, 892,000 to 1,111,000 with 2 million, 1,295,000 to 1,390,000 with 3 million, and 1,751,000 to 2,089,000 with 6 million or anything above.
- After a price has jumped by a third or more over the month before, it falls more than 20% within three days in 20 to 23% of cases, against 4 to 7% normally (48 markets, 2,350 market-days). The median change is only 0 to -4%, and no line is stocked for more than a few days of sales, so nothing was added against it.
- Markets not traded yet held about 1.6 million gil of profit by the same rules in one snapshot: 26 markets, mostly one lot of each, led by gear for the current raid tier and crafting reagents. Several of the best are the tomestone materials the user has said never to buy.

## Ranked findings

| # | Finding | Impact | Confidence | Status |
|---|---|---|---|---|
| 1 | Realized profit does not exist anywhere: no sale is matched to its cost, no trip is judged against its forecast | High | Certain | done |
| 2 | The trip gate counts stock the planner refuses (coverage, lots, slots, rules), so a trip can repeat for up to 24 h and buy nothing | High | Certain in code | done |
| 3 | Stock over the 9-listing cap still counts as filling free slots, so nothing else is bought for them | High | Certain in code | done |
| 4 | Seller fee assumed at 5% when 3% was charged: floors about 2% too high, returns understated | High | Exact match | done |
| 5 | Home is read twice per trip, for every line, whatever the trip is for | High | Logs and code | done |
| 6 | A disconnect while a purchase is pending resumes shopping by itself; a stop right after a submit loses the record | Safety | Certain in code | done |
| 7 | Disabling or retiring a line erases the cost of stock still in the bags | Safety | Certain in code | done |
| 8 | An unreadable settings file is overwritten with defaults, and the next start replaces the good backup | Safety | Certain in code | done |
| 9 | Lines that sell badly never lower their assumed 30% share, so the weakest lines stay oversized | Medium | Certain in code | done |
| 10 | Dye and materia lot size contradicts the 25,000 gil lot minimum | Medium | Certain in code | done |
| 11 | Lots are counted where listings are meant (slot limit, tier and spare-stock limits) | Medium | Certain in code | done |
| 12 | Refused world transfers, dead boards and failures away from home each idle for ten minutes | Medium | Logs and code | done |
| 13 | Rows already bought, or gone from a board, keep attracting trips | Medium | Certain in code | done |
| 14 | A pass that listed new stacks opened the wrong rows afterwards: it left the new slots out of its queue but opens rows by position. 20 of 466 repricing visits, about 49 of 285 older stacks passed over. It also explains all 18 "server verification" errors, which first looked like lost writes: the price had landed on an identical neighbour | Medium | Logs | done |
| 15 | Whole-bag scans every frame, disk flushes per repriced row, a config save per drag frame | Medium | Certain in code | done |
| 16 | Discovered lines the player removes come back; sizes edited by hand are overwritten | Medium | Certain in code | done |
| 17 | The dashboard presents estimated wealth change as income, and describes behavior that no longer exists | Medium | Certain in code | done |
| 22 | Every purchase copied the general pricing rule into the item. A later change of the general rule never reached anything bought once: 30 items in the live settings | Medium | Certain in code | done |
| 23 | Stock listed at break-even above the market counted at its asking price in the wealth figures | Low | Certain in code | done |
| 19 | Buying stops at the price of the first chosen lot. Dearer lots the comparison also chose on that world are dropped without a word: 3 of 109 in the logs | Low | Logs and test | done |
| 20 | Lines the plugin adds by itself list everything of that item in the bags, the player's own supply included | Safety | Certain in code | done |
| 21 | One unanswered request postpones the daily sales ranking by a day, and half an answer replaces the last full one | Low | Certain in code | done |
| 18 | Sales velocity is roughly halved for the fastest lines: 100 sales are requested, and Universalis spreads whatever it returns over a week. Popcorn read 946 units a day while selling 2,018 | High | Measured live | done |

## Work checklist

- [x] A. Safety: findings 6, 7, 8, plus an exception-safe plugin start and stop.
- [x] B. Trade ledger (1, 4, 9). One JSON file per character, bookkeeping only.
  - Purchases enter at their exact cost and leave first in, first out. Stock that was there before opens at the saved average cost, or as "cost unknown", which is never counted as profit.
  - A sale needs proof: the game's message, or a vanished listing whose exact proceeds appear in its retainer's gil. The second kind also books sales made while the game was closed.
  - Each proof also gives the seller fee, because price x quantity minus the fee is an exact integer. Purchases are planned at the highest fee proven among the retainers in use, and at 5% where nothing recent proves one.
  - The capture share is now learned from time on sale and what it sold (gamma-Poisson mean, the configured share counting as three sales). The previous estimate needed five sales first, so it could never correct a line that does not sell, and it only counted hours online. It, its watch spans and the never-called `SellThroughObserver` are gone.
- [x] C. Trips (2, 5, 12, 13, 18).
  - `TripPlanner` (Core) runs the remembered offers through the planner that decides the purchases, under the same `PlanLimits` (gil, slots, stock held, margins). The scheduler, the route and the dashboard read the one `NextTrip` decision. A trip needs 25,000 gil of expected profit (`TargetedTripMinimumProfit`), the least one lot may earn, and each stop the lot minimum. The first draft asked for 75,000; the simulator showed that this left 7% of the profit behind.
  - A trip of fewer than three worlds takes along spares: where it would go if the planned stock were gone.
  - When a circuit is due, only the worlds nobody has priced for six hours are visited (a survey). `FullCircuitReadsEveryWorld` restores the old behavior. Public readings of the traded lines have a median age of 1.4 hours, so a full circuit mostly re-read known prices.
  - Public prices are read every 10 minutes instead of 30 (config v48), the home market still every 30. About half of a bargain's worth is gone after six hours, and a fifth after two.
  - The home board is read before leaving only for what the trip is for, and again before buying only for lines that would be bought and whose quote would run out first.
  - A refused visit is noticed after a minute while buying too, and tried once more behind the others. Two unanswered items end a world. A closed board costs that world, not the trip. A failure away from home starts the way back after 30 seconds. A listing the server refuses to sell no longer ends the sweep.
  - Trips that buy nothing space out the next ones: 3, 6, then 12 times the interval.
  - A character left on another world by a stop can be sent home without buying anything (`ReturnHomeNow`, only ever on request).
  - The forecast runs once a minute at most, on the game thread: 2 to 6 ms on 51 lines x 47 worlds with plenty of gil or up to a million, 15 to 40 ms with two or three million, where the most swaps are tried. Only while the automation waits at home or the dashboard is open. It took 30 ms for 31 worlds before the planner re-scored only the line it had just picked. Same plans on 20,000 random markets.
- [x] D. Buying (3, 9, 10, 11, 19, 20).
  - Slot accounting, cap-aware bag stock, thin boards and whole-plan sweeps.
  - The purchase lot and the listing size are separate for every line (config v48). Dyes and materia are bought in any lot up to the board's 99. A listing is worth the stock at hand divided by the sale slots, between 50,000 and 400,000 gil (the simulator preferred the lower end to 100,000), and never larger than home buyers have been seen to take every other day (`ListingSizePolicy`, `ProcurementController.Sizes`). Food and potions keep the sizes the user chose; the measurements agree with them.
  - The planner, the stock count, the purchase record and the bag lister all ask for the same size, so a lot is judged by the listings it really becomes. A scrap under half a listing goes up with the last full one. Other leftovers only take slots that would stand empty, three kept free (`BagListingPolicy`).
  - A margin bar is chosen by what the lot itself is worth, not by a full stack of the line. Larger lots would otherwise have loosened the bar for small ones. Food and potions keep the full-stack measure.
  - Before a line has a record of its own, its expected share counts only the demand a listing of our size serves. A first lot our share would need more than ten days to clear is refused.
  - When the gil runs out, lots are also chosen by their score for each gil they cost, and the best of the three plans is used. One expensive lot had crowded out cheaper ones that earn more together: with 1 million gil, both regions on offer gave a plan worth less than Europe alone. Never worse, 3 to 6% more in 3,000 random markets, about 12% on the real boards with up to 2 million gil, and no change in the simulator, where money is rarely the limit. Against the best of every combination on 1,500 random markets with 9 to 12 lots it reaches 99.9% of the score (99.5% before, 97.8% in v77).
  - Lots are chosen by the best score and by the best score for each sale slot, and the plan that is worth more is used. Ranking lots by their total alone let one large lot of a slow item take the last nine slots. Two readings of the real boards of both regions at a 5% fee, expected gil a day: 10 open slots +35% and +19%, 20 slots +27% and +29%, 40 slots +15% and +9%, 60 slots +10% and unchanged. Each choice is trimmed to the wallet before the two are compared; comparing first had kept the worse one in 264 of 6,000 random markets. The simulator, where slots are rarely short, does not change.
  - Lines the plugin adds keep back whatever the player already held when they were added (`ReserveHeldUnits`).
  - The daily ranking runs its 60 best untraded markets through the real buying rules, so a suggestion says what it would earn (`MarketReachPolicy`). The user decides; the plugin still only adds food and medicine by itself.
- [x] E. Repricing (14). The planned write retry was dropped: no write was ever lost.
  - A pass opens every visible row, stacks it has just listed included, so those get the live price in the same visit instead of the one they were queued with. A write counts as verified when the matched slot or an identical stack carries the new price.
  - A free slot goes to the stack that earns most per day (`SaleSlotPolicy`: price x quantity over the days until it clears, behind the units already up), not to the first one in the bags.
  - Board readings are shared per item for 30 seconds. They used to be shared only between neighbouring rows, so 699 of 1,344 reads were repeats.
  - Items follow the general pricing rule unless given pricing of their own; a purchase only leaves its cost with the item (config v49).
  - The update limit ends the writing, not the session: the pass goes on reading, listing and collecting gil.
- [x] F. Optional settings, off by default: `ProcurementQuickSaleRoiPercent` (a thinner margin for lots expected to sell within a day), `MarketDiscoveryAnyCategory` (add any goods with 75,000 gil in reach), `ConsumableSeasonEnds` (wind food and potions down before the expansion), `ListingValueGoal` (a fixed listing value), `FullCircuitReadsEveryWorld`.
- [x] G. Simulator (`tests/SmartUndercutBot.Simulation`): v77 Core against the new Core on identical synthetic markets, 22 situations, 20 seeds, 14 days. Method, limits and all results are in its README.
  - Synthetic: profit a day rises in all 22 situations, by 3 to 39% (12% on an ordinary market), and every 95% range is above zero. Hours away fall from 194 to 17 in a fortnight, because 594 of v77's 707 trips bought nothing.
  - Synthetic: a quick-sale margin of 12% adds 3 to 31% more (18% on an ordinary market). It lowers an approved margin, so it is off and left to the user.
  - Synthetic sweeps confirm 7 days of stock, 9 listings, a 30% share, undercutting by 1 gil, 5% loss on stuck stock and the 110% raise cap as good values. Matching instead of undercutting costs 14%, undercutting by 50 gil 28%.
  - Real boards (two snapshots, all traded lines, the real planner): at a 0% seller fee the same rules find 80 to 85% more profit than at 5%. The city the retainers sell in matters more than any margin setting.
  - Real 90-day Siren history: stock bought at 12% and sold within a day would have lost money 10% of the time; stock bought at 20% and held a week 11%.
  - Tried and rejected: ignoring small undercutters for a while, a higher bar for slow sellers, weekday stock targets.
- [x] H. Performance (15) and discovery edits (16). Logs, holdings and books are written off the game thread, and dragged settings are saved once they rest; unchanged bags are not rebuilt. The dashboard takes about 0.1 ms and 4 KB a frame, against 0.16 ms and 27 KB for the old front page (measured offline).
- [x] I. Dashboard around realized profit (17): Overview, Stock, Shopping, Markets, Results, Settings, Activity. Drawn and clicked through offline with invented data; not yet seen in the game.
- [x] L. Merge of v1.0.0.79. What the two versions did differently, and what the merged code does:
  - Both used settings version 47. The published one keeps it; the two upgrade steps of this branch are 48 and 49.
  - An unanswered purchase: the published rule decides (wallet and bags untouched: the listing is skipped and the trip goes on; anything else: home). On top of it the open purchase stays on record, survives a crash, and is booked at its cost if it still arrives. Leaving the world settles it, because no answer can come from there any more. A lost connection while a purchase is open still stops for the player.
  - Errors in a retainer check: the published recovery replaces the half-hour rule of this branch.
  - The update limit: writing stops and the pass goes on, instead of returning to the bell.
  - Buying order: the data center the character stands in, then the rest of that region, then the others by profit, and the home data center last. The published order went by profit alone and could cross between the regions for every stop. One published test described that order; it now provokes the same case (a home stop between two failed European visits) through the second attempt.
  - A refused visit on the buying leg is noticed after a minute instead of ten, in both regions.
  - Trips, surveys, the daily ranking and its reach all read both regions while Europe is shopped. Everything that counted 60 slots counts 20 for each retainer.
  - Travel to Europe is temporary by Square Enix's own announcement, without an end date. When it closes, two failed starts in a row leave it out for six hours at a time, and nothing else has to change.
- [x] J. Validation: 992 of 992 tests, Release build with 0 warnings and 0 errors, upgrade rehearsed on a private copy of the live settings, four independent reviews. Nothing was run in the game.
  - Migration rehearsed on a private copy of the live settings, read and written the way Dalamud does: from settings 44 (v1.0.0.73) and from what v1.0.0.79 makes of the same file (47). Both arrive at the same settings 49, value for value. No arming switch turns on, no cost of tracked stock is lost, a second start changes nothing.
  - First independent review (the branch before the merge), 8 findings, all fixed: a purchase in flight was lost in a crash; a lot counted for more listings than its item may have; a sale message matched to another retainer's stack booked a sale twice; gil taken out by hand hid the next offline sales; messages were dropped after three days; pricing of untraded items was lost; a double click on "Trade"; a tooltip that claimed purchases on the spot.
  - Second independent review (books, upgrade, the rest), 13 findings, 11 fixed: among them a failed settings save that could interrupt a stop, settings changes that were never retried, a sale booked twice through the message of another city, a seller fee learned from the wrong stack, and a dismissed retainer that stayed in the books for ever. In a random world with 38 mixes and 20 seeds each, sales booked twice went from up to 30 to 0 of 48,000, wrongly learned fees from up to 3,636 to 0.
  - Third independent review (the merged branch), four areas, each finding checked by a second reviewer. Fixed, each with a test that fails without the fix: the late stack of an unanswered purchase was taken for the next purchase on that world (it now waits two minutes there); a trip went on for whichever character logged in next; the planner compared its two choices before trimming them to the wallet; listings of a dismissed retainer counted for good; a sale was booked twice when prices had changed after a visit that broke off, and not proven when that happened without a message; an unconfirmed listing was forgotten when an error followed it; an emptied settings file next to a good backup was taken for a first start; a stop that could not be saved was undone by a restart.
  - What it confirmed: 80 random nights of ten hours each on the real controllers (895 purchases, 15,793 retainer checks, 52 reloads, 185 stops, faults injected throughout) never bought another item, never paid more than was seen, kept the reserve and the trip budget, bought nothing twice after an unclear answer, wrote no price to another item and did nothing after a stop. 3,000 random markets kept every limit of the planner.
  - Fourth independent review (the fixes of the third), five findings, all minor. Fixed: a retainer the game lists but will not open lost its stock in the count; a character that logs in while another's purchase is open was told to press Start, which then did nothing for up to 15 minutes, and now reads when it can begin; gil that went on a trip without a purchase on record is pointed out in the log, for a stack that arrives later than anyone waits. Left as it is: two stacks repriced by hand to the same total, sold while another retainer sells the same line, are booked twice. Using messages that several retainers could have caused would settle that, but in random worlds of single units it booked 15 sales twice instead of 1 of 28,500. Also left: one random market in 400,000 where the plan scores 2.6% below the version before.
  - What it confirmed: 2,750 random runs with disconnects, two characters, stops and reloads never bought before a Start, after a Stop, for the wrong character or twice, and never beyond the plan; 740,000 random markets kept every limit of the planner; 4,000 random sequences of starts, stops, failed saves and crashes never came back armed after a stop. Repeated on the final code: 4,400 more random runs of the shopping controller and 190,000 random markets, nothing found.
- [x] K. Released on 2026-12-22 and verified from the public download URLs.
  - 31 commits up to bce6376 pushed to origin/main; annotated tag v1.0.0.80 on bce6376. Release workflow 51066206598 and Build 51066188637 both succeeded on that commit.
  - The latest release is v1.0.0.80, published 13:13 UTC, not a draft or prerelease. The public latest `repo.json` and the ZIP manifest report 1.0.0.80 / API 15, with the install and update URLs unchanged.
  - Both DLLs and the manifest are at the ZIP root. The ZIP is 1,204,716 bytes, and its SHA-256 matches GitHub's digest: 6DF31D39D9C1FE7C4DA35868557E17CE381951F106F666CBFAB5466FB75AB8F7.
  - Ready through the Dalamud installer. Nothing in this version has run in the game yet.

## To look at in the first live session

The first live sessions since v1.0.0.73 were on 2026-12-22 with v1.0.0.81 and on 2026-12-23 with v1.0.0.82. What they proved is listed under v1.0.0.82 and v1.0.0.83 above. Still open, all of it in the session log unless noted:

New in v1.0.0.87:

- `MARKET READ`: on a full board 100 rows received, and as many read as are not on a mannequin. The home price of an item has to be the one the market window shows.
- That trips buy again at the cheapest offers, and that `PRICE MEMORY` says once that older board readings were left out.

New in v1.0.0.86:

- `SOLD WHILE AWAY`: only for gil taken off a retainer by hand, at the second full check after the start. Then nothing that sold may be written off (`left without a recorded sale`). Sales whose gil still lies on the retainers are booked at the first check, without this line.
- "it takes about 17 days to sell, but 10 days of sales bring back 6.5 times what it costs" in the plan of a trip, and `PURCHASED` after it. Expect that rarely: of 9,529 offers known on 25 December one qualified. The rest of such a lot goes up without waiting.

New in v1.0.0.85. Seen on 26 December: 48 of 60 slots filled in two and a half minutes, and `LEAVING with` says that only 0.5 days of a preferred line are bought. Still open:

- That `PURCHASED` really shows few potions and little popcorn at 20 to 30% while plenty waits.
- That the piles get smaller over some days, and that a trip buys ordinary stock again once fewer than six listings wait, without a slot staying open in between.
- `PASSED OVER`: that the lot behind the small one is bought. Since v1.0.0.86 also for a lot that would take too long to sell, with the days, and the gil when that is the reason.
- The net worth graph after the update, at the first check that no trip follows at once: the points of 22 to 24 December move up by about 475,000, and the step on the evening of the 24th shrinks from 868,000 to 393,000. Everything since stays as it was.
- "Should bring" under Stock and the gray line under Results > Wealth: lower than before by what the potions in the bags were valued too high, once.

Seen on 25 December with v1.0.0.84: the settings upgrade, 60 of 60, a graph that stays level through a trip and moves with a sale. Still open of it:

- How fast the listings of popcorn beyond nine sell. In the first hours about one of them went an hour.
- `SKIPPED BUY` with "days of stock are held already": that what is refused at a board really is more of the same.
- A whole night: how many trips leave, with how much gil, and what they bring.

New in v1.0.0.83:

- `STEADY GOODS`: that the daily look finishes in the background, how many goods pass, and how many are cheap enough.
- **How many of the sales of a steady good go to our listing.** The plan assumes 20% for goods sold one at a time. What was measured is in the tip on "Your share of the home market" under Settings > Stock levels, and the plugin plans with it from then on.
- `KEPT FOR YOU`: only for items the player had or found. Never for one the plugin bought.
- `TAKING THE LOSS`: that the item follows the cheapest rival from the next check on, and is bought again only once none is left.
- `has not opened yet; trying again`: whether a board or a bell still ignores the first click now that the character walks closer, and whether the next click opens it.

Still open from before:

- `WORLD VISIT REFUSED` and `WORLD FULL`: that the game's refusal is heard at a full world, by number, on the screen or both, and that the trip goes on within seconds.
- Results > Items: whether booked sales match the retainers' sale history.
- If `STUCK AT THE CHARACTER SCREEN` appears, whether Lifestream brings the character home.
- An unattended night: whether recovery gets back to the bell, and how often (`UNATTENDED RECOVERY`).
- `GIL WITHOUT A PURCHASE` should never appear; if it does, a stack arrived later than the plugin waits.

## Measured, and left for later

- **Holding stock in a slump.** On days when a price stood a third to a half below its month, stock kept back until it recovered to 80% of the month, for four days at most, brought 32% more on average and 19% more in the middle case, after 2.4 days on average, and 5% less or worse in a fifth of the cases (public Siren history; few markets, the average is driven by a few of them). It would mean not undercutting for a while, which changes an approved rule, and the plugin keeps only seven days of prices today. A candidate for an optional setting once real sales are on record.
- **Building a route world by world.** A trip goes to the six worlds that are worth most in a plan over all of them. Adding one world after the other, always the one that raises the plan most, gave 8 to 12% more expected gil a day for a single trip on the real boards of both regions. In 264 simulated fortnights it changed nothing, because the next trip picks up what one leaves behind, and with little gil it took up to half a second. Worth another look if the books show trips that keep filling six worlds.
- **Logging back in** after a disconnect (Lifestream can do it). Left out for the reason given under v1.0.0.79.
- **Margins learned per line** from the books, once a few weeks of sales exist.

# Completed: v1.0.0.79 run overnight, shop Europe, fill every retainer

On 2026-12-15 the user asked for a full review aimed at one thing: leave it running overnight and have it keep making gil. It should travel, buy deals, keep every retainer stocked (however many there are) and listing the whole time, on food, potions and other high-volume stock. They added that travel to Europe is now possible, and said to make whatever changes were needed and push them.

## What the review found

The trading rules (v1.0.0.77) already match the request: food and potions are the preferred core, bag refills come before shopping, a sale brings the next check forward, and the whole wallet is reinvested. What stood between that and an unattended night was not the economics but the stops:

- [x] The summoning-bell list closing between two checks halted scheduled runs until Start was pressed.
- [x] Any exception in a retainer pass latched `Faulted` for the night.
- [x] A new listing the game did not confirm, and every aborted bag fill, latched `RequiresManualRestart`.
- [x] Reaching `MaximumUpdatesPerSession` called `Complete` with the sell list open and nothing scheduled, so the loop never ran again.
- [x] A purchase the bags did not confirm in 30 s latched shopping with the character standing at a foreign market board. Nothing at home was repriced or restocked until morning.
- [x] Shopping only knew North America: a hard-coded 31-world list, with data centers assumed to be eight-world blocks of it.
- [x] The stock target was a fixed 60 sale slots, which is three retainers.

## Work checklist

- [x] **Unattended recovery, retainer side** (`AutomationController`).
  - `TryRecoverUnattended` returns to the bell through the existing `RecoveringRetainerInterface` state and starts a fresh pass. A fresh pass re-reads listings, prices, gil and bag counts, so an unanswered price or gil request is seen done or made again.
  - Used for: bell closed while waiting, an exception during a run, an unconfirmed new listing, and an action left "needing server verification".
  - An aborted bag fill no longer latches. Free slots become unknown so no fill restarts straight away, a full check follows after 5 minutes (longer each time in a row, 30 at most), and filling resumes.
  - The update limit unwinds to the bell and takes the next scheduled run.
  - Bounded by `UnattendedRecoveryAttempts` (5). A finished pass clears the count. Aborted fills are counted on their own and cleared only by a listing that went up at a validated price, so full checks in between cannot let a failing fill repeat for ever.
  - After a recovered exception nothing runs for 4, 8, 16, 32, then 60 seconds, so an error thrown every frame cannot use up every attempt in one second.
  - A deliberate Stop is never undone. Movement and logout still stop the loop.
- [x] **Unattended recovery, shopping side** (`ProcurementController.ResolveUnconfirmedPurchase`, `LeaveUnresolvedPurchase`).
  - Wallet and bag count both exactly where they were before the request: nothing was bought. The listing is excluded for the rest of the trip and the route carries on. A second one on the same trip sends the character home.
  - Anything else (the wallet moved, an exception while waiting, lost state): nothing more is bought on that trip, the character goes home, nothing is written to the ledger, and the next trip plans from the bags and the wallet.
  - More than `UnattendedRecoveryAttempts` unconfirmed purchases of either kind with none confirmed in between stops shopping. The stop is made by `TryAutomaticStart` once the character is home, so retainer checks carry on.
- [x] **Europe** (`WorldDirectory`, new in Core).
  - Data centers and regions are read from the game's World sheet (`WorldRegionGroup` 2 = North America, 3 = Europe) with a built-in table as fallback. The route planner groups by real data center: home data center, then the home region, then the other region.
  - Price hints and the 30-minute scans ask Universalis for each region separately; one failing does not lose the other.
  - Travel uses Lifestream `TPAndChangeWorld` with the data-center-transfer flag. `/li <world>` and `ChangeWorld` only accept the home region's worlds, so they are not used for the other region.
  - Two failed starts in a row drop the other region for `CrossRegionRetryHours` (6); shopping continues at home.
  - `CrossRegionShoppingEnabled` defaults to on. A European home character gets the mirror image.
- [x] **Every retainer.** `LastKnownSaleSlotCapacity` is 20 times the retainers a full check visited. `ProcurementController.TargetSaleSlots` uses it in place of `ProcurementTargetSaleSlots` when `MatchSaleSlotsToRetainers` is on.
- [x] Config v47: both new features on; a `ProcurementTargetSaleSlots` the user changed from 60 is kept and `MatchSaleSlotsToRetainers` stays off for it. `PriorityWorldsPerTrip` may now go to 64.
- [x] Dashboard: the other-region checkbox and retry hours, the recovery checkbox and attempts, the retainer-count checkbox with what the last check counted.
- [x] README: a "Running overnight" section, and the statements about stops, scopes and scans corrected.
- [x] Tests: 686 pass (57 new since v77).
  - Retainer recovery, purchase resolution and cross-region routes each run the production controller against the simulated game services.
  - The older route cases pin `CrossRegionShoppingEnabled = false`; the four cases that assert the old stop pin `UnattendedRecoveryEnabled = false`.
- [x] Release build: 0 warnings, 0 errors, built here against the current Dalamud development files.
- [x] Review follow-up before the tag. An independent read of the diff found these; each is fixed with a test that fails when the fix is reverted.
  - Prices remembered from Europe were still compared, travelled to and bought after the setting was switched off or the breaker opened (reproduced: 40,100 gil spent on Cerberus and Lich with the setting off). `IsHeldRegionWorld` now filters the comparison, and `DropHeldRegionWorlds` takes such worlds off a route in hand.
  - A failed visit was attributed to the other region from where the character stood, so two busy home-region worlds retried from Europe closed Europe for 6 hours. It is judged from home now.
  - Any arrival reset the failed-visit count, so a buy route alternating regions never closed an unreachable Europe. Only an arrival in the other region resets it.
  - `StartNow` refilled the recovery attempts, and shopping calls it after every trip. `ResetRecoveryBudget` is now separate and only a Start the user pressed calls it.
  - An unconfirmed listing left its purchase entry pending, so a run that carried on could list the same quantity again from other stock of that item. `WriteOffUnconfirmedListing` counts it as listed first.
  - Unconfirmed purchases that took no gil were bounded per trip only, so a broken purchase window meant a trip out and back all night.
  - The update-limit unwind left a pending fill-only request set.
  - Not changed: a refused visit on a buy leg still waits the 10-minute travel deadline (only the scouting legs detect a refusal after a minute). With the count fixed, that costs two waits before a region is closed.

## Publication

- [x] Commits eea3706, f0de18d, 82a661a, 4ab19cf and 7055bfa pushed to origin/main on 2026-12-15. Build workflow 49569099007 succeeded on 7055bfa (Windows runner: tests, then the plugin build).
- [x] **v1.0.0.78 was tagged but never released.** The session that did this work could push branches but not tags, so the user pushed the tag. It points at d7c274b, a commit whose message carries the skip-CI marker, and GitHub does not start push workflows for such a commit, tag pushes included. No release exists for it and the installer still served 1.0.0.77. The tag is left in place (published tags are not replaced).
- [x] The version is 1.0.0.79, with the same code, on a commit without the marker.
- [x] The user pushed annotated tag v1.0.0.79 at 93dad48 on 2026-12-15. Release workflow 49639680497 succeeded; Build 49638533871 had succeeded on the same commit.
- [x] Verified 2026-12-15 from the public download URLs:
  - the latest release is v1.0.0.79, published 20:29 UTC, not a draft or prerelease;
  - the public latest `repo.json` and the ZIP manifest report 1.0.0.79 / API 15, with the install and update URLs unchanged;
  - both DLLs and the manifest are at the ZIP root;
  - the ZIP is 839,064 bytes, and its SHA-256 matches GitHub's digest: 73D6427CC8097CBB2C7AE96E82F347088F12B7811855EA46B71B34BE2450ABC1.
- Ready through the Dalamud installer.
- For next time: tag the release commit first and record the publication afterwards. A tag on a commit whose message carries the skip-CI marker starts no workflow.

## Not done

- No re-login. A disconnect, a maintenance kick or a data center visit that ends at the title screen still ends the night. Lifestream exposes `ConnectAndLogin`, which could bring the character back; it was left out because logging in unattended is a larger decision than recovering a menu.
- A full circuit still checkpoints at 31 worlds, so Europe is normally priced on the circuit after the North American one. Targeted trips are not affected.

## Validation boundary

Nothing was run in the game. Unverified until the first session log:
- Lifestream carrying a North American character to Chaos or Light through `TPAndChangeWorld`. This was read from Lifestream's source (2.6.2.0), where the lobby step looks the data center up by name across every region the lobby lists; it has not been watched working.
- Whether the market board sells to a visitor from the other region exactly as it does to a visitor from another data center.
- Each recovery path against the real retainer and market windows.
- The World sheet's region numbers on the live client; the built-in table is used if fewer than two regions are found.

# Completed: Phase 2, the user's nine decisions (v1.0.0.77)

On 2026-11-01 the user answered the decision list from the review with "All recommendations". Each decision is implemented as recommended in the review report; the shipped values are listed below.

- [x] 1. **Stuck stock.**
  - When the market is below cost, list at break-even right away instead of holding the old ask (`PricingStrategyService`, with a `StuckStockPolicy`).
  - After 24 h continuously below cost, follow the market down to at most 5% under cost (`PositionCostPolicy.RelaxedListingPrice`).
  - Never during a detected price war (crash); the price-war branch comes first.
  - `Configuration.BelowCostSince` is persisted per item and quality, started by live repricer reads. It is cleared when the market recovers or the position sells out (`ReconcilePositionCosts`).
  - D2 follows: bag listing passes the same policy, so new stacks get break-even, not our stuck median.
- [x] 2. **Raise prices.**
  - Re-price to 1 gil under the true cheapest competitor (not the depth-adjusted price), capped at 110% of the same-quality median. `MarketDataService` now splits the in-game history by `IsHq`, needing at least 3 sales.
  - No same-quality median means no raise. Never raise during a price war; the check is repeated for known-cost stock above its floor.
  - Sole seller: raised to the cap only when the board was read (rows > 0) and the row count is not a multiple of 10.
  - Ties are undercut. A listing already strictly cheapest within the undercut band is left alone.
  - A listing below its floor while the market is below cost is raised to break-even, not left at a loss.
- [x] 3. **Spread across items.**
  - At most 9 listings per item (`ProcurementEmergencyMaximumSlotsPerItem` 9). Enforced in `BagListingController` and by the `MayListAnotherOf` predicate on `TryAutoListPurchase`, which counts the live retainer plus `portfolioListings`.
  - Bulk preferred holdings stay coverage-bounded. Velocity for sizing is the market rate times the capture share: 30% default, or measured by `CaptureShareEstimator` from sales during watched spans after 12 h of listening and 5+ sales, clamped to 5–90%.
  - Liquidity and tier tests keep whole-market velocity. A first lot the whole market could carry may still open a position.
- [x] 4. **Margin floors.**
  - Fast mover 20, high volume 25, standard 25, absolute 20.
  - Fill 25, which switches the top-up off.
  - 25,000 profit per purchase lot, with the Core exemption removed.
  - The `Consumable` flag gives non-preferred food the 20% bar.
- [x] 5. **Targeted trips** (`ProcurementController.Trips.cs`).
  - Targets are up to 6 worlds whose remembered rows, at the home reference, clear each line's required ROI for at least one lot of profit. Remembered bargains count.
  - The trip stops scouting at 75% of 40 min.
  - It never touches `PriorityScoutRoute`, `PriorityNextWorld` or its item.
  - A full circuit runs when there are fewer than 3 targets and none for at least 6 h (`LastFullCircuitAt`, set at start).
  - With no targets and no circuit due, the scheduler holds before scanning. `Shop now` still travels.
- [x] 6. **Listing sizes.**
  - `ListingStackSize` separates the listing size from `TargetStackSize`, which remains the lot. Values: Popcorn and Potage 50, G4 99, Nachos 20, Command Materia XI 4 and XII 3, Mason's 5, Alchemic 99.
  - `ResaleStockPolicy.ListingQuantity` raises explicit sizes to 100,000 gil.
  - Converted to listing size: bag listing, the purchase ledger, `CollectBagStock` and `PreferredRestockSlots`. The planner stays on lots.
- [x] 7. **New lines.**
  - Nachos HQ 49239, Mason's Abrasive 46252 and Multifaceted Alchemic 27796 are seeded once (`SecondaryLinesSeeded`), with ListFromBags on and reserve 0. Command XI/XII already existed; demand already lifts their slot floor.
  - The daily Siren scan offers food and medicine (`MarketDiscoveryPolicy.ProposeFromHomeRanking`: 50+ units/day, 5+ sales/day, worth 150k per lot, 30%+ spread) to the `MarketDiscoveryService` merge.
  - The merge adds at most 2 per scan and 6 in all, retires to LiquidateOnly after 3 misses, and never pins.
  - Incomplete scans are not offered. `MarketDiscoveryEnabled` (NA rawstats) stays off.
- [x] 8. **Legacy minimums.**
  - `ClearLegacyMinimums` clears `MinimumPrice`, `MinimumMarginPercent`, and untracked `CostBasis`/`AcquisitionFloor` on rules not opted in. The values are kept in `ClearedLegacyMinimums`, logged once at start, and restorable from Advanced > Pricing.
  - Live copy: 26 cleared. They are 24 untracked dyes and materia, whose floors drop from up to 13,264 to 1, plus G4 Strength and Pastel Pink Dye, which keep their tracked basis.
- [x] 9. **Faster passes.** 2/2 minutes; the clamp minimum is now 2, and `EnableStockAutomation` sets 2.
- [x] Config v46 migration, seeding, dashboard (listing column, cap, share, trips, stuck stock and raises, restore button), README.
- [x] Tests: 629 pass (71 new since v76).
  - The route harness pins old share, cap, trips and margins for the older mechanics cases; the new behaviour has its own tests.
  - Mutation checks: reverting any of the 16 key lines across the nine decisions fails its test.
  - The real v46 migration was run on a copy of the live settings through the built plugin DLL, including a Newtonsoft round trip: version 44 → 46, all values as listed.
- [x] Review follow-up before the tag:
  - The per-item cap counted demand in purchase lots against stock counted in listings. A line listed smaller than it is bought (Nachos: lot 99, listing 20) was refused with coverage to spare; both now count listings, with a mutation-checked test.
  - The pre-scan trip gate now uses the same lines as the trip.
- [x] Published:
  - Release build: 0 warnings, 0 errors. 629 tests pass.
  - Commits ab52e48, 8b789f4, 8c3c8de, 8ceee4f, 9fbcf82 and 6a62b36 pushed to origin/main with annotated tag v1.0.0.77.
  - Release workflow 41290551833 and Build 41290550053 both succeeded.
  - Verified 2026-11-01:
    - the public latest `repo.json` and the ZIP manifest report 1.0.0.77 / API 15, with the install and update URLs unchanged;
    - both DLLs are at the ZIP root;
    - the ZIP is 811,594 bytes, and its SHA-256 matches GitHub's digest: 9AFD353B704F4CFF6C9F16476121E0764771CA723F747D3142B9E9A88589BFBA.
  - Ready through the Dalamud installer.

Points where the approved decisions do not fit together; tell the user each one:
- Materia median purchase is 3–4 units (about 39k), under the 100k per-listing and 25k profit floors. Implemented literally, so about 11 per listing; editable per rule.
- 25k is measured per purchase lot. Measured per 50-unit sale listing, it would silently raise the Popcorn/Potage bar to about 27%.
- Nachos is a secondary line, not curated: no 100-unit bag reserve.
- Discovered food is never auto-pinned to core.

Validation boundary: nothing was run in the game. Unverified until the first session log:
- the LogMessage layout from v76;
- the per-quality history split;
- live auto-listing under the cap;
- targeted routes against real Universalis memory.

# Previous: 2026-10-31 volume review, price memory, scans and real sale tracking

The user asked (2026-10-31, overnight run authorized):
- Keep all 60 slots full and selling constantly. "Sales volume beats all."
- Food and potions first, then whatever the API scans show sells well.
- No wimpy sales: spend millions at a good margin.
- Keep shopping trips.
- Add a local price memory and periodic Universalis/Saddlebag scans, at whatever cadence Claude thinks best.
- Do a full code + logic review and give an opinion.

Evidence:
- The installed plugin is 1.0.0.73. The game has not loaded it since 2026-09-26, so v74/v75 have never run.
- Sep logs:
  - Trips take 61–101 min, with repricing paused.
  - About 20 sales/day across about 57 listings.
  - 7,761 Popcorn bought; 28 of 51 slots were Popcorn.
  - Floors kept every listing above market on 09-26.
- Market research (Siren vs NA, 2026-10-31) and the verified API facts are in the AutoUnderCut memory note `market-data-apis`.

Phase 1 (decision-independent, overnight). Each part is tested and defensive; nothing changes buying or pricing economics:
- [ ] Retainer sale tracking from `IChatGui.LogMessage`.
  - LogMessage 745 parameters: 0 = town, 1 = item, 2 = qty, 4 = gil after fees. Row 748 is a single item, with qty = 1.
  - Log the raw parameters on the first sales, to confirm the layout in game.
  - Keep a sales ledger and an early relist pass after a sale.
- [ ] Persistent price memory, per character, in atomic JSON + .bak:
  - live away and home reads, Universalis hints and depth, our sales
  - restore scout knowledge within `ScoutKnowledgeMaxAgeHours` after a reload
  - add memory-based route scoring
- [ ] Scan scheduler:
  - tracked items' NA aggregated hints and cheapest-100 depth every 30 min
  - daily Saddlebag marketshare (Siren) plus Universalis spreads for candidates
  - results on a Market tab
- [ ] Fix the Saddlebag provider:
  - rawstats is 7-day NA-wide, not one day on the home world
  - add marketshare
  - enable gzip and keep the user agent
- [ ] Clear defects from the three read-only reviews (config, repricing, market path); see the review report.
- [ ] Tests, Release build, version bump, publish, verify.

## Review findings (2026-11-01, three read-only agents plus the economics core)

These were checked against code and logs. Logs are from builds up to v1.0.0.73; v74/v75 have never run in game.

**Purchase and travel path**
- **P1 (critical).** `MarketPurchaseService.cs:98-105` records a server rejection only when `itemId == pendingPurchaseItem`. HQ responses carry item + 1,000,000, so a rejected HQ buy becomes "PURCHASE OUTCOME UNKNOWN" after 30 s. The halt is latched and the character is stranded with repricing halted. In the logs, 108 buy requests produced only 4 response lines, all NQ.
- **P2.** In `ProcurementController.cs:1170,1205,2516-2522`, two "failed" worlds call `FinishShopping` and drop the whole scouted circuit with no comparison. The 6-unreachable path compares instead.
- **P3.** There is no per-world breaker: a dead board burns about 11 min. Travel deadlines are 600 s, against a measured same-DC hop of 38 s and cross-DC of 136 s.
- **P4.** A failure away from home idles at least 10 min (`ProcurementIntervalMinutes`) before starting home (`PC:364-366,493-497,2574-2578`). A user halt or unknown outcome never goes home.
- **P5.** A closed board or Lifestream busy during the buy leg abandons the whole plan (`PC:1411-1415`). A test pins this as intentional.
- **P6.** `IsListingBoardPartial` has no caller; partial home boards anchor resale as if complete. `MarketDataService` (repricer reads) still has the pre-rewrite first-request-id latch (`MDS:184`); latent.
- **P7.** There is no gil-delta check after a purchase (`PC:1642-1665`).
- **P8.** Minor: the second attempt for the last world is lost (`PC:1237`), and `LifestreamService` returns true on a decline.
- **Throughput** (8 trips): 61–134 min, mean 99. Home leg 9–12 min, about 1.7–3.4 min per world, home refresh about 5 min, and about 4 s of actual buying. Each trip bought from 1–3 of 29–31 worlds. Repricing was paused for 59–91% of the time.

**Repricing and listing**
- **D1.** Price writes are lost after auto-listing bursts. 18 of 152 writes within 90 s of AUTO-LISTED failed verification, against 0 of 466 otherwise (`AC:749-757,1337-1422`, `RLS:409-410`).
- **D2.** New bag stacks are listed at the median of our own stuck asks when BelowFloor or PriceWar (`BagListingController.cs:345-356`). This is tied to decision 1.
- **D3.** Unknown-cost stock has a 1-gil floor, and the crash guard fails open when the history median is missing (`PositionCostPolicy.cs:66-67`, `PricingStrategyService.cs:58-62`, `MDS:48-53`).
- **D4.** `StartBagListingNow` calls `ForgetProblemListings` on every automatic fill (`AC:302-314`, `BLC:386`).
- **D5.** The bag depth walk returns the dearest row on a thin board (`PricingStrategyService.cs:120`). The agent's claim that Universalis retainer ids are hashed is wrong: live data has numeric strings.
- **D6.** Legacy `MinimumPrice` values return once a tracked position sells out (`PositionCostPolicy.cs:61-67`). Live examples: Strength 5,930, Pink Dye 39,790. This needs a user decision.
- **D7.** Reaching `MaximumUpdatesPerSession` calls `Complete` with no reschedule (`AC:1282-1287`). `CuratedAutoListItems` lacks Popoto Potage (`AC:67-74`).
- **B1.** BelowFloor keeps the old ask, with no time relaxation. On 9-20, 29 of 58 listings were stuck for more than 1 h with the floor only 3% above market.
- **B3.** Repricing runs on a 5-min idle plus a 2.3–3.5 min pass, a 7–9 min cycle.
- **B4.** The queue is not grouped by item, so it reuses fewer reads (2.9 s vs 1.7 s per row).
- **B6.** Manual-restart latches: a closed bell list, movement or an exception stops everything until Start.
- **B7.** Ties are left alone. Prices never rise: 19 Potage stacks sat at 2,098 while we were the only seller.

**Configuration and persistence**
- **C1.** Price knowledge is RAM-only: homePrices, scout listings and stamps, regionHints, observations. Only RememberedBargains, capped at 8 for 24 h, persists.
- **C2.** `PrepareScoutRoute`'s `leadsRoute` ignores the resume cursor, so a fresh remembered market can be skipped (`Priority.cs:119-140`).
- **C3.** The cursor is persisted but its observations are not, so a reload mid-circuit skips worlds.
- **C4.** On load, an unreadable config is treated as new and saved over: 268 rules and 30 cost floors, with no .bak.
- **C5.** Floor-blocked listings are valued at the competitor price, and bag stock at the single cheapest row.
- **C6.** Wealth samples mix the live wallet with stale listings ("Up 2.37M" on 9-26).
- **C7.** Some dashboard text is wrong (the "100% bought immediately" claim and the route description), and "All automation: OFF" shows while running.
- **C8.** Start overwrites the Advanced repeat intervals with 5.
- **C9.** One config save per frame while dragging a slider, and computed properties are serialized.
- **C10.** Trip bargains are flushed only on ReturnHome.
- **C11.** The Plugin constructor is not exception-safe.

**Economics core (Claude)**
- **E1.** Coverage uses the whole Siren market's units/day with no capture share. With PreferredCoverageDays = 7 and BulkPreferredPurchases on, `EffectiveMaximumSlots` returns `int.MaxValue`, so the Popcorn target was about 13,700 units. In practice 7,761 were bought and 28 of 51 slots were Popcorn.
- **E2.** Margin bars are thin: 10% core and 8% absolute. A normal 20% dip wipes them out; Popcorn went from about 2,600 to 2,098 after our own buying.

## Phase 1: v1.0.0.76 (built overnight 2026-11-01)

- [x] Core:
  - `PriceMemoryModels` and `PriceMemory` (thread-safe; prune at 7 d, sales at 30 d).
  - `RetainerSaleParser`: rows 745/748, macros read from game data with Lumina. Parameter 0 is the town, 1 the item (HQ adds 1,000,000), 2 the quantity, 4 the gil after fees.
  - `SaddlebagParser`, `UniversalisMemoryParser` and `ItemIdentity`.
- [x] Plugin:
  - `PriceMemoryService`: per-character atomic JSON with .bak; saves off-thread at most every 2 min, and flushes on dispose or a character change.
  - `MarketScanService` and `MarketScanSource`:
    - Every 30 min, for tracked lines: NA cheapest-100 depth and the home market, using `fields` filters and gzip (about 1.3–1.9 KB per 2 items on the wire).
    - Daily: Saddlebag marketshare for the home world, plus Universalis spreads.
  - `RetainerSaleService` (`IChatGui.LogMessage`): writes a SOLD log line, records the sale and raises an event. The first 5 sales per session also log their raw parameters.
  - `AutomationController.RequestEarlyCheck` moves a waiting pass to 30 s after a sale; it never starts a pass mid-run or after a stop.
  - `KnownListings` and `KnownRetainerNames`.
  - `ProcurementController.Memory`: records every live read (home reads also become home snapshots); restores live readings within `ScoutKnowledgeMaxAgeHours` after a reload; adds memory route scores to the hint scores.
  - Market tab: your sales, where traded lines are cheapest (units at a 15% margin), and what sells on the home world.
  - Settings, no migration: `MarketScanEnabled` (on), `MarketScanIntervalMinutes` 30, `MarketDiscoveryScanHours` 24, `SaleTrackingEnabled` (on), `RelistAfterSale` (on).
- [x] Saddlebag:
  - Rawstats quantities are now divided by 7 (they are 7-day NA-wide totals).
  - Host changed to `api.`; gzip enabled; marketshare call added.
  - Universalis client: gzip, plus `RegionListingsAsync`, `WorldMarketAsync`, `AggregatedAsync` and `ResolveWorldName`. `LookupItem` now carries the board category.
- [x] Clear fixes:
  - **P1:** HQ purchase answers are matched by base id.
  - **P2:** two failed worlds after scouting now compare instead of discarding the circuit.
  - **D3:** with no sale history, our own ask is the price-war reference, so the guard fails closed.
  - **D4:** automatic fills no longer forget problem rows.
  - **D7b:** Popoto Potage added to `CuratedAutoListItems`.
  - **C2:** the remembered-market lead now respects the resume cursor.
  - **C4:** a config that does not load is copied to `.unreadable-<ts>` before defaults are saved, and a config that loads is copied to `.bak` once per start.
- [x] Pre-release hardening:
  - Sales dedupe only inside 250 ms, so two identical stacks bought seconds apart count twice.
  - A parsed sale is accepted only for a tradable item within its stack size, which guards against an off-by-one in the parameter layout.
  - Start is blocked, and Home shows a red notice, while the settings file could not be loaded. Defaults have no cost floors.
  - The Market tab's cheapest-world rows are cached for 2 s.
- [x] Tests: 558 pass (35 new).
  - Mutation-checked: reverting C2, P2 or D3 fails its test.
  - Release build: 0 warnings, 0 errors.

- [x] Published:
  - Commits c32b951 and c303a33 pushed to origin/main with annotated tag v1.0.0.76.
  - Release workflow 41277901151 and Build 41277900405 both succeeded.
  - Verified 2026-11-01: the public latest `repo.json` and the ZIP manifest report 1.0.0.76 / API 15, with the install and update URLs unchanged.
  - Both DLLs are at the ZIP root, the same layout as v1.0.0.75.
  - ZIP is 762,942 bytes. Its SHA-256 matches GitHub's digest: 7141E8A9E375E91915A590E64D34E8DA4414EE82E7EC1BDFC1F90F210953D1AC.
  - Ready through the Dalamud installer.

Not changed (decision or game test needed): D1, D2, D6, D7a, B1, B3, B4, B6, B7, P3, P4, P5, P6, P7, C5–C11, E1, E2.

Validation boundary: no native game operation was exercised. Still unverified in game:
- The LogMessage parameter layout. It comes from game data; the first session log's `RETAINER SALE raw` lines confirm it.
- Universalis field filters and Saddlebag responses were checked live from this machine with curl.

Phase 2: wait for the user's answers to the numbered decision list in the review (pause until then):
- stuck-stock exit below cost
- per-item slot cap and capture-share sizing
- discovery categories
- margin and profit-per-listing floor
- trip shape
- stack sizes

# Next: confirm the market-read rewrite from the first post-update session log

Read the newest `%APPDATA%\XIVLauncher\pluginConfigs\SmartUndercutBot\logs` session
before changing planner or repricer economics. Healthy: few `0 listings` checks,
rows above 49 where markets are deep, home "lowest" matching repricer "live
lowest". Act on: `2 request id(s)` with `board ~50` (counts per stream), or
`MARKET READ abandoned ... declared N ... board 0` (a non-listing notice source).
Then consider (user decisions): raising prices toward the cheapest competitor, and
a time-based exit for stock stuck under its cost floor (Popcorn 2,929 units at a
2,142 basis, floor 2,256, market ~2,190 on 2026-09-20).

# Completed: v1.0.0.75 review follow-ups

v1.0.0.74 is published. Two read-only reviews covered the retainer/listing side
(RetainerListingService, BagListingController, Plugin, ledger) and the data
services, policies and configuration migrations. Each finding was checked against
the code (and the live config) before anything changed. Planner and repricer
economics stay as they are until a post-update session log shows what the board
now delivers.

Fixed (confirmed):
- [x] Popoto Potage, a requested core food, had no rule in existing configs: v12
      deleted it as an old default and favorites only seed into an empty list.
      `FavoriteRulesBackfilled` (reset by migration 45) adds missing favorites once
      at plugin start. Favorites now also seed `AlwaysScout` (the v40 step that set
      it ran before any favorite existed on a new install).
- [x] "Wide Spectrum #1/#2 Dye" were seeded sell-only because the seeder matched
      only "Wide-Spectrum". Shared `ResaleStockPolicy.IsMassMarketDye` accepts both
      spellings; migration 45 drops the sell-only rules and re-seeds tradeable dyes.
- [x] Placeholder repair ran for any listing above 1,000,000 gil/unit, so a rare dye
      already cheapest could be rewritten to an unrelated price or its history
      median. Now curated consumables or genuine seed prices only, with item-aware
      safety checks.
- [x] A row skipped after two failures stayed skipped, by slot, until a manual
      Start - including the next listing put in that slot. Skips now require the
      same item and lapse after an hour; failure counts are per item.

Checked and left alone (low value or latent here): HQ ethers never sold (no ethers
held), discovery retiring rules with stock and counting re-fetches as confirmations
(discovery is off in the live config), free-slot count skipping rows without a
readable price (no sign in logs), unverified auto-listing leaving the ledger
pending (needs >10 s server lag and a manual restart), `/isort` via ProcessCommand
(no-op), history median mixing HQ and NQ sales (only loosens the price-war guard).

- [x] Tests: 516 passed (mutation-checked: each new retainer test fails with its
      fix reverted). Clean Release rebuild: 0 warnings, 0 errors.
- [x] Commit e119aa1 pushed to origin/main with annotated v1.0.0.75.
      Release workflow 40365616725 and Build 40365611052 both succeeded.
- [x] Verified public latest repo.json and SmartUndercutBot.zip on 2026-10-26.
      Installer and ZIP manifests plus the plugin DLL report 1.0.0.75/API 15; both
      DLLs at ZIP root; install/update URLs unchanged. ZIP 659,808 bytes; SHA-256
      matches GitHub's digest:
      B600C867F84E11C4EE448719AA4FD414985745F7A42C779FF0CC4505B028E83E.
      Ready through the Dalamud installer.

Native game operations have not been exercised in this session.

# Completed: v1.0.0.74 trustworthy live market reads after the 7.56 hotfix

User asked for a full review, bug fixes and better logic, then a GitHub upload.
Evidence comes from the saved session logs; no native game session was run here.

## What the logs show

- Since the 2026-09-17 game hotfix (Dalamud 15.0.3.5), 67-69% of shopping reads
  return "0 listings" (1.7% before), and no read exceeds 49 rows (50-100 were
  routine before). Zero reads land ~1.4 s after the row click, i.e. a declared
  count of 0 plus the tracker's 750 ms quiet rule; they occur at the same rate even
  60 s+ after the previous request, so this is not server throttling.
- Home-world reads now miss the cheapest rows: Popcorn "lowest 2,590" while the
  repricer saw a 2,188 competitor six minutes later (pre-patch the two agreed to
  the gil). The inflated anchor is how a trip bought 495 Popcorn at a 2,140 landed
  cost into a ~2,190 market.
- The tracker latches the first request id, drops pages from any other id, takes
  the last declared count (a 0 can overwrite N) and filters proxy rows by the ids
  it happened to keep. All of that is fragile against the changed packet flow.
- Every item is searched twice: the 6 s deadline starts before typing, the name
  search alone takes 4-5 s, so attempt 1 always expires just after the row click
  (626 retries in 959 reads on Sep 15, 295 in 621 on Sep 20).
- The repricer snapshot deduplicates value-equal records, so identical stacks from
  one retainer collapse into one row ("aggregated 2-3 listings"), understating the
  supply the depth-adjusted resale anchor walks past.

## Work checklist

- [x] Tracker: proxy rows are the source of truth; max of declared counts; rows
      from any request id in the generation; empty only after 2.5 s quiet; short
      page (0.4 s) / full page (1.5 s) / shortfall (3 s, flagged partial) windows;
      owed rows never read as empty; diagnostic `Describe()`. Even a met declared
      count settles 0.4 s, in case counts are per stream and a dearer stream lands
      first (advisor review).
- [x] Purchase service: drop the `Contains` filter from reads, attribute counts by
      SearchItemId before and after the native handler, one `MARKET READ` log line
      per loaded or abandoned read.
- [x] Controller: 15 s per attempt plus 10 s from the row click; empty boards leave
      home prices unknown (re-read by the pre-purchase refresh) and do not stamp
      24 h scout knowledge.
- [x] Repricer snapshot keeps every listing (`MarketListing.ListingId`); home price
      seeding requires competitor depth beyond half a day of demand.
- [x] Tests: 504 passed (tracker rewritten for the new rules; controller cases for
      the deadline grace, empty home/away boards and snapshot seeding). Clean
      Release rebuild: 0 warnings, 0 errors.
- [x] Commit 581cf12 pushed to origin/main with annotated v1.0.0.74.
      Release workflow 40360000584 and Build 40360000566 both succeeded.
- [x] Verified public latest repo.json and SmartUndercutBot.zip on 2026-10-26.
      Installer and ZIP manifests plus the plugin DLL report 1.0.0.74/API 15; both
      DLLs at ZIP root; install/update URLs unchanged. ZIP 658,479 bytes; SHA-256
      matches GitHub's digest:
      FDC244030A4B3AA49692BBB1277CC30C1EEF6C824011B894F968ECA253281B9F.
      Ready through the Dalamud installer.

## Validation boundary

The mechanism is inferred from session-log statistics and decompiled Dalamud /
ClientStructs handlers, not observed in game. The new per-read diagnostic line is
there so the first post-update session log confirms or refutes it.

# Completed: v1.0.0.73 remember productive markets and revisit them first

- [x] Record every world/item a trip actually bought from, with the price paid, the
      units taken, and which limit stopped buying (`BargainMemory`).
- [x] Distinguish "swept clean" from "we ran out". A bargain sweep also ends when the
      wallet empties, so `RefreshBargainOrder` now checks whether listings remain at
      our price: clean markets are forgotten, budget/space-bound ones are remembered
      with `OutOfGil`/`OutOfSpace`.
- [x] `ShoppingScoutPolicy.BuildRoute` takes revisit worlds that lead the circuit;
      the remainder keeps data-centre batching. `PrepareScoutRoute` rebuilds the
      cached route and resets the resume cursor when a new market leads it.
- [x] The remembered item is priced first on its own world (`RevisitItems`).
- [x] Persisted in `Configuration.RememberedBargains`, capped at 8, expired against
      `ScoutKnowledgeMaxAgeHours` (24 h default) by the controller's injected clock.
      `Normalize()` only drops malformed rows - ageing there used the wall clock and
      discarded valid entries under a shifted clock.
- [x] Tests: 486 passed (new `BargainMemoryPolicyTests`, `BargainRevisitTests`).
- [ ] Native validation still needed: the revisit ordering and memory are exercised
      only against the fake market. No in-game session has been run.

# Completed: v1.0.0.72 same-item batch purchasing

- [x] Reuse a valid same-item listing session after a confirmed purchase instead of
      resetting the search. `AdvanceOrder(reuseSession:)` skips `ResetListingRequest`
      and the 1,200 ms inter-search delay; `BeginCurrentOrder` keeps the loaded
      results because `MarketSearchSession.Request` is idempotent for the same item.
      Covers both consecutive same-item plan orders and bargain sweeps.
- [x] Exclude consumed listing ids BEFORE candidate selection. `TrySelectLiveListing`
      takes an excluded-listing-id set so a purchased row that stays visible cannot
      keep winning selection or the cheapest-listing fallback.
- [x] `MarketResponseTracker` latches completeness per request generation, records the
      real network observation time, and exposes `IsComplete`/`CompletedAt`/`IsReusable`.
      A purchased row disappearing can no longer make a finished response look partial;
      partial responses are still never treated as complete.
- [x] Every existing guard re-runs per stack via `PollListings` (gil, budget, tax, ROI,
      minimum profit, authorized ceiling, quality, stack size, coverage, capacity,
      reserves, preferred allowance, home-price freshness, purchase arming).
- [x] Bounded reuse: 90 s since observation and 25 stacks per response, then a full
      validated refresh. One refresh is allowed when reused rows no longer qualify.
- [x] Scouting remains comparison-only; batching is disabled while `stockHuntScanning`.
- [x] Tests: 474 passed (new `BatchPurchaseTests`, extended `MarketResponseTrackerTests`).
- [x] Released as v1.0.0.72.
- [ ] Native validation still needed: whether this client keeps `ItemSearchResult`
      visible and `SearchItemId` set after a purchase. If it does not, reuse simply
      declines and the old full-search path runs, so behaviour degrades to v1.0.0.71
      speed rather than breaking. No in-game session has been exercised.

# Completed: v1.0.0.71 profitable repricing and persistent wealth

- [x] Trace potion price floors and graph/portfolio resets.
- [x] Allow tracked stock to undercut whenever proceeds exceed paid cost after fees.
      Actual saved Strength rule (cost 3681, old minimum 5930) now permits 5306 ->
      4748 versus 4749 competitors; explicit purchased-stock minimum is opt-in.
- [x] Preserve per-character retainer estimates across bell passes, travel and restarts.
      Replace observed retainer rows; retain unvisited holdings and loaded wallet.
      Atomic JSON saves with backup recovery; loading never clears cached values.
- [x] Fix graph sampling/rendering and include eligible unlisted bag value.
      Preserve first sample, fixed time buckets, single-point rendering, actual-time
      x positions. Bag reserves/quality respected, saved home prices survive restart,
      paid-cost fallback labeled, unknown units excluded. Unsold value is not income.
- [x] Regression coverage: 459 tests passed. Final Release build: zero warnings/errors.
      Persistence tests require normal Windows permissions: sandbox denied File.Replace.
      Public remote checked: 1.0.0.71 unused; packaged manifest and DLL report .71/API15.
- [x] Commit 2331027 pushed to origin/main with annotated v1.0.0.71.
      Release workflow 34936371741 and Build 34936371797 both succeeded.
- [x] Verified public latest repo.json and SmartUndercutBot.zip on 2026-09-15.
      Installer and ZIP manifests, plus the plugin DLL, report 1.0.0.71/API15.
      Both required DLLs are at ZIP root. ZIP: 635,336 bytes; SHA-256 matches
      GitHub's published digest:
      118D4D796CB51C853C8E7EBFDACED874EB01BF037BCBC5CDFDBBF77A58593C01.
      Installer/install/update URLs unchanged; ready through Dalamud installer.
      Run one full retainer scan after updating to populate saved holdings.

Native game operations have not been exercised in this session.

# Completed: v1.0.0.70 shopping cadence fix

User reports almost 7M gil and open slots but no shopping. Latest local session
shows 36/60 occupied sale slots. v1.0.0.69's bag-stock hold can suppress trips
indefinitely; the older vacancy hold and purchase buffer can also block scouting.

- [x] Inspect scheduler, live configuration, tests and latest retainer log.
- [x] Allow normal shopping with vacancies; full shelves plus backup stock slow
      automatic hunts to at least hourly without suppressing them indefinitely.
- [x] Keep listing/undercutting first; allow preferred deals within existing
      demand, quality, fee, wallet and physical inventory limits.
- [x] Add 15 scheduling regressions and revise superseded hold expectations.
      Full stocked scouts visit away worlds even when purchase capacity is zero.
      Dashboard/docs updated. Release tests: 418 passed; solution build: zero
      warnings/errors using SDK 10.0.400, single-process MSBuild.
      Version 1.0.0.70 confirmed unused on origin; diff reviewed.
- [x] Commit 515dbb1 pushed to origin/main with annotated v1.0.0.70 tag.
      Release workflow 34738667855 and Build 34738666445 both succeeded.
- [x] Verified public latest repo.json and SmartUndercutBot.zip at 04:48 UTC
      2026-09-13. Installer/ZIP manifests and plugin assembly report 1.0.0.70,
      API 15; both DLLs present. ZIP 603,096 bytes; installer/install/update URLs
      unchanged. SHA-256 matches GitHub's published digest:
      3E11B89AB8B6A425411EDE3CAB54BAB9202CA312DD041C045DCEBE8128B65203.
      Ready to update through the in-game Dalamud installer.

Native game operations have not been exercised in this session.

# Completed: v1.0.0.69 bulk bargains, then five-minute undercuts

User reports leaving many cheap popcorn listings after only a few buys. Standing
AGENTS.md authorization covers validation and GitHub/Dalamud publication.

- [x] Inspect controller, planner and live session log. At 19:47 the planner chose
      eight x99 popcorn orders and rejected more for sale capacity; seven bought,
      one disappeared. At 21:32 the next basket also reached its budget limit.
- [x] Refresh and sweep affordable preferred fast-mover bargains at the selected
      price or better, beyond the small buffer and original order count. Preserve
      demand coverage, current home prices, ROI/tax, wallet and bag reserves.
- [x] Hold new shopping while relisting stock covers sales, including startup and
      live tours. User clarified only shop when low on stock with enough gil;
      default, migrated and Start stock automation checks now use five minutes.
- [x] Add 19 controller regressions, update explanations, pass Release build/tests:
      403 passed; solution build 0 warnings/errors with SDK 10.0.301.
      Preferred coverage defaults/migrates from 3 to 7 days; custom values kept.
- [x] Version 1.0.0.69, commit f75f7e2 pushed to origin/main with annotated tag.
      Release workflow 34668817044 and Build 34668816525 both succeeded.
- [x] Verified public latest repo.json and SmartUndercutBot.zip. Installer and ZIP
      manifests plus plugin assembly all report 1.0.0.69; API 15; both DLLs present.
      ZIP 602,127 bytes; install/update URLs unchanged. SHA-256:
      91B4EAD4EF049A99FC967295195867F11F661DB9D601773A2EE9F93DD18E9A80.
      Ready to update through the in-game Dalamud installer.

Native game operations have not been exercised in this session.

# Completed: v1.0.0.68 adaptive reinvestment

User reports ~4M idle gil while full retainers repeatedly list/reprice cheap
materia; wants stock clearing to stay first, then deal hunting when food/potions
are thin. Also requested surrounding logic improvements, build and publication.

- [x] Inspect scheduling, capacity, budgets and latest local session logs.
      The 2026-09-10 23:57 pass has 60/60 occupied slots, mostly materia.
      The flat 10-vacancy hold blocks shopping regardless of portfolio mix;
      the global 20% buffer cap also incorrectly limits preferred purchases.
- [x] Make shopping capacity and trip holds respond to preferred listed/bag stock.
- [x] Scope spare-stock budget/capacity limits to non-preferred purchases in both
      planning and live purchase checks; retain demand, fee and reserve guards.
- [x] Prevent long bag-listing passes from immediately taking another turn.
- [x] Review ROI consistency: retain volume/value ladder (10/14/20/35% net),
      verify a ~13% deal buys and receives the 10% resale floor. Do not weaken
      evidence, fee, coverage, personal reserve or travel reserve requirements.
- [x] Fix expired home quotes ending long circuits: retain scouting observations,
      refresh home anchors once before comparison when half their lifetime is
      used, then re-plan. Failed/empty/collapsed anchors cannot authorize buys.
- [x] Add 21 regressions, update dashboard explanations and logic documentation.
      Fix test logger concurrency to match production after a discovery-log race.
- [x] Release solution build: 0 warnings/errors; full suite: 384 passed.
      Use local SDK 10.0.301 with -m:1 -nr:false -p:UseSharedCompilation=false
      because the sandbox cannot use the normal multi-process MSBuild path.
      Version 1.0.0.68 confirmed unused on origin; diff reviewed.
- [x] Commit 8418ee9 pushed to origin/main with annotated tag v1.0.0.68.
- [x] Release workflow 34565623675 and Build 34565622494 both succeeded.
- [x] Verified 2026-09-11: unchanged public latest repo.json reports 1.0.0.68,
      API 15 and unchanged ZIP install/update URLs. ZIP is 597,403 bytes, contains
      both DLLs, and its manifest and plugin assembly both report 1.0.0.68.
      SHA-256: 5C15D10517BE0A741DC141A4A442B166CEF062F67E2CA5BEDE49F40ECE2201D6.
      Ready to update through the in-game Dalamud installer.

Native game operations have not been exercised in this session.

# Completed: v1.0.0.67 marginal-allocation economics release

Publishing requested by the user; AGENTS.md standing authorization applies.

- [x] Recover HEAD 47498d0 and inspect inherited implementation, tests and notes.
- [x] Marginal rescoring and bounded market-cap improvement implemented.
- [x] Adversarial regressions added (marginal allocation, sell-through observer).
- [x] Release solution build clean (0 warnings) and full suite green on SDK 10.0.302.
- [x] PROFIT_OPTIMIZATION_IMPLEMENTATION.md and PURCHASING_RESALE_LOGIC.md updated,
      with the 15M example reproduced from code by a test.
- [x] Version bumped 1.0.0.66 -> 1.0.0.67 (1.0.0.66 was never released; live was .65).
- [x] Pushed main (a3b9f0e) + annotated tag v1.0.0.67. Release workflow run
      34516051646 concluded success; published repo.json reports AssemblyVersion
      1.0.0.67 and SmartUndercutBot.zip resolves (591,917 bytes) from the installer
      URL. Verified 2026-09-10; ready to update in-game via the Dalamud installer.

Personal sell-through forecasting remains deferred: inventory differences are not
verified sales, and every confound biases the estimate toward buying more. The
estimator and its tests are retained but nothing calls them. Native game operations
have not been exercised.

## Superseded publication checklist from the earlier session

- [x] Read the requested implementation and existing audit; reviewed unfinished changes.
- [ ] Finish planner/controller/configuration integration, fee and inventory safeguards.
- [ ] Add economic regression tests and implementation documentation.
- [ ] Pass complete Release build and tests; review diff.
- [ ] Commit and push main and unused annotated v1.0.0.66 tag.
- [ ] Verify successful release workflow, public repo.json and ZIP.

Native game actions have not been exercised. Earlier entries below are historical.

# Current: v1.0.0.65 skip congested worlds, and tour one data center at a time

User report against v1.0.0.64: the circuit still seemed to reach only a couple of
servers per data center, "obviously sometimes a world can be congested, just skip
it if that's the case, otherwise visit every world to check prices". Then, once
coverage looked right: it makes "weird data center jumps rather than just do the
whole data center one at a time".

## What was actually wrong

Every travel failure was funnelled into `SkipStockHuntWorld`, which counts toward
`StopUnproductiveTour`. Two worlds in a row that could not be reached - exactly
what congestion looks like, and congestion clusters - ended the entire circuit,
however many worlds were left. Worse, that stop happened *before* the world index
advanced, so `PriorityNextWorld` still pointed at the world that had just failed:
the next trip resumed onto it, failed there again, and stalled at the same wall
for good. A refused visit also burned the full ten-minute travel deadline first.

The data center jumps were the wave interleave in `BuildRoute` (two stops per
data center, four waves). It was deliberate - a trip that ends early then still
compares deals region-wide - but a crossing every second world goes out through
character selection each time, and that is most of the trip's clock.

## Work checklist

- [x] New `SkipUnreachableWorld`: congestion, a full world, a refused visit and an
      excluded world skip the stop and carry on. They never count toward
      `StopUnproductiveTour`, which now only measures worlds that were *reached*
      and returned no completed item search.
- [x] Each unreachable world is queued once behind the rest of the circuit (in the
      saved route as well), so a world that was busy at 8pm is still priced later
      in the same circuit rather than waiting for the next one.
- [x] A guard against the other failure: `UnreachableWorldLimit` = 6 in a row means
      world travel itself is unavailable. In priority mode that still finishes
      through `FinishPriorityScouting`, so the trip buys what it did find.
- [x] Recognise a refused visit in about a minute - Lifestream idle, character
      loaded, still on the world we left - instead of waiting out the 600s travel
      deadline for every congested destination.
- [x] The cursor now advances past a failed world *before* the tour may stop, in
      both `SkipStockHuntWorld` and `FinishStockHuntWorld`. That is the stall fix.
- [x] `BuildRoute` groups the circuit by data center: the character's own first
      (no transfer), then the rest in cached-hint score order, worlds inside each
      ordered the same way. Three crossings per circuit instead of ~15.
- [x] Config migration 41 clears the saved route and cursor, because a stored
      route is only rebuilt when its set of worlds changes and would otherwise
      keep the old interleave for the rest of the circuit.
- [x] 301 Release tests pass; the API 15 plugin builds with 0 warnings, 0 errors.
- [ ] Commit and push v1.0.0.65, publish the annotated tag, wait for the release
      workflow, and verify public `repo.json` and `SmartUndercutBot.zip`.

## Trade-off accepted

Grouping by data center is what the user asked for and it buys back most of the
travel time, but a trip that ends early on bag space now compares deals from the
data centers it reached rather than a sample of all four. Ordering the away data
centers by hint score keeps the early stops on the worlds worth visiting.

## Validation boundary

No native game actions were exercised this session; congestion is simulated in
the fixtures (travel accepted, character never leaves) rather than observed.

# Completed: v1.0.0.64 sweep every world, and snipe the rare dyes

User report against v1.0.0.63: only a couple of Primal and Crystal worlds were
visited. Every server should be checked so a far-world deal can be sniped, and
Jet Black and Pure White dye should be searched because they occasionally list
far below the home price.

## What was actually wrong

`BuildRoute` was never the problem: its wave interleave already covers all 31
away worlds exactly once per circuit. `PriorityWorldsPerTrip` was 8, so a trip
stopped after two stops per data center and the saved cursor resumed there next
time. Four trips covered the region, which with the new trip holds could be a
very long time.

Both dyes were already configured, enabled and on the tour. They are low volume,
so the volume ordering and the rotation buried them: `MinimumWeeklyUnitsSold`
could also drop them from the hunt list entirely on a thin week.

## Work checklist

- [x] `PriorityWorldsPerTrip` 8 -> 31 and `PriorityMinutesPerTrip` 45 -> 180, so
      one circuit sweeps every away world. The trip still returns early when the
      bags or the wallet run out, and the cursor still resumes.
- [x] New `AlwaysScout` rule flag: priced on every world of the circuit and never
      dropped for a thin sales week. Unlike `PreferredStock` it says nothing about
      portfolio tiering or the spending cap.
- [x] Migration seeds it for the curated consumables and for Jet Black and Pure
      White dye, and turns their tour flag on.
- [x] `PriorityItemsPerWorld` 12 -> 14, because the block is now eight items.
- [x] Considered grouping the route by data center to save cross-region travel,
      and rejected it: a trip that ends early on bag space would then compare
      deals from only the data center it started in. The interleave is kept.
- [x] 298 Release tests pass; the API 15 plugin builds with 0 warnings, 0 errors.
- [x] Commit and push v1.0.0.64, publish the annotated tag, wait for both
      workflows, and verify public `repo.json` and `SmartUndercutBot.zip`.

## Validation boundary

A full 31-world circuit has not been run in game. The fake board answers far
slower per search than the live client, so the circuit test lowers the per-stop
width to finish inside the trip clock; live timing is ~1.5-4 minutes per world,
which fits 180 minutes with headroom but has not been observed end to end.

# Completed: v1.0.0.63 hold for a worthwhile trip, and fix the net worth graph

User direction while watching v1.0.0.62: diversification matters less now that
undercutting runs every 5-10 minutes, so do not take a trip for a couple of
slots. Wait until 10-20 slots open and there is real gil, then shop the busiest
lines across all data centers. Also: the net worth graph does not work.

## What the saved history actually shows

`wealth-history.json` alternated between real valuations and gil-only ones:
1,832,189 -> 4,217,559 -> 2,510,308 -> 6,869,448, with `ListedNet` exactly 0 on
the low points. A fill-only bag-listing pass never reads the existing listings,
but `ResetPortfolio` still marked it `isFullBellRun`, so it was recorded as a
complete valuation worth retainer gil alone. The graph drew a cliff to bare gil
and back on every bag pass.

## Work checklist

- [x] `ShoppingTripMinimumFreeSaleSlots` (default 10): below this the route stays
      home and keeps undercutting, which is what frees the slots. 0 disables.
- [x] `ShoppingTripMinimumGil` (default 1,000,000) on spendable gil, so a trip is
      not spent buying one cheap stack. 0 disables.
- [x] Both holds skip the periodic Universalis scan, because no trip can result
      from it; the capacity and income triggers still wake it when a hold lifts.
- [x] Half the non-preferred capacity on every world goes to the highest average
      volume lines; cached hints drop from half the stop to a quarter; the tail
      still rotates so quiet lines are not starved.
- [x] A fill-only pass is no longer a full-bell valuation, so the net worth graph
      stops sawtoothing, and the graph gained a Clear history button because an
      existing history keeps its bad points.
- [x] 295 Release tests pass; the API 15 plugin builds with 0 warnings, 0 errors.
- [x] Commit d3c642c pushed to main with annotated v1.0.0.63. Release Actions
      34389308832 and Build 34389302721 both succeeded. Public latest repo.json
      and ZIP verified at 1.0.0.63, API 15, both DLLs present, ZIP 548,144 bytes.

## Validation boundary

The holds and the scan skip are covered by controller tests; the graph fix is
covered by a fill-only pass assertion. No in-game circuit has been run on this
build, so the hold has not been observed live.

# Completed: v1.0.0.62 price food and potions on every world

User report against 1.0.0.61, watching a live circuit: the bot travelled to a
world and never checked food or potion prices.

## What the session log actually shows

`session-20260909-125235.log`, items priced per away world:

- Midgardsormr: 3 gemdraughts, popcorn, potage, then 2 materia.
- Gilgamesh: 1 gemdraught, popcorn, potage, then 5 materia.
- Lamia, Exodus, Malboro: no food or potions at all. 8 materia and dye lines
  each, home sales of 14-140 units/day against gemdraughts at 840-1000.
- Mateus: 1 gemdraught, then 7 materia and dye.

## Cause

`PrepareScoutRoute` rotated the scout window across the whole rule list:
`offset = i * (limit / 2) % stockHuntRules.Count`. With 52 rules and 8 items per
stop the window had walked past every gemdraught by the third world. The
preferred flag existed and the planner already ranked core stock first, but the
items were never priced, so no core candidate ever reached the planner.

## Work checklist

- [x] Reproduce from the live log: which items were priced on which world.
- [x] `ShoppingScoutPolicy.SelectWorldItems` reserves the preferred food and
      potion block on every world; only the secondary lines rotate.
- [x] Preferred stock leads the scan order, so a trip cut short by the clock or a
      bad board has still priced the food.
- [x] Preferred stock is never dropped from the hunt list for a thin sales week.
- [x] Preferred observations are always re-read, so no world is skipped as
      "already known" and every world in the circuit is visited.
- [x] Preferred stock is exempt from the bag-buffer gil cap, so gil can keep
      going into food and potions while the cap still restrains everything else.
- [x] `PriorityItemsPerWorld` 8 -> 12 with a migration, so the 6-item block does
      not squeeze out the rotation.
- [x] 289 Release tests pass; the API 15 plugin builds with 0 warnings, 0 errors.
- [x] Commit 2d264dc..b179b51 pushed to main with annotated v1.0.0.62. Release
      Actions 34388157409 and Build 34388152931 both succeeded.

## Validation boundary

Oceania was already excluded and needed no change: the 32-world route is North
America only, and `ProcurementTravelPolicy` strips the Oceania/Materia scope and
the five Oceanian worlds. Scan composition is covered by unit tests against the
real controller; no in-game circuit has been run on this build.

# Completed: v1.0.0.61 root cause and design notes

User report against v1.0.0.60: Item Search types each configured name, visibly
renders the exact **First Letter Match** row, retries three times, then advances
without ever opening the price/listings window. The laptop is not using a
coordinate path, so display resolution and UI scale are not direct inputs.

## Root cause established from the live client

The v1.0.0.60 diagnostics added for the previous report captured the decisive
state on every attempt in `session-20260908-222704.log` and
`session-20260908-223547.log`:

    agent rows 0, list rows 1, mode Normal

The visible row exists, but `ReadRows()` bounded the rendered list by the
transient `AgentItemSearch.ItemCount`. That makes the count `min(0, 1) = 0`, so
`ActivateRow()` is never called. Commit `d40e302` / v1.0.0.36 introduced this by
replacing the durable visible-page mapping (`ListingPageItemIds` and
`ListingPageItemCount`) with the transient `ItemBuffer` and `ItemCount`. The
v1.0.0.36 native path was not exercised in game, and the new v1.0.0.60 evidence
disproves that change's assumption. A laptop's different frame cadence can make
the transient buffer drain before the fixed 500 ms sample more consistently.

## Repair

- Reconcile the rendered rows through `ListingPageItemIds` first, bounded to the
  actual list count, and accept only the exact expected item id on an enabled,
  settled row. Use the transient buffer only if the durable mapping has no ids.
- If both native id sources are empty, permit only one fail-closed fallback: one
  rendered enabled row, normal mode, a settled search, and an exact full item-name
  query. Every later result, listing read, and purchase guard still independently
  requires the expected item id.
- Pass the expected id and name through both row reads so the identity is
  revalidated immediately before the native click.
- Treat row activation as dispatched rather than acknowledged. If neither the
  target proxy nor the results window acknowledges it within 1.2 seconds,
  revalidate and retry the click once inside the same search. Never click again
  after target acknowledgement.
- Expand the stall diagnostic with durable/transient counts and first ids, query,
  pending flags, and list interaction state.

# Completed: v1.0.0.61 open the market-search row the game rendered

## Work checklist

- [x] Read the v1.0.0.60 session and Dalamud logs and reproduce the zero-transient /
      one-rendered-row contradiction.
- [x] Trace the regression to `d40e302` / v1.0.0.36.
- [x] Add the durable row resolver, fail-closed singleton fallback, native adapter
      integration, and bounded activation acknowledgement retry.
- [x] Add regression and safety tests for durable/transient precedence, conflicting
      ids, disabled and unsettled rows, singleton guards, bounds, and dropped click.
- [x] 276 Release tests pass; the API 15 plugin builds with 0 warnings and errors.
- [x] Commit 2d264dc pushed to main with annotated v1.0.0.61. Release Actions
      34309714817 and Build 34309712068 both succeeded. Public latest repo.json
      and ZIP verified at 1.0.0.61, API 15, both DLLs present, ZIP 544,212 bytes.
      Installer URL unchanged.

## Validation boundary

The exact live failure is evidenced by the v1.0.0.60 game logs, and the corrected
native adapter compiles against the installed API 15 structs. This work session
has not exercised the new click in FFXIV, so native success must not be claimed
until the user runs the published build.

# Completed: v1.0.0.60 restore market-board search confidence

User report against 1.0.0.58: the market board opened the Gemdraught of Mind
search repeatedly and never showed the price listings.

## What the session log actually shows

`session-20260908-220912.log` and `dalamud.log` for 22:09-22:12:

- Repricing worked: 13 price updates submitted and server-verified across three
  retainers. Bag listing worked: 11 stacks listed.
- Shopping failed at the name search only. `MARKET SEARCH submitted 'Grade 4
  Gemdraught of Mind'` then `Waiting for search rows; no results are visible yet`
  for three attempts, then the same for Gemdraught of Dexterity, then the user
  stopped it.
- No exceptions. Only two hitches from this plugin all session, 161.9 ms and
  83.4 ms, neither during a search. Thread starvation is not the cause.
- `git diff --name-only v1.0.0.57..v1.0.0.58` does not include
  `MarketPurchaseService.cs`, `MarketSearchSession.cs`, `MarketResponseTracker.cs`
  or `RetainerListingService.cs`. The native search path is unchanged from .57.

So the evidence neither convicts nor clears .58. `ReadRows()` returns an empty
list for six different reasons and the log cannot distinguish them.

## Changes

1. **Name the cause.** `IMarketSearchUi.RowDiagnostics` reports which precondition
   is refusing - window not loaded/visible/ready, missing results list, agent
   unavailable, no result buffer, partial search still running, rows still being
   pushed - and otherwise the actual counts (agent rows, list rows, mode, filter,
   proxy item, awaiting-listings). The next stalled search names its own cause.
2. **Remove the new runtime surface.** `MarketDiscoveryEnabled` now defaults off
   and config version 37 disarms it on upgrade and retires its suggested rules.
   It was the only part of .58 that added behaviour outside the planner: it
   downloaded a 16,822-item region dataset on the first scan after every load.
   The portfolio objective is unaffected - it is pure planner logic.
3. **Make discovery safe for when it is switched back on.** The configured rule
   ids and region are snapshotted on the framework thread instead of being
   enumerated from the background task while the controller mutates them.
   `MarketDiscoveryPolicy` ranks numerically first and looks up at most 500 items
   in the game's data instead of all 16,822. `LookupItem` resolves the Excel sheet
   handle once.
4. **Stop the per-frame portfolio recomputation.** `PortfolioSummary` read the
   bags and priced every holding on every dashboard frame and every purchase tick.
   It is now cached for two seconds and invalidated after a confirmed purchase.

## Work checklist
- [x] Read the session and Dalamud logs; establish what is and is not evidenced.
- [x] Confirm the native search path is unchanged since .57.
- [x] Add row diagnostics to the stalled-search path.
- [x] Default discovery off, migrate 36 -> 37, retire discovered rules.
- [x] Fix the cross-thread config read and the 16,822 off-thread item lookups.
- [x] Cache the portfolio summary.
- [x] 260 tests pass; Release build 1.0.0.59 clean.
- [x] v1.0.0.59 published, but its Build run failed on a flaky test of mine:
      MarketDiscoveryService sets LastSuccessAt inside RefreshAsync, before the
      task completes, so a test that waited on it could race the next
      RefreshIfDue into the "already running" guard. Added IsRefreshing and
      waited on that; 12 consecutive Release runs of the discovery tests pass.
- [x] Build workflow now writes a TRX and uploads it even on failure, because
      the checks API reports only "exit code 1".
- [x] Commit 87d0189 pushed to main with annotated v1.0.0.60. Release Actions
      34307467926 and Build 34307465424 both succeeded. Public latest repo.json
      and ZIP verified at 1.0.0.60, API 15, both DLLs present, ZIP 541,078 bytes.
      Installer URL unchanged.

## What the user should do
Update to .59 and run one shopping pass. If the search still stalls, the log line
now says why, and that names the actual defect. Market discovery can be switched
back on afterwards under Shopping > Shopping limits.

## Validation boundary
No FFXIV client session was exercised by this work. The diagnostics and the
opt-in change are compile- and unit-tested only; whether they resolve the
in-game search stall is not established and must not be claimed.

# Completed: v1.0.0.58 portfolio-quality procurement

The economic objective changes from "fill as many retainer slots as possible" to
"maintain a high-quality trading portfolio first, then use remaining capacity for
secondary opportunities". An empty slot is better than a slot full of junk.

## Why the current code buys junk

- `ProcurementPlannerService.Allocate()` builds five candidate plans and then
  picks `OrderByDescending(x => x.Orders.Count)` first. Slot occupancy is the
  primary objective, so a cheap dye that fits one more slot beats a richer plan.
- `ProcurementController.Priority.TopUpEmptySaleSlots()` re-runs the whole plan at
  `ProcurementFillRoiPercent` (10%) over *every* buyable rule, so any dye or
  materia with a technically positive margin can occupy an empty slot.
- ROI and `MinimumProfitPerUnit` are the only quality gates. 300% ROI on a
  2,100-gil dye stack outranks nothing, because absolute value is never compared.

## Design

### 1. Portfolio tiers (`SmartUndercutBot.Core/Services/PortfolioPolicy.cs`)

`PortfolioTier` = `Core` | `Secondary` | `Opportunistic`.

- **Core**: `ProcurementRule.PreferredStock` is set. Seeded true for the six
  curated consumables (`ResaleStockPolicy.IsCuratedConsumable`,
  `UniversalisService.CreateFavoriteRules`) and settable by discovery for
  objectively high-value/high-volume food and medicine.
- **Secondary**: not pinned, but the live metrics show real trading stock -
  resale value per sale slot, sales velocity and turnover all clear the gates.
- **Opportunistic**: everything else (dyes, materia, one-off arbitrage).

`PortfolioGates` carries the thresholds. Only three come from configuration; the
secondary liquidity floors are documented constants so the settings screen does
not become a knob pile.

### 2. Metrics beyond ROI

Per candidate, all measured *per occupied sale slot*:

- `ExpectedResaleValue` = target sale price x quantity
- `ExpectedProfit` (already computed, after buyer fee and market tax)
- `SalesPerDay` from `SalesVelocityPolicy` (home-world units/day, HQ/NQ separate)
- `EstimatedDaysToSell` = quantity / salesPerDay, clamped to [0.25, 30] days so a
  one-unit listing cannot manufacture an absurd score and an unsold item is not
  treated as instant
- `ProfitVelocity` = expectedProfit / estimatedDaysToSell (gil per day of slot
  occupancy)

ROI stays as a safety/profitability guard, not the objective.

### 3. Lexicographic allocation

`Allocate` still generates several greedy fills (a single ordering cannot solve
the budget knapsack), but every ordering is tier-major, and the resulting plans
are compared lexicographically:

1. maximise core progress = `min(core slots selected, core deficit)`
2. opportunistic slots (existing + selected) must stay within the cap - enforced
   as a hard constraint while filling, and re-checked when comparing
3. maximise core+secondary profit velocity (high-quality opportunity value)
4. maximise total expected absolute profit
5. maximise slot occupancy
6. tie-break: fewer worlds, then lower cost

A cheap low-value item can therefore never win purely by filling one more slot.

### 4. Existing inventory counts

`StockExposure` gains a `Tier`. `ProcurementController.CollectOwnedStock()`
classifies listed retainer stacks and bag holdings with the same policy, so:

- already-listed curated consumables count toward the preferred target;
- already-listed dyes/materia (including the liquidation backlog) consume the
  opportunistic cap and stop further opportunistic buying;
- the denominator is `PortfolioCapacitySlots` (the configured target sale slot
  count), not just this run's free slots, so percentages describe the whole
  portfolio rather than one shopping trip.

### 5. Top-up pass

`TopUpEmptySaleSlots()` keeps the lower fill margin but runs with
`OpportunisticMaximumPercent = 0`, so it can only reach Core and genuinely
high-liquidity Secondary stock. `PollListings()` additionally refuses to buy an
opportunistic order flagged `IsFillOrder`, so the cheaper margin cannot be
reached through a stale plan.

### 6. Market intelligence vs purchase authorization

New Core abstractions keep cached statistics away from purchase decisions:

- `IMarketStatisticsProvider` - per-item aggregates (median price, units/day).
  `SaddlebagStatisticsProvider` implements it (optional, daily raw stats).
  `UniversalisAggregatedParser.ParseStatistics` produces the same shape from the
  aggregate endpoint, which `UniversalisService` reads for scout hints.
- `MarketDiscoveryService` - turns statistics into candidate rules, validated
  against local Lumina data (exists, tradable, HQ capability, food/medicine
  category), cached for `MarketDiscoveryCacheHours` (24h).
- `MarketPriceHint` - a deliberately separate type from
  `ProcurementMarketListing`. Cached/aggregated data can only produce hints, so
  it is structurally incapable of becoming a purchase candidate. Purchases still
  require a fresh live board read, live buyer tax, the home resale anchor inside
  `HomePriceMaxAgeMinutes`, and every existing guard.

Universalis: `GET /api/v2/aggregated/{scope}/{ids}` (100 ids per request) replaces
the `listings=100&entries=100` regional sweep used only for scout routing. The
home scan still uses the full endpoint because it needs real competing listings
and sale history. This removes requests and payload rather than adding retries.
Aggregate velocity is deliberately *not* merged into home demand: it is the whole
region's rate, and shopping priority is judged on home-world sales.

Saddlebag Exchange (`POST https://docs.saddlebagexchange.com/api/ffxivrawstats`,
verified 2026-09-08: returns `medianNQ/HQ`, `averageNQ/HQ`, `quantitySoldNQ/HQ`,
`mainCategory`, `subCategory`, `lastUpdateTimeUnix`, `itemName`, keyed by item id)
is optional discovery only. If it fails, curated rules and Universalis/live
systems continue unchanged. Live queries are never routed through it.

### 7. Configuration (version 35 -> 36)

- `PreferredPortfolioTargetPercent` = 75
- `OpportunisticPortfolioMaximumPercent` = 10
- `ProcurementMinimumProfitPerSaleSlot` = 2,500 (value gate, tiers 2 and 3)
- `MarketDiscoveryEnabled` = true
- `MarketDiscoveryCacheHours` = 24
- migration pins `PreferredStock` on existing curated consumable rules

### 8. Observability

`ProcurementPlan` carries a `PortfolioAllocationSummary` and per-item
`PortfolioDecision` rows, logged and shown compactly in the dashboard:

```
Caramel Popcorn  CORE  420 units/day  41,000 profit  52% ROI  0.24d  selected: core portfolio below target
Yellow Dye  OPPORTUNISTIC  340% ROI  2,100 profit  skipped: opportunistic cap reached
Preferred 41/45 target | Secondary 8 | Opportunistic 5/6 cap
```

## Work checklist
- [x] Core: portfolio policy, models, planner rewrite.
- [x] Plugin: configuration + migration, controller wiring, top-up rework.
- [x] Market intelligence: aggregated Universalis, optional Saddlebag discovery.
- [x] Observability: logs and compact dashboard summary.
- [x] 258 tests pass, including the ten required behaviours.
- [x] Release build 1.0.0.58 passes with zero warnings and errors.
- [x] Commit cfd52f6 pushed to main with annotated v1.0.0.58.
- [x] Release Actions 34305093661 and Build 34305091103 succeeded.
- [x] Downloaded public latest repo.json and update ZIP: installer, packaged
      manifest and plugin assembly all 1.0.0.58, API 15; both DLLs present.
      ZIP 538,800 bytes. Existing in-game installer URL is unchanged.

## Realistic planner review
A twelve-slot run with four curated consumables, one unpinned high-value tincture,
two dye lines and grade XII materia, on a 60-slot portfolio already holding two
core and two opportunistic slots, selects nine core stacks, two tinctures and one
dye: 19,763,100 gil spent for 8,206,641 expected profit. The 180-212% ROI dyes
lose to 37-53% ROI consumables, and total expected profit is higher than the old
slot-filling objective produced on the same board (7,455,699), because the slots
went to 400,000-gil flips instead of 25,000-gil ones.

The first draft used a 20,000 gil secondary value floor, which let a 40,000 gil
dye stack reach Secondary and take three slots. Curated stacks carry 1.2-4.4
million gil per slot, so the floor is 150,000: ordinary dyes stay opportunistic
while genuine medicine and grade XII materia still qualify.

## Validation boundary
Tests use simulated market/game services. No FFXIV client session is exercised by
this work; do not describe native purchase behaviour as tested. The Universalis
aggregate and Saddlebag raw-statistics response shapes were confirmed against the
live endpoints on 2026-09-08; the in-game purchase path was not exercised.

# Completed: v1.0.0.57 sales-per-day priority and cached-loop validation

The .55 recovery changes and .56 cached-price/top-up changes were committed by
another active workspace session while this task was running. Preserve them.
Latest user screenshots request actual sales/day as a higher shopping priority.

- [x] Confirm .54 native purchases, all-four-DC travel and Sky Blue repricing.
- [x] Confirm .55 contains this task's tested retainer recovery fixes.
- [x] Parse home-world HQ/NQ sales velocity and preserve it through data merges;
      use actual demand before category priority in scouting and purchase plans.
- [x] Show the sales/day number used in shopping comparisons and logs.
- [x] Correct Universalis statsWithin from 604800ms to 604800000ms (seven days).
- [x] Skip fully known worlds before travel; refresh repriced/sold offers during
      buying revisits, invalidate failed reads, and count reused home evidence.
- [x] Apply the fill margin through live tax checks and resale cost protection;
      reserve normal-plan fees and inventory, and allow fill buys only for actual
      uncovered retainer slots (not the spare bag buffer).
- [x] 236 tests pass, including repeated cached circuits, cache expiry, changed
      winners, quality-specific demand, live fill buying and stock changes.
- [x] Final 1.0.0.57 release build passes without warnings/errors; diff check clean.
- [x] Remote main matches f1ffee7; v1.0.0.57 is unused; increment version.
- [x] Commit 327027d pushed to main with annotated v1.0.0.57.
- [x] Release Actions 34159676341 and Build 34159676210 succeeded.
- [x] Downloaded public latest repo.json and update ZIP: installer, packaged
      manifest and plugin assembly all 1.0.0.57, API 15; both DLLs present.
      ZIP 480,303 bytes. Existing in-game installer URL is unchanged.

# Completed: v1.0.0.55 retainer handoff and automatic menu recovery

Screenshot: retainer recovery latched after a shopping return. Latest native log
session-20260907-100244 confirms successful cross-DC scouting, purchased items,
and Sky Blue Dye repricing. At 11:05:53 return-to-bell began a retainer pass;
11:06:04 selection timed out; 11:07:04 recovery halted. No unverified write was
logged for that failure. Exact addon state at the timeout was not recorded.

- [x] Inspect current source, screenshot, and native shopping/retainer log.
- [x] Wait for usable, settled retainer list after travel; retry missed selection.
- [x] Reopen a nearby bell during menu-only recovery; bounded attempts and
      increasing cooldowns, retaining manual stops and uncertain-write holds.
- [x] Report recovery accurately instead of implying an unknown purchase.
- [x] Regressions for dropped selections, closed bell recovery, long outages,
      disabled automation and unverified writes; build/test and publish.
- [x] Commit/main/tag push, Actions and public installer/ZIP verification.

# Completed: v1.0.0.54 faster scouting and compared purchases

Latest user steering: proceed as soon as real prices arrive; retry an unanswered
empty screen with backoff. Scout across data centers and compare normal deals;
buy immediately only for exceptional margins. Publish the finished update.

- [x] Inspect current game/session logs and saved rule priorities.
- [x] Normalize formatted/wrapped editor names; resolve unmapped rows from the
      actual returned item ID instead of requesting a guessed inventory-row ID.
- [x] Preserve .50-.53's now-working native response hooks; completed packet/row
      evidence is authoritative. Remove extra three-second waits and the quiet
      delay on complete non-empty responses; retain empty-response settling.
- [x] Short bounded retries on missing prices, with diagnostics and visible
      comparison/skip reasons; never treat a timeout as an empty market.
- [x] Preserve .50's migrated default priorities; North America cached shortlist,
      two worlds per DC per wave, 8 items per away world, persisted full circuit.
      Compare live offers after scouting, revisit normal winners at the observed
      price or better, buy exceptional 100%+ net ROI immediately. Keep all guards.
- [x] Fix inconsistent home quote lifetimes (24h reuse vs 30min buy rejection).
      Use one configurable 5-30 minute lifetime for reuse and purchase approval.
- [x] 209 tests pass: wrapped dye mapped and repriced, counted response speed,
      empty retries, 31-world circuit, short 51-item scouting, Crystal beating
      Aether, immediate exceptional deals, stale/changed prices, spending across
      both phases, automatic repeat trips and home quote expiry.
- [x] Final 1.0.0.54 build passed with zero warnings/errors; 209 tests pass.
- [x] Commit 750c62b pushed to main with annotated v1.0.0.54.
- [x] Release Actions 34135916011 and Build 34135916091 succeeded. Downloaded
      public latest installer and ZIP: installer/manifest/plugin DLL = 1.0.0.54,
      API 15, both DLLs present, ZIP 465,743 bytes. Installer URL unchanged.

Evidence: .49 log at 01:19 skips Sky Blue #13721 because it cannot map the editor.
Other long dye rows produce requests for the wrong provisional inventory item.
Shopping from 01:21 to 01:38 never completes one comparison, spending about 90s
per item. Saved buyable rules all have legacy TourPriority=5 / HuntOnTour=false.
Do not describe .49's native shopping run as successful.
The repository advanced through .53 while this task was active; those changes
were preserved. User now reports shopping working and asks for faster broader
scouting. This session has not exercised .54 in FFXIV. Installer URL unchanged.

# Completed: v1.0.0.49 reliable priority shopping

Standing authorization: implement, test, commit, push and publish (AGENTS.md).

Evidence: latest log accepts results 10-60 ms after row selection, before listings
arrive. Dark Brown Dye bought successfully; Metallic Red timed out twice with no
confirmation prompt. Packet submission is not server acceptance. Lifestream's
TaskMBShortcut hardcodes Ul'dah and our controller always invokes it.

- [x] Require a matching fresh server response and settled rows before buying.
- [x] Pace search, row selection and purchase; never retry unknown purchases.
- [x] Nearby boards/bells first; migrate default `/li mb` to Limsa; gateway IPC uses Limsa.
- [x] Home demand/prices first, then prioritized flips; buy live profitable deals
      during each visit with tax, demand, exposure, stock and spending checks.
- [x] Aether -> Primal -> Crystal -> Dynamis; periodic return/list/collect with
      saved progress so the next trip continues the route. No Oceania.
- [x] Price comparison log and clear Shopping/Home status.
- [x] 185 tests pass: delayed/empty/stale responses, immediate buys, full circuit,
      automatic repeat trips, checkpoints, stock budgets and Limsa gateway calls.
- [x] Release build passed; version bumped to unused 1.0.0.49.
- [x] Published main commit 44e0583 and annotated v1.0.0.49. Release workflow
      34090050056 and Build 34090049939 succeeded. Public latest repo.json,
      ZIP manifest and plugin assembly all verified at 1.0.0.49, API 15.
      ZIP: 439,757 bytes; plugin and Core DLLs present.
      https://github.com/Neycourt5/AutoUnderCut/releases/tag/v1.0.0.49

No native game actions have been exercised by this session. Use local .NET 10 SDK
as documented below. Historical plans follow; the .36 unchecked release entry is
obsolete: the repository has since published .48. See work_progress.md.

# Historical retainer automation and UI plan

## Active release: v1.0.0.36 market-search handoff
Screenshot shows an item typed while the wishlist remains visible. Local Dalamud
log confirms search timeouts on Behemoth before any purchase (20:06-20:07).
- [x] Prepare normal search mode and focus; wait 400 ms, then drive editable
  text through clear/change, set/change and Enter callbacks. Do not mirror cached
  search strings or call RunSearch directly.
- [x] Read name-search matches from ItemBuffer/ItemCount (not category-page IDs),
  wait for the exact enabled row, dispatch one click, and accept
  only that item's fresh listing response after our selection.
- [x] Show the current search stage in Home and information-level game logs.
- [x] 146 tests pass and Release build has no warnings/errors. Existing purchase
  verification is preserved; no unverified write is retried.
- [ ] Publish v1.0.0.36 and verify the actual public installer JSON and ZIP.

Native calls have not been exercised in game. Existing local game log lines prove
that .35 timed out before buying; the new state-machine tests simulate UI responses.
Resume point: implementation is committed only after validation, then tag/push
and record actual artifact verification here and in work_progress.md.

## Active release: v1.0.0.35 comfortable bag stock
User wants a comfortable bag reserve and says the 932-stack count is wrong.
- [x] Exclude sale-only backlog from trading buffer capacity and acquisition cost.
- [x] Default to comfortable stock: 20% of checked sale capacity (5-20 sale stacks),
  so 60 retainer slots target 12 spares; cap each item's bag target at 1-3 stacks.
- [x] Permit spare replacements beside already-full listed item exposure while
  keeping total-quantity sales-volume limits, ROI, budget and bag space checks.
- [x] Keep periodic searches running when stocked, without repeated immediate scans.
- [x] Distinguish physical bag slots, units, personal reserves and planned sale lots.
- [x] 136 tests pass, including the 932-sale-lot regression, automatic trip/return,
  reserve buying beside full listings, periodic scouting, and config migration.
- [x] Published v1.0.0.35 from 3a5b473. Release 34070840381 and build
  34070840362 succeeded. Public installer JSON, ZIP manifest and DLL all verified
  at 1.0.0.35, API 15, both required DLLs present (ZIP 382,179 bytes).
  https://github.com/Neycourt5/AutoUnderCut/releases/tag/v1.0.0.35

No in-game bag contents or native actions were directly read/exercised here.
The screenshot's count was theoretical sale lots and included sell-off stock;
regression fixtures demonstrate the corrected distinction, not actual bag contents.

## Current release: v1.0.0.34 continuous-loop fixes
- [x] Count existing resale bags plus pending purchases without counting them twice.
- [x] Limit buffer acquisition cost to 20% of available capital when sale slots are
  covered; preserve wallet reinvestment for vacancies and wake when income arrives.
- [x] Preserve full check deadlines across bag refills; recover safe menu failures.
- [x] Fix the reported empty-retainer false stop: read sorted RetainerManager records
  and availability, wait up to 30 seconds for data, then use a timed retry.
- [x] Show actual spending mode, bag stock, capacity and waiting reasons on Home.
- [x] Exclude Oceania from saved scopes, plans, guided routes and live shopping travel.
- [x] Run 125 regression tests, including actual retainer-controller tests with a
  simulated three-day repeat run, and build Release with 0 warnings / errors.
- [x] Published v1.0.0.34 from f0c49f6. Release workflow 34069792116 succeeded.
  Downloaded the public latest installer JSON and update ZIP: installer, ZIP
  manifest and plugin DLL all report 1.0.0.34, API 15, with both DLLs included.
  Release: https://github.com/Neycourt5/AutoUnderCut/releases/tag/v1.0.0.34

Native game operations still require an in-game smoke test. Unknown purchase or
listing outcomes and explicit Stop stay stopped. The screenshot proves the old
UI reported zero available retainers despite visible active rows; it does not
verify native behavior of the new adapter. RetainerManager fields were checked
against upstream FFXIVClientStructs and the installed Dalamud 15 build.

The sections below are historical implementation notes; current behavior is
recorded above and in the newest entry in `work_progress.md`.

## Active update: reinvestment, diversification, and bag awareness
User requests: use available gil for profitable purchases (starting from 0), avoid
overbuying when retainers are saturated, diversify into fast-selling dyes, scan
bags, and publish the update for in-game installation.

- [x] Add wallet-based reinvestment with optional cap and visible travel reserve;
  wait at 0 gil and recheck when income arrives.
- [x] Count owned listings and resale bag stock before planning purchases; apply
  per-item exposure limits across trips and observed sales-volume limits.
- [x] Improve budget allocation for small wallets and limited sale slots.
- [x] Dyes and materia are sell-only, not stock to buy (user revised this: they
  carry no dye or materia inventory and want existing holdings cleared).
- [x] Scan bag inventory, show stock, and use eligible configured stock before
  shopping without listing unrelated equipment or other unconfigured items.
- [x] Update UI/docs, add regression tests, build, and publish next version.

### Wiring completed this session
The previous session defined the settings and planner inputs but never connected
them; `ResaleStockPolicy.SpendableGil` and `ProcurementWeeklySalesSharePercent`
were dead code and `OwnedStock` was never passed. Now:
- `SpendableGil()` replaces the fixed `Math.Min(budget, gil)` in both planners, the
  live-tour capacity guard, and the per-purchase budget check.
- `CollectOwnedStock()` feeds listed retainer stacks plus bag holdings to the
  planner so per-item exposure spans trips.
- The weekly-sales share always permits one full target stack. Without that floor a
  20-per-week minimum and a 25% share can never admit a 99-stack, so the planner
  would have bought nothing at all.
- `ProcurementRule.LiquidateOnly` marks sell-only stock. Dyes and materia are
  seeded with it, are listed from bags with no reserve, and are excluded from every
  purchase plan. Config migrates to version 19 and re-seeds both.

- Running dry mid-route abandons the trip and returns to the home bell, where the
  repeating retainer pass collects sale proceeds. Start already sets RepeatBellRuns
  and AutomaticallyCollectRetainerGil, so the zero-gil cycle closes on its own.

### v1.0.0.31 - Universalis 504 and the sell-off list
Reported in game: the scan sat on "504 (Gateway Timeout)" and nothing was queued to
list. Root cause was this session's own dye/materia seeding - every sell-only rule
was still being sent to the buy scan, turning a five-item request into hundreds of
ids across two scopes. Bag listing prices through the same service, so it failed too
and left "0 stacks queued to list".
- Sell-only rules are excluded from the deal scan.
- Universalis retries 504/502/429/timeouts three times with backoff, keeps partial
  results, and fails only if no batch answered. Concurrency 3 -> 2, timeout 30s ->
  20s per try, scan deadline 90s -> 150s.
- Ethers joined dyes and materia; per-item sell cap 2 -> 5 slots. Curated
  consumables can never be swept into the sell-off list. Config version 20 re-seeds.
- The all-world tour now covers every buyable rule and both qualities, not just
  HQ-required ones, so normal-quality food and potions are included.

### v1.0.0.32 - buy high quality only
User: "only HQ items sell tbh". The previous version had broadened the all-world
tour to both qualities, which was wrong for this account. Added
`BuyHighQualityOnly` (default on, config version 21) rather than hardcoding it:
- The planner yields no normal-quality candidates, and an item with no HQ form
  produces nothing at all, so it is skipped instead of stocked unsellably.
- The tour does not visit worlds for items it would not buy, and reads only HQ rows.
- Owned-stock exposure and the low-stock threshold count HQ only, so an NQ pile
  never suppresses restocking of the HQ form.
- Selling is untouched: dyes, materia and ethers are normal quality and are still
  listed from the bags.

### v1.0.0.33 - one button, bag buffer, buyable dyes
See `work_progress.md` for the full trail. Shopping was always part of Start; it was
idle only because retainers were full, and the UI never said so. Added the loop
readout, the bag buffer, and buyable high-volume dyes, and corrected the HQ-only
rule so it no longer excludes categories that have no HQ form.

### Deferred (user: low priority, do not break anything)
- Quieter travel destinations. Only the safe half is in: the summoning-bell leg now
  has its own optional Lifestream command, defaulting to empty, which reuses the
  market-board command and so changes nothing. Choosing older-expansion cities or
  ranking market boards by how busy they are is not implemented.

No running FFXIV inventory has been inspected by this session. Bag scanning will
run through the plugin's game adapter; do not claim actual bag contents were read
from the workspace.

## Goal
Make the everyday workflow easy to understand: check every retainer, refill empty
sale slots from eligible bag stock, travel to buy profitable stock when needed,
return home and list purchases, then repeat as items sell.

## Approach
- Preserve the existing game adapters, live purchase validation, cost floors,
  inventory reserves, and unknown-outcome stops.
- Add an explicit Keep retainers stocked mode that coordinates the existing
  controllers and enables the settings needed for the complete loop.
- Put Start, Stop, current activity, next action, capacity, and spending limits on
  a simple home screen; retain detailed controls under clearly named tabs.
- Prefer the existing Universalis plan plus live purchase validation for regular
  restocking. Keep the slow all-world live hunt and guided route as manual tools.
- Do not promise full retainers when no qualifying profitable stock is available.

## Work checklist
- [x] Inspect repository, UI entry points, controller scheduling, and test setup.
- [x] Trace refill/purchase handoffs and fix capacity or scheduling gaps.
- [x] Implement coordinated stock mode, explicit restart, and shared stop.
- [x] Simplify dashboard and explain prerequisites / blocked states.
- [x] Add regression coverage for continuous restocking and stop behavior.
- [x] Run tests and plugin build; inspect final diff.
- [x] Update README and this file with results and remaining limitations.

## Initial findings / resume notes
- Working tree was clean at start. No AGENTS.md found in the repository.
- Plugin.cs wires AutomationController, BagListingController, and
  ProcurementController via IsStartBlocked callbacks.
- Existing controls require separate arming for writes, purchases, listing,
  repeated bell runs, and automatic procurement. There is no unified start.
- Procurement can use a six-hour live-hunt cooldown instead of regular scans.
- Emergency stop suspends procurement and bag listing; a unified restart must
  explicitly resume those controllers without bypassing purchase verification.
- Bag listing retries every five minutes; retainer passes supply free slots.
- `dotnet --version` reports no SDK installed. Resolve build tooling if possible;
  do not report tests or live game validation as passed without evidence.

## Implementation checkpoint
- Added StockAutomationController: unified Start arms the required controls,
  resumes shopping and bag schedulers, and starts a full retainer check. Stop
  disarms all recurring work and active writes, then stops each controller.
- Added `/sub start`; `/sub stop` now uses the shared stop.
- Reorganized dashboard into Home, Stock, Shopping, Earnings, Advanced. Start /
  Stop stay visible. Home explains activity, capacity, cadence, and per-trip
  spending. Settings save automatically; detailed controls remain available.
- Retainer safety stops stay latched across window close/reopen. Bag fills react
  to increased empty-slot counts. Purchases require confirmed unreserved sale
  capacity and bag space.
- Regular deal planning now fetches home-world sales and competing listings in
  addition to the buying scope. Home competition caps the resale estimate and
  the player's own retainers are excluded.
- Failed home journeys retry returning home on the procurement interval.
  Uncertain purchase submissions and lost verification state stay stopped.
- 88 tests currently pass, including two restock cycles, sold-slot triggers,
  shared start/stop, home recovery, uncertain purchases, and local resale pricing.
- Final Release solution build passed against installed Dalamud 15 with zero
  warnings and errors. `git diff --check` passed. README includes the new workflow,
  per-trip budget behavior, recovery behavior, and validation limits.

## Build tooling
Use `%USERPROFILE%/.dotnet/dotnet.exe` (SDK 10.0.301), not the PATH dotnet.
Set DOTNET_CLI_HOME to `$env:TEMP/AutoUnderCut-dotnet-home`. NuGet restore was
completed with approved network access. Tests can now run with `--no-restore`.
Use `-p:UseSharedCompilation=false` to avoid sandbox compiler-server pipe access.

## Final handoff
Implementation and local validation are complete. The plugin build is at
`src/SmartUndercutBot/bin/x64/Release/SmartUndercutBot.dll` with its companion
`SmartUndercutBot.Core.dll`. Tests use simulated game services; visual UI behavior and native game
operations have not been exercised in FFXIV.

## GitHub publication (user requested)
- Standing instruction recorded in AGENTS.md: publish completed plugin updates
  so the user can update in game.
- Published v1.0.0.29 from commit 2c5082e on main; v1.0.0.28 was the previous release.
- Added release workflow checks to reject failed tests/builds and mismatched tags.
- [x] Validate versioned build and manifest, commit, and push main + release tag.
- [x] Confirm GitHub Actions success and the public installer manifest / ZIP.
- GitHub Build run 34054881383 and release run 34054881342 both succeeded.
- Downloaded the public latest installer manifest and its update ZIP. Confirmed
  installer version, ZIP manifest version, and DLL assembly version all equal
  1.0.0.29, with Dalamud API 15 and both required DLLs at the ZIP root.
- Release: https://github.com/Neycourt5/AutoUnderCut/releases/tag/v1.0.0.29

For an in-game smoke test: open the bell with Lifestream and vnavmesh ready, review
the per-trip budget and item rules, start the stock loop, observe a bag refill and
one purchase/return/list cycle, then verify that Stop prevents a later restart.
Confirm the next scheduled retainer check discovers sold slots. No profitable
deals, insufficient inventory space, and unknown purchase/listing outcomes should
remain visible instead of forcing a purchase or retrying an uncertain write.

## Validation boundary
Controller regression tests can simulate route completion and failures. Actual
FFXIV UI callbacks, travel plugins, and listing writes need an in-game smoke test.
No in-game session has been verified in this workspace.
