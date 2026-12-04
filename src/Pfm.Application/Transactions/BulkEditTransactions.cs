using FluentValidation;
using Pfm.Application.Abstractions;
using Pfm.Application.Contracts.Budgets;
using Pfm.Application.Contracts.Accounts;
using Pfm.Application.Contracts.Identity;
using Pfm.Application.Transactions.Categories;
using Pfm.Application.Transactions.Tags;
using Pfm.Application.UseCases;
using Pfm.Domain.Transactions;

namespace Pfm.Application.Transactions;

/// <summary>What a bulk action does to every transaction it selects (spec TXN-7).</summary>
public enum BulkAction
{
    /// <summary>Puts each on one category.</summary>
    SetCategory,

    /// <summary>Puts one tag on each.</summary>
    AddTag,

    /// <summary>Takes one tag off each.</summary>
    RemoveTag,

    /// <summary>Moves each to one account.</summary>
    MoveToAccount,

    /// <summary>Deletes each, softly; a leg of a transfer takes its transfer with it, so its other leg cannot be left out.</summary>
    Delete,
}

/// <summary>
/// One action on many of the user's transactions, which all take it or none does (spec TXN-7, section 11): the
/// ones named by <paramref name="TransactionIds"/>, or every one that passes <paramref name="Filter"/> but those in
/// <paramref name="ExceptTransactionIds"/>, never both. A delete that selects one leg of a transfer and leaves out
/// its other leg is refused on the selected leg, as a delete of one leg always deletes both (ADR 0001); as reconciled
/// when the transfer is, since no change to the selection would let it go.
/// </summary>
/// <param name="Action">A <see cref="BulkAction"/> as it travels: <c>setCategory</c>, <c>addTag</c>, ...</param>
/// <param name="CategoryId">The category <see cref="BulkAction.SetCategory"/> puts them on.</param>
/// <param name="Tag">The name of the tag <see cref="BulkAction.AddTag"/> and <see cref="BulkAction.RemoveTag"/> put on and take off.</param>
/// <param name="AccountId">The account <see cref="BulkAction.MoveToAccount"/> moves them to.</param>
public sealed record BulkEditTransactionsCommand(
    string? Action, IReadOnlyList<Guid>? TransactionIds, TransactionFilter? Filter, Guid? CategoryId = null, string? Tag = null, Guid? AccountId = null,
    IReadOnlyList<Guid>? ExceptTransactionIds = null)
{
    /// <summary>The most transactions one bulk action takes.</summary>
    public const int MaxSelected = 1000;

    public BulkAction? ParsedAction { get; } = EnumText<BulkAction>.Read(Action);

    /// <summary>The tag's name as a tag keeps it: trimmed and in lower case.</summary>
    public string? NormalisedTag { get; } = Domain.Transactions.Tag.Normalised(Tag);
}

public sealed class BulkEditTransactionsValidator : AbstractValidator<BulkEditTransactionsCommand>
{
    public BulkEditTransactionsValidator()
    {
        RuleFor(command => command.Action)
            .Must((command, _) => command.ParsedAction is not null)
            .WithMessage($"Choose one of: {string.Join(", ", EnumText<BulkAction>.Names)}.");
        RuleFor(command => command.TransactionIds)
            .Must((command, ids) => (ids is null) != (command.Filter is null))
            .WithMessage("Select transactions by their ids or by a filter, one of the two.")
            .DependentRules(() => RuleFor(command => command.TransactionIds)
                .Must(ids => IsNotSentOrCountsEachOnceFrom(ids, atLeast: 1))
                .WithMessage($"Select 1 to {BulkEditTransactionsCommand.MaxSelected} transactions."));
        RuleFor(command => command.ExceptTransactionIds)
            .Must((command, ids) => ids is not { Count: > 0 } || command.Filter is not null)
            .WithMessage("Leave transactions out only of those a filter selects.")
            .DependentRules(() => RuleFor(command => command.ExceptTransactionIds)
                .Must(ids => IsNotSentOrCountsEachOnceFrom(ids, atLeast: 0))
                .WithMessage($"Leave out at most {BulkEditTransactionsCommand.MaxSelected} transactions."));
        RuleFor(command => command.CategoryId).NotNull().Required().When(command => command.ParsedAction == BulkAction.SetCategory);
        RuleFor(command => command.AccountId).NotNull().Required().When(command => command.ParsedAction == BulkAction.MoveToAccount);
        RuleFor(command => command.Tag)
            .Must(Domain.Transactions.Tag.IsValidName)
            .When(command => command.ParsedAction is BulkAction.AddTag or BulkAction.RemoveTag)
            .WithMessage($"Enter a tag of 1 to {Domain.Transactions.Tag.MaxNameLength} characters.");
    }

    /// <summary>
    /// Whether the ids were not sent at all, or number from <paramref name="atLeast"/> to the most one bulk action
    /// takes, an id sent twice counting once.
    /// </summary>
    private static bool IsNotSentOrCountsEachOnceFrom(IReadOnlyList<Guid>? ids, int atLeast)
    {
        if (ids is null)
        {
            return true;
        }

        var count = ids.Distinct().Count();
        return count >= atLeast && count <= BulkEditTransactionsCommand.MaxSelected;
    }
}

/// <summary>What a bulk action came to: done to every transaction it selected, or refused, with nothing changed.</summary>
public abstract record BulkEditOutcome
{
    private BulkEditOutcome()
    {
    }

    /// <param name="Count">How many transactions took it: every one it selected, and the other leg of each transfer it deleted.</param>
    public sealed record Done(int Count) : BulkEditOutcome;

    /// <summary>
    /// The filter selects more transactions than one bulk action takes, counting those that pass it but the ones left
    /// out, so none took it: narrow the filter.
    /// </summary>
    /// <param name="Max">The most one bulk action takes.</param>
    public sealed record TooMany(int Max) : BulkEditOutcome;

    /// <summary>Some of the transactions cannot take the action, so none did.</summary>
    /// <param name="Rows">Each transaction refused and why, in the order they were selected.</param>
    public sealed record Refused(IReadOnlyList<RefusedTransaction> Rows) : BulkEditOutcome;
}

/// <summary>A transaction a bulk action selected that cannot take it.</summary>
/// <param name="Message">Why, in words: what the rule it breaks says.</param>
/// <param name="Transaction">The transaction as it is, unchanged, so it can be named wherever it is not on screen; null when not found.</param>
public sealed record RefusedTransaction(Guid TransactionId, BulkRefusal Reason, string Message, TransactionDetails? Transaction)
{
    /// <summary>A transaction the user has no such one of, or deleted.</summary>
    public static RefusedTransaction NotFound(Guid transactionId) =>
        new(transactionId, BulkRefusal.NotFound, "You have no such transaction, or it was deleted.", null);

    /// <summary>A leg of a transfer a delete selects while it leaves out the other leg, which would go with it.</summary>
    public static RefusedTransaction OtherLegLeftOut(Transaction leg) =>
        new(leg.Id, BulkRefusal.OtherLegLeftOut,
            "This is a leg of a transfer whose other leg is left out, and a transfer is deleted whole: leave this one out as well, or select its other leg again.",
            TransactionDetails.Of(leg));
}

/// <summary>
/// Acts on every selected transaction in one save, or on none. Each transaction takes the change through its own
/// method, which refuses it with the reason a bulk action names (<see cref="TransactionRuleViolation.Refusal"/>); one
/// refused, nothing is saved. A delete of a leg of a transfer deletes the transfer, as deleting one alone does.
/// Like a delete, it names no row version: one that meets a change made at the same moment is made again on what
/// was saved.
/// </summary>
public sealed class BulkEditTransactionsHandler(
    IValidator<BulkEditTransactionsCommand> validator, ITransactionRepository transactions, ICategoryRepository categories, IAccountLookup accounts,
    TransactionTags tags, ITagRepository tagRepository, IBudgetNotifications budgetNotifications, IAuditLog auditLog, IUnitOfWork unitOfWork, TimeProvider clock)
    : CommandHandler<BulkEditTransactionsCommand, BulkEditOutcome>(validator)
{
    protected override Task<Result<BulkEditOutcome>> ExecuteAsync(BulkEditTransactionsCommand command, CancellationToken cancellationToken) =>
        unitOfWork.RetryOnConcurrentChangeAsync(() => ActAsync(command, cancellationToken));

    private async Task<Result<BulkEditOutcome>> ActAsync(BulkEditTransactionsCommand command, CancellationToken cancellationToken)
    {
        var refused = new List<RefusedTransaction>();
        Selection selection;
        if (command.Filter is { } filter)
        {
            // Load one more than the limit, plus one for each transaction left out. Even if every left-out one passes
            // the filter, what remains then shows whether more than the limit are selected.
            var except = (command.ExceptTransactionIds ?? []).ToHashSet();
            var passing = await transactions.ListAsync(
                filter, TransactionSort.NewestFirst, BulkEditTransactionsCommand.MaxSelected + 1 + except.Count, after: null, cancellationToken);
            IReadOnlyList<Transaction> passingNotLeftOut = [.. passing.Where(transaction => !except.Contains(transaction.Id))];
            if (passingNotLeftOut.Count > BulkEditTransactionsCommand.MaxSelected)
            {
                return new BulkEditOutcome.TooMany(BulkEditTransactionsCommand.MaxSelected);
            }

            // Only a leg the filter selects is left out: one it never selected leaves its transfer to go whole.
            selection = new Selection(
                passingNotLeftOut,
                passing.Where(transaction => except.Contains(transaction.Id) && transaction.IsTransferLeg)
                    .Select(transaction => transaction.TransferId!.Value).ToHashSet());
        }
        else
        {
            var ids = command.TransactionIds!.Distinct().ToList();
            var found = (await transactions.FindManyAsync(ids, cancellationToken)).ToDictionary(transaction => transaction.Id);
            refused.AddRange(ids.Where(id => !found.ContainsKey(id)).Select(RefusedTransaction.NotFound));
            selection = new Selection([.. ids.Where(found.ContainsKey).Select(id => found[id])], new HashSet<Guid>());
        }

        var selected = selection.Transactions;
        var acted = await ActOnEachAsync(command, selection, refused, clock.GetUtcNow(), cancellationToken);
        if (!acted.IsValid)
        {
            return Result<BulkEditOutcome>.Invalid(acted.Errors);
        }

        if (refused.Count > 0)
        {
            // Nothing is saved, so what the others took is dropped with this request.
            var order = (command.TransactionIds ?? [.. selected.Select(transaction => transaction.Id)]).Distinct().ToList();
            return new BulkEditOutcome.Refused([.. refused.OrderBy(row => order.IndexOf(row.TransactionId))]);
        }

        if (acted.Outcome.Count == 0)
        {
            // A filter that selected nothing changed nothing: there is nothing to save, nor to record.
            return new BulkEditOutcome.Done(0);
        }

        // In the same save as the action, so the log has it exactly when the transactions took it.
        await auditLog.BulkActionTakenAsync(acted.Outcome.Action, acted.Outcome.Count, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        if (command.ParsedAction is not (BulkAction.AddTag or BulkAction.RemoveTag))
        {
            // A new category, account or a delete moves spent in the months of what was selected.
            await budgetNotifications.CheckAsync([.. selected.Select(transaction => transaction.Date).Distinct()], cancellationToken);
        }

        return new BulkEditOutcome.Done(acted.Outcome.Count);
    }

    /// <summary>
    /// Makes the action's change to each selected transaction, adding to <paramref name="refused"/> each that refuses
    /// it, and says how many transactions took it (a delete of a leg of a transfer deletes the other leg too) and what
    /// it did, as the audit log says it. A delete refuses the selected legs of each transfer the
    /// <paramref name="selection"/> left out a leg of, as reconciled when the transfer is, and else as left out.
    /// Invalid when what the action names (a category, an account) cannot be used at all.
    /// </summary>
    private async Task<Result<Acted>> ActOnEachAsync(
        BulkEditTransactionsCommand command, Selection selection, List<RefusedTransaction> refused, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var selected = selection.Transactions;
        void Change(IEnumerable<Transaction> these, Action<Transaction> change)
        {
            foreach (var transaction in these)
            {
                try
                {
                    change(transaction);
                }
                catch (TransactionRuleViolation violation) when (violation.Refusal is { } reason)
                {
                    refused.Add(new RefusedTransaction(transaction.Id, reason, violation.Message, TransactionDetails.Of(transaction)));
                }
            }
        }

        switch (command.ParsedAction!.Value)
        {
            case BulkAction.SetCategory:
                if (await categories.FindAsync(command.CategoryId!.Value, cancellationToken) is not { IsArchived: false } category)
                {
                    return Result<Acted>.Invalid(FieldError.On(nameof(command.CategoryId), Choices.NotACategory));
                }

                Change(selected, transaction => transaction.Recategorise(category, now));
                return new Acted(selected.Count, new AuditedBulkAction.CategorySet(category.Name));

            case BulkAction.AddTag:
                var tag = (await tags.FindOrCreateAsync([command.NormalisedTag!], cancellationToken))[0];
                Change(selected, transaction => transaction.AddTag(tag, now));
                return new Acted(selected.Count, new AuditedBulkAction.TagAdded(command.NormalisedTag!));

            case BulkAction.RemoveTag:
                var named = await tagRepository.FindByNamesAsync([command.NormalisedTag!], cancellationToken);
                Change(selected, transaction =>
                {
                    foreach (var had in named)
                    {
                        transaction.RemoveTag(had.Id, now);
                    }
                });
                return new Acted(selected.Count, new AuditedBulkAction.TagRemoved(command.NormalisedTag!));

            case BulkAction.MoveToAccount:
                if (await accounts.FindChoosableAsync(command.AccountId!.Value, keeps: null, cancellationToken) is not { } account)
                {
                    return Result<Acted>.Invalid(FieldError.On(nameof(command.AccountId), Choices.NotAnAccount));
                }

                Change(selected, transaction => transaction.MoveTo(account.Id, account.Currency, now));
                return new Acted(selected.Count, new AuditedBulkAction.MovedToAccount(account.Name));

            case BulkAction.Delete:
                var alone = selected.Where(transaction => !transaction.IsTransferLeg).ToList();
                Change(alone, transaction => transaction.Delete(now));
                var transfersDeleted = 0;
                foreach (var legs in selected.Where(transaction => transaction.IsTransferLeg).GroupBy(transaction => transaction.TransferId!.Value))
                {
                    // The other leg deleted by another request in between fails the save, and the action is made again.
                    var transfer = (await transactions.FindTransferAsync(legs.Key, deletedToo: true, cancellationToken))!;

                    // A reconciled transfer is refused as reconciled even with a leg left out: changing the selection
                    // cannot make it go, so that is the reason the user hears.
                    if (!transfer.IsReconciled && selection.TransfersWithALegLeftOut.Contains(legs.Key))
                    {
                        refused.AddRange(legs.Select(RefusedTransaction.OtherLegLeftOut));
                        continue;
                    }

                    Change(legs, _ => transfer.Delete(now));
                    transfersDeleted++;
                }

                // Both legs of each transfer go, whether one or both were selected.
                return new Acted(alone.Count + (2 * transfersDeleted), new AuditedBulkAction.Deleted());

            default:
                throw new ArgumentOutOfRangeException(nameof(command), command.ParsedAction, "Not a bulk action.");
        }
    }

    /// <summary>
    /// The transactions an action is made on, and the transfers one leg of which the filter selected but the user left
    /// out, so a delete cannot take the whole transfer; none when selected by id.
    /// </summary>
    private sealed record Selection(IReadOnlyList<Transaction> Transactions, IReadOnlySet<Guid> TransfersWithALegLeftOut);

    /// <summary>How many transactions an action took, and what it did to them.</summary>
    private sealed record Acted(int Count, AuditedBulkAction Action);
}
