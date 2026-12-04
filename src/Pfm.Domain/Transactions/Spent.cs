namespace Pfm.Domain.Transactions;

/// <summary>
/// How one amount counts towards spent (<see cref="Signed"/>), the total of a category's expenses in a budget
/// month minus its refunds, in the base currency (spec section 6, Calculation). The total itself is summed
/// from transactions where they are stored, never kept, and can be negative: a refund that lands in a month
/// with less spending in its category takes it below zero, and it is shown as it is, never clamped to zero.
/// </summary>
public static class Spent
{
    /// <summary>
    /// An amount as it moves spent, or any total of expenses: an expense adds it and a refund takes it away.
    /// Income does not move it, and neither does a leg of a transfer, which is not spending (spec section 3,
    /// rule 3). The one definition of that sign, for sums the database adds up per type as well. It is the
    /// balance's sign (<see cref="TransactionTypes.Signed"/>) turned round, for expenses alone.
    /// </summary>
    /// <param name="isRefund">Whether the expense is a refund. Only an expense can be one.</param>
    public static decimal Signed(TransactionType type, decimal amount, bool isRefund)
    {
        var balance = type.Signed(amount, isRefund);
        return type == TransactionType.Expense ? -balance : 0;
    }
}
