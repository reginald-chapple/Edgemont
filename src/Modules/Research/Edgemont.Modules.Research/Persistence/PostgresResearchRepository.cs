using System.Text.Json;
using Edgemont.Modules.Research.Contracts;
using Edgemont.SharedKernel;
using Npgsql;
using NpgsqlTypes;

namespace Edgemont.Modules.Research.Persistence;

/// <summary>
/// PostgreSQL 19 (<see cref="NpgsqlDataSource"/>) adapter for migration <c>0007_research_briefs.sql</c>.
/// Uses parameterized SQL and atomic <c>ON CONFLICT (market_event_id, scope_key) DO UPDATE</c> upserts.
/// </summary>
public sealed class PostgresResearchRepository : IResearchRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Initializes a new instance of <see cref="PostgresResearchRepository"/>.</summary>
    public PostgresResearchRepository(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task<ResearchBriefDto> UpsertBriefAsync(ResearchBriefDto brief, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);

        const string sql = """
            INSERT INTO research_briefs (
                id, strategy_id, market_event_id, scope_key, query_text, summary_text,
                suggested_value, sources_json, created_at_epoch, updated_at_epoch
            )
            VALUES (
                @id, @strategy_id, @market_event_id, @scope_key, @query_text, @summary_text,
                @suggested_value, @sources_json, @created_at_epoch, @updated_at_epoch
            )
            ON CONFLICT (market_event_id, scope_key) DO UPDATE SET
                query_text = EXCLUDED.query_text,
                summary_text = EXCLUDED.summary_text,
                suggested_value = EXCLUDED.suggested_value,
                sources_json = EXCLUDED.sources_json,
                updated_at_epoch = EXCLUDED.updated_at_epoch
            RETURNING id, created_at_epoch;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);

        cmd.Parameters.AddWithValue("id", brief.BriefId);
        cmd.Parameters.AddWithValue("strategy_id", brief.StrategyId.Value);
        cmd.Parameters.AddWithValue("market_event_id", brief.MarketEventId.Value);
        cmd.Parameters.AddWithValue("scope_key", brief.ScopeKey);
        cmd.Parameters.AddWithValue("query_text", brief.QueryText);
        cmd.Parameters.AddWithValue("summary_text", brief.SummaryText);
        cmd.Parameters.AddWithValue("suggested_value", (object?)brief.SuggestedValue ?? DBNull.Value);
        cmd.Parameters.Add(new NpgsqlParameter("sources_json", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(brief.Sources, JsonOptions),
        });
        cmd.Parameters.AddWithValue("created_at_epoch", brief.CreatedAt.ToUnixTimeSeconds());
        cmd.Parameters.AddWithValue("updated_at_epoch", brief.UpdatedAt.ToUnixTimeSeconds());

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return brief with
            {
                BriefId = reader.GetGuid(0),
                CreatedAt = DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1)),
            };
        }

        return brief;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ResearchBriefDto>> ListBriefsByEventAsync(
        MarketEventId marketEventId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, market_event_id, scope_key, query_text, summary_text,
                   suggested_value, sources_json, created_at_epoch, updated_at_epoch
            FROM research_briefs
            WHERE market_event_id = @market_event_id
            ORDER BY updated_at_epoch DESC;
            """;

        List<ResearchBriefDto> results = [];
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("market_event_id", marketEventId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            List<ResearchCitationDto> sources = JsonSerializer.Deserialize<List<ResearchCitationDto>>(reader.GetString(7), JsonOptions) ?? [];
            results.Add(new ResearchBriefDto(
                BriefId: reader.GetGuid(0),
                StrategyId: new StrategyId(reader.GetGuid(1)),
                MarketEventId: new MarketEventId(reader.GetGuid(2)),
                ScopeKey: reader.GetString(3),
                QueryText: reader.GetString(4),
                SummaryText: reader.GetString(5),
                SuggestedValue: reader.IsDBNull(6) ? null : reader.GetString(6),
                Sources: sources,
                UsedOfflineFallback: sources.Count == 0,
                CreatedAt: DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(8)),
                UpdatedAt: DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(9))));
        }

        return results;
    }

    /// <inheritdoc />
    public async Task<ResearchAttachmentDto> InsertAttachmentAsync(
        ResearchAttachmentDto attachment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        const string sql = """
            INSERT INTO research_attachments (
                id, strategy_id, market_event_id, plan_pick_id, object_key,
                original_filename, content_type, size_bytes, parsed_values_json, created_at_epoch
            )
            VALUES (
                @id, @strategy_id, @market_event_id, @plan_pick_id, @object_key,
                @original_filename, @content_type, @size_bytes, @parsed_values_json, @created_at_epoch
            );
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);

        cmd.Parameters.AddWithValue("id", attachment.AttachmentId);
        cmd.Parameters.AddWithValue("strategy_id", attachment.StrategyId.Value);
        cmd.Parameters.AddWithValue("market_event_id", attachment.MarketEventId.Value);
        cmd.Parameters.AddWithValue("plan_pick_id", attachment.PlanPickId.Value);
        cmd.Parameters.AddWithValue("object_key", attachment.ObjectKey);
        cmd.Parameters.AddWithValue("original_filename", attachment.OriginalFilename);
        cmd.Parameters.AddWithValue("content_type", attachment.ContentType);
        cmd.Parameters.AddWithValue("size_bytes", attachment.SizeBytes);
        cmd.Parameters.Add(new NpgsqlParameter("parsed_values_json", NpgsqlDbType.Jsonb)
        {
            Value = JsonSerializer.Serialize(attachment.ParsedValues, JsonOptions),
        });
        cmd.Parameters.AddWithValue("created_at_epoch", attachment.CreatedAt.ToUnixTimeSeconds());

        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return attachment;
    }

    /// <inheritdoc />
    public async Task<ResearchAttachmentDto?> GetAttachmentAsync(Guid attachmentId, CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, market_event_id, plan_pick_id, object_key,
                   original_filename, content_type, size_bytes, parsed_values_json, created_at_epoch
            FROM research_attachments
            WHERE id = @id;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("id", attachmentId);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadAttachment(reader)
            : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ResearchAttachmentDto>> ListAttachmentsByPickAsync(
        PlanPickId planPickId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT id, strategy_id, market_event_id, plan_pick_id, object_key,
                   original_filename, content_type, size_bytes, parsed_values_json, created_at_epoch
            FROM research_attachments
            WHERE plan_pick_id = @plan_pick_id
            ORDER BY created_at_epoch DESC;
            """;

        List<ResearchAttachmentDto> results = [];
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("plan_pick_id", planPickId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadAttachment(reader));
        }

        return results;
    }

    private static ResearchAttachmentDto ReadAttachment(NpgsqlDataReader r)
    {
        Dictionary<string, double> parsed = JsonSerializer.Deserialize<Dictionary<string, double>>(r.GetString(8), JsonOptions) ?? [];
        return new ResearchAttachmentDto(
            AttachmentId: r.GetGuid(0),
            StrategyId: new StrategyId(r.GetGuid(1)),
            MarketEventId: new MarketEventId(r.GetGuid(2)),
            PlanPickId: new PlanPickId(r.GetGuid(3)),
            ObjectKey: r.GetString(4),
            OriginalFilename: r.GetString(5),
            ContentType: r.GetString(6),
            SizeBytes: r.GetInt64(7),
            ParsedValues: parsed,
            CreatedAt: DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(9)));
    }
}
