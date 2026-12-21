using Edgemont.Modules.Ledger.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Domain;

/// <summary>
/// Per-Strategy double-entry ledger book root entity.
/// Anchors a Strategy's isolated currency, creation timestamps, and natural display-sign conventions
/// matching the <c>ledger_books</c> table in <c>0002_trading_ledger.sql</c>.
/// </summary>
public sealed class LedgerBook : AggregateRoot<StrategyId>
{
    private LedgerBook(StrategyId strategyId, Currency currency, DateTimeOffset createdAt, DateTimeOffset updatedAt)
        : base(strategyId)
    {
        Currency = currency;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    /// <summary>Uniform ISO-4217 currency enforced across all accounts, transactions, splits, and lots in this book.</summary>
    public Currency Currency { get; }

    /// <summary>UTC timestamp when the book was provisioned.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>UTC timestamp of the last book-level metadata update.</summary>
    public DateTimeOffset UpdatedAt { get; }

    /// <summary>Creates a newly provisioned <see cref="LedgerBook"/>.</summary>
    /// <param name="strategyId">Owning Strategy identifier (must be non-empty).</param>
    /// <param name="currency">ISO-4217 currency code.</param>
    /// <param name="createdAt">UTC provisioning timestamp.</param>
    /// <returns>The created <see cref="LedgerBook"/> or a validation error.</returns>
    public static Result<LedgerBook> Create(StrategyId strategyId, Currency currency, DateTimeOffset createdAt)
    {
        if (strategyId.Value == Guid.Empty)
        {
            return Result<LedgerBook>.Failure(
                DomainError.Validation("ledger.invalid_strategy_id", "A valid strategy identifier is required."));
        }

        return Result<LedgerBook>.Success(new LedgerBook(strategyId, currency, createdAt, createdAt));
    }

    /// <summary>Rehydrates a persisted <see cref="LedgerBook"/> row.</summary>
    /// <param name="strategyId">Owning Strategy identifier.</param>
    /// <param name="currency">Book currency.</param>
    /// <param name="createdAt">UTC creation timestamp.</param>
    /// <param name="updatedAt">UTC last-update timestamp.</param>
    /// <returns>Rehydrated <see cref="LedgerBook"/>.</returns>
    public static LedgerBook Rehydrate(StrategyId strategyId, Currency currency, DateTimeOffset createdAt, DateTimeOffset updatedAt) =>
        new(strategyId, currency, createdAt, updatedAt);

    /// <summary>
    /// Converts an internal signed minor-unit total to a natural human-positive display amount for the account kind.
    /// Asset and Expense accounts have positive natural balances; Equity and Income accounts store inflows as
    /// negative signed minor units and are negated for plain-English display.
    /// </summary>
    /// <param name="kind">Account classification.</param>
    /// <param name="signedMinor">Raw signed minor-unit sum.</param>
    /// <returns>Natural display minor-unit value.</returns>
    public static long ToNaturalDisplayMinor(AccountKind kind, long signedMinor) =>
        kind is AccountKind.Equity or AccountKind.Income ? checked(-signedMinor) : signedMinor;

    /// <summary>
    /// Computes exact minor-unit <see cref="StrategyBalancesDto"/> from rolled-up signed minor-unit totals
    /// keyed by <see cref="SystemAccountRole"/>.
    /// </summary>
    /// <param name="strategyId">Owning Strategy identifier.</param>
    /// <param name="currency">Book currency.</param>
    /// <param name="roleTotals">Rolled-up signed minor-unit totals for the 8 system root roles.</param>
    /// <returns>Summary balances DTO.</returns>
    public static StrategyBalancesDto ComputeBalances(
        StrategyId strategyId,
        Currency currency,
        IReadOnlyDictionary<SystemAccountRole, long> roleTotals)
    {
        ArgumentNullException.ThrowIfNull(roleTotals);

        long avail = roleTotals.GetValueOrDefault(SystemAccountRole.AvailableCash);
        long reserve = roleTotals.GetValueOrDefault(SystemAccountRole.ProtectedReserve);
        long openPos = roleTotals.GetValueOrDefault(SystemAccountRole.OpenPositions);
        long gains = checked(-roleTotals.GetValueOrDefault(SystemAccountRole.TradingGains));
        long losses = roleTotals.GetValueOrDefault(SystemAccountRole.TradingLosses);
        long fees = roleTotals.GetValueOrDefault(SystemAccountRole.TradingAndVenueFees);

        long netPnl = checked(gains - losses - fees);
        long equity = checked(avail + reserve + openPos);

        return new StrategyBalancesDto(
            strategyId,
            currency,
            new Money(avail, currency),
            new Money(reserve, currency),
            new Money(openPos, currency),
            new Money(gains, currency),
            new Money(losses, currency),
            new Money(fees, currency),
            new Money(netPnl, currency),
            new Money(equity, currency));
    }
}
