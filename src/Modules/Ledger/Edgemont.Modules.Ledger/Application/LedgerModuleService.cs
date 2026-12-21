using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.Persistence;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Ledger.Application;

/// <summary>
/// Thread-safe application service implementing <see cref="ILedgerModule"/>.
/// Enforces zero-sum double-entry accounting, Protected Reserve preservation, exact proportional
/// lot cost-basis retirement, idempotent deadline settlements, and immutable CSV statement archival.
/// </summary>
public sealed class LedgerModuleService : ILedgerModule, IDisposable
{
    private readonly ConcurrentDictionary<StrategyId, LedgerBookState> _books = new();
    private readonly IArtifactObjectStore _artifactStore;
    private readonly IClock _clock;

    /// <summary>
    /// Initializes a new instance of <see cref="LedgerModuleService"/>.
    /// </summary>
    /// <param name="artifactStore">Private object store for statement archives.</param>
    /// <param name="clock">Deterministic UTC clock.</param>
    public LedgerModuleService(IArtifactObjectStore artifactStore, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(artifactStore);
        ArgumentNullException.ThrowIfNull(clock);
        _artifactStore = artifactStore;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<Result<StrategyBalancesDto>> ProvisionBookAsync(
        ProvisionBookRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (request.StartingBudget.Currency != request.Currency ||
            request.ProtectedReserve.Currency != request.Currency)
        {
            return Result<StrategyBalancesDto>.Failure(
                DomainError.Validation("ledger.currency_mismatch", "Starting budget and reserve must match the strategy currency."));
        }

        if (request.StartingBudget.AmountMinor <= 0)
        {
            return Result<StrategyBalancesDto>.Failure(
                DomainError.Validation("ledger.invalid_budget", "Starting budget must be greater than zero."));
        }

        if (request.ProtectedReserve.AmountMinor < 0 ||
            request.ProtectedReserve.AmountMinor >= request.StartingBudget.AmountMinor)
        {
            return Result<StrategyBalancesDto>.Failure(
                DomainError.Validation("ledger.invalid_reserve", "Protected reserve must be non-negative and less than your starting budget."));
        }

        IReadOnlyList<LedgerAccount> roots = LedgerAccount.CreateSystemRootAccounts(request.StrategyId, request.Currency);
        LedgerBookState book = new(request.StrategyId, request.Currency, roots);

        long availMinor = checked(request.StartingBudget.AmountMinor - request.ProtectedReserve.AmountMinor);
        List<LedgerSplit> splits =
        [
            new(Guid.CreateVersion7(), book.SystemRoots[SystemAccountRole.AvailableCash].Id, null, new Money(availMinor, request.Currency), SplitStatus.Cleared, "Opening available cash"),
            new(Guid.CreateVersion7(), book.SystemRoots[SystemAccountRole.Deposits].Id, null, new Money(-request.StartingBudget.AmountMinor, request.Currency), SplitStatus.Cleared, "Initial strategy deposit"),
        ];
        if (request.ProtectedReserve.AmountMinor > 0)
        {
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                book.SystemRoots[SystemAccountRole.ProtectedReserve].Id,
                null,
                request.ProtectedReserve,
                SplitStatus.Cleared,
                "Initial protected reserve"));
        }

        Result<LedgerTransaction> txResult = LedgerTransaction.Create(
            request.StrategyId,
            request.Currency,
            LedgerEntryKind.OpeningFunding,
            request.Description,
            _clock.UtcNow,
            splits);

        if (txResult.IsFailure)
        {
            book.Dispose();
            return Result<StrategyBalancesDto>.Failure(txResult.Error!);
        }

        book.Transactions.Add(txResult.Value);

        if (!_books.TryAdd(request.StrategyId, book))
        {
            book.Dispose();
            return Result<StrategyBalancesDto>.Failure(
                DomainError.Conflict("ledger.already_provisioned", "A trading ledger already exists for this strategy."));
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return Result<StrategyBalancesDto>.Success(book.ComputeBalances());
    }

    /// <inheritdoc />
    public async Task<Result<StrategyBalancesDto>> GetStrategyBalancesAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        if (!_books.TryGetValue(strategyId, out LedgerBookState? book))
        {
            return Result<StrategyBalancesDto>.Failure(BookNotFound());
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
            return Result<IReadOnlyList<AccountTreeNodeDto>>.Failure(BookNotFound());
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
                    new Money(LedgerBookState.ToNaturalDisplayMinor(a.Kind, totals[a.Id]), a.Currency)))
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
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (!_books.TryGetValue(strategyId, out LedgerBookState? book))
        {
            return Result<IReadOnlyList<LedgerRegisterRowDto>>.Failure(BookNotFound());
        }

        int boundedLimit = Math.Clamp(limit, 1, 500);
        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<LedgerRegisterRowDto> rows = [];
            foreach (LedgerTransaction tx in book.Transactions.OrderByDescending(t => t.PostedAt))
            {
                foreach (LedgerSplit split in tx.Splits)
                {
                    LedgerAccount account = book.Accounts[split.AccountId];
                    long natural = LedgerBookState.ToNaturalDisplayMinor(account.Kind, split.SignedAmount.AmountMinor);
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
            return Result<IReadOnlyList<PositionLotDto>>.Failure(BookNotFound());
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
            return Result<AccountTreeNodeDto>.Failure(BookNotFound());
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
            bool duplicateCode = book.Accounts.Values.Any(a => string.Equals(a.Code, child.Code, StringComparison.OrdinalIgnoreCase));
            if (duplicateCode)
            {
                return Result<AccountTreeNodeDto>.Failure(
                    DomainError.Conflict("ledger.duplicate_code", "An account with that code already exists."));
            }

            bool duplicateSibling = book.Accounts.Values.Any(a =>
                a.ParentId == child.ParentId &&
                string.Equals(a.Name, child.Name, StringComparison.OrdinalIgnoreCase));
            if (duplicateSibling)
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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<TransactionId>.Failure(BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (request.Amount.Currency != book.Currency || request.Amount.AmountMinor <= 0)
            {
                return Result<TransactionId>.Failure(
                    DomainError.Validation("ledger.invalid_amount", "Transfer amount must be positive and match the strategy currency."));
            }

            StrategyBalancesDto balances = book.ComputeBalances();
            long amt = request.Amount.AmountMinor;
            AccountId availId = book.SystemRoots[SystemAccountRole.AvailableCash].Id;
            AccountId reserveId = book.SystemRoots[SystemAccountRole.ProtectedReserve].Id;
            AccountId depositsId = book.SystemRoots[SystemAccountRole.Deposits].Id;
            AccountId withdrawalsId = book.SystemRoots[SystemAccountRole.Withdrawals].Id;

            LedgerEntryKind entryKind;
            LedgerSplit[] splits;

            switch (request.Kind)
            {
                case CapitalTransferKind.DepositToAvailableCash:
                    entryKind = LedgerEntryKind.Deposit;
                    splits =
                    [
                        new(Guid.CreateVersion7(), availId, null, new Money(amt, book.Currency), SplitStatus.Cleared, "Cash deposit"),
                        new(Guid.CreateVersion7(), depositsId, null, new Money(-amt, book.Currency), SplitStatus.Cleared, "External deposit"),
                    ];
                    break;

                case CapitalTransferKind.WithdrawFromAvailableCash:
                    if (amt > balances.AvailableCash.AmountMinor)
                    {
                        return Result<TransactionId>.Failure(
                            DomainError.Conflict("ledger.insufficient_cash", "Withdrawal exceeds your free Available Cash. Protected Reserve cannot be withdrawn directly."));
                    }

                    entryKind = LedgerEntryKind.Withdrawal;
                    splits =
                    [
                        new(Guid.CreateVersion7(), availId, null, new Money(-amt, book.Currency), SplitStatus.Cleared, "Cash withdrawal"),
                        new(Guid.CreateVersion7(), withdrawalsId, null, new Money(amt, book.Currency), SplitStatus.Cleared, "External withdrawal"),
                    ];
                    break;

                case CapitalTransferKind.MoveCashToReserve:
                    if (amt > balances.AvailableCash.AmountMinor)
                    {
                        return Result<TransactionId>.Failure(
                            DomainError.Conflict("ledger.insufficient_cash", "Not enough free Available Cash to increase your Protected Reserve by that amount."));
                    }

                    entryKind = LedgerEntryKind.ReserveTransfer;
                    splits =
                    [
                        new(Guid.CreateVersion7(), availId, null, new Money(-amt, book.Currency), SplitStatus.Cleared, "Moved to protected reserve"),
                        new(Guid.CreateVersion7(), reserveId, null, new Money(amt, book.Currency), SplitStatus.Cleared, "Added to protected reserve"),
                    ];
                    break;

                case CapitalTransferKind.ReleaseReserveToCash:
                    if (amt > balances.ProtectedReserve.AmountMinor)
                    {
                        return Result<TransactionId>.Failure(
                            DomainError.Conflict("ledger.insufficient_reserve", "Amount exceeds your current Protected Reserve."));
                    }

                    entryKind = LedgerEntryKind.ReserveTransfer;
                    splits =
                    [
                        new(Guid.CreateVersion7(), reserveId, null, new Money(-amt, book.Currency), SplitStatus.Cleared, "Released from protected reserve"),
                        new(Guid.CreateVersion7(), availId, null, new Money(amt, book.Currency), SplitStatus.Cleared, "Returned to available cash"),
                    ];
                    break;

                default:
                    return Result<TransactionId>.Failure(
                        DomainError.Validation("ledger.invalid_transfer_kind", "Unsupported transfer type."));
            }

            Result<LedgerTransaction> txResult = LedgerTransaction.Create(
                request.StrategyId,
                book.Currency,
                entryKind,
                request.Description,
                _clock.UtcNow,
                splits);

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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<PositionLotDto>.Failure(BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (request.UnitCost.Currency != book.Currency || request.Fee.Currency != book.Currency || request.Fee.AmountMinor < 0)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Validation("ledger.invalid_trade_money", "Trade price and fee must use the strategy currency with a non-negative fee."));
            }

            if (request.Contracts <= 0 || request.UnitCost.AmountMinor <= 0)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Validation("ledger.invalid_trade_qty", "Contracts and contract price must be positive."));
            }

            long principalMinor;
            long totalCashOutMinor;
            try
            {
                principalMinor = checked(request.Contracts * request.UnitCost.AmountMinor);
                totalCashOutMinor = checked(principalMinor + request.Fee.AmountMinor);
            }
            catch (OverflowException)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Validation("ledger.trade_overflow", "Total trade cost exceeds the supported range."));
            }

            StrategyBalancesDto balances = book.ComputeBalances();
            if (totalCashOutMinor > balances.AvailableCash.AmountMinor)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Conflict("ledger.insufficient_cash", "This trade exceeds your Available Cash. Your Protected Reserve stays untouched."));
            }

            AccountId availId = book.SystemRoots[SystemAccountRole.AvailableCash].Id;
            AccountId openPosId = book.SystemRoots[SystemAccountRole.OpenPositions].Id;
            AccountId feesId = book.SystemRoots[SystemAccountRole.TradingAndVenueFees].Id;

            TransactionId pendingTxId = TransactionId.New();
            Result<PositionLot> lotResult = PositionLot.Open(
                request.StrategyId,
                openPosId,
                book.Currency,
                request.MarketEventId,
                request.OptionTicker,
                request.Side,
                request.Contracts,
                request.UnitCost,
                pendingTxId);

            if (lotResult.IsFailure)
            {
                return Result<PositionLotDto>.Failure(lotResult.Error!);
            }

            PositionLot lot = lotResult.Value;
            List<LedgerSplit> splits =
            [
                new(Guid.CreateVersion7(), availId, null, new Money(-totalCashOutMinor, book.Currency), SplitStatus.Cleared, "Cash locked for trade"),
                new(Guid.CreateVersion7(), openPosId, lot.Id, new Money(principalMinor, book.Currency), SplitStatus.Cleared, $"Open {request.Contracts} {request.OptionTicker}"),
            ];
            if (request.Fee.AmountMinor > 0)
            {
                splits.Add(new LedgerSplit(
                    Guid.CreateVersion7(),
                    feesId,
                    lot.Id,
                    request.Fee,
                    SplitStatus.Cleared,
                    "Entry venue fee"));
            }

            Result<LedgerTransaction> txResult = LedgerTransaction.Create(
                request.StrategyId,
                book.Currency,
                LedgerEntryKind.TradeOpen,
                request.Description,
                _clock.UtcNow,
                splits);

            if (txResult.IsFailure)
            {
                return Result<PositionLotDto>.Failure(txResult.Error!);
            }

            // Re-anchor lot's opened transaction id while preserving the exact LotId referenced by the splits.
            Result<PositionLot> anchoredLot = PositionLot.Open(
                request.StrategyId,
                openPosId,
                book.Currency,
                request.MarketEventId,
                request.OptionTicker,
                request.Side,
                request.Contracts,
                request.UnitCost,
                txResult.Value.Id,
                lot.Id);

            if (anchoredLot.IsFailure)
            {
                return Result<PositionLotDto>.Failure(anchoredLot.Error!);
            }

            book.Transactions.Add(txResult.Value);
            book.Lots[anchoredLot.Value.Id] = anchoredLot.Value;
            return Result<PositionLotDto>.Success(anchoredLot.Value.ToDto());
        }
        finally
        {
            book.Gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<Result<PositionLotDto>> RecordTradeSaleAsync(
        RecordTradeSaleRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<PositionLotDto>.Failure(BookNotFound());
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

            List<LedgerSplit> splits = BuildExitSplits(book, lot.Id, retiredBasisMinor, netCashMinor, feeMinor, grossPnlMinor, SplitStatus.Cleared, "Early sale");

            Result<LedgerTransaction> txResult = LedgerTransaction.Create(
                request.StrategyId,
                book.Currency,
                LedgerEntryKind.TradeSale,
                request.Description,
                _clock.UtcNow,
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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_books.TryGetValue(request.StrategyId, out LedgerBookState? book))
        {
            return Result<PositionLotDto>.Failure(BookNotFound());
        }

        await book.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!book.Lots.TryGetValue(request.LotId, out PositionLot? lot))
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.NotFound("ledger.lot_not_found", "Position was not found."));
            }

            // Strict idempotency: repeated stage calls with the same settlement key succeed without duplicating splits.
            if (lot.Status == LotStatus.SettlementStaged &&
                string.Equals(lot.SettlementKey, request.SettlementKey.Trim(), StringComparison.Ordinal))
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
                    DomainError.Validation("ledger.invalid_settlement_money", "Settlement payout and fee must be non-negative."));
            }

            long retiredBasisMinor = lot.RemainingCostBasis.AmountMinor;
            long grossMinor = request.GrossPayout.AmountMinor;
            long feeMinor = request.Fee.AmountMinor;
            long netCashMinor = checked(grossMinor - feeMinor);
            long grossPnlMinor = checked(grossMinor - retiredBasisMinor);

            List<LedgerSplit> splits = BuildExitSplits(book, lot.Id, retiredBasisMinor, netCashMinor, feeMinor, grossPnlMinor, SplitStatus.Pending, "Staged deadline settlement");

            Result<LedgerTransaction> txResult = LedgerTransaction.Create(
                request.StrategyId,
                book.Currency,
                LedgerEntryKind.Settlement,
                request.Description,
                _clock.UtcNow,
                splits,
                externalRef: request.SettlementKey.Trim());

            if (txResult.IsFailure)
            {
                return Result<PositionLotDto>.Failure(txResult.Error!);
            }

            Result stage = lot.StageSettlement(request.SettlementKey, txResult.Value.Id);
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
            return Result<PositionLotDto>.Failure(BookNotFound());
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
    public async Task<Result<string>> ExportStatementArchiveAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        Result<IReadOnlyList<LedgerRegisterRowDto>> rowsResult = await GetRegisterRowsAsync(strategyId, 500, cancellationToken).ConfigureAwait(false);
        if (rowsResult.IsFailure)
        {
            return Result<string>.Failure(rowsResult.Error!);
        }

        StringBuilder csv = new();
        csv.AppendLine("Date,Description,Account,Money In,Money Out,Status");
        foreach (LedgerRegisterRowDto row in rowsResult.Value)
        {
            string desc = row.Description.Replace("\"", "\"\"", StringComparison.Ordinal);
            string acct = row.AccountName.Replace("\"", "\"\"", StringComparison.Ordinal);
            string moneyIn = row.MoneyIn?.FormatPlain() ?? string.Empty;
            string moneyOut = row.MoneyOut?.FormatPlain() ?? string.Empty;
            csv.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{row.PostedAt:O},\"{desc}\",\"{acct}\",{moneyIn},{moneyOut},{row.Status}"));
        }

        string key = string.Create(
            CultureInfo.InvariantCulture,
            $"ledger-statements/{strategyId}/{_clock.UtcNow:yyyyMMddHHmmss}.csv");
        byte[] bytes = Encoding.UTF8.GetBytes(csv.ToString());

        Result put = await _artifactStore.PutBytesAsync(key, "text/csv", bytes, cancellationToken).ConfigureAwait(false);
        return put.IsSuccess
            ? Result<string>.Success(key)
            : Result<string>.Failure(put.Error!);
    }

    private static List<LedgerSplit> BuildExitSplits(
        LedgerBookState book,
        LotId lotId,
        long retiredBasisMinor,
        long netCashMinor,
        long feeMinor,
        long grossPnlMinor,
        SplitStatus status,
        string label)
    {
        List<LedgerSplit> splits =
        [
            new(Guid.CreateVersion7(), book.SystemRoots[SystemAccountRole.OpenPositions].Id, lotId, new Money(-retiredBasisMinor, book.Currency), status, $"{label} retired cost basis"),
        ];

        if (netCashMinor != 0)
        {
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                book.SystemRoots[SystemAccountRole.AvailableCash].Id,
                lotId,
                new Money(netCashMinor, book.Currency),
                status,
                $"{label} net cash proceeds"));
        }

        if (feeMinor > 0)
        {
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                book.SystemRoots[SystemAccountRole.TradingAndVenueFees].Id,
                lotId,
                new Money(feeMinor, book.Currency),
                status,
                $"{label} venue fee"));
        }

        if (grossPnlMinor > 0)
        {
            // Gain is income (negative signed minor units).
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                book.SystemRoots[SystemAccountRole.TradingGains].Id,
                lotId,
                new Money(-grossPnlMinor, book.Currency),
                status,
                $"{label} realized gain"));
        }
        else if (grossPnlMinor < 0)
        {
            // Loss is expense (positive signed minor units).
            splits.Add(new LedgerSplit(
                Guid.CreateVersion7(),
                book.SystemRoots[SystemAccountRole.TradingLosses].Id,
                lotId,
                new Money(checked(-grossPnlMinor), book.Currency),
                status,
                $"{label} realized loss"));
        }

        return splits;
    }

    private static DomainError BookNotFound() =>
        DomainError.NotFound("ledger.book_not_found", "No trading ledger exists for this strategy yet.");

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
