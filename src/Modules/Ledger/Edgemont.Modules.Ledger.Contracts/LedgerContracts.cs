using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Contracts;

/// <summary>High-level accounting classification of a ledger account.</summary>
public enum AccountKind
{
    /// <summary>Asset account (Available Cash, Protected Reserve, Open Positions).</summary>
    Asset = 0,

    /// <summary>Equity account (Deposits, Withdrawals).</summary>
    Equity = 1,

    /// <summary>Income account (Trading Gains).</summary>
    Income = 2,

    /// <summary>Expense account (Trading Losses, Trading &amp; Venue Fees).</summary>
    Expense = 3,
}

/// <summary>Locked system root account roles provisioned automatically for every Strategy.</summary>
public enum SystemAccountRole
{
    /// <summary>Free cash available for new trades.</summary>
    AvailableCash = 0,

    /// <summary>Protected reserve floor untouched by planning or trade opens.</summary>
    ProtectedReserve = 1,

    /// <summary>Cost basis currently locked in open trades.</summary>
    OpenPositions = 2,

    /// <summary>External deposits funding the Strategy.</summary>
    Deposits = 3,

    /// <summary>External withdrawals taken out of the Strategy.</summary>
    Withdrawals = 4,

    /// <summary>Realized gross trading gains.</summary>
    TradingGains = 5,

    /// <summary>Realized gross trading losses.</summary>
    TradingLosses = 6,

    /// <summary>Trading and venue execution fees.</summary>
    TradingAndVenueFees = 7,
}

/// <summary>Contract side held in a position lot.</summary>
public enum PositionSide
{
    /// <summary>Long YES contract.</summary>
    Yes = 0,

    /// <summary>Long NO contract.</summary>
    No = 1,
}

/// <summary>Lifecycle status of a ledger split.</summary>
public enum SplitStatus
{
    /// <summary>Staged pending user confirmation (e.g., deadline settlement preview).</summary>
    Pending = 0,

    /// <summary>Posted and reflected in confirmed Strategy balances.</summary>
    Cleared = 1,

    /// <summary>Reconciled against external venue statement.</summary>
    Reconciled = 2,

    /// <summary>Voided prior to clearing.</summary>
    Voided = 3,
}

/// <summary>Lifecycle status of a contract cost-basis position lot.</summary>
public enum LotStatus
{
    /// <summary>Lot has remaining open contracts.</summary>
    Open = 0,

    /// <summary>Deadline settlement transaction is staged pending confirmation.</summary>
    SettlementStaged = 1,

    /// <summary>All contracts have been sold or settled and remaining cost basis is zero.</summary>
    Closed = 2,
}

/// <summary>Journal entry classification stored on <c>ledger_transactions</c>.</summary>
public enum LedgerEntryKind
{
    /// <summary>Initial Strategy funding entry.</summary>
    OpeningFunding = 0,

    /// <summary>Additional cash deposit.</summary>
    Deposit = 1,

    /// <summary>Cash withdrawal.</summary>
    Withdrawal = 2,

    /// <summary>Transfer between Available Cash and Protected Reserve.</summary>
    ReserveTransfer = 3,

    /// <summary>Transfer between cash sub-accounts.</summary>
    CashReallocation = 4,

    /// <summary>Opening purchase locking cash into a PositionLot.</summary>
    TradeOpen = 5,

    /// <summary>Partial or full early sale retiring proportional lot basis.</summary>
    TradeSale = 6,

    /// <summary>Event deadline resolution settlement.</summary>
    Settlement = 7,

    /// <summary>Explicit reversing entry offsetting a prior transaction.</summary>
    Reversal = 8,
}

/// <summary>Direction of a capital transfer requested by the user or Strategy module.</summary>
public enum CapitalTransferKind
{
    /// <summary>Deposit external money into Available Cash.</summary>
    DepositToAvailableCash = 0,

    /// <summary>Withdraw free Available Cash out of the Strategy.</summary>
    WithdrawFromAvailableCash = 1,

    /// <summary>Move cash from Available Cash into Protected Reserve.</summary>
    MoveCashToReserve = 2,

    /// <summary>Release cash from Protected Reserve back into Available Cash.</summary>
    ReleaseReserveToCash = 3,
}

/// <summary>Exact minor-unit summary balances for a Strategy's ledger book.</summary>
/// <param name="StrategyId">Owning Strategy identifier.</param>
/// <param name="Currency">Book currency.</param>
/// <param name="AvailableCash">Free cash available for trades.</param>
/// <param name="ProtectedReserve">Protected reserve floor.</param>
/// <param name="LockedInTrades">Remaining cost basis locked in open positions.</param>
/// <param name="TotalGains">Cumulative realized gross gains.</param>
/// <param name="TotalLosses">Cumulative realized gross losses.</param>
/// <param name="TotalFees">Cumulative trading and venue fees.</param>
/// <param name="NetRealizedPnL">Net realized profit or loss (<c>TotalGains - TotalLosses - TotalFees</c>).</param>
/// <param name="TotalEquity">Total Strategy equity (<c>AvailableCash + ProtectedReserve + LockedInTrades</c>).</param>
public sealed record StrategyBalancesDto(
    StrategyId StrategyId,
    Currency Currency,
    Money AvailableCash,
    Money ProtectedReserve,
    Money LockedInTrades,
    Money TotalGains,
    Money TotalLosses,
    Money TotalFees,
    Money NetRealizedPnL,
    Money TotalEquity);

/// <summary>Hierarchical account node with rolled-up balance including all descendant sub-accounts.</summary>
/// <param name="AccountId">Account identifier.</param>
/// <param name="ParentId">Optional parent account identifier.</param>
/// <param name="Code">Short account code.</param>
/// <param name="Name">Plain-English account name.</param>
/// <param name="Kind">Account kind.</param>
/// <param name="SystemRole">System role if locked root account; otherwise <see langword="null"/>.</param>
/// <param name="RolledUpBalance">Display-oriented balance including descendants.</param>
public sealed record AccountTreeNodeDto(
    AccountId AccountId,
    AccountId? ParentId,
    string Code,
    string Name,
    AccountKind Kind,
    SystemAccountRole? SystemRole,
    Money RolledUpBalance);

/// <summary>Read-only snapshot of a contract cost-basis position lot.</summary>
public sealed record PositionLotDto(
    LotId LotId,
    StrategyId StrategyId,
    MarketEventId MarketEventId,
    string OptionTicker,
    PositionSide Side,
    long ContractsOpened,
    long ContractsRemaining,
    Money UnitCost,
    Money RemainingCostBasis,
    LotStatus Status,
    TransactionId OpenedTransactionId,
    TransactionId? StagedSettlementTransactionId,
    TransactionId? ClosedTransactionId);

/// <summary>Plain-English register row rendered in the Strategy Ledger UI (zero Debit/Credit jargon).</summary>
public sealed record LedgerRegisterRowDto(
    TransactionId TransactionId,
    DateTimeOffset PostedAt,
    string Description,
    string AccountName,
    Money? MoneyIn,
    Money? MoneyOut,
    SplitStatus Status);

/// <summary>Request to provision a new Strategy ledger book with initial opening funding.</summary>
public sealed record ProvisionBookRequest(
    StrategyId StrategyId,
    Currency Currency,
    Money StartingBudget,
    Money ProtectedReserve,
    string Description = "Initial strategy funding");

/// <summary>Request to create a custom user child sub-account under an existing parent account.</summary>
public sealed record CreateSubAccountRequest(
    StrategyId StrategyId,
    AccountId ParentAccountId,
    string Code,
    string Name,
    string Description = "");

/// <summary>Request to record a deposit, withdrawal, or reserve transfer.</summary>
public sealed record CapitalTransferRequest(
    StrategyId StrategyId,
    CapitalTransferKind Kind,
    Money Amount,
    string Description);

/// <summary>Request to open a new trade position locking cash into a <see cref="PositionLotDto"/>.</summary>
public sealed record RecordTradeOpenRequest(
    StrategyId StrategyId,
    MarketEventId MarketEventId,
    string OptionTicker,
    PositionSide Side,
    long Contracts,
    Money UnitCost,
    Money Fee,
    string Description);

/// <summary>Request to record a partial or full confirmed early sale against an open lot.</summary>
public sealed record RecordTradeSaleRequest(
    StrategyId StrategyId,
    LotId LotId,
    long ContractsSold,
    Money GrossProceeds,
    Money Fee,
    string Description);

/// <summary>Request to stage a pending deadline settlement for an open lot.</summary>
public sealed record StageSettlementRequest(
    StrategyId StrategyId,
    LotId LotId,
    string SettlementKey,
    Money GrossPayout,
    Money Fee,
    string Description);

/// <summary>Request to confirm a previously staged deadline settlement.</summary>
public sealed record ConfirmSettlementRequest(
    StrategyId StrategyId,
    LotId LotId);

/// <summary>
/// Public cross-module port for the Double-Entry Trading Ledger bounded context.
/// </summary>
public interface ILedgerModule
{
    /// <summary>Provisions a Strategy's 8 system root accounts and posts its balanced opening funding entry.</summary>
    Task<Result<StrategyBalancesDto>> ProvisionBookAsync(ProvisionBookRequest request, CancellationToken cancellationToken = default);

    /// <summary>Returns exact minor-unit confirmed balances for the specified Strategy.</summary>
    Task<Result<StrategyBalancesDto>> GetStrategyBalancesAsync(StrategyId strategyId, CancellationToken cancellationToken = default);

    /// <summary>Returns the hierarchical account tree with rolled-up balances for the specified Strategy.</summary>
    Task<Result<IReadOnlyList<AccountTreeNodeDto>>> GetAccountTreeAsync(StrategyId strategyId, CancellationToken cancellationToken = default);

    /// <summary>Returns recent plain-English register rows for the specified Strategy.</summary>
    Task<Result<IReadOnlyList<LedgerRegisterRowDto>>> GetRegisterRowsAsync(StrategyId strategyId, int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>Returns all position lots (open, staged, and closed) for the specified Strategy.</summary>
    Task<Result<IReadOnlyList<PositionLotDto>>> GetPositionLotsAsync(StrategyId strategyId, CancellationToken cancellationToken = default);

    /// <summary>Creates a custom user child sub-account under an existing parent account.</summary>
    Task<Result<AccountTreeNodeDto>> CreateSubAccountAsync(CreateSubAccountRequest request, CancellationToken cancellationToken = default);

    /// <summary>Records a balanced deposit, withdrawal, or reserve transfer.</summary>
    Task<Result<TransactionId>> RecordCapitalTransferAsync(CapitalTransferRequest request, CancellationToken cancellationToken = default);

    /// <summary>Records an opening trade purchase, locking principal + fee from Available Cash and creating a PositionLot.</summary>
    Task<Result<PositionLotDto>> RecordTradeOpenAsync(RecordTradeOpenRequest request, CancellationToken cancellationToken = default);

    /// <summary>Records a partial or full early sale retiring exact proportional lot cost basis.</summary>
    Task<Result<PositionLotDto>> RecordTradeSaleAsync(RecordTradeSaleRequest request, CancellationToken cancellationToken = default);

    /// <summary>Idempotently stages a pending deadline settlement transaction for an open lot.</summary>
    Task<Result<PositionLotDto>> StageSettlementAsync(StageSettlementRequest request, CancellationToken cancellationToken = default);

    /// <summary>Confirms a staged deadline settlement, closing the lot and releasing payout to Available Cash.</summary>
    Task<Result<PositionLotDto>> ConfirmSettlementAsync(ConfirmSettlementRequest request, CancellationToken cancellationToken = default);

    /// <summary>Exports an immutable CSV statement archive for the Strategy into private object storage and returns its object key.</summary>
    Task<Result<string>> ExportStatementArchiveAsync(StrategyId strategyId, CancellationToken cancellationToken = default);
}
