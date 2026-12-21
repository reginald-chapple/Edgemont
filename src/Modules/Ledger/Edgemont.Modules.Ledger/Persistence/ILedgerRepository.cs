using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Persistence;

/// <summary>
/// Persistence port for the Double-Entry Trading Ledger bounded context.
/// Implemented by <see cref="InMemoryLedgerRepository"/> (fast deterministic tests and zero-config local runs)
/// and <see cref="PostgresLedgerRepository"/> (PostgreSQL 19 transactional store with canonical
/// <c>FOR NO KEY UPDATE</c> row locking, <c>WITH RECURSIVE</c> account rollups, and deferred zero-sum verification).
/// </summary>
public interface ILedgerRepository
{
    /// <summary>Atomically creates a Strategy's ledger book, its 8 locked system root accounts, and opening funding entry.</summary>
    Task<Result<StrategyBalancesDto>> ProvisionBookAsync(
        LedgerBook book,
        IReadOnlyList<LedgerAccount> systemRoots,
        LedgerTransaction openingTransaction,
        CancellationToken cancellationToken = default);

    /// <summary>Returns exact minor-unit confirmed balances for a Strategy.</summary>
    Task<Result<StrategyBalancesDto>> GetStrategyBalancesAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the hierarchical account tree with rolled-up balances including all descendant sub-accounts.</summary>
    Task<Result<IReadOnlyList<AccountTreeNodeDto>>> GetAccountTreeAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>Returns recent plain-English register rows ordered newest-first.</summary>
    Task<Result<IReadOnlyList<LedgerRegisterRowDto>>> GetRegisterRowsAsync(
        StrategyId strategyId,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Returns all position lots (open, settlement-staged, and closed) for a Strategy.</summary>
    Task<Result<IReadOnlyList<PositionLotDto>>> GetPositionLotsAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>Creates a custom child sub-account under an existing parent account.</summary>
    Task<Result<AccountTreeNodeDto>> CreateSubAccountAsync(
        CreateSubAccountRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Atomically validates balances and records a deposit, withdrawal, or reserve transfer.</summary>
    Task<Result<TransactionId>> RecordCapitalTransferAsync(
        CapitalTransferRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default);

    /// <summary>Atomically validates Available Cash, locks cash into Open Positions, and opens a new <see cref="PositionLot"/>.</summary>
    Task<Result<PositionLotDto>> RecordTradeOpenAsync(
        RecordTradeOpenRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default);

    /// <summary>Atomically retires proportional cost basis on an open lot and posts the balanced early-sale entry.</summary>
    Task<Result<PositionLotDto>> RecordTradeSaleAsync(
        RecordTradeSaleRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default);

    /// <summary>Idempotently stages a pending deadline settlement transaction for an open lot.</summary>
    Task<Result<PositionLotDto>> StageSettlementAsync(
        StageSettlementRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default);

    /// <summary>Idempotently confirms a staged deadline settlement, clearing its splits and closing the lot.</summary>
    Task<Result<PositionLotDto>> ConfirmSettlementAsync(
        ConfirmSettlementRequest request,
        CancellationToken cancellationToken = default);
}
