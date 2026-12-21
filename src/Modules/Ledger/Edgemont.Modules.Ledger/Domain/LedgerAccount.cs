using Edgemont.Modules.Ledger.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Domain;

/// <summary>
/// Hierarchical ledger account belonging to a single Strategy's <c>LedgerBook</c>.
/// Locked system root accounts have a non-null <see cref="SystemRole"/> and null <see cref="ParentId"/>;
/// user-created sub-accounts have a null <see cref="SystemRole"/> and a non-null <see cref="ParentId"/>.
/// </summary>
public sealed class LedgerAccount : Entity<AccountId>
{
    private LedgerAccount(
        AccountId id,
        StrategyId strategyId,
        AccountId? parentId,
        Currency currency,
        AccountKind kind,
        SystemAccountRole? systemRole,
        string code,
        string name,
        string description)
        : base(id)
    {
        StrategyId = strategyId;
        ParentId = parentId;
        Currency = currency;
        Kind = kind;
        SystemRole = systemRole;
        Code = code;
        Name = name;
        Description = description;
    }

    /// <summary>Owning Strategy identifier.</summary>
    public StrategyId StrategyId { get; }

    /// <summary>Optional parent account identifier (null for locked system root accounts).</summary>
    public AccountId? ParentId { get; }

    /// <summary>ISO-4217 account currency.</summary>
    public Currency Currency { get; }

    /// <summary>Accounting classification.</summary>
    public AccountKind Kind { get; }

    /// <summary>Locked system role if root account; otherwise null.</summary>
    public SystemAccountRole? SystemRole { get; }

    /// <summary>Short account code (1–32 chars).</summary>
    public string Code { get; }

    /// <summary>Plain-English account name (1–80 chars).</summary>
    public string Name { get; }

    /// <summary>Optional description (0–280 chars).</summary>
    public string Description { get; }

    /// <summary>
    /// Creates the eight canonical locked system root accounts for a newly provisioned Strategy ledger book.
    /// </summary>
    /// <param name="strategyId">Owning Strategy identifier.</param>
    /// <param name="currency">Book currency.</param>
    /// <returns>The eight system root accounts.</returns>
    public static IReadOnlyList<LedgerAccount> CreateSystemRootAccounts(StrategyId strategyId, Currency currency) =>
    [
        new(AccountId.New(), strategyId, null, currency, AccountKind.Asset, SystemAccountRole.AvailableCash, "1000", "Available Cash", "Cash ready for new trades."),
        new(AccountId.New(), strategyId, null, currency, AccountKind.Asset, SystemAccountRole.ProtectedReserve, "1100", "Protected Reserve", "Reserved cash protected from trade risk."),
        new(AccountId.New(), strategyId, null, currency, AccountKind.Asset, SystemAccountRole.OpenPositions, "1200", "Open Positions", "Cost basis currently locked in active trades."),
        new(AccountId.New(), strategyId, null, currency, AccountKind.Equity, SystemAccountRole.Deposits, "3000", "Deposits", "External money deposited into this strategy."),
        new(AccountId.New(), strategyId, null, currency, AccountKind.Equity, SystemAccountRole.Withdrawals, "3100", "Withdrawals", "Money withdrawn from this strategy."),
        new(AccountId.New(), strategyId, null, currency, AccountKind.Income, SystemAccountRole.TradingGains, "4000", "Trading Gains", "Realized gains from closed and settled trades."),
        new(AccountId.New(), strategyId, null, currency, AccountKind.Expense, SystemAccountRole.TradingLosses, "5000", "Trading Losses", "Realized losses from closed and settled trades."),
        new(AccountId.New(), strategyId, null, currency, AccountKind.Expense, SystemAccountRole.TradingAndVenueFees, "5100", "Trading & Venue Fees", "Execution and venue fees."),
    ];

    /// <summary>
    /// Creates a validated user-defined child sub-account inheriting <see cref="StrategyId"/>,
    /// <see cref="Currency"/>, and <see cref="Kind"/> from <paramref name="parent"/>.
    /// </summary>
    public static Result<LedgerAccount> CreateChild(LedgerAccount parent, string code, string name, string description)
    {
        ArgumentNullException.ThrowIfNull(parent);

        string cleanCode = (code ?? string.Empty).Trim();
        string cleanName = (name ?? string.Empty).Trim();
        string cleanDesc = (description ?? string.Empty).Trim();

        if (cleanCode.Length is < 1 or > 32)
        {
            return Result<LedgerAccount>.Failure(
                DomainError.Validation("ledger.invalid_code", "Account code must be between 1 and 32 characters."));
        }

        if (cleanName.Length is < 1 or > 80)
        {
            return Result<LedgerAccount>.Failure(
                DomainError.Validation("ledger.invalid_name", "Account name must be between 1 and 80 characters."));
        }

        if (cleanDesc.Length > 280)
        {
            return Result<LedgerAccount>.Failure(
                DomainError.Validation("ledger.invalid_description", "Account description must be 280 characters or fewer."));
        }

        return Result<LedgerAccount>.Success(new LedgerAccount(
            AccountId.New(),
            parent.StrategyId,
            parent.Id,
            parent.Currency,
            parent.Kind,
            null,
            cleanCode,
            cleanName,
            cleanDesc));
    }

    /// <summary>Rehydrates a persisted account row without generating a new identifier.</summary>
    public static LedgerAccount Rehydrate(
        AccountId id,
        StrategyId strategyId,
        AccountId? parentId,
        Currency currency,
        AccountKind kind,
        SystemAccountRole? systemRole,
        string code,
        string name,
        string description) =>
        new(id, strategyId, parentId, currency, kind, systemRole, code, name, description);
}
