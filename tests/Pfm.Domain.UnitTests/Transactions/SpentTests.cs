using Pfm.Domain.Transactions;

namespace Pfm.Domain.UnitTests.Transactions;

public class SpentTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 11, 30);
    private static readonly Guid Everyday = Guid.CreateVersion7();
    private static readonly Category Clothing = Category.Create("Clothing", CategoryKind.Expense, "shirt", Color.Parse("#ea580c"), Now);
    private static readonly Category Shoes = Category.Create("Shoes", CategoryKind.Expense, "footprints", Color.Parse("#ea580c"), Now, parent: Clothing);
    private static readonly Category Groceries = Category.Create("Groceries", CategoryKind.Expense, "shopping-cart", Color.Parse("#ea580c"), Now);
    private static readonly Category Salary = Category.Create("Salary", CategoryKind.Income, "briefcase", Color.Parse("#16a34a"), Now);

    [Fact]
    public void An_expense_is_spent_in_its_category_and_in_any_set_of_categories_that_holds_it()
    {
        var shoes = Expense(1_200_000m, Shoes, new DateOnly(2026, 11, 30));

        Assert.Equal(1_200_000m, shoes.SpentAmountIn([Clothing.Id, Shoes.Id]));
        Assert.Equal(1_200_000m, shoes.SpentAmountIn([Shoes.Id]));
        Assert.Equal(0m, shoes.SpentAmountIn([Clothing.Id]));
        Assert.Equal(0m, shoes.SpentAmountIn([Groceries.Id]));
    }

    [Fact]
    public void Income_is_never_spent()
    {
        var salary = Converted(Transaction.Record(TransactionType.Income, new AccountAmount(Everyday, Currency.VND, 15_000_000m), new DateOnly(2026, 11, 2), Salary, null, null, new Moment(Today, Now)));

        Assert.Equal(0m, salary.SpentAmountIn([Salary.Id]));
    }

    [Fact]
    public void A_refund_takes_its_amount_away_from_spent_in_its_category()
    {
        var refund = Refund(300_000m, Clothing, new DateOnly(2026, 11, 9));

        Assert.Equal(-300_000m, refund.SpentAmountIn([Clothing.Id]));
        Assert.Equal(0m, refund.SpentAmountIn([Groceries.Id]));
    }

    [Fact]
    public void Spent_is_in_the_base_currency_and_a_refund_takes_away_its_own_converted_amount()
    {
        var bought = Transaction.Record(TransactionType.Expense, new AccountAmount(Everyday, Currency.USD, 40m), new DateOnly(2026, 11, 2), Clothing, null, null, new Moment(Today, Now));
        bought.ConvertInto(Currency.VND, 1_000_000m, 25_000m, new DateOnly(2026, 11, 2));
        var refunded = Transaction.Record(TransactionType.Expense, new AccountAmount(Everyday, Currency.USD, 40m), new DateOnly(2026, 11, 10), Clothing, null, null, new Moment(Today, Now), isRefund: true);
        refunded.ConvertInto(Currency.VND, 1_040_000m, 26_000m, new DateOnly(2026, 11, 10));

        Assert.Equal((1_000_000m, -1_040_000m), (bought.SpentAmount, refunded.SpentAmount));
        Assert.Equal((1_000_000m, -1_040_000m), (bought.SpentAmountIn([Clothing.Id]), refunded.SpentAmountIn([Clothing.Id])));
    }

    [Fact]
    public void A_deleted_transaction_and_one_not_converted_are_left_out_of_spent()
    {
        var deleted = Refund(300_000m, Clothing, new DateOnly(2026, 11, 9));
        deleted.Delete(Now);
        var notConverted = Transaction.Record(TransactionType.Expense, new AccountAmount(Everyday, Currency.USD, 40m), new DateOnly(2026, 11, 2), Clothing, null, null, new Moment(Today, Now), isRefund: true);
        notConverted.FlagNotConverted(Currency.VND);
        var neverSaved = Transaction.Record(TransactionType.Expense, new AccountAmount(Everyday, Currency.VND, 40m), new DateOnly(2026, 11, 2), Clothing, null, null, new Moment(Today, Now));

        Assert.Equal([0m, 0m, 0m], new[] { deleted, notConverted, neverSaved }.Select(transaction => transaction.SpentAmountIn([Clothing.Id])));
    }

    [Fact]
    public void A_split_transaction_adds_each_line_to_spent_in_that_lines_category()
    {
        var split = Converted(Transaction.RecordSplit(
            TransactionType.Expense, new AccountAmount(Everyday, Currency.VND, 500_000m), new DateOnly(2026, 11, 2),
            [new SplitLine(Groceries, 320_000m), new SplitLine(Shoes, 150_000m), new SplitLine(Clothing, 30_000m)], null, null, new Moment(Today, Now)));
        var refunded = Converted(Transaction.RecordSplit(
            TransactionType.Expense, new AccountAmount(Everyday, Currency.VND, 100_000m), new DateOnly(2026, 11, 9),
            [new SplitLine(Groceries, 60_000m), new SplitLine(Shoes, 40_000m)], null, null, new Moment(Today, Now), isRefund: true));

        Assert.Equal(320_000m, split.SpentAmountIn([Groceries.Id]));
        Assert.Equal(180_000m, split.SpentAmountIn([Clothing.Id, Shoes.Id]));
        Assert.Equal(150_000m, split.SpentAmountIn([Shoes.Id]));
        Assert.Equal(0m, split.SpentAmountIn([Salary.Id]));
        Assert.Equal(-60_000m, refunded.SpentAmountIn([Groceries.Id]));
        Assert.Equal(-40_000m, refunded.SpentAmountIn([Shoes.Id]));
    }

    [Fact]
    public void The_lines_of_a_split_share_its_converted_amount_as_they_share_its_amount_and_the_shares_sum_exactly_to_it()
    {
        // 100 dollars in three equal parts, converted to 2,500,000 đồng, which has no decimals to share a remainder in.
        var split = Transaction.RecordSplit(
            TransactionType.Expense, new AccountAmount(Everyday, Currency.USD, 100m), new DateOnly(2026, 11, 2),
            [new SplitLine(Groceries, 33.33m), new SplitLine(Shoes, 33.33m), new SplitLine(Clothing, 33.34m)], null, null, new Moment(Today, Now));
        split.ConvertInto(Currency.VND, 2_500_000m, 25_000m, new DateOnly(2026, 11, 2));

        var shares = new[] { Groceries, Shoes, Clothing }.Select(category => split.SpentAmountIn([category.Id])).ToArray();

        Assert.Equal([833_250m, 833_250m, 833_500m], shares);
        Assert.Equal(2_500_000m, shares.Sum());
        Assert.Equal(2_500_000m, split.SpentAmountIn([Groceries.Id, Shoes.Id, Clothing.Id]));
    }

    [Fact]
    public void A_share_that_does_not_come_out_even_is_rounded_and_the_last_line_takes_what_is_left()
    {
        var split = Transaction.RecordSplit(
            TransactionType.Expense, new AccountAmount(Everyday, Currency.VND, 100m), new DateOnly(2026, 11, 2),
            [new SplitLine(Groceries, 33m), new SplitLine(Shoes, 33m), new SplitLine(Clothing, 34m)], null, null, new Moment(Today, Now));
        split.ConvertInto(Currency.USD, 0.05m, 0.0005m, new DateOnly(2026, 11, 2));

        Assert.Equal(
            [0.02m, 0.02m, 0.01m],
            new[] { Groceries, Shoes, Clothing }.Select(category => split.SpentAmountIn([category.Id])));
    }

    private static Transaction Expense(decimal amount, Category category, DateOnly date) =>
        Converted(Transaction.Record(TransactionType.Expense, new AccountAmount(Everyday, Currency.VND, amount), date, category, null, null, new Moment(Today, Now)));

    private static Transaction Refund(decimal amount, Category category, DateOnly date) =>
        Converted(Transaction.Record(TransactionType.Expense, new AccountAmount(Everyday, Currency.VND, amount), date, category, null, null, new Moment(Today, Now), isRefund: true));

    /// <summary>In the base currency already, so converted at a rate of one.</summary>
    private static Transaction Converted(Transaction transaction)
    {
        transaction.ConvertInto(Currency.VND, transaction.Amount, 1m, transaction.Date);
        return transaction;
    }
}
