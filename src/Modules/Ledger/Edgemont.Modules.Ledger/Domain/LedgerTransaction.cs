using Edgemont.Modules.Ledger.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Domain;

/// <summary>
/// Single signed minor-unit leg of a zero-sum <see cref="LedgerTransaction"/>.
/// Positive amounts increase Asset/Expense accounts; negative amounts increase Equity/Income accounts.
/// </summary>
public sealed record LedgerSplit(
    Guid Id,
    AccountId AccountId,
    LotId? LotId,
    Money SignedAmount,
    SplitStatus Status,
    string Memo,
    DateTimeOffset? ReconciledAt = null);

/// <summary>
/// Immutable, zero-sum double-entry journal transaction.
/// Structurally guarantees <c>Splits.Count &gt;= 2</c>, uniform currency, non-zero split amounts,
/// and exact checked sum <c>SUM(SignedAmount.AmountMinor) == 0</c>.
/// </summary>
public sealed class LedgerTransaction : AggregateRoot<TransactionId>
{
    private LedgerTransaction(
        TransactionId id,
        StrategyId strategyId,
        Currency currency,
        LedgerEntryKind entryKind,
        string description,
        DateTimeOffset postedAt,
        IReadOnlyList<LedgerSplit> splits,
        string? externalRef = null,
        TransactionId? reversesTransactionId = null)
        : base(id)
    {
        StrategyId = strategyId;
        Currency = currency;
        EntryKind = entryKind;
        Description = description;
        PostedAt = postedAt;
        Splits = splits;
        ExternalRef = externalRef;
        ReversesTransactionId = reversesTransactionId;
    }

    /// <summary>Owning Strategy identifier.</summary>
    public StrategyId StrategyId { get; }

    /// <summary>Uniform ISO-4217 currency across all splits.</summary>
    public Currency Currency { get; }

    /// <summary>Journal entry kind.</summary>
    public LedgerEntryKind EntryKind { get; }

    /// <summary>Plain-English transaction description.</summary>
    public string Description { get; }

    /// <summary>UTC posting timestamp.</summary>
    public DateTimeOffset PostedAt { get; }

    /// <summary>Balanced splits summing to exact zero.</summary>
    public IReadOnlyList<LedgerSplit> Splits { get; }

    /// <summary>Optional external reference key.</summary>
    public string? ExternalRef { get; }

    /// <summary>Optional reversed transaction identifier when <see cref="EntryKind"/> is <see cref="LedgerEntryKind.Reversal"/>.</summary>
    public TransactionId? ReversesTransactionId { get; }

    /// <summary>
    /// Validates and constructs an immutable zero-sum <see cref="LedgerTransaction"/>.
    /// </summary>
    public static Result<LedgerTransaction> Create(
        StrategyId strategyId,
        Currency currency,
        LedgerEntryKind entryKind,
        string description,
        DateTimeOffset postedAt,
        IReadOnlyList<LedgerSplit> splits,
        string? externalRef = null,
        TransactionId? reversesTransactionId = null)
    {
        string cleanDesc = (description ?? string.Empty).Trim();
        if (cleanDesc.Length is < 1 or > 240)
        {
            return Result<LedgerTransaction>.Failure(
                DomainError.Validation("ledger.invalid_description", "Transaction description must be between 1 and 240 characters."));
        }

        if (splits is null || splits.Count < 2)
        {
            return Result<LedgerTransaction>.Failure(
                DomainError.Validation("ledger.too_few_splits", "Every journal entry requires at least two balanced lines."));
        }

        long runningSum = 0;
        bool hasPending = false;
        bool hasVoided = false;
        bool hasConfirmed = false;

        foreach (LedgerSplit split in splits)
        {
            if (split.SignedAmount.Currency != currency)
            {
                return Result<LedgerTransaction>.Failure(
                    DomainError.Validation("ledger.currency_mismatch", "All lines in a journal entry must use the same currency."));
            }

            if (split.SignedAmount.AmountMinor == 0L)
            {
                return Result<LedgerTransaction>.Failure(
                    DomainError.Validation("ledger.zero_split", "Journal entry lines cannot have a zero amount."));
            }

            try
            {
                runningSum = checked(runningSum + split.SignedAmount.AmountMinor);
            }
            catch (OverflowException)
            {
                return Result<LedgerTransaction>.Failure(
                    DomainError.Validation("ledger.sum_overflow", "Journal entry amounts exceeded the supported range."));
            }

            switch (split.Status)
            {
                case SplitStatus.Pending:
                    hasPending = true;
                    break;
                case SplitStatus.Voided:
                    hasVoided = true;
                    break;
                default:
                    hasConfirmed = true;
                    break;
            }
        }

        if (runningSum != 0L)
        {
            return Result<LedgerTransaction>.Failure(
                DomainError.Validation("ledger.unbalanced", "Journal entry lines must balance to exact zero."));
        }

        int statusBuckets = (hasPending ? 1 : 0) + (hasVoided ? 1 : 0) + (hasConfirmed ? 1 : 0);
        if (statusBuckets > 1)
        {
            return Result<LedgerTransaction>.Failure(
                DomainError.Validation("ledger.mixed_split_status", "Journal entry lines cannot mix pending, voided, and confirmed statuses."));
        }

        return Result<LedgerTransaction>.Success(new LedgerTransaction(
            TransactionId.New(),
            strategyId,
            currency,
            entryKind,
            cleanDesc,
            postedAt,
            splits.ToArray(),
            externalRef,
            reversesTransactionId));
    }

    /// <summary>Creates a new transaction copy with all pending splits promoted to <see cref="SplitStatus.Cleared"/>.</summary>
    public LedgerTransaction WithClearedSplits() =>
        new(
            Id,
            StrategyId,
            Currency,
            EntryKind,
            Description,
            PostedAt,
            Splits.Select(s => s with { Status = SplitStatus.Cleared }).ToArray(),
            ExternalRef,
            ReversesTransactionId);
}
