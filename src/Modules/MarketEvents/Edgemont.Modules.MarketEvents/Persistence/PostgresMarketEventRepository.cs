using System.Text.Json;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.SharedKernel;
using Npgsql;
using NpgsqlTypes;

namespace Edgemont.Modules.MarketEvents.Persistence;

/// <summary>
/// PostgreSQL 19 <see cref="IMarketEventRepository"/> mapping migrations <c>0004_market_events.sql</c>
/// and <c>0009_market_liquidity_and_filter_telemetry.sql</c>.
/// Uses parameterized <c>INSERT ... ON CONFLICT (venue, normalized_event_ticker) DO UPDATE RETURNING</c>
/// to deduplicate venue syncs atomically while preserving user <c>manual_archetype_override</c> selections,
/// and leverages the <c>search_vector</c> GIN index with <c>websearch_to_tsquery('english', @search)</c>.
/// </summary>
public sealed class PostgresMarketEventRepository : IMarketEventRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>
    /// Initializes a new instance of <see cref="PostgresMarketEventRepository"/>.
    /// </summary>
    public PostgresMarketEventRepository(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<MarketEventDto>>> UpsertBatchAsync(
        IReadOnlyList<MarketEventDto> events,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0)
        {
            return Result<IReadOnlyList<MarketEventDto>>.Success([]);
        }

        const string sql = """
            INSERT INTO market_events (
                id,
                venue,
                event_ticker,
                normalized_event_ticker,
                series_ticker,
                venue_category,
                title,
                sub_title,
                mutually_exclusive,
                status,
                matched_domain,
                matched_archetype,
                manual_archetype_override,
                match_confidence,
                match_reason,
                alternative_matches,
                child_markets,
                microstructure,
                earliest_close_at,
                latest_close_at,
                effective_resolution_at,
                total_volume_24h_cents,
                total_open_interest_cents,
                max_top_book_depth_cents,
                raw_archive_key,
                synced_at
            )
            VALUES (
                @id,
                @venue,
                @event_ticker,
                @normalized_event_ticker,
                @series_ticker,
                @venue_category,
                @title,
                @sub_title,
                @mutually_exclusive,
                @status,
                @matched_domain::domain_category_slug,
                @matched_archetype,
                @manual_archetype_override,
                @match_confidence,
                @match_reason,
                @alternative_matches::jsonb,
                @child_markets::jsonb,
                @microstructure::jsonb,
                @earliest_close_at,
                @latest_close_at,
                @effective_resolution_at,
                @total_volume_24h_cents,
                @total_open_interest_cents,
                @max_top_book_depth_cents,
                @raw_archive_key,
                @synced_at
            )
            ON CONFLICT (venue, normalized_event_ticker)
            DO UPDATE SET
                event_ticker = EXCLUDED.event_ticker,
                series_ticker = EXCLUDED.series_ticker,
                venue_category = EXCLUDED.venue_category,
                title = EXCLUDED.title,
                sub_title = EXCLUDED.sub_title,
                mutually_exclusive = EXCLUDED.mutually_exclusive,
                status = EXCLUDED.status,
                matched_domain = CASE
                    WHEN market_events.manual_archetype_override IS NOT NULL THEN market_events.matched_domain
                    ELSE EXCLUDED.matched_domain
                END,
                matched_archetype = EXCLUDED.matched_archetype,
                match_confidence = EXCLUDED.match_confidence,
                match_reason = EXCLUDED.match_reason,
                alternative_matches = EXCLUDED.alternative_matches,
                child_markets = EXCLUDED.child_markets,
                microstructure = EXCLUDED.microstructure,
                earliest_close_at = EXCLUDED.earliest_close_at,
                latest_close_at = EXCLUDED.latest_close_at,
                effective_resolution_at = EXCLUDED.effective_resolution_at,
                total_volume_24h_cents = EXCLUDED.total_volume_24h_cents,
                total_open_interest_cents = EXCLUDED.total_open_interest_cents,
                max_top_book_depth_cents = EXCLUDED.max_top_book_depth_cents,
                raw_archive_key = COALESCE(EXCLUDED.raw_archive_key, market_events.raw_archive_key),
                synced_at = EXCLUDED.synced_at
            RETURNING id, manual_archetype_override, matched_domain::text;
            """;

        List<MarketEventDto> saved = new(events.Count);

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        foreach (MarketEventDto ev in events)
        {
            await using NpgsqlCommand cmd = new(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", ev.Id.Value);
            cmd.Parameters.AddWithValue("venue", ev.Venue.ToSlug());
            cmd.Parameters.AddWithValue("event_ticker", ev.EventTicker);
            cmd.Parameters.AddWithValue("normalized_event_ticker", ev.NormalizedEventTicker);
            cmd.Parameters.AddWithValue("series_ticker", ev.SeriesTicker);
            cmd.Parameters.AddWithValue("venue_category", ev.VenueCategory);
            cmd.Parameters.AddWithValue("title", ev.Title);
            cmd.Parameters.AddWithValue("sub_title", ev.SubTitle);
            cmd.Parameters.AddWithValue("mutually_exclusive", ev.MutuallyExclusive);
            cmd.Parameters.AddWithValue("status", ev.Status.ToSlug());
            cmd.Parameters.AddWithValue("matched_domain", ev.MatchedDomain.ToSlug());
            cmd.Parameters.AddWithValue("matched_archetype", ev.MatchedArchetype.ToSlug());
            cmd.Parameters.AddWithValue("manual_archetype_override", NpgsqlDbType.Text, (object?)ev.ManualArchetypeOverride?.ToSlug() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("match_confidence", (short)Math.Clamp(ev.MatchConfidence, 0, 100));
            cmd.Parameters.AddWithValue("match_reason", ev.MatchReason);
            cmd.Parameters.AddWithValue("alternative_matches", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(ev.AlternativeMatches, JsonOptions));
            cmd.Parameters.AddWithValue("child_markets", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(ev.ChildMarkets, JsonOptions));
            cmd.Parameters.AddWithValue("microstructure", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(ev.Microstructure, JsonOptions));
            cmd.Parameters.AddWithValue("earliest_close_at", NpgsqlDbType.TimestampTz, (object?)ev.EarliestCloseAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("latest_close_at", NpgsqlDbType.TimestampTz, (object?)ev.LatestCloseAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("effective_resolution_at", NpgsqlDbType.TimestampTz, (object?)ev.EffectiveResolutionAt ?? DBNull.Value);
            cmd.Parameters.AddWithValue("total_volume_24h_cents", Math.Max(0L, ev.TotalVolume24hCents));
            cmd.Parameters.AddWithValue("total_open_interest_cents", Math.Max(0L, ev.TotalOpenInterestCents));
            cmd.Parameters.AddWithValue("max_top_book_depth_cents", Math.Max(0L, ev.MaxTopBookDepthCents));
            cmd.Parameters.AddWithValue("raw_archive_key", NpgsqlDbType.Text, (object?)ev.RawArchiveKey ?? DBNull.Value);
            cmd.Parameters.AddWithValue("synced_at", ev.SyncedAt);

            await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                Guid id = reader.GetGuid(0);
                string? overrideSlug = reader.IsDBNull(1) ? null : reader.GetString(1);
                string domainSlug = reader.GetString(2);

                ArchetypeSlug? manualOverride = overrideSlug is not null &&
                    MarketEventEnumExtensions.ParseArchetypeSlug(overrideSlug) is { IsSuccess: true } parsed
                    ? parsed.Value
                    : null;
                DomainCategory persistedDomain = DomainCategoryExtensions.ParseSlug(domainSlug) is { IsSuccess: true } dom
                    ? dom.Value
                    : ev.MatchedDomain;

                saved.Add(ev with
                {
                    Id = new MarketEventId(id),
                    ManualArchetypeOverride = manualOverride,
                    MatchedDomain = persistedDomain,
                });
            }
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return Result<IReadOnlyList<MarketEventDto>>.Success(saved);
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<MarketEventDto>>> ListScopedAsync(
        IReadOnlyList<DomainCategory> categories,
        MarketStatus? statusFilter,
        DateTimeOffset? maxResolutionUtc,
        string? searchQuery,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(categories);

        string[] domainSlugs = categories.Select(c => c.ToSlug()).ToArray();
        int boundedLimit = Math.Clamp(limit, 1, 200);
        string? trimmedSearch = string.IsNullOrWhiteSpace(searchQuery) ? null : searchQuery.Trim();

        const string sql = """
            SELECT
                id, venue, event_ticker, normalized_event_ticker, series_ticker, venue_category,
                title, sub_title, mutually_exclusive, status, matched_domain::text, matched_archetype,
                manual_archetype_override, match_confidence, match_reason, alternative_matches::text,
                child_markets::text, microstructure::text, earliest_close_at, latest_close_at,
                effective_resolution_at, total_volume_24h_cents, total_open_interest_cents,
                max_top_book_depth_cents, raw_archive_key, synced_at
            FROM market_events
            WHERE (cardinality(@domains) = 0 OR matched_domain::text = ANY(@domains))
              AND (@status IS NULL OR status = @status)
              AND (@max_resolution IS NULL OR effective_resolution_at IS NULL OR effective_resolution_at <= @max_resolution)
              AND (@search IS NULL OR search_vector @@ websearch_to_tsquery('english', @search))
            ORDER BY effective_resolution_at ASC NULLS LAST, max_top_book_depth_cents DESC
            LIMIT @limit;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("domains", NpgsqlDbType.Array | NpgsqlDbType.Text, domainSlugs);
        cmd.Parameters.AddWithValue("status", NpgsqlDbType.Text, (object?)statusFilter?.ToSlug() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("max_resolution", NpgsqlDbType.TimestampTz, (object?)maxResolutionUtc ?? DBNull.Value);
        cmd.Parameters.AddWithValue("search", NpgsqlDbType.Text, (object?)trimmedSearch ?? DBNull.Value);
        cmd.Parameters.AddWithValue("limit", boundedLimit);

        List<MarketEventDto> results = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadRow(reader));
        }

        return Result<IReadOnlyList<MarketEventDto>>.Success(results);
    }

    /// <inheritdoc />
    public async Task<Result<MarketEventDto>> GetByIdAsync(
        MarketEventId eventId,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            SELECT
                id, venue, event_ticker, normalized_event_ticker, series_ticker, venue_category,
                title, sub_title, mutually_exclusive, status, matched_domain::text, matched_archetype,
                manual_archetype_override, match_confidence, match_reason, alternative_matches::text,
                child_markets::text, microstructure::text, earliest_close_at, latest_close_at,
                effective_resolution_at, total_volume_24h_cents, total_open_interest_cents,
                max_top_book_depth_cents, raw_archive_key, synced_at
            FROM market_events
            WHERE id = @id;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("id", eventId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<MarketEventDto>.Failure(
                DomainError.NotFound("market_events.not_found", "The requested market event could not be found."));
        }

        return Result<MarketEventDto>.Success(ReadRow(reader));
    }

    /// <inheritdoc />
    public async Task<Result<MarketEventDto>> UpdateManualOverrideAsync(
        MarketEventId eventId,
        ArchetypeSlug? overrideArchetype,
        CancellationToken cancellationToken = default)
    {
        const string sql = """
            UPDATE market_events
               SET manual_archetype_override = @override_slug,
                   matched_domain = COALESCE(@override_domain::domain_category_slug, matched_domain)
             WHERE id = @id
            RETURNING
                id, venue, event_ticker, normalized_event_ticker, series_ticker, venue_category,
                title, sub_title, mutually_exclusive, status, matched_domain::text, matched_archetype,
                manual_archetype_override, match_confidence, match_reason, alternative_matches::text,
                child_markets::text, microstructure::text, earliest_close_at, latest_close_at,
                effective_resolution_at, total_volume_24h_cents, total_open_interest_cents,
                max_top_book_depth_cents, raw_archive_key, synced_at;
            """;

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("id", eventId.Value);
        cmd.Parameters.AddWithValue("override_slug", NpgsqlDbType.Text, (object?)overrideArchetype?.ToSlug() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("override_domain", NpgsqlDbType.Text, (object?)overrideArchetype?.ToDomainCategory().ToSlug() ?? DBNull.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<MarketEventDto>.Failure(
                DomainError.NotFound("market_events.not_found", "The requested market event could not be found."));
        }

        return Result<MarketEventDto>.Success(ReadRow(reader));
    }

    private static MarketEventDto ReadRow(NpgsqlDataReader r)
    {
        MarketVenue venue = MarketEventEnumExtensions.ParseVenueSlug(r.GetString(1)).Value;
        MarketStatus status = MarketEventEnumExtensions.MapVenueStatus(r.GetString(9));
        DomainCategory domain = DomainCategoryExtensions.ParseSlug(r.GetString(10)).Value;
        ArchetypeSlug matchedArchetype = MarketEventEnumExtensions.ParseArchetypeSlug(r.GetString(11)).Value;
        ArchetypeSlug? manualOverride = r.IsDBNull(12)
            ? null
            : MarketEventEnumExtensions.ParseArchetypeSlug(r.GetString(12)).Value;

        List<AlternativeArchetypeMatchDto> alternatives =
            JsonSerializer.Deserialize<List<AlternativeArchetypeMatchDto>>(r.GetString(15), JsonOptions) ?? [];
        List<ChildMarketDto> children =
            JsonSerializer.Deserialize<List<ChildMarketDto>>(r.GetString(16), JsonOptions) ?? [];
        MicrostructureSummaryDto microstructure =
            JsonSerializer.Deserialize<MicrostructureSummaryDto>(r.GetString(17), JsonOptions)
            ?? new MicrostructureSummaryDto(0.0, 0.0, false, 0, []);

        return new MarketEventDto(
            new MarketEventId(r.GetGuid(0)),
            venue,
            r.GetString(2),
            r.GetString(3),
            r.GetString(4),
            r.GetString(5),
            r.GetString(6),
            r.GetString(7),
            r.GetBoolean(8),
            status,
            domain,
            matchedArchetype,
            manualOverride,
            r.GetInt16(13),
            r.GetString(14),
            alternatives,
            children,
            microstructure,
            r.IsDBNull(18) ? null : r.GetFieldValue<DateTimeOffset>(18),
            r.IsDBNull(19) ? null : r.GetFieldValue<DateTimeOffset>(19),
            r.IsDBNull(20) ? null : r.GetFieldValue<DateTimeOffset>(20),
            r.GetInt64(21),
            r.GetInt64(22),
            r.GetInt64(23),
            r.IsDBNull(24) ? null : r.GetString(24),
            r.GetFieldValue<DateTimeOffset>(25));
    }
}
