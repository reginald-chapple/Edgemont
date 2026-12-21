using System.Collections.Concurrent;
using Edgemont.Modules.Ledger.Application;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Persistence;

/// <summary>
/// Thread-safe in-memory <see cref="ILedgerRepository"/> backed by per-Strategy <see cref="SemaphoreSlim"/> gates.
/// Provides deterministic, zero-I/O execution for unit tests, HTTP integration tests, and local development
/// without requiring a live PostgreSQL instance while upholding the exact same invariants as <see cref="PostgresLedgerRepository"/>.
/// </summary>
public sealed class InMemoryLedgerRepository : ILedgerRepository, IDisposable
{
    private readonly ConcurrentDictionary<StrategyId, LedgerBookState> _books = new();

    /// <inheritdoc />
    public Task<Result<StrategyBalancesDto>> ProvisionBookAsync(
        LedgerBook book,
        IReadOnlyList<LedgerAccount> systemRoots,
        LedgerTransaction openingTransaction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(systemRoots);
        ArgumentNullException.ThrowIfNull(openingTransaction);
        cancellationToken.ThrowIfCancellationRequested();

        LedgerBookState state = new(book, systemRoots);
        state.Transactions.Add(openingTransaction);

        if (!_books.TryAdd(book.Id, state))
        {
            state.Dispose();
            return Task.FromResult(Result<StrategyBalancesDto>.Failure(
                DomainError.Conflict("ledger.already_provisioned", "A trading ledger already exists for this strategy.")));
        }

        return Task.FromResult(Result<StrategyBalancesDto>.Success(state.ComputeBalances()));
    }

    /// <inheritdoc />
    public async Task<Result<StrategyBalancesDto>> GetStrategyBalancesAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        if (!_books.TryGetValue(strategyId, out LedgerBookState? book))
        {
            return Result<StrategyBalancesDto>.Failure(LedgerPostingRules.BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return Result<StrategyBalancesDto>.Success(book.ComputeBalances());
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<AccountTreeNodeDto>>> GetAccountTreeAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        if (!_books.TryGetValue(strategyId, out LedgerBookState? book))
        {
            return Result<IReadOnlyList<AccountTreeNodeDto>>.Failure(LedgerPostingRules.BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<AccountId, long> totals = book.ComputeRolledUpSignedTotals();
            AccountTreeNodeDto[] nodes = book.Accounts.Values
                .OrderBy(a => a.Code, StringComparer.Ordinal)
                .ThenBy(a => a.Name, StringComparer.Ordinal)
                .Select(a => new AccountTreeNodeDto(
                    a.Id,
                    a.ParentId,
                    a.Code,
                    a.Name,
                    a.Kind,
                    a.SystemRole,
                    new Money(LedgerBook.ToNaturalDisplayMinor(a.Kind, totals[a.Id]), a.Currency)))
                .ToArray();

            return Result<IReadOnlyList<AccountTreeNodeDto>>.Success(nodes);
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<LedgerRegisterRowDto>>> GetRegisterRowsAsync(
        StrategyId strategyId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        if (!_books.TryGetValue(strategyId, out LedgerBookState? book))
        {
            return Result<IReadOnlyList<LedgerRegisterRowDto>>.Failure(LedgerPostingRules.BookNotFound());
        }

        int boundedLimit = Math.Clamp(limit, 1, 500);
        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<LedgerRegisterRowDto> rows = [];
            foreach (LedgerTransaction tx in book.Transactions
                         .OrderByDescending(t => t.PostedAt)
                         .ThenByDescending(t => t.Id.Value))
            {
                foreach (LedgerSplit split in tx.Splits)
                {
                    LedgerAccount account = book.Accounts[split.AccountId];
                    long natural = LedgerBook.ToNaturalDisplayMinor(account.Kind, split.SignedAmount.AmountMinor);
                    Money? moneyIn = natural > 0 ? new Money(natural, book.Currency) : null;
                    Money? moneyOut = natural < 0 ? new Money(checked(-natural), book.Currency) : null;

                    rows.Add(new LedgerRegisterRowDto(
                        tx.Id,
                        tx.PostedAt,
                        tx.Description,
                        account.Name,
                        moneyIn,
                        moneyOut,
                        split.Status));

                    if (rows.Count >= boundedLimit)
                    {
                        return Result<IReadOnlyList<LedgerRegisterRowDto>>.Success(rows);
                    }
                }
            }

            return Result<IReadOnlyList<LedgerRegisterRowDto>>.Success(rows);
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<PositionLotDto>>> GetPositionLotsAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        if (!_books.TryGetValue(strategyId, out LedgerBookState? book))
        {
            return Result<IReadOnlyList<PositionLotDto>>.Failure(LedgerPostingRules.BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PositionLotDto[] lots = book.Lots.Values
                .Select(l => l.ToDto())
                .ToArray();
            return Result<IReadOnlyList<PositionLotDto>>.Success(lots);
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<AccountTreeNodeDto>> CreateSubAccountAsync(
        CreateSubAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<AccountTreeNodeDto>.Failure(LedgerPostingRules.BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!book.Accounts.TryGetValue(request.ParentAccountId, out LedgerAccount? parent))
            {
                return Result<AccountTreeNodeDto>.Failure(
                    DomainError.NotFound("ledger.parent_not_found", "Selected parent account was not found."));
            }

            Result<LedgerAccount> childResult = LedgerAccount.CreateChild(parent, request.Code, request.Name, request.Description);
            if (childResult.IsFailure)
            {
                return Result<AccountTreeNodeDto>.Failure(childResult.Error!);
            }

            LedgerAccount child = childResult.Value;
            if (book.Accounts.Values.Any(a => string.Equals(a.Code, child.Code, StringComparison.OrdinalIgnoreCase)))
            {
                return Result<AccountTreeNodeDto>.Failure(
                    DomainError.Conflict("ledger.duplicate_code", "An account with that code already exists."));
            }

            if (book.Accounts.Values.Any(a =>
                    a.ParentId == child.ParentId &&
                    string.Equals(a.Name, child.Name, StringComparison.OrdinalIgnoreCase)))
            {
                return Result<AccountTreeNodeDto>.Failure(
                    DomainError.Conflict("ledger.duplicate_name", "A sub-account with that name already exists under this parent."));
            }

            book.Accounts[child.Id] = child;
            return Result<AccountTreeNodeDto>.Success(new AccountTreeNodeDto(
                child.Id,
                child.ParentId,
                child.Code,
                child.Name,
                child.Kind,
                null,
                Money.Zero(child.Currency)));
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<TransactionId>> RecordCapitalTransferAsync(
        CapitalTransferRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<TransactionId>.Failure(LedgerPostingRules.BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StrategyBalancesDto balances = book.ComputeBalances();
            Result<LedgerTransaction> txResult = LedgerPostingRules.BuildCapitalTransferTransaction(
                request.StrategyId,
                book.Currency,
                book.SystemRootIds,
                balances,
                request,
                postedAt);

            if (txResult.IsFailure)
            {
                return Result<TransactionId>.Failure(txResult.Error!);
            }

            book.Transactions.Add(txResult.Value);
            return Result<TransactionId>.Success(txResult.Value.Id);
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<PositionLotDto>> RecordTradeOpenAsync(
        RecordTradeOpenRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            StrategyBalancesDto balances = book.ComputeBalances();
            Result<(LedgerTransaction Transaction, PositionLot Lot)> openResult = LedgerPostingRules.BuildTradeOpen(
                request.StrategyId,
                book.Currency,
                book.SystemRootIds,
                balances,
                request,
                postedAt);

            if (openResult.IsFailure)
            {
                return Result<PositionLotDto>.Failure(openResult.Error!);
            }

            book.Transactions.Add(openResult.Value.Transaction);
            book.Lots[openResult.Value.Lot.Id] = openResult.Value.Lot;
            return Result<PositionLotDto>.Success(openResult.Value.Lot.ToDto());
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<PositionLotDto>> RecordTradeSaleAsync(
        RecordTradeSaleRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!book.Lots.TryGetValue(request.LotId, out PositionLot? lot))
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.NotFound("ledger.lot_not_found", "Position was not found."));
            }

            if (request.GrossProceeds.Currency != book.Currency || request.Fee.Currency != book.Currency ||
                request.GrossProceeds.AmountMinor < 0 || request.Fee.AmountMinor < 0)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Validation("ledger.invalid_sale_money", "Sale proceeds and fee must be non-negative and match the strategy currency."));
            }

            Result<Money> basisResult = lot.CalculateProportionalRetirementBasis(request.ContractsSold);
            if (basisResult.IsFailure)
            {
                return Result<PositionLotDto>.Failure(basisResult.Error!);
            }

            long retiredBasisMinor = basisResult.Value.AmountMinor;
            long grossMinor = request.GrossProceeds.AmountMinor;
            long feeMinor = request.Fee.AmountMinor;
            long netCashMinor = checked(grossMinor - feeMinor);
            long grossPnlMinor = checked(grossMinor - retiredBasisMinor);

            if (netCashMinor < 0)
            {
                StrategyBalancesDto balances = book.ComputeBalances();
                if (checked(-netCashMinor) > balances.AvailableCash.AmountMinor)
                {
                    return Result<PositionLotDto>.Failure(
                        DomainError.Conflict("ledger.insufficient_cash", "Sale fee exceeds proceeds and your free Available Cash. Protected Reserve stays untouched."));
                }
            }

            List<LedgerSplit> splits = LedgerPostingRules.BuildExitSplits(
                book.Currency,
                book.SystemRootIds,
                lot.Id,
                retiredBasisMinor,
                netCashMinor,
                feeMinor,
                grossPnlMinor,
                SplitStatus.Cleared,
                "Early sale");

            Result<LedgerTransaction> txResult = LedgerTransaction.Create(
                request.StrategyId,
                book.Currency,
                LedgerEntryKind.TradeSale,
                request.Description,
                postedAt,
                splits);

            if (txResult.IsFailure)
            {
                return Result<PositionLotDto>.Failure(txResult.Error!);
            }

            Result apply = lot.ApplySale(request.ContractsSold, basisResult.Value, txResult.Value.Id);
            if (apply.IsFailure)
            {
                return Result<PositionLotDto>.Failure(apply.Error!);
            }

            book.Transactions.Add(txResult.Value);
            return Result<PositionLotDto>.Success(lot.ToDto());
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<PositionLotDto>> StageSettlementAsync(
        StageSettlementRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
        }

        string cleanKey = (request.SettlementKey ?? string.Empty).Trim();
        if (cleanKey.Length is < 1 or > 120)
        {
            return Result<PositionLotDto>.Failure(
                DomainError.Validation("lot.invalid_settlement_key", "Settlement reference key must be between 1 and 120 characters."));
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!book.Lots.TryGetValue(request.LotId, out PositionLot? lot))
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.NotFound("ledger.lot_not_found", "Position was not found."));
            }

            if (lot.Status == LotStatus.SettlementStaged &&
                string.Equals(lot.SettlementKey, cleanKey, StringComparison.Ordinal))
            {
                return Result<PositionLotDto>.Success(lot.ToDto());
            }

            if (lot.Status != LotStatus.Open)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Conflict("ledger.lot_not_open", "Position is already closed or has a different staged settlement."));
            }

            if (request.GrossPayout.Currency != book.Currency || request.Fee.Currency != book.Currency ||
                request.GrossPayout.AmountMinor < 0 || request.Fee.AmountMinor < 0)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Validation("ledger.invalid_settlement_money", "Settlement payout and fee must be non-negative and match the strategy currency."));
            }

            long retiredBasisMinor = lot.RemainingCostBasis.AmountMinor;
            long grossMinor = request.GrossPayout.AmountMinor;
            long feeMinor = request.Fee.AmountMinor;
            long netCashMinor = checked(grossMinor - feeMinor);
            long grossPnlMinor = checked(grossMinor - retiredBasisMinor);

            List<LedgerSplit> splits = LedgerPostingRules.BuildExitSplits(
                book.Currency,
                book.SystemRootIds,
                lot.Id,
                retiredBasisMinor,
                netCashMinor,
                feeMinor,
                grossPnlMinor,
                SplitStatus.Pending,
                "Staged deadline settlement");

            Result<LedgerTransaction> txResult = LedgerTransaction.Create(
                request.StrategyId,
                book.Currency,
                LedgerEntryKind.Settlement,
                request.Description,
                postedAt,
                splits,
                externalRef: cleanKey);

            if (txResult.IsFailure)
            {
                return Result<PositionLotDto>.Failure(txResult.Error!);
            }

            Result stage = lot.StageSettlement(cleanKey, txResult.Value.Id);
            if (stage.IsFailure)
            {
                return Result<PositionLotDto>.Failure(stage.Error!);
            }

            book.Transactions.Add(txResult.Value);
            return Result<PositionLotDto>.Success(lot.ToDto());
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<PositionLotDto>> ConfirmSettlementAsync(
        ConfirmSettlementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!book.Lots.TryGetValue(request.LotId, out PositionLot? lot))
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.NotFound("ledger.lot_not_found", "Position was not found."));
            }

            if (lot.Status == LotStatus.Closed)
            {
                return Result<PositionLotDto>.Success(lot.ToDto());
            }

            if (lot.Status != LotStatus.SettlementStaged || !lot.StagedSettlementTransactionId.HasValue)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Conflict("ledger.not_staged", "No staged deadline settlement exists to confirm."));
            }

            TransactionId stagedTxId = lot.StagedSettlementTransactionId.Value;
            int txIdx = book.Transactions.FindIndex(t => t.Id == stagedTxId);
            if (txIdx < 0)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.NotFound("ledger.tx_not_found", "Staged settlement entry was not found."));
            }

            Result confirm = lot.ConfirmSettlement(stagedTxId);
            if (confirm.IsFailure)
            {
                return Result<PositionLotDto>.Failure(confirm.Error!);
            }

            book.Transactions[txIdx] = book.Transactions[txIdx].WithClearedSplits();
            return Result<PositionLotDto>.Success(lot.ToDto());
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (LedgerBookState book in _books.Values)
        {
            book.Dispose();
        }

        _books.Clear();
    }
}
