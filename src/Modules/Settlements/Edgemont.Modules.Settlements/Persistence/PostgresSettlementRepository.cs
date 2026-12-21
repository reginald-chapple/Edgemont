using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.SharedKernel;
using Npgsql;

namespace Edgemont.Modules.Settlements.Persistence;

/// <summary>
/// PostgreSQL 19 (<see cref="NpgsqlDataSource"/>) adapter for migration <c>0008_settlement_events.sql</c>.
/// Uses parameterized queries, <c>ON CONFLICT (lot_id, settlement_event_key)</c> idempotency,
/// and <c>FOR NO KEY UPDATE</c> row locking on confirmation.
/// </summary>
public sealed class PostgresSettlementRepository : ISettlementRepository
{
    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Initializes a new instance of <see cref="PostgresSettlementRepository"/>.</summary>
    public PostgresSettlementRepository(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task<SettlementEventDto> UpsertStagedSettlementAsync(
        SettlementEventDto settlement,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settlement);

        const string sql = """
            INSERT INTO settlement_events (
                id, strategy_id, lot_id, market_event_id, settlement_event_key, ledger_tx_id,
                resolved_outcome, payout_per_contract_minor, settlement_fee_minor, status,
                created_at_epoch, confirmed_at_epoch
            )
            VALUES (
                @id, @strategy_id, @lot_id, @market_event_id, @settlement_event_key, @ledger_tx_id,
                @resolved_outcome, @payout_per_contract_minor, @settlement_fee_minor, @status,
                @created_at_epoch, @confirmed_at_epoch
            )
            ON CONFLICT (lot_id, settlement_event_key) DO NOTHING;

            SELECT id, strategy_id, lot_id, market_event_id, settlement_event_key, ledger_tx_id,
                   resolved_outcome, payout_per_contract_minor, settlement_fee_minor, status,
                   created_at_epoch, confirmed_at_epoch
            FROM settlement_events
            WHERE lot_id = @lot_id AND settlement_event_key = @settlement_event_key;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);

        cmd.Parameters.AddWithValue("id", settlement.SettlementEventId);
        cmd.Parameters.AddWithValue("strategy_id", settlement.StrategyId.Value);
        cmd.Parameters.AddWithValue("lot_id", settlement.LotId.Value);
        cmd.Parameters.AddWithValue("market_event_id", settlement.MarketEventId.Value);
        cmd.Parameters.AddWithValue("settlement_event_key", settlement.SettlementEventKey);
        cmd.Parameters.AddWithValue("ledger_tx_id", settlement.LedgerTransactionId.Value);
        cmd.Parameters.AddWithValue("resolved_outcome", settlement.ResolvedOutcome == PositionSide.Yes ? "yes" : "no");
        cmd.Parameters.AddWithValue("payout_per_contract_minor", settlement.PayoutPerContract.AmountMinor);
        cmd.Parameters.AddWithValue("settlement_fee_minor", settlement.SettlementFee.AmountMinor);
        cmd.Parameters.AddWithValue("status", settlement.Status.ToSlug());
        cmd.Parameters.AddWithValue("created_at_epoch", settlement.CreatedAt.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("confirmed_at_epoch", (object?)settlement.ConfirmedAt?.ToUnixTimeSeconds() ?? DBNull.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadSettlement(reader)
            : settlement;
    }

    /// <inheritdoc />
    public async Task<SettlementEventDto?> GetByLotIdAsync(LotId lotId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, lot_id, market_event_id, settlement_event_key, ledger_tx_id,
                   resolved_outcome, payout_per_contract_minor, settlement_fee_minor, status,
                   created_at_epoch, confirmed_at_epoch
            FROM settlement_events
            WHERE lot_id = @lot_id
            ORDER BY created_at_epoch DESC
            LIMIT 1;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("lot_id", lotId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSettlement(reader) : null;
    }

    /// <inheritdoc />
    public async Task<SettlementEventDto?> GetByLotAndKeyAsync(
        LotId lotId,
        string settlementEventKey,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, lot_id, market_event_id, settlement_event_key, ledger_tx_id,
                   resolved_outcome, payout_per_contract_minor, settlement_fee_minor, status,
                   created_at_epoch, confirmed_at_epoch
            FROM settlement_events
            WHERE lot_id = @lot_id AND settlement_event_key = @settlement_event_key;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("lot_id", lotId.Value);
        cmd.Parameters.AddWithValue("settlement_event_key", settlementEventKey);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadSettlement(reader) : null;
    }

    /// <inheritdoc />
    public async Task<SettlementEventDto> MarkConfirmedAsync(
        Guid settlementEventId,
        DateTimeOffset confirmedAt,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE settlement_events
            SET status = 'confirmed',
                confirmed_at_epoch = COALESCE(confirmed_at_epoch, @confirmed_at_epoch)
            WHERE id = @id
            RETURNING id, strategy_id, lot_id, market_event_id, settlement_event_key, ledger_tx_id,
                      resolved_outcome, payout_per_contract_minor, settlement_fee_minor, status,
                      created_at_epoch, confirmed_at_epoch;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        const string lockSql = "SELECT id FROM settlement_events WHERE id = @id FOR NO KEY UPDATE;";
        await using (NpgsqlCommand lockCmd = new(lockSql, conn, tx))
        {
            lockCmd.Parameters.AddWithValue("id", settlementEventId);
            await lockCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        await using NpgsqlCommand cmd = new(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", settlementEventId);
        cmd.Parameters.AddWithValue("confirmed_at_epoch", confirmedAt.ToUnixTimeSeconds());

        SettlementEventDto? result = null;
        await using (NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                result = ReadSettlement(reader);
            }
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result ?? throw new InvalidOperationException($"Settlement event {settlementEventId} not found.");
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SettlementEventDto>> ListSettlementsByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, lot_id, market_event_id, settlement_event_key, ledger_tx_id,
                   resolved_outcome, payout_per_contract_minor, settlement_fee_minor, status,
                   created_at_epoch, confirmed_at_epoch
            FROM settlement_events
            WHERE strategy_id = @strategy_id
            ORDER BY created_at_epoch DESC;
            """;

        List<SettlementEventDto> list = [];
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(ReadSettlement(reader));
        }

        return list;
    }

    /// <inheritdoc />
    public async Task<ForecastAccuracyScoreDto> UpsertAccuracyScoreAsync(
        ForecastAccuracyScoreDto score,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(score);

        const string sql = """
            INSERT INTO forecast_accuracy_scores (
                id, strategy_id, forecast_id, market_event_id, accuracy_score, market_accuracy_score,
                settled_option_count, correct_calls, beat_market, verdict_label, settled_summary, scored_at_epoch
            )
            VALUES (
                @id, @strategy_id, @forecast_id, @market_event_id, @accuracy_score, @market_accuracy_score,
                @settled_option_count, @correct_calls, @beat_market, @verdict_label, @settled_summary, @scored_at_epoch
            )
            ON CONFLICT (forecast_id) DO UPDATE SET
                accuracy_score = EXCLUDED.accuracy_score,
                market_accuracy_score = EXCLUDED.market_accuracy_score,
                settled_option_count = EXCLUDED.settled_option_count,
                correct_calls = EXCLUDED.correct_calls,
                beat_market = EXCLUDED.beat_market,
                verdict_label = EXCLUDED.verdict_label,
                settled_summary = EXCLUDED.settled_summary,
                scored_at_epoch = EXCLUDED.scored_at_epoch
            RETURNING id;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);

        cmd.Parameters.AddWithValue("id", score.ScoreId);
        cmd.Parameters.AddWithValue("strategy_id", score.StrategyId.Value);
        cmd.Parameters.AddWithValue("forecast_id", score.ForecastId.Value);
        cmd.Parameters.AddWithValue("market_event_id", score.MarketEventId.Value);
        cmd.Parameters.AddWithValue("accuracy_score", score.AccuracyScore);
        cmd.Parameters.AddWithValue("market_accuracy_score", (object?)score.MarketAccuracyScore ?? DBNull.Value);
        cmd.Parameters.AddWithValue("settled_option_count", score.SettledOptionCount);
        cmd.Parameters.AddWithValue("correct_calls", score.CorrectCalls);
        cmd.Parameters.AddWithValue("beat_market", (object?)score.BeatMarket ?? DBNull.Value);
        cmd.Parameters.AddWithValue("verdict_label", score.VerdictLabel);
        cmd.Parameters.AddWithValue("settled_summary", score.SettledSummary);
        cmd.Parameters.AddWithValue("scored_at_epoch", score.ScoredAt.ToUnixTimeSeconds());

        object? idObj = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return idObj is Guid persistedId ? score with { ScoreId = persistedId } : score;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ForecastAccuracyScoreDto>> ListAccuracyScoresByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, forecast_id, market_event_id, accuracy_score, market_accuracy_score,
                   settled_option_count, correct_calls, beat_market, verdict_label, settled_summary, scored_at_epoch
            FROM forecast_accuracy_scores
            WHERE strategy_id = @strategy_id
            ORDER BY scored_at_epoch DESC;
            """;

        List<ForecastAccuracyScoreDto> list = [];
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new ForecastAccuracyScoreDto(
                ScoreId: reader.GetGuid(0),
                StrategyId: new StrategyId(reader.GetGuid(1)),
                ForecastId: new ForecastId(reader.GetGuid(2)),
                MarketEventId: new MarketEventId(reader.GetGuid(3)),
                AccuracyScore: reader.GetDouble(4),
                MarketAccuracyScore: reader.IsDBNull(5) ? null : reader.GetDouble(5),
                SettledOptionCount: reader.GetInt32(6),
                CorrectCalls: reader.GetInt32(7),
                BeatMarket: reader.IsDBNull(8) ? null : reader.GetBoolean(8),
                VerdictLabel: reader.GetString(9),
                SettledSummary: reader.GetString(10),
                ScoredAt: DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(11))));
        }

        return list;
    }

    private static SettlementEventDto ReadSettlement(NpgsqlDataReader r)
    {
        PositionSide outcome = string.Equals(r.GetString(6), "yes", StringComparison.OrdinalIgnoreCase)
            ? PositionSide.Yes
            : PositionSide.No;
        SettlementStatus status = SettlementEnumExtensions.ParseSettlementStatus(r.GetString(9)).Value;
        return new SettlementEventDto(
            SettlementEventId: r.GetGuid(0),
            StrategyId: new StrategyId(r.GetGuid(1)),
            LotId: new LotId(r.GetGuid(2)),
            MarketEventId: new MarketEventId(r.GetGuid(3)),
            SettlementEventKey: r.GetString(4),
            LedgerTransactionId: new TransactionId(r.GetGuid(5)),
            ResolvedOutcome: outcome,
            PayoutPerContract: new Money(r.GetInt64(7), Currency.Usd),
            SettlementFee: new Money(r.GetInt64(8), Currency.Usd),
            Status: status,
            CreatedAt: DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(10)),
            ConfirmedAt: r.IsDBNull(11) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(11)));
    }
}
