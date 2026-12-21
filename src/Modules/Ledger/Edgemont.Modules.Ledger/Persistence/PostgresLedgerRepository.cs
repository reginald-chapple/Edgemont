using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Ledger.Domain;
using Edgemont.SharedKernel;
using Npgsql;

namespace Edgemont.Modules.Ledger.Persistence;

/// <summary>
/// PostgreSQL 19 transactional <see cref="ILedgerRepository"/> mapped to <c>0002_trading_ledger.sql</c>.
/// <para>
/// Concurrency &amp; integrity guarantees:
/// <list type="bullet">
///   <item>All multi-row mutations lock affected <c>ledger_accounts</c> in canonical <c>ORDER BY id ASC FOR NO KEY UPDATE</c>
///         and target <c>ledger_lots</c> with <c>FOR NO KEY UPDATE</c> to prevent deadlocks (<c>40P01</c>) and double-spend write skew.</item>
///   <item>Hierarchical account rollups use a single <c>WITH RECURSIVE</c> CTE query with zero N+1 round-trips.</item>
///   <item>Double-entry zero-sum invariants are enforced both in domain constructors and at <c>COMMIT</c> by the
///         <c>DEFERRABLE INITIALLY DEFERRED</c> constraint triggers on <c>ledger_transactions</c> and <c>ledger_splits</c>.</item>
///   <item>Transient serialization/deadlock errors (<c>40001</c>, <c>40P01</c>) are retried with bounded jittered backoff.</item>
/// </list>
/// </para>
/// </summary>
public sealed class PostgresLedgerRepository : ILedgerRepository
{
    private const int MaxTransientRetries = 3;

    /// <summary>
    /// Canonical row-lock query acquiring <c>FOR NO KEY UPDATE</c> locks in deterministic <c>ORDER BY id ASC</c>
    /// order to eliminate lock-order deadlocks (<c>40P01</c>) across concurrent transactions on the same Strategy.
    /// </summary>
    internal const string LockAccountsSql = """
        SELECT id, system_role, currency
          FROM ledger_accounts
         WHERE strategy_id = @strategy_id
         ORDER BY id ASC
           FOR NO KEY UPDATE;
        """;

    /// <summary>
    /// Single-round-trip <c>WITH RECURSIVE</c> CTE computing confirmed (<c>cleared</c> / <c>reconciled</c>)
    /// signed minor-unit rollups across every root account and arbitrary user child sub-accounts.
    /// </summary>
    internal const string AccountTreeRollupSql = """
        WITH RECURSIVE account_tree AS (
            SELECT id AS root_id, id AS descendant_id
              FROM ledger_accounts
             WHERE strategy_id = @strategy_id
            UNION ALL
            SELECT t.root_id, c.id AS descendant_id
              FROM account_tree t
              JOIN ledger_accounts c
                ON c.parent_id = t.descendant_id
               AND c.strategy_id = @strategy_id
        ),
        direct_totals AS (
            SELECT account_id, COALESCE(SUM(amount_minor), 0)::BIGINT AS total_minor
              FROM ledger_splits
             WHERE strategy_id = @strategy_id
               AND status IN ('cleared', 'reconciled')
             GROUP BY account_id
        )
        SELECT a.id,
               a.parent_id,
               a.currency,
               a.account_kind,
               a.system_role,
               a.code,
               a.name,
               COALESCE(SUM(dt.total_minor), 0)::BIGINT AS rolled_up_signed_minor
          FROM ledger_accounts a
          LEFT JOIN account_tree t ON t.root_id = a.id
          LEFT JOIN direct_totals dt ON dt.account_id = t.descendant_id
         WHERE a.strategy_id = @strategy_id
         GROUP BY a.id, a.parent_id, a.currency, a.account_kind, a.system_role, a.code, a.name
         ORDER BY a.code ASC, a.name ASC;
        """;

    /// <summary>
    /// Row-lock query for a target <c>PositionLot</c> using <c>FOR NO KEY UPDATE</c> to serialize
    /// concurrent partial sales and deadline settlements without blocking foreign-key child checks.
    /// </summary>
    internal const string LockLotSql = """
        SELECT id, strategy_id, open_positions_account_id, currency, market_event_id,
               option_ticker, side, contracts_opened, contracts_remaining,
               unit_cost_minor, opening_cost_basis_minor, remaining_cost_basis_minor,
               lot_status, opened_tx_id, staged_settlement_tx_id, settlement_key, closed_tx_id
          FROM ledger_lots
         WHERE strategy_id = @strategy_id
           AND id = @lot_id
           FOR NO KEY UPDATE;
        """;

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>
    /// Initializes a new instance of <see cref="PostgresLedgerRepository"/>.
    /// </summary>
    /// <param name="dataSource">Pooled Npgsql data source targeting the Edgemont PostgreSQL 19 database.</param>
    public PostgresLedgerRepository(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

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

        return ExecuteWithRetryAsync(async ct =>
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            await using (NpgsqlCommand bookCmd = new("""
                INSERT INTO ledger_books (strategy_id, currency, created_at, updated_at)
                VALUES (@strategy_id, @currency, @created_at, @updated_at);
                """, conn, tx))
            {
                bookCmd.Parameters.AddWithValue("strategy_id", book.Id.Value);
                bookCmd.Parameters.AddWithValue("currency", book.Currency.Code);
                bookCmd.Parameters.AddWithValue("created_at", book.CreatedAt);
                bookCmd.Parameters.AddWithValue("updated_at", book.UpdatedAt);
                await bookCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            foreach (LedgerAccount acct in systemRoots)
            {
                await InsertAccountAsync(conn, tx, acct, ct).ConfigureAwait(false);
            }

            await InsertTransactionAndSplitsAsync(conn, tx, openingTransaction, ct).ConfigureAwait(false);

            StrategyBalancesDto? balances = await ReadBalancesInTxAsync(conn, tx, book.Id, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);

            return balances is not null
                ? Result<StrategyBalancesDto>.Success(balances)
                : Result<StrategyBalancesDto>.Failure(LedgerPostingRules.BookNotFound());
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Result<StrategyBalancesDto>> GetStrategyBalancesAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        StrategyBalancesDto? balances = await ReadBalancesInTxAsync(conn, null, strategyId, cancellationToken).ConfigureAwait(false);
        return balances is not null
            ? Result<StrategyBalancesDto>.Success(balances)
            : Result<StrategyBalancesDto>.Failure(LedgerPostingRules.BookNotFound());
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<AccountTreeNodeDto>>> GetAccountTreeAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        List<AccountTreeNodeDto> nodes = [];

        await using NpgsqlCommand cmd = new(AccountTreeRollupSql, conn);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            AccountId id = new(reader.GetGuid(0));
            AccountId? parentId = reader.IsDBNull(1) ? null : new AccountId(reader.GetGuid(1));
            Currency currency = Currency.Parse(reader.GetString(2)).Value;
            AccountKind kind = ParseAccountKind(reader.GetString(3));
            SystemAccountRole? role = reader.IsDBNull(4) ? null : ParseSystemRole(reader.GetString(4));
            string code = reader.GetString(5);
            string name = reader.GetString(6);
            long signedMinor = reader.GetInt64(7);

            nodes.Add(new AccountTreeNodeDto(
                id,
                parentId,
                code,
                name,
                kind,
                role,
                new Money(LedgerBook.ToNaturalDisplayMinor(kind, signedMinor), currency)));
        }

        if (nodes.Count == 0)
        {
            return Result<IReadOnlyList<AccountTreeNodeDto>>.Failure(LedgerPostingRules.BookNotFound());
        }

        return Result<IReadOnlyList<AccountTreeNodeDto>>.Success(nodes);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<LedgerRegisterRowDto>>> GetRegisterRowsAsync(
        StrategyId strategyId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        int boundedLimit = Math.Clamp(limit, 1, 500);
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        if (!await BookExistsAsync(conn, null, strategyId, cancellationToken).ConfigureAwait(false))
        {
            return Result<IReadOnlyList<LedgerRegisterRowDto>>.Failure(LedgerPostingRules.BookNotFound());
        }

        List<LedgerRegisterRowDto> rows = [];
        await using NpgsqlCommand cmd = new("""
            SELECT t.id,
                   t.posted_at,
                   t.description,
                   a.name,
                   a.account_kind,
                   s.currency,
                   s.amount_minor,
                   s.status
              FROM ledger_splits s
              JOIN ledger_transactions t
                ON t.id = s.transaction_id
               AND t.strategy_id = s.strategy_id
              JOIN ledger_accounts a
                ON a.id = s.account_id
               AND a.strategy_id = s.strategy_id
             WHERE s.strategy_id = @strategy_id
             ORDER BY t.posted_at DESC, t.id DESC, s.line_ordinal ASC
             LIMIT @limit;
            """, conn);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);
        cmd.Parameters.AddWithValue("limit", boundedLimit);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            TransactionId txId = new(reader.GetGuid(0));
            DateTimeOffset postedAt = reader.GetFieldValue<DateTimeOffset>(1);
            string description = reader.GetString(2);
            string accountName = reader.GetString(3);
            AccountKind kind = ParseAccountKind(reader.GetString(4));
            Currency currency = Currency.Parse(reader.GetString(5)).Value;
            long signedMinor = reader.GetInt64(6);
            SplitStatus status = ParseSplitStatus(reader.GetString(7));

            long natural = LedgerBook.ToNaturalDisplayMinor(kind, signedMinor);
            Money? moneyIn = natural > 0 ? new Money(natural, currency) : null;
            Money? moneyOut = natural < 0 ? new Money(checked(-natural), currency) : null;

            rows.Add(new LedgerRegisterRowDto(txId, postedAt, description, accountName, moneyIn, moneyOut, status));
        }

        return Result<IReadOnlyList<LedgerRegisterRowDto>>.Success(rows);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<PositionLotDto>>> GetPositionLotsAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        if (!await BookExistsAsync(conn, null, strategyId, cancellationToken).ConfigureAwait(false))
        {
            return Result<IReadOnlyList<PositionLotDto>>.Failure(LedgerPostingRules.BookNotFound());
        }

        List<PositionLotDto> lots = [];
        await using NpgsqlCommand cmd = new("""
            SELECT id, strategy_id, open_positions_account_id, currency, market_event_id,
                   option_ticker, side, contracts_opened, contracts_remaining,
                   unit_cost_minor, opening_cost_basis_minor, remaining_cost_basis_minor,
                   lot_status, opened_tx_id, staged_settlement_tx_id, settlement_key, closed_tx_id
              FROM ledger_lots
             WHERE strategy_id = @strategy_id
             ORDER BY created_at DESC, id DESC;
            """, conn);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            lots.Add(ReadLot(reader).ToDto());
        }

        return Result<IReadOnlyList<PositionLotDto>>.Success(lots);
    }

    /// <inheritdoc />
    public Task<Result<AccountTreeNodeDto>> CreateSubAccountAsync(
        CreateSubAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWithRetryAsync(async ct =>
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            if (!await BookExistsAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false))
            {
                return Result<AccountTreeNodeDto>.Failure(LedgerPostingRules.BookNotFound());
            }

            LedgerAccount? parent = await LoadAccountForUpdateAsync(conn, tx, request.StrategyId, request.ParentAccountId, ct).ConfigureAwait(false);
            if (parent is null)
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
            await InsertAccountAsync(conn, tx, child, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);

            return Result<AccountTreeNodeDto>.Success(new AccountTreeNodeDto(
                child.Id,
                child.ParentId,
                child.Code,
                child.Name,
                child.Kind,
                null,
                Money.Zero(child.Currency)));
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<TransactionId>> RecordCapitalTransferAsync(
        CapitalTransferRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWithRetryAsync(async ct =>
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            (Currency Currency, Dictionary<SystemAccountRole, AccountId> RootIds)? locked =
                await LockStrategyAccountsAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false);
            if (locked is null)
            {
                return Result<TransactionId>.Failure(LedgerPostingRules.BookNotFound());
            }

            StrategyBalancesDto? balances = await ReadBalancesInTxAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false);
            if (balances is null)
            {
                return Result<TransactionId>.Failure(LedgerPostingRules.BookNotFound());
            }

            Result<LedgerTransaction> txResult = LedgerPostingRules.BuildCapitalTransferTransaction(
                request.StrategyId,
                locked.Value.Currency,
                locked.Value.RootIds,
                balances,
                request,
                postedAt);

            if (txResult.IsFailure)
            {
                return Result<TransactionId>.Failure(txResult.Error!);
            }

            await InsertTransactionAndSplitsAsync(conn, tx, txResult.Value, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return Result<TransactionId>.Success(txResult.Value.Id);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<PositionLotDto>> RecordTradeOpenAsync(
        RecordTradeOpenRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWithRetryAsync(async ct =>
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            (Currency Currency, Dictionary<SystemAccountRole, AccountId> RootIds)? locked =
                await LockStrategyAccountsAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false);
            if (locked is null)
            {
                return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
            }

            StrategyBalancesDto? balances = await ReadBalancesInTxAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false);
            if (balances is null)
            {
                return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
            }

            Result<(LedgerTransaction Transaction, PositionLot Lot)> openResult = LedgerPostingRules.BuildTradeOpen(
                request.StrategyId,
                locked.Value.Currency,
                locked.Value.RootIds,
                balances,
                request,
                postedAt);

            if (openResult.IsFailure)
            {
                return Result<PositionLotDto>.Failure(openResult.Error!);
            }

            // Insert order satisfies FKs while the deferred zero-sum trigger validates splits at COMMIT:
            // 1. ledger_transactions -> 2. ledger_lots (FK opened_tx_id) -> 3. ledger_splits (FK transaction_id & lot_id).
            await InsertTransactionHeaderAsync(conn, tx, openResult.Value.Transaction, ct).ConfigureAwait(false);
            await InsertLotAsync(conn, tx, openResult.Value.Lot, ct).ConfigureAwait(false);
            await InsertSplitsAsync(conn, tx, openResult.Value.Transaction, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);

            return Result<PositionLotDto>.Success(openResult.Value.Lot.ToDto());
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<PositionLotDto>> RecordTradeSaleAsync(
        RecordTradeSaleRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWithRetryAsync(async ct =>
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            (Currency Currency, Dictionary<SystemAccountRole, AccountId> RootIds)? locked =
                await LockStrategyAccountsAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false);
            if (locked is null)
            {
                return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
            }

            PositionLot? lot = await LockLotAsync(conn, tx, request.StrategyId, request.LotId, ct).ConfigureAwait(false);
            if (lot is null)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.NotFound("ledger.lot_not_found", "Position was not found."));
            }

            Currency currency = locked.Value.Currency;
            if (request.GrossProceeds.Currency != currency || request.Fee.Currency != currency ||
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
                StrategyBalancesDto? balances = await ReadBalancesInTxAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false);
                if (balances is null || checked(-netCashMinor) > balances.AvailableCash.AmountMinor)
                {
                    return Result<PositionLotDto>.Failure(
                        DomainError.Conflict("ledger.insufficient_cash", "Sale fee exceeds proceeds and your free Available Cash. Protected Reserve stays untouched."));
                }
            }

            List<LedgerSplit> splits = LedgerPostingRules.BuildExitSplits(
                currency,
                locked.Value.RootIds,
                lot.Id,
                retiredBasisMinor,
                netCashMinor,
                feeMinor,
                grossPnlMinor,
                SplitStatus.Cleared,
                "Early sale");

            Result<LedgerTransaction> txResult = LedgerTransaction.Create(
                request.StrategyId,
                currency,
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

            await InsertTransactionAndSplitsAsync(conn, tx, txResult.Value, ct).ConfigureAwait(false);
            await UpdateLotAsync(conn, tx, lot, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);

            return Result<PositionLotDto>.Success(lot.ToDto());
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<PositionLotDto>> StageSettlementAsync(
        StageSettlementRequest request,
        DateTimeOffset postedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        string cleanKey = (request.SettlementKey ?? string.Empty).Trim();
        if (cleanKey.Length is < 1 or > 120)
        {
            return Task.FromResult(Result<PositionLotDto>.Failure(
                DomainError.Validation("lot.invalid_settlement_key", "Settlement reference key must be between 1 and 120 characters.")));
        }

        return ExecuteWithRetryAsync(async ct =>
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            (Currency Currency, Dictionary<SystemAccountRole, AccountId> RootIds)? locked =
                await LockStrategyAccountsAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false);
            if (locked is null)
            {
                return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
            }

            PositionLot? lot = await LockLotAsync(conn, tx, request.StrategyId, request.LotId, ct).ConfigureAwait(false);
            if (lot is null)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.NotFound("ledger.lot_not_found", "Position was not found."));
            }

            if (lot.Status == LotStatus.SettlementStaged &&
                string.Equals(lot.SettlementKey, cleanKey, StringComparison.Ordinal))
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return Result<PositionLotDto>.Success(lot.ToDto());
            }

            if (lot.Status != LotStatus.Open)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Conflict("ledger.lot_not_open", "Position is already closed or has a different staged settlement."));
            }

            Currency currency = locked.Value.Currency;
            if (request.GrossPayout.Currency != currency || request.Fee.Currency != currency ||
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
                currency,
                locked.Value.RootIds,
                lot.Id,
                retiredBasisMinor,
                netCashMinor,
                feeMinor,
                grossPnlMinor,
                SplitStatus.Pending,
                "Staged deadline settlement");

            Result<LedgerTransaction> txResult = LedgerTransaction.Create(
                request.StrategyId,
                currency,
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

            await InsertTransactionAndSplitsAsync(conn, tx, txResult.Value, ct).ConfigureAwait(false);
            await UpdateLotAsync(conn, tx, lot, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);

            return Result<PositionLotDto>.Success(lot.ToDto());
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Result<PositionLotDto>> ConfirmSettlementAsync(
        ConfirmSettlementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteWithRetryAsync(async ct =>
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

            (Currency Currency, Dictionary<SystemAccountRole, AccountId> RootIds)? locked =
                await LockStrategyAccountsAsync(conn, tx, request.StrategyId, ct).ConfigureAwait(false);
            if (locked is null)
            {
                return Result<PositionLotDto>.Failure(LedgerPostingRules.BookNotFound());
            }

            PositionLot? lot = await LockLotAsync(conn, tx, request.StrategyId, request.LotId, ct).ConfigureAwait(false);
            if (lot is null)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.NotFound("ledger.lot_not_found", "Position was not found."));
            }

            if (lot.Status == LotStatus.Closed)
            {
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return Result<PositionLotDto>.Success(lot.ToDto());
            }

            if (lot.Status != LotStatus.SettlementStaged || !lot.StagedSettlementTransactionId.HasValue)
            {
                return Result<PositionLotDto>.Failure(
                    DomainError.Conflict("ledger.not_staged", "No staged deadline settlement exists to confirm."));
            }

            TransactionId stagedTxId = lot.StagedSettlementTransactionId.Value;
            Result confirm = lot.ConfirmSettlement(stagedTxId);
            if (confirm.IsFailure)
            {
                return Result<PositionLotDto>.Failure(confirm.Error!);
            }

            await using (NpgsqlCommand clearCmd = new("""
                UPDATE ledger_splits
                   SET status = 'cleared'
                 WHERE strategy_id = @strategy_id
                   AND transaction_id = @transaction_id
                   AND status = 'pending';
                """, conn, tx))
            {
                clearCmd.Parameters.AddWithValue("strategy_id", request.StrategyId.Value);
                clearCmd.Parameters.AddWithValue("transaction_id", stagedTxId.Value);
                int updatedSplits = await clearCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                if (updatedSplits < 2)
                {
                    return Result<PositionLotDto>.Failure(
                        DomainError.NotFound("ledger.tx_not_found", "Staged settlement entry was not found."));
                }
            }

            await UpdateLotAsync(conn, tx, lot, ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);

            return Result<PositionLotDto>.Success(lot.ToDto());
        }, cancellationToken);
    }

    private static async Task<Result<T>> ExecuteWithRetryAsync<T>(
        Func<CancellationToken, Task<Result<T>>> operation,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await operation(cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState is "40001" or "40P01" && attempt < MaxTransientRetries)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(15 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                return Result<T>.Failure(MapUniqueViolation(ex));
            }
            catch (PostgresException ex) when (ex.SqlState == "23514")
            {
                return Result<T>.Failure(
                    DomainError.Validation("ledger.constraint_violation", "Ledger operation violated an accounting integrity rule."));
            }
        }
    }

    private static DomainError MapUniqueViolation(PostgresException ex) => ex.ConstraintName switch
    {
        "ledger_books_pkey" => DomainError.Conflict("ledger.already_provisioned", "A trading ledger already exists for this strategy."),
        "ledger_accounts_unique_code_key" => DomainError.Conflict("ledger.duplicate_code", "An account with that code already exists."),
        "ledger_accounts_unique_sibling_name_key" => DomainError.Conflict("ledger.duplicate_name", "A sub-account with that name already exists under this parent."),
        "ledger_lots_idempotent_settlement_key" => DomainError.Conflict("ledger.duplicate_settlement", "A settlement with that reference key already exists for this position."),
        _ => DomainError.Conflict("ledger.conflict", "A conflicting ledger record already exists."),
    };

    private static async Task<bool> BookExistsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        StrategyId strategyId,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new("SELECT EXISTS (SELECT 1 FROM ledger_books WHERE strategy_id = @strategy_id);", conn, tx);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);
        object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is true;
    }

    private static async Task<(Currency Currency, Dictionary<SystemAccountRole, AccountId> RootIds)?> LockStrategyAccountsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        StrategyId strategyId,
        CancellationToken ct)
    {
        Dictionary<SystemAccountRole, AccountId> roots = [];
        Currency? currency = null;

        await using NpgsqlCommand cmd = new(LockAccountsSql, conn, tx);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            AccountId id = new(reader.GetGuid(0));
            if (!reader.IsDBNull(1))
            {
                roots[ParseSystemRole(reader.GetString(1))] = id;
            }

            currency ??= Currency.Parse(reader.GetString(2)).Value;
        }

        if (currency is null || roots.Count == 0)
        {
            return null;
        }

        return (currency.Value, roots);
    }

    private static async Task<LedgerAccount?> LoadAccountForUpdateAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        StrategyId strategyId,
        AccountId accountId,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new("""
            SELECT id, strategy_id, parent_id, currency, account_kind, system_role, code, name, description
              FROM ledger_accounts
             WHERE strategy_id = @strategy_id
               AND id = @id
               FOR NO KEY UPDATE;
            """, conn, tx);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);
        cmd.Parameters.AddWithValue("id", accountId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return LedgerAccount.Rehydrate(
            new AccountId(reader.GetGuid(0)),
            new StrategyId(reader.GetGuid(1)),
            reader.IsDBNull(2) ? null : new AccountId(reader.GetGuid(2)),
            Currency.Parse(reader.GetString(3)).Value,
            ParseAccountKind(reader.GetString(4)),
            reader.IsDBNull(5) ? null : ParseSystemRole(reader.GetString(5)),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8));
    }

    private static async Task<PositionLot?> LockLotAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        StrategyId strategyId,
        LotId lotId,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new(LockLotSql, conn, tx);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);
        cmd.Parameters.AddWithValue("lot_id", lotId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadLot(reader) : null;
    }

    private static PositionLot ReadLot(NpgsqlDataReader reader)
    {
        Currency currency = Currency.Parse(reader.GetString(3)).Value;
        return PositionLot.Rehydrate(
            new LotId(reader.GetGuid(0)),
            new StrategyId(reader.GetGuid(1)),
            new AccountId(reader.GetGuid(2)),
            currency,
            new MarketEventId(reader.GetGuid(4)),
            reader.GetString(5),
            ParsePositionSide(reader.GetString(6)),
            reader.GetInt64(7),
            reader.GetInt64(8),
            new Money(reader.GetInt64(9), currency),
            new Money(reader.GetInt64(10), currency),
            new Money(reader.GetInt64(11), currency),
            ParseLotStatus(reader.GetString(12)),
            new TransactionId(reader.GetGuid(13)),
            reader.IsDBNull(14) ? null : new TransactionId(reader.GetGuid(14)),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : new TransactionId(reader.GetGuid(16)));
    }

    private static async Task<StrategyBalancesDto?> ReadBalancesInTxAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        StrategyId strategyId,
        CancellationToken ct)
    {
        Dictionary<SystemAccountRole, long> roleTotals = [];
        Currency? currency = null;

        await using NpgsqlCommand cmd = new(AccountTreeRollupSql, conn, tx);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            currency ??= Currency.Parse(reader.GetString(2)).Value;
            if (!reader.IsDBNull(4))
            {
                roleTotals[ParseSystemRole(reader.GetString(4))] = reader.GetInt64(7);
            }
        }

        return currency.HasValue
            ? LedgerBook.ComputeBalances(strategyId, currency.Value, roleTotals)
            : null;
    }

    private static async Task InsertAccountAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        LedgerAccount acct,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new("""
            INSERT INTO ledger_accounts
                (id, strategy_id, parent_id, currency, account_kind, system_role, code, name, description)
            VALUES
                (@id, @strategy_id, @parent_id, @currency, @account_kind, @system_role, @code, @name, @description);
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", acct.Id.Value);
        cmd.Parameters.AddWithValue("strategy_id", acct.StrategyId.Value);
        cmd.Parameters.AddWithValue("parent_id", (object?)acct.ParentId?.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("currency", acct.Currency.Code);
        cmd.Parameters.AddWithValue("account_kind", ToSql(acct.Kind));
        cmd.Parameters.AddWithValue("system_role", acct.SystemRole.HasValue ? ToSql(acct.SystemRole.Value) : DBNull.Value);
        cmd.Parameters.AddWithValue("code", acct.Code);
        cmd.Parameters.AddWithValue("name", acct.Name);
        cmd.Parameters.AddWithValue("description", acct.Description);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertTransactionAndSplitsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        LedgerTransaction ledgerTx,
        CancellationToken ct)
    {
        await InsertTransactionHeaderAsync(conn, tx, ledgerTx, ct).ConfigureAwait(false);
        await InsertSplitsAsync(conn, tx, ledgerTx, ct).ConfigureAwait(false);
    }

    private static async Task InsertTransactionHeaderAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        LedgerTransaction ledgerTx,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new("""
            INSERT INTO ledger_transactions
                (id, strategy_id, currency, entry_kind, description, external_ref, reverses_transaction_id, posted_at)
            VALUES
                (@id, @strategy_id, @currency, @entry_kind, @description, @external_ref, @reverses_transaction_id, @posted_at);
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", ledgerTx.Id.Value);
        cmd.Parameters.AddWithValue("strategy_id", ledgerTx.StrategyId.Value);
        cmd.Parameters.AddWithValue("currency", ledgerTx.Currency.Code);
        cmd.Parameters.AddWithValue("entry_kind", ToSql(ledgerTx.EntryKind));
        cmd.Parameters.AddWithValue("description", ledgerTx.Description);
        cmd.Parameters.AddWithValue("external_ref", (object?)ledgerTx.ExternalRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("reverses_transaction_id", (object?)ledgerTx.ReversesTransactionId?.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("posted_at", ledgerTx.PostedAt);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task InsertSplitsAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        LedgerTransaction ledgerTx,
        CancellationToken ct)
    {
        for (int i = 0; i < ledgerTx.Splits.Count; i++)
        {
            LedgerSplit split = ledgerTx.Splits[i];
            await using NpgsqlCommand cmd = new("""
                INSERT INTO ledger_splits
                    (id, transaction_id, strategy_id, account_id, lot_id, currency, line_ordinal, amount_minor, status, memo, reconciled_at)
                VALUES
                    (@id, @transaction_id, @strategy_id, @account_id, @lot_id, @currency, @line_ordinal, @amount_minor, @status, @memo, @reconciled_at);
                """, conn, tx);
            cmd.Parameters.AddWithValue("id", split.Id);
            cmd.Parameters.AddWithValue("transaction_id", ledgerTx.Id.Value);
            cmd.Parameters.AddWithValue("strategy_id", ledgerTx.StrategyId.Value);
            cmd.Parameters.AddWithValue("account_id", split.AccountId.Value);
            cmd.Parameters.AddWithValue("lot_id", (object?)split.LotId?.Value ?? DBNull.Value);
            cmd.Parameters.AddWithValue("currency", split.SignedAmount.Currency.Code);
            cmd.Parameters.AddWithValue("line_ordinal", i);
            cmd.Parameters.AddWithValue("amount_minor", split.SignedAmount.AmountMinor);
            cmd.Parameters.AddWithValue("status", ToSql(split.Status));
            cmd.Parameters.AddWithValue("memo", split.Memo);
            cmd.Parameters.AddWithValue("reconciled_at", (object?)split.ReconciledAt ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task InsertLotAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        PositionLot lot,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new("""
            INSERT INTO ledger_lots
                (id, strategy_id, open_positions_account_id, currency, market_event_id,
                 option_ticker, side, contracts_opened, contracts_remaining,
                 unit_cost_minor, opening_cost_basis_minor, remaining_cost_basis_minor,
                 lot_status, opened_tx_id, staged_settlement_tx_id, settlement_key, closed_tx_id)
            VALUES
                (@id, @strategy_id, @open_positions_account_id, @currency, @market_event_id,
                 @option_ticker, @side, @contracts_opened, @contracts_remaining,
                 @unit_cost_minor, @opening_cost_basis_minor, @remaining_cost_basis_minor,
                 @lot_status, @opened_tx_id, @staged_settlement_tx_id, @settlement_key, @closed_tx_id);
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", lot.Id.Value);
        cmd.Parameters.AddWithValue("strategy_id", lot.StrategyId.Value);
        cmd.Parameters.AddWithValue("open_positions_account_id", lot.OpenPositionsAccountId.Value);
        cmd.Parameters.AddWithValue("currency", lot.Currency.Code);
        cmd.Parameters.AddWithValue("market_event_id", lot.MarketEventId.Value);
        cmd.Parameters.AddWithValue("option_ticker", lot.OptionTicker);
        cmd.Parameters.AddWithValue("side", ToSql(lot.Side));
        cmd.Parameters.AddWithValue("contracts_opened", lot.ContractsOpened);
        cmd.Parameters.AddWithValue("contracts_remaining", lot.ContractsRemaining);
        cmd.Parameters.AddWithValue("unit_cost_minor", lot.UnitCost.AmountMinor);
        cmd.Parameters.AddWithValue("opening_cost_basis_minor", lot.OpeningCostBasis.AmountMinor);
        cmd.Parameters.AddWithValue("remaining_cost_basis_minor", lot.RemainingCostBasis.AmountMinor);
        cmd.Parameters.AddWithValue("lot_status", ToSql(lot.Status));
        cmd.Parameters.AddWithValue("opened_tx_id", lot.OpenedTransactionId.Value);
        cmd.Parameters.AddWithValue("staged_settlement_tx_id", (object?)lot.StagedSettlementTransactionId?.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("settlement_key", (object?)lot.SettlementKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("closed_tx_id", (object?)lot.ClosedTransactionId?.Value ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task UpdateLotAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        PositionLot lot,
        CancellationToken ct)
    {
        await using NpgsqlCommand cmd = new("""
            UPDATE ledger_lots
               SET contracts_remaining = @contracts_remaining,
                   remaining_cost_basis_minor = @remaining_cost_basis_minor,
                   lot_status = @lot_status,
                   staged_settlement_tx_id = @staged_settlement_tx_id,
                   settlement_key = @settlement_key,
                   closed_tx_id = @closed_tx_id
             WHERE strategy_id = @strategy_id
               AND id = @id;
            """, conn, tx);
        cmd.Parameters.AddWithValue("contracts_remaining", lot.ContractsRemaining);
        cmd.Parameters.AddWithValue("remaining_cost_basis_minor", lot.RemainingCostBasis.AmountMinor);
        cmd.Parameters.AddWithValue("lot_status", ToSql(lot.Status));
        cmd.Parameters.AddWithValue("staged_settlement_tx_id", (object?)lot.StagedSettlementTransactionId?.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("settlement_key", (object?)lot.SettlementKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("closed_tx_id", (object?)lot.ClosedTransactionId?.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("strategy_id", lot.StrategyId.Value);
        cmd.Parameters.AddWithValue("id", lot.Id.Value);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static string ToSql(AccountKind kind) => kind switch
    {
        AccountKind.Asset => "asset",
        AccountKind.Equity => "equity",
        AccountKind.Income => "income",
        AccountKind.Expense => "expense",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported account kind."),
    };

    internal static AccountKind ParseAccountKind(string value) => value switch
    {
        "asset" => AccountKind.Asset,
        "equity" => AccountKind.Equity,
        "income" => AccountKind.Income,
        "expense" => AccountKind.Expense,
        _ => throw new InvalidOperationException($"Unknown SQL account_kind '{value}'."),
    };

    internal static string ToSql(SystemAccountRole role) => role switch
    {
        SystemAccountRole.AvailableCash => "available_cash",
        SystemAccountRole.ProtectedReserve => "protected_reserve",
        SystemAccountRole.OpenPositions => "open_positions",
        SystemAccountRole.Deposits => "deposits",
        SystemAccountRole.Withdrawals => "withdrawals",
        SystemAccountRole.TradingGains => "trading_gains",
        SystemAccountRole.TradingLosses => "trading_losses",
        SystemAccountRole.TradingAndVenueFees => "trading_and_venue_fees",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported system role."),
    };

    internal static SystemAccountRole ParseSystemRole(string value) => value switch
    {
        "available_cash" => SystemAccountRole.AvailableCash,
        "protected_reserve" => SystemAccountRole.ProtectedReserve,
        "open_positions" => SystemAccountRole.OpenPositions,
        "deposits" => SystemAccountRole.Deposits,
        "withdrawals" => SystemAccountRole.Withdrawals,
        "trading_gains" => SystemAccountRole.TradingGains,
        "trading_losses" => SystemAccountRole.TradingLosses,
        "trading_and_venue_fees" => SystemAccountRole.TradingAndVenueFees,
        _ => throw new InvalidOperationException($"Unknown SQL system_role '{value}'."),
    };

    internal static string ToSql(LedgerEntryKind kind) => kind switch
    {
        LedgerEntryKind.OpeningFunding => "opening_funding",
        LedgerEntryKind.Deposit => "deposit",
        LedgerEntryKind.Withdrawal => "withdrawal",
        LedgerEntryKind.ReserveTransfer => "reserve_transfer",
        LedgerEntryKind.CashReallocation => "cash_reallocation",
        LedgerEntryKind.TradeOpen => "trade_open",
        LedgerEntryKind.TradeSale => "trade_sale",
        LedgerEntryKind.Settlement => "settlement",
        LedgerEntryKind.Reversal => "reversal",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported entry kind."),
    };

    internal static string ToSql(PositionSide side) => side switch
    {
        PositionSide.Yes => "yes",
        PositionSide.No => "no",
        _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unsupported position side."),
    };

    internal static PositionSide ParsePositionSide(string value) => value switch
    {
        "yes" => PositionSide.Yes,
        "no" => PositionSide.No,
        _ => throw new InvalidOperationException($"Unknown SQL side '{value}'."),
    };

    internal static string ToSql(LotStatus status) => status switch
    {
        LotStatus.Open => "open",
        LotStatus.SettlementStaged => "settlement_staged",
        LotStatus.Closed => "closed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported lot status."),
    };

    internal static LotStatus ParseLotStatus(string value) => value switch
    {
        "open" => LotStatus.Open,
        "settlement_staged" => LotStatus.SettlementStaged,
        "closed" => LotStatus.Closed,
        _ => throw new InvalidOperationException($"Unknown SQL lot_status '{value}'."),
    };

    internal static string ToSql(SplitStatus status) => status switch
    {
        SplitStatus.Pending => "pending",
        SplitStatus.Cleared => "cleared",
        SplitStatus.Reconciled => "reconciled",
        SplitStatus.Voided => "voided",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported split status."),
    };

    internal static SplitStatus ParseSplitStatus(string value) => value switch
    {
        "pending" => SplitStatus.Pending,
        "cleared" => SplitStatus.Cleared,
        "reconciled" => SplitStatus.Reconciled,
        "voided" => SplitStatus.Voided,
        _ => throw new InvalidOperationException($"Unknown SQL split status '{value}'."),
    };
}
