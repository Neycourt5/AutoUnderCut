using System.Text.Json;
using SmartUndercutBot.Core.Models;
using SmartUndercutBot.Core.Services;
using Xunit;

namespace SmartUndercutBot.Core.Tests;

public sealed class TradeLedgerTests
{
    private const uint Potion = 44162, Food = 44178;
    private const ulong RetainerA = 11, RetainerB = 12, RetainerC = 13;
    private const uint Limsa = 1, Kugane = 7;
    private static readonly DateTimeOffset Start = new(2026, 9, 14, 12, 0, 0, TimeSpan.Zero);

    private static TradeLedger Books(TradeLedgerData? data = null) => new(data, TimeZoneInfo.Utc);

    private static TrackedListing Listing(short slot, uint item = Potion, uint quantity = 99, uint price = 4_000, bool hq = true) =>
        new() { Slot = slot, ItemId = item, ItemName = $"Item {item}", IsHighQuality = hq, Quantity = quantity, UnitPrice = price };

    private static Dictionary<(uint, bool), HeldStock> Held(params (uint Item, long Units)[] stock) =>
        stock.ToDictionary(x => (x.Item, true), x => new HeldStock($"Item {x.Item}", x.Units));

    private static RetainerSale Message(DateTimeOffset at, uint quantity, ulong gil, uint town = Limsa, uint item = Potion) =>
        new(at, item, true, quantity, gil, town, $"Item {item}");

    [Fact]
    public void SellerFeeIsAWholePercentOfTheGrossRoundedDown()
    {
        Assert.Equal(192_060UL, SaleReconciler.Proceeds(2_000, 99, 3));
        // 5% of 99 gil is 4.95: the game takes 4.
        Assert.Equal(95UL, SaleReconciler.Proceeds(99, 1, 5));
        Assert.Equal(3m, SaleReconciler.FeeFor(2_000, 99, 192_060));
        // A cheap single unit pays the same at several rates, so it proves none.
        Assert.Null(SaleReconciler.FeeFor(10, 1, 10));
        Assert.Null(SaleReconciler.FeeFor(2_000, 99, 192_061));
    }

    [Fact]
    public void ProfitIsProceedsMinusWhatThoseUnitsCostOldestFirst()
    {
        var books = Books();
        books.RecordPurchase(Start, Potion, "Potion", true, 99, 99_000, "Leviathan");
        books.RecordPurchase(Start.AddHours(1), Potion, "Potion", true, 99, 198_000, "Ultros");

        var first = books.RecordSaleMessage(Message(Start.AddHours(2), 99, 300_000))!;
        var second = books.RecordSaleMessage(Message(Start.AddHours(3), 50, 150_000))!;

        Assert.Equal(201_000, first.Profit);
        Assert.Equal(150_000 - 100_000, second.Profit);
        var today = books.Totals(Start.AddHours(4), 1);
        Assert.Equal(450_000UL, today.Revenue);
        Assert.Equal(297_000UL, today.Spent);
        Assert.Equal(251_000, today.Profit);
        var left = Assert.Single(books.Positions());
        Assert.Equal(49UL, left.Units);
        Assert.Equal(98_000UL, left.Cost);
    }

    [Fact]
    public void StacksRepricedAfterACutOffVisitAreNotBookedTwiceWhenTheirSumStaysTheSame()
    {
        // Seen at 4,005 and 4,001, then set to 4,003 each just before the visit broke off. The
        // retainer's gil fits the old prices as well as the new ones; the messages do not.
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0, price: 4_005), Listing(1, price: 4_001)], Start, newVisit: true);
        var each = SaleReconciler.Proceeds(4_003, 99, 5);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, each));
        books.RecordSaleMessage(Message(Start.AddHours(1).AddSeconds(5), 99, each));

        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)(2 * each), [], Start.AddHours(2), newVisit: true);

        Assert.Equal((0, 2), (found.NewSales.Count, found.ConfirmedMessages));
        var totals = books.Totals(Start.AddHours(3), 1);
        Assert.Equal((2, 2 * each), (totals.Sales, totals.Revenue));
    }

    [Fact]
    public void StockOfUnknownCostIsIncomeButNeverProfit()
    {
        var books = Books();
        books.Reconcile(Held((Potion, 30)), Start);
        books.RecordPurchase(Start, Potion, "Potion", true, 70, 70_000, "Leviathan");

        // 30 units nobody knows the cost of go first, then 69 that were bought.
        var sale = books.RecordSaleMessage(Message(Start.AddHours(1), 99, 198_000))!;

        Assert.Equal(69u, sale.CostedUnits);
        Assert.Equal(69_000UL, sale.Cost);
        Assert.Equal(138_000UL, sale.CostedRevenue);
        var totals = books.Totals(Start.AddHours(1), 1);
        Assert.Equal(60_000UL, totals.UncostedRevenue);
        Assert.Equal(69_000, totals.Profit);
    }

    [Fact]
    public void TheBooksOpenWithTheAverageCostSavedEarlier()
    {
        var books = Books();
        books.Reconcile(Held((Potion, 120), (Food, 40)), Start, new Dictionary<uint, (uint, uint)> { [Potion] = (1_000, 100) });

        var potion = books.Positions().Single(x => x.ItemId == Potion);
        Assert.Equal(120UL, potion.Units);
        Assert.Equal(100UL, potion.CostedUnits);
        Assert.Equal(1_000m, potion.UnitCost);
        Assert.Null(books.Positions().Single(x => x.ItemId == Food).UnitCost);
        // Nothing was bought or earned by opening the books.
        Assert.Equal(0UL, books.Totals(Start, 1).Spent);
    }

    [Fact]
    public void StockIsWrittenOffOnlyWhenTwoCountsAgreeItIsGone()
    {
        var books = Books();
        books.Reconcile(Held(), Start);
        books.RecordPurchase(Start, Potion, "Potion", true, 100, 100_000, "Leviathan");

        // A count taken while a sale was in flight looks 99 short once.
        Assert.Equal(0, books.Reconcile(Held((Potion, 1)), Start.AddMinutes(2)));
        Assert.Equal(0, books.Reconcile(Held((Potion, 100)), Start.AddMinutes(4)));
        Assert.Equal(100UL, books.Positions().Single().Units);

        books.Reconcile(Held((Potion, 60)), Start.AddMinutes(6));
        Assert.Equal(40, books.Reconcile(Held((Potion, 60)), Start.AddMinutes(8)));

        var totals = books.Totals(Start, 1);
        Assert.Equal(40UL, totals.UnitsGone);
        Assert.Equal(40_000UL, totals.CostGone);
        // Shown on its own line, not hidden inside profit.
        Assert.Equal(0, totals.Profit);
        Assert.Equal(60UL, books.Positions().Single().Units);
    }

    [Fact]
    public void ASaleMadeWhileTheGameWasClosedIsProvenByTheRetainersGil()
    {
        var books = Books();
        books.RecordPurchase(Start, Potion, "Potion", true, 198, 198 * 3_000, "Leviathan");
        books.ObserveRetainer(RetainerA, Limsa, 0, [], Start, true);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1), Listing(2, Food, 50, 2_100)], Start.AddMinutes(1), false);

        var next = Start.AddHours(10);
        var proceeds = SaleReconciler.Proceeds(4_000, 99, 3);
        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)proceeds, [Listing(1), Listing(2, Food, 50, 2_100)], next, true);

        var sale = Assert.Single(found.NewSales);
        Assert.Equal(SaleEvidence.RetainerGil, sale.Evidence);
        Assert.Equal(proceeds, sale.GilAfterFees);
        Assert.Equal((long)proceeds - 99 * 3_000, sale.Profit);
        Assert.Equal(3m, found.FeePercent);
        Assert.Equal(3m, books.SellerFee(RetainerA, next));
        // It sold somewhere in those ten hours: the middle is the fair guess.
        Assert.InRange(sale.DaysListed!.Value, 4.9m / 24, 5.1m / 24);
    }

    [Fact]
    public void ASaleSeenBothAsMessageAndAsGilIsBookedOnce()
    {
        var books = Books();
        var proceeds = SaleReconciler.Proceeds(4_000, 99, 5);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1)], Start, true);

        Assert.NotNull(books.RecordSaleMessage(Message(Start.AddMinutes(5), 99, proceeds)));
        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)proceeds, [Listing(1)], Start.AddMinutes(10), true);
        Assert.Empty(found.NewSales);
        Assert.Equal(1, found.ConfirmedMessages);

        // The other way round: the retainer is seen first, the message arrives late.
        found = books.ObserveRetainer(RetainerA, Limsa, (uint)proceeds * 2, [], Start.AddMinutes(12), true);
        Assert.Single(found.NewSales);
        Assert.Null(books.RecordSaleMessage(Message(Start.AddMinutes(12).AddSeconds(2), 99, proceeds)));

        Assert.Equal(2, books.Totals(Start, 1).Sales);
        Assert.Equal(0UL, books.Totals(Start, 1).UnexplainedIncome);
    }

    [Fact]
    public void TwoIdenticalStacksSoldAtOnceAreTwoSalesEvenIfOneMessageWasLost()
    {
        var books = Books();
        var proceeds = SaleReconciler.Proceeds(4_000, 99, 3);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1)], Start, true);

        books.RecordSaleMessage(Message(Start.AddMinutes(1), 99, proceeds));
        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)proceeds * 2, [], Start.AddMinutes(5), true);

        Assert.Equal(1, found.ConfirmedMessages);
        Assert.Single(found.NewSales);
        Assert.Equal(proceeds * 2, books.Totals(Start, 1).Revenue);
    }

    [Fact]
    public void GilThatArrivesOneCheckLaterStillProvesTheSale()
    {
        var books = Books();
        var proceeds = SaleReconciler.Proceeds(4_000, 99, 0);
        books.ObserveRetainer(RetainerA, Kugane, 5_000, [Listing(0)], Start, true);

        Assert.Empty(books.ObserveRetainer(RetainerA, Kugane, 5_000, [], Start.AddMinutes(3), true).NewSales);
        var found = books.ObserveRetainer(RetainerA, Kugane, 5_000 + (uint)proceeds, [], Start.AddMinutes(6), true);

        Assert.Single(found.NewSales);
        Assert.Equal(0m, books.SellerFee(RetainerA, Start.AddMinutes(6)));
    }

    [Fact]
    public void AWithdrawnListingIsNotASaleAndUnprovenGilIsReportedAsSuch()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1, Food, 50, 2_000)], Start, true);

        // The user took one stack back and dropped some of their own gil in.
        RetainerFindings found = RetainerFindings.Nothing;
        for (var i = 1; i <= 3; i++)
            found = books.ObserveRetainer(RetainerA, Limsa, 12_345, [Listing(1, Food, 50, 2_000)], Start.AddMinutes(i * 3), true);

        Assert.Equal(12_345UL, found.UnexplainedGil);
        Assert.Equal(1, found.Withdrawn);
        var totals = books.Totals(Start, 1);
        Assert.Equal(0, totals.Sales);
        Assert.Equal(12_345UL, totals.UnexplainedIncome);
        // Written off once, then the slate is clean.
        Assert.Equal(0UL, books.ObserveRetainer(RetainerA, Limsa, 12_345, [Listing(1, Food, 50, 2_000)], Start.AddHours(1), true).UnexplainedGil);
    }

    [Fact]
    public void CollectingGilDoesNotLookLikeLosingIt()
    {
        var books = Books();
        var proceeds = SaleReconciler.Proceeds(4_000, 99, 3);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1)], Start, true);
        books.ObserveRetainer(RetainerA, Limsa, (uint)proceeds, [Listing(1)], Start.AddMinutes(5), true);
        books.RecordCollected(RetainerA, (uint)proceeds, Start.AddMinutes(6));

        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)proceeds, [], Start.AddMinutes(10), true);

        Assert.Single(found.NewSales);
        Assert.Equal(proceeds, books.Totals(Start, 1).Collected);
        Assert.Equal(proceeds * 2, books.Totals(Start, 1).Revenue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnotherRetainersSaleIsNotTakenForThisOnes(bool soldToo)
    {
        // Both sell the same line a gil apart. The second one's sale was announced. The first
        // one's stack sold while the game was closed, or was taken down by the player.
        var books = Books();
        ulong first = SaleReconciler.Proceeds(4_000, 99, 5), second = SaleReconciler.Proceeds(4_001, 99, 5);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0, price: 4_000)], Start, true);
        books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0, price: 4_001)], Start, true);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, second));

        books.ObserveRetainer(RetainerA, Limsa, soldToo ? (uint)first : 0, [], Start.AddHours(2), true);
        books.ObserveRetainer(RetainerB, Limsa, (uint)second, [], Start.AddHours(3), true);

        var totals = books.Totals(Start.AddHours(4), 1);
        Assert.Equal(soldToo ? 2 : 1, totals.Sales);
        Assert.Equal(second + (soldToo ? first : 0), totals.Revenue);
        Assert.Equal(0UL, totals.UnexplainedIncome);
    }

    [Fact]
    public void ARetainersOwnMessageIsUsedBeforeOneThatSeveralCouldHaveCaused()
    {
        // Three sell the same line at the same price, two of them in one city. The first sale
        // could be either's of those two, the second only the third retainer's.
        var books = Books();
        var paid = SaleReconciler.Proceeds(4_000, 99, 3);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerC, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerB, Kugane, 0, [Listing(0)], Start, true);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, paid));
        books.RecordSaleMessage(Message(Start.AddHours(2), 99, paid, Kugane));

        books.ObserveRetainer(RetainerB, Kugane, (uint)paid, [], Start.AddHours(3), true);
        books.ObserveRetainer(RetainerA, Limsa, (uint)paid, [], Start.AddHours(3), true);

        Assert.Equal(2, books.Totals(Start.AddHours(3), 1).Sales);
        Assert.Empty(books.ToData().OpenMessages);
    }

    [Fact]
    public void ASaleNobodyAnnouncedDoesNotUseUpAMessageFromAnotherCity()
    {
        var books = Books();
        var paid = SaleReconciler.Proceeds(4_000, 99, 3);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerC, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerB, Kugane, 0, [Listing(0)], Start, true);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, paid));

        // This one sold while the game was closed.
        var unannounced = books.ObserveRetainer(RetainerB, Kugane, (uint)paid, [], Start.AddHours(3), true);
        // The announced one, with gil on top that only the message can tell from the sale.
        var announced = books.ObserveRetainer(RetainerA, Limsa, (uint)paid + 777, [], Start.AddHours(3), true);

        Assert.Single(unannounced.NewSales);
        Assert.Equal(1, announced.ConfirmedMessages);
        Assert.Equal(paid * 2, books.Totals(Start.AddHours(3), 1).Revenue);
    }

    [Fact]
    public void ARetainerThatMovedStillHasTheSalesOfItsOldCity()
    {
        var books = Books();
        var paid = SaleReconciler.Proceeds(4_000, 99, 3);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerC, Limsa, 0, [Listing(0)], Start, true);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, paid));

        var found = books.ObserveRetainer(RetainerA, Kugane, (uint)paid, [], Start.AddHours(2), true);

        Assert.Empty(found.NewSales);
        Assert.Equal(1, books.Totals(Start.AddHours(2), 1).Sales);
    }

    [Fact]
    public void AnnouncedSalesCountOnceEvenIfTheGameNumbersItsCitiesInAnotherWay()
    {
        var books = Books();
        var paid = SaleReconciler.Proceeds(4_000, 99, 3);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerB, Kugane, 0, [Listing(0)], Start, true);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, paid, town: 41));

        books.ObserveRetainer(RetainerB, Kugane, (uint)paid, [], Start.AddHours(2), true);

        Assert.Equal(1, books.Totals(Start.AddHours(2), 1).Sales);
    }

    [Fact]
    public void AMessageDoesNotTeachAFeeThatTheOtherStackExplainsAsWell()
    {
        // 3,800 without a fee brings what 4,000 brings at five percent.
        var books = Books();
        books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0, price: 3_800)], Start, true);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start.AddMinutes(1), true);

        books.RecordSaleMessage(Message(Start.AddHours(1), 99, SaleReconciler.Proceeds(4_000, 99, 5)));

        Assert.Null(books.SellerFee(RetainerA, Start.AddHours(1)));
        Assert.Equal(5m, books.PlanningFee(Start.AddHours(1)));
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(2, 2)]
    public void AMessageReplacesAProvenFeeOnlyWhenNothingFitsThatOne(int charged, int believed)
    {
        var books = Books();
        books.RecordTownFees([new(Limsa, 5m)], Start, null);
        books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0, price: 3_800)], Start, true);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start.AddMinutes(1), true);

        var sale = books.RecordSaleMessage(Message(Start.AddHours(1), 99, SaleReconciler.Proceeds(4_000, 99, charged)));

        Assert.Equal(4_000u, sale!.AskingUnitPrice);
        Assert.Equal(charged, sale.FeePercent);
        Assert.Equal(believed, books.SellerFee(RetainerA, Start.AddHours(1)));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(45)]
    public void ASaleAnnouncedBeforeALongBreakIsNotBookedAgainAfterIt(int days)
    {
        var books = Books();
        var paid = SaleReconciler.Proceeds(4_000, 99, 3);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0)], Start, true);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, paid));
        var back = Start.AddDays(days);
        books.Prune(back);
        books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0)], back, true);
        books.Prune(back);

        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)paid, [], back.AddMinutes(1), true);

        Assert.Empty(found.NewSales);
        Assert.Equal(1, found.ConfirmedMessages);
    }

    [Fact]
    public void AnAnnouncedSaleIsStillKnownWhenItsRetainerIsVisitedDaysLater()
    {
        var books = Books();
        var paid = SaleReconciler.Proceeds(4_000, 99, 5);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0, Food)], Start, true);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, paid));
        for (var day = 1; day <= 6; day++)
            books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0, Food)], Start.AddDays(day), true);

        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)paid, [], Start.AddDays(6), true);

        Assert.Empty(found.NewSales);
        Assert.Equal(1, found.ConfirmedMessages);
        Assert.Equal(paid, books.Totals(Start.AddDays(6), 10).Revenue);
    }

    [Fact]
    public void ASaleAfterThePlayerEmptiedTheRetainerIsStillFound()
    {
        var books = Books();
        var paid = SaleReconciler.Proceeds(4_000, 99, 5);
        books.ObserveRetainer(RetainerA, Limsa, 500_000, [Listing(0), Listing(1)], Start, true);

        // The balance fell, because more was taken out than the stack then brought.
        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)paid, [Listing(1)], Start.AddHours(5), true);
        // Nothing of the missing 500,000 is held against the sale after it.
        var next = books.ObserveRetainer(RetainerA, Limsa, (uint)paid * 2, [], Start.AddHours(9), true);

        Assert.Single(found.NewSales);
        Assert.Single(next.NewSales);
        Assert.Equal(paid * 2, books.Totals(Start.AddHours(9), 1).Revenue);
    }

    [Fact]
    public void AStackListedAgainBeforeTheGilOfTheOldOneArrivedDoesNotHideThatSale()
    {
        var books = Books();
        var paid = SaleReconciler.Proceeds(4_000, 99, 5);
        books.ObserveRetainer(RetainerA, Limsa, 500, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerA, Limsa, 500, [], Start.AddMinutes(10), true);
        books.ObserveRetainer(RetainerA, Limsa, 500, [Listing(0)], Start.AddMinutes(11), false);

        var found = books.ObserveRetainer(RetainerA, Limsa, 500 + (uint)paid, [Listing(0)], Start.AddMinutes(20), true);

        Assert.Single(found.NewSales);
        Assert.Single(books.Listings);
    }

    [Fact]
    public void AStackThatHasOnlyJustGoneIsNotWrittenOffWithAnOlderOne()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1, Food, 50, 2_000)], Start, true);
        // The player takes the first stack down. Two visits later the second one sells, and its
        // gil is a visit late.
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(1, Food, 50, 2_000)], Start.AddMinutes(10), true);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(1, Food, 50, 2_000)], Start.AddMinutes(20), true);
        Assert.Equal(1, books.ObserveRetainer(RetainerA, Limsa, 0, [], Start.AddMinutes(30), true).Withdrawn);

        var found = books.ObserveRetainer(RetainerA, Limsa, (uint)SaleReconciler.Proceeds(2_000, 50, 5), [],
            Start.AddMinutes(40), true);

        Assert.Equal(Food, Assert.Single(found.NewSales).ItemId);
    }

    /// <summary>A stack put up and sold between two looks leaves gil that nothing accounts for.</summary>
    [Fact]
    public void GilNothingExplainsDoesNotHideTheNextSale()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1, Food)], Start, newVisit: true);
        var strange = books.ObserveRetainer(RetainerA, Limsa, 123_456, [Listing(0), Listing(1, Food)], Start.AddHours(1), newVisit: true);

        var paid = SaleReconciler.Proceeds(4_000, 99, 5);
        var next = books.ObserveRetainer(RetainerA, Limsa, 123_456 + (uint)paid, [Listing(1, Food)], Start.AddHours(2), newVisit: true);
        var last = books.ObserveRetainer(RetainerA, Limsa, 123_456 + (uint)paid, [Listing(1, Food)], Start.AddHours(3), newVisit: true);

        Assert.Empty(strange.NewSales);
        Assert.Equal(paid, Assert.Single(next.NewSales).GilAfterFees);
        Assert.Equal((0UL, 123_456UL), (next.UnexplainedGil, last.UnexplainedGil));
        Assert.Equal((1, paid), (books.Totals(Start.AddHours(3), 1).Sales, books.Totals(Start.AddHours(3), 1).Revenue));
    }

    [Fact]
    public void AStackTakenDownDoesNotHideWhatSoldOvernight()
    {
        var books = Books();
        // Lines priced a gil or two apart, as undercutting leaves them.
        var stacks = Enumerable.Range(0, 12).Select(x => Listing((short)x, x % 2 == 0 ? Potion : Food, price: 4_000 + (uint)x)).ToArray();
        books.ObserveRetainer(RetainerA, Limsa, 0, stacks, Start, newVisit: true);
        var first = (uint)SaleReconciler.Proceeds(stacks[11].UnitPrice, 99, 5);
        books.ObserveRetainer(RetainerA, Limsa, first, stacks[..11], Start.AddHours(1), newVisit: true);

        // The player took one of them down before going to bed.
        var overnight = stacks[..11].Where(x => x.Slot != 4).Sum(x => (long)SaleReconciler.Proceeds(x.UnitPrice, 99, 5));
        var found = books.ObserveRetainer(RetainerA, Limsa, first + (uint)overnight, [], Start.AddHours(10), newVisit: true);

        Assert.Equal(10, found.NewSales.Count);
        Assert.Equal(overnight, found.NewSales.Sum(x => (long)x.GilAfterFees));
    }

    [Fact]
    public void AStackTakenDownDoesNotHideThatTheFeeHasChanged()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1), Listing(2, Food, price: 4_010)], Start, newVisit: true);
        var before = (uint)SaleReconciler.Proceeds(4_000, 99, 3);
        books.ObserveRetainer(RetainerA, Limsa, before, [Listing(1), Listing(2, Food, price: 4_010)], Start.AddHours(1), newVisit: true);
        Assert.Equal(3m, books.SellerFee(RetainerA, Start.AddHours(1)));

        var after = books.ObserveRetainer(RetainerA, Limsa, before + (uint)SaleReconciler.Proceeds(4_000, 99, 5), [],
            Start.AddHours(2), newVisit: true);

        Assert.Equal(5m, Assert.Single(after.NewSales).FeePercent);
        Assert.Equal(5m, books.SellerFee(RetainerA, Start.AddHours(2)));
    }

    [Fact]
    public void TheSameGoodsForTheSameGilAreOneAnswer()
    {
        // The first and last together, or the two in the middle.
        var stacks = new uint[] { 4_000, 4_002, 4_002, 4_004 }.Select((x, i) => Listing((short)i, price: x)).ToArray();
        Assert.Equal(2, SaleReconciler.Explain(stacks, 99 * 8_004UL)!.Value.Sold.Count);
    }

    [Fact]
    public void AnAmbiguousAmountProvesNothing()
    {
        // Either listing explains the gil exactly, at different fees.
        var a = Listing(0, Potion, 100, 100);
        var b = Listing(1, Food, 100, 99);
        Assert.Equal(9_900UL, SaleReconciler.Proceeds(100, 100, 1));
        Assert.Equal(9_900UL, SaleReconciler.Proceeds(99, 100, 0));
        Assert.Null(SaleReconciler.Explain([a, b], 9_900));
        // Twins are the same answer whichever of them sold.
        Assert.NotNull(SaleReconciler.Explain([Listing(0), Listing(1)], SaleReconciler.Proceeds(4_000, 99, 3)));
    }

    [Fact]
    public void ThePlanningFeeIsTheHighestProvenOneAndFullWhereNothingIsProven()
    {
        var books = Books();
        Assert.Equal(5m, books.PlanningFee(Start));
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerB, Kugane, 0, [Listing(0)], Start, true);

        books.RecordSaleMessage(Message(Start, 99, SaleReconciler.Proceeds(4_000, 99, 0), Kugane));
        // One retainer still sells at a rate nobody has seen.
        Assert.Equal(5m, books.PlanningFee(Start));
        books.RecordSaleMessage(Message(Start, 99, SaleReconciler.Proceeds(4_000, 99, 3), Limsa));
        Assert.Equal(3m, books.PlanningFee(Start));
        Assert.Equal(0m, books.SellerFee(RetainerB, Start));

        // Rates move, so an old proof stops counting unless the game gave an end date.
        var later = Start.AddDays(4);
        books.ObserveRetainer(RetainerB, Kugane, 0, [Listing(0)], later, true);
        Assert.Equal(5m, books.PlanningFee(later));
        books.RecordTownFees(new Dictionary<uint, decimal> { [Limsa] = 5m, [Kugane] = 0m }, later, later.AddDays(3));
        Assert.Equal(0m, books.PlanningFee(later.AddDays(2.9)));
    }

    [Fact]
    public void AProvenFeeBeatsWhatTheSellWindowShows()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, 0, 0, [Listing(0)], Start, true);
        books.RecordShownFee(RetainerA, 5m, Start);
        Assert.Equal(5m, books.SellerFee(RetainerA, Start));

        books.RecordSaleMessage(Message(Start, 99, SaleReconciler.Proceeds(4_000, 99, 3), 0));
        books.RecordShownFee(RetainerA, 5m, Start.AddHours(1));
        Assert.Equal(3m, books.SellerFee(RetainerA, Start.AddHours(2)));
        // Once the proof has aged out, the window is better than nothing.
        books.RecordShownFee(RetainerA, 4m, Start.AddDays(4));
        Assert.Equal(4m, books.SellerFee(RetainerA, Start.AddDays(4)));
    }

    [Fact]
    public void AStackMissingForOneLookKeepsItsAge()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 500, [Listing(0)], Start, true);
        // The slot's price had not loaded yet, so the row was left out.
        books.ObserveRetainer(RetainerA, Limsa, 500, [], Start.AddDays(1), true);
        books.ObserveRetainer(RetainerA, Limsa, 500, [Listing(0)], Start.AddDays(1).AddSeconds(5), false);

        Assert.Equal(Start, Assert.Single(books.Listings).FirstSeenAt);
        Assert.Equal(0, books.Totals(Start.AddDays(1), 2).Sales);
    }

    [Fact]
    public void ATripKnowsWhatItsPurchasesEarned()
    {
        var books = Books();
        var trip = books.BeginTrip(TripKind.Targeted, Start, ["Leviathan", "Ultros"], 500_000);
        books.RecordPurchase(Start.AddMinutes(10), Potion, "Potion", true, 99, 300_000, "Leviathan", 4_000, 0.5m, 80_000, trip);
        books.EndTrip(trip, "Sold out", 1_200, Start.AddMinutes(25), ["Leviathan"]);
        books.RecordPurchase(Start.AddMinutes(30), Potion, "Potion", true, 99, 310_000, "Siren");
        books.RecordSaleMessage(Message(Start.AddHours(5), 99, 384_120));
        books.RecordSaleMessage(Message(Start.AddHours(6), 99, 384_120));

        var record = Assert.Single(books.Trips);
        Assert.Equal(TimeSpan.FromMinutes(25), record.Duration(Start.AddHours(9)));
        Assert.Equal(["Leviathan"], record.Worlds);
        Assert.Equal(80_000UL, record.ExpectedProfit);
        Assert.Equal(84_120, record.RealizedProfit);
        Assert.Equal(100m, record.SoldPercent);
        var totals = books.Totals(Start, 1);
        Assert.Equal(84_120 + 74_120 - 1_200, totals.Profit);
        Assert.Equal(25m, totals.TripMinutes);
    }

    [Fact]
    public void ATripCutOffByAReloadIsClosedWithoutInventingItsLength()
    {
        var books = Books();
        books.BeginTrip(TripKind.FullCircuit, Start, ["Leviathan"]);
        var reloaded = Books(books.ToData());
        reloaded.CloseOpenTrips("Interrupted", Start.AddHours(9));

        var trip = Assert.Single(reloaded.Trips);
        Assert.Equal("Interrupted", trip.Outcome);
        Assert.Equal(TimeSpan.Zero, trip.Duration(Start.AddDays(1)));
        Assert.Equal(0, reloaded.Totals(Start, 1).Trips);
    }

    [Fact]
    public void PerformanceComparesWhatHappenedWithWhatWasPlanned()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [], Start, true);
        // Planned: gone in half a day at 4,000. It took a whole day and a lower price.
        books.RecordPurchase(Start, Potion, "Potion", true, 99, 300_000, "Leviathan", 4_000, 0.5m);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0, price: 3_600)], Start, false);
        books.RecordSaleMessage(Message(Start.AddDays(1), 99, SaleReconciler.Proceeds(3_600, 99, 5)));

        var line = Assert.Single(books.Performance(Start));
        Assert.Equal(0.9m, line.PriceVersusPlan);
        Assert.Equal(2m, line.TimeVersusPlan);
        Assert.Equal(1m, line.MedianDaysListed);
    }

    [Fact]
    public void ExposureCountsListedTimeOnceAndIncludesWhatHasNotSold()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [], Start, true);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1)], Start, false);
        books.RecordSaleMessage(Message(Start.AddDays(1), 99, SaleReconciler.Proceeds(4_000, 99, 5)));
        books.ObserveRetainer(RetainerA, Limsa, (uint)SaleReconciler.Proceeds(4_000, 99, 5), [Listing(1)], Start.AddDays(1), true);

        var exposure = books.Exposure(Potion, true, Start.AddDays(4), TimeSpan.FromDays(14));

        Assert.Equal(1, exposure.Sales);
        Assert.Equal(99UL, exposure.Units);
        // Two listings side by side for a day are one day on sale, two listing-days.
        Assert.Equal(4m, exposure.ListedDays);
        Assert.Equal(5m, exposure.ListingDays);
        // Only the part inside the window counts.
        Assert.Equal(2m, books.Exposure(Potion, true, Start.AddDays(4), TimeSpan.FromDays(2)).ListedDays);
    }

    [Fact]
    public void ADismissedRetainerIsNotStillSelling()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0)], Start, true);
        books.RecordPass(Start, 2);
        // A month without the game says nothing about either of them, and one check that missed
        // a retainer very little.
        var now = Start.AddDays(30);
        void CheckOnlyTheFirst()
        {
            now = now.AddMinutes(5);
            books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], now, true);
            books.RecordPass(now, 1);
        }
        CheckOnlyTheFirst();
        Assert.Equal(2, books.Listings.Count);

        for (var check = 0; check < 10; check++)
            CheckOnlyTheFirst();

        Assert.Single(books.Listings);
        Assert.Equal(14m, books.Exposure(Potion, true, now, TimeSpan.FromDays(14)).ListingDays);
        // Found after all, it counts again.
        books.ObserveRetainer(RetainerB, Limsa, 0, [Listing(0)], now.AddMinutes(1), true);
        books.RecordPass(now.AddMinutes(2), 2);
        Assert.Equal(2, books.Listings.Count);
    }

    [Fact]
    public void ListingsKeepTheirAgeThroughRepricingAndSlotChanges()
    {
        var books = Books();
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0), Listing(1)], Start.AddHours(1), true);
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0, price: 3_900), Listing(5, price: 3_900)], Start.AddHours(2), true);

        Assert.Equal([Start, Start.AddHours(1)], books.Listings.OrderBy(x => x.FirstSeenAt).Select(x => x.FirstSeenAt));
        Assert.Equal([false, true], books.Listings.OrderBy(x => x.FirstSeenAt).Select(x => x.AgeKnown));
        Assert.All(books.Listings, x => Assert.Equal(3_900u, x.UnitPrice));
    }

    [Fact]
    public void SlotTimeIsSplitAtMidnightAndIgnoredAfterAWeekAway()
    {
        var books = Books();
        books.RecordPass(Start, 40);
        books.RecordPass(Start.AddHours(24), 60);

        var days = books.Daily(Start.AddDays(1), 2);
        Assert.Equal(40m * 12, days[0].Record!.OccupiedSlotHours);
        Assert.Equal(40m * 12, days[1].Record!.OccupiedSlotHours);

        books.RecordPass(Start.AddDays(30), 60);
        Assert.Equal(40m, books.Totals(Start.AddDays(30), 60).OccupiedSlotDays);
    }

    [Fact]
    public void RunningTimeCountsOnlyWhileAutomationRuns()
    {
        var books = Books();
        for (var i = 0; i <= 600; i++)
            books.MarkRunning(Start.AddSeconds(i), true);
        for (var i = 601; i <= 1_200; i++)
            books.MarkRunning(Start.AddSeconds(i), false);
        // Coming back after an hour does not claim that hour.
        books.MarkRunning(Start.AddHours(2), true);

        Assert.InRange(books.Totals(Start, 1).RunningHours, 9.9m / 60, 10.1m / 60);
    }

    [Fact]
    public void TheBooksSurviveBeingWrittenAndReadBack()
    {
        var books = Books();
        var trip = books.BeginTrip(TripKind.Targeted, Start, ["Leviathan"], 1_000);
        books.RecordPurchase(Start, Potion, "Potion", true, 198, 500_000, "Leviathan", 4_000, 1m, 90_000, trip);
        books.ObserveRetainer(RetainerA, Kugane, 77, [Listing(0), Listing(1)], Start, true);
        books.RecordSaleMessage(Message(Start.AddHours(1), 99, SaleReconciler.Proceeds(4_000, 99, 0), Kugane));
        books.RecordPass(Start, 3);

        var json = JsonSerializer.Serialize(books.ToData());
        var data = JsonSerializer.Deserialize<TradeLedgerData>(json)!;
        Assert.True(TradeLedger.IsUsable(data));
        var again = Books(data);

        Assert.Equal(json, JsonSerializer.Serialize(again.ToData()));
        Assert.Equal(books.Totals(Start, 1), again.Totals(Start, 1));
        Assert.Equal(books.Positions(), again.Positions());
        Assert.Equal(0m, again.SellerFee(RetainerA, Start.AddHours(1)));
        // Nothing derived is stored: it could only ever go stale.
        Assert.DoesNotContain("RealizedProfit", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ASavedCopyDoesNotChangeWhileTradingContinues()
    {
        var books = Books();
        books.RecordPurchase(Start, Potion, "Potion", true, 99, 99_000, "Leviathan");
        books.ObserveRetainer(RetainerA, Limsa, 0, [Listing(0)], Start, true);
        var before = JsonSerializer.Serialize(books.ToData());
        var copy = books.ToData();

        books.RecordSaleMessage(Message(Start.AddHours(1), 50, 200_000));
        books.ObserveRetainer(RetainerA, Limsa, 9, [Listing(3, price: 1)], Start.AddHours(1), true);

        Assert.Equal(before, JsonSerializer.Serialize(copy));
    }

    [Fact]
    public void OldSalesAreDroppedButTheirDaysKeepCounting()
    {
        var books = Books();
        books.RecordPurchase(Start, Potion, "Potion", true, 99, 99_000, "Leviathan");
        books.RecordSaleMessage(Message(Start, 99, 300_000));
        books.Prune(Start.AddDays(36));

        Assert.Empty(books.SalesSince(DateTimeOffset.MinValue));
        Assert.Equal(201_000, books.Totals(Start.AddDays(36), 60).Profit);
    }
}
