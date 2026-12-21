using System.Text.Json;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.SharedKernel;
using Npgsql;
using NpgsqlTypes;

namespace Edgemont.Modules.Playbooks.Persistence;

/// <summary>
/// PostgreSQL 19 (<see cref="NpgsqlDataSource"/>) adapter for migration <c>0006_playbook_forecasts.sql</c>.
/// Uses parameterized queries and atomic <c>ON CONFLICT (plan_pick_id) DO UPDATE</c> upserts.
/// </summary>
public sealed class PostgresPlaybookForecastRepository : IPlaybookForecastRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Initializes a new instance of <see cref="PostgresPlaybookForecastRepository"/>.</summary>
    public PostgresPlaybookForecastRepository(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task<PlaybookForecastDto> UpsertAsync(PlaybookForecastDto forecast, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(forecast);

        const string sql = """
            INSERT INTO playbook_forecasts (
                id, strategy_id, plan_id, plan_pick_id, market_event_id, archetype_slug, currency,
                inputs_json, options_json, recommendations_json, margin_adjusted, summary_text,
                recommended_action, effective_envelope_minor, recommended_ticker, recommended_side,
                recommended_contracts, recommended_unit_cost_minor, recommended_fee_minor,
                recommended_total_cost_minor, confirmed_lot_id, confirmed_tx_id, status,
                created_at_epoch, updated_at_epoch
            )
            VALUES (
                @id, @strategy_id, @plan_id, @plan_pick_id, @market_event_id, @archetype_slug, @currency,
                @inputs_json, @options_json, @recommendations_json, @margin_adjusted, @summary_text,
                @recommended_action, @effective_envelope_minor, @recommended_ticker, @recommended_side,
                @recommended_contracts, @recommended_unit_cost_minor, @recommended_fee_minor,
                @recommended_total_cost_minor, @confirmed_lot_id, @confirmed_tx_id, @status,
                @created_at_epoch, @updated_at_epoch
            )
            ON CONFLICT (plan_pick_id) DO UPDATE SET
                archetype_slug = EXCLUDED.archetype_slug,
                currency = EXCLUDED.currency,
                inputs_json = EXCLUDED.inputs_json,
                options_json = EXCLUDED.options_json,
                recommendations_json = EXCLUDED.recommendations_json,
                margin_adjusted = EXCLUDED.margin_adjusted,
                summary_text = EXCLUDED.summary_text,
                recommended_action = EXCLUDED.recommended_action,
                effective_envelope_minor = EXCLUDED.effective_envelope_minor,
                recommended_ticker = EXCLUDED.recommended_ticker,
                recommended_side = EXCLUDED.recommended_side,
                recommended_contracts = EXCLUDED.recommended_contracts,
                recommended_unit_cost_minor = EXCLUDED.recommended_unit_cost_minor,
                recommended_fee_minor = EXCLUDED.recommended_fee_minor,
                recommended_total_cost_minor = EXCLUDED.recommended_total_cost_minor,
                confirmed_lot_id = EXCLUDED.confirmed_lot_id,
                confirmed_tx_id = EXCLUDED.confirmed_tx_id,
                status = EXCLUDED.status,
                updated_at_epoch = EXCLUDED.updated_at_epoch
            RETURNING id, created_at_epoch;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);

        cmd.Parameters.AddWithValue("id", forecast.ForecastId.Value);
        cmd.Parameters.AddWithValue("strategy_id", forecast.StrategyId.Value);
        cmd.Parameters.AddWithValue("plan_id", forecast.PlanId.Value);
        cmd.Parameters.AddWithValue("plan_pick_id", forecast.PlanPickId.Value);
        cmd.Parameters.AddWithValue("market_event_id", forecast.MarketEventId.Value);
        cmd.Parameters.AddWithValue("archetype_slug", forecast.ArchetypeSlug.ToSlug());
        cmd.Parameters.AddWithValue("currency", forecast.Currency.Code);
        cmd.Parameters.Add(new NpgsqlParameter("inputs_json", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(forecast.Inputs, JsonOptions),
        });
        cmd.Parameters.Add(new NpgsqlParameter("options_json", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(forecast.Options, JsonOptions),
        });
        cmd.Parameters.Add(new NpgsqlParameter("recommendations_json", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(forecast.Recommendations, JsonOptions),
        });
        cmd.Parameters.AddWithValue("margin_adjusted", forecast.MarginAdjusted);
        cmd.Parameters.AddWithValue("summary_text", forecast.SummaryText);
        cmd.Parameters.AddWithValue("recommended_action", forecast.RecommendedAction.ToSlug());
        cmd.Parameters.AddWithValue("effective_envelope_minor", forecast.EffectiveEnvelope.AmountMinor);
        cmd.Parameters.AddWithValue("recommended_ticker", (object?)forecast.RecommendedTicker ?? DBNull.Value);
        cmd.Parameters.AddWithValue(
            "recommended_side",
            forecast.RecommendedSide.HasValue
                ? (forecast.RecommendedSide.Value == PositionSide.Yes ? "yes" : "no")
                : DBNull.Value);
        cmd.Parameters.AddWithValue("recommended_contracts", forecast.RecommendedContracts);
        cmd.Parameters.AddWithValue("recommended_unit_cost_minor", forecast.RecommendedUnitCost.AmountMinor);
        cmd.Parameters.AddWithValue("recommended_fee_minor", forecast.RecommendedFee.AmountMinor);
        cmd.Parameters.AddWithValue("recommended_total_cost_minor", forecast.RecommendedTotalCost.AmountMinor);
        cmd.Parameters.AddWithValue("confirmed_lot_id", (object?)forecast.ConfirmedLotId?.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("confirmed_tx_id", (object?)forecast.ConfirmedTransactionId?.Value ?? DBNull.Value);
        cmd.Parameters.AddWithValue("status", forecast.Status.ToSlug());
        cmd.Parameters.AddWithValue("created_at_epoch", forecast.CreatedAt.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("updated_at_epoch", forecast.UpdatedAt.ToUnixTimeSeconds());

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            Guid persistedId = reader.GetGuid(0);
            long createdEpoch = reader.GetInt64(1);
            return forecast with
            {
                ForecastId = new ForecastId(persistedId),
                CreatedAt = DateTimeOffset.FromUnixTimeSeconds(createdEpoch),
            };
        }

        return forecast;
    }

    /// <inheritdoc />
    public async Task<PlaybookForecastDto?> GetByPickIdAsync(PlanPickId planPickId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, plan_id, plan_pick_id, market_event_id, archetype_slug, currency,
                   inputs_json, options_json, recommendations_json, margin_adjusted, summary_text,
                   recommended_action, effective_envelope_minor, recommended_ticker, recommended_side,
                   recommended_contracts, recommended_unit_cost_minor, recommended_fee_minor,
                   recommended_total_cost_minor, confirmed_lot_id, confirmed_tx_id, status,
                   created_at_epoch, updated_at_epoch
            FROM playbook_forecasts
            WHERE plan_pick_id = @plan_pick_id;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("plan_pick_id", planPickId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRow(reader)
            : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PlaybookForecastDto>> ListByStrategyIdAsync(StrategyId strategyId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, plan_id, plan_pick_id, market_event_id, archetype_slug, currency,
                   inputs_json, options_json, recommendations_json, margin_adjusted, summary_text,
                   recommended_action, effective_envelope_minor, recommended_ticker, recommended_side,
                   recommended_contracts, recommended_unit_cost_minor, recommended_fee_minor,
                   recommended_total_cost_minor, confirmed_lot_id, confirmed_tx_id, status,
                   created_at_epoch, updated_at_epoch
            FROM playbook_forecasts
            WHERE strategy_id = @strategy_id
            ORDER BY updated_at_epoch DESC;
            """;

        List<PlaybookForecastDto> rows = [];
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadRow(reader));
        }

        return rows;
    }

    private static PlaybookForecastDto ReadRow(NpgsqlDataReader r)
    {
        Currency currency = Currency.Parse(r.GetString(6)).Value;
        ArchetypeSlug archetype = MarketEventEnumExtensions.ParseArchetypeSlug(r.GetString(5)).Value;
        PlaybookAction action = PlaybookEnumExtensions.ParsePlaybookAction(r.GetString(12)).Value;
        PlaybookForecastStatus status = PlaybookEnumExtensions.ParseForecastStatus(r.GetString(22)).Value;

        Dictionary<string, double> inputs = JsonSerializer.Deserialize<Dictionary<string, double>>(r.GetString(7), JsonOptions) ?? [];
        List<PlaybookOptionAnalysisDto> options = JsonSerializer.Deserialize<List<PlaybookOptionAnalysisDto>>(r.GetString(8), JsonOptions) ?? [];
        List<TradeRecommendationDto> recs = JsonSerializer.Deserialize<List<TradeRecommendationDto>>(r.GetString(9), JsonOptions) ?? [];

        PositionSide? side = r.IsDBNull(15)
            ? null
            : string.Equals(r.GetString(15), "yes", StringComparison.OrdinalIgnoreCase)
                ? PositionSide.Yes
                : PositionSide.No;

        return new PlaybookForecastDto(
            ForecastId: new ForecastId(r.GetGuid(0)),
            StrategyId: new StrategyId(r.GetGuid(1)),
            PlanId: new PlanId(r.GetGuid(2)),
            PlanPickId: new PlanPickId(r.GetGuid(3)),
            MarketEventId: new MarketEventId(r.GetGuid(4)),
            ArchetypeSlug: archetype,
            Currency: currency,
            Inputs: inputs,
            Options: options,
            Recommendations: recs,
            MarginAdjusted: r.GetBoolean(10),
            SummaryText: r.GetString(11),
            RecommendedAction: action,
            EffectiveEnvelope: new Money(r.GetInt64(13), currency),
            RecommendedTicker: r.IsDBNull(14) ? null : r.GetString(14),
            RecommendedSide: side,
            RecommendedContracts: r.GetInt32(16),
            RecommendedUnitCost: new Money(r.GetInt64(17), currency),
            RecommendedFee: new Money(r.GetInt64(18), currency),
            RecommendedTotalCost: new Money(r.GetInt64(19), currency),
            ConfirmedLotId: r.IsDBNull(20) ? null : new LotId(r.GetGuid(20)),
            ConfirmedTransactionId: r.IsDBNull(21) ? null : new TransactionId(r.GetGuid(21)),
            Status: status,
            CreatedAt: DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(23)),
            UpdatedAt: DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(24)));
    }
}
