using System.Text.Json;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Planning.Domain;
using Edgemont.SharedKernel;
using Npgsql;
using NpgsqlTypes;

namespace Edgemont.Modules.Planning.Persistence;

/// <summary>
/// PostgreSQL 19 <see cref="IPlanRepository"/> mapping migration <c>0005_strategy_plans.sql</c>:
/// <c>strategy_plans</c> (with partial unique index enforcing at most one <c>active</c> plan per Strategy),
/// append-only <c>strategy_plan_revisions</c>, and <c>strategy_plan_picks</c> (forbidding duplicate
/// <c>market_event_id</c> or <c>normalized_event_ticker</c>).
/// </summary>
public sealed class PostgresPlanRepository : IPlanRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>
    /// Initializes a new instance of <see cref="PostgresPlanRepository"/>.
    /// </summary>
    public PostgresPlanRepository(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task<Result<StrategyPlanDto>> SaveDraftAsync(
        StrategyPlanDto draftPlan,
        IReadOnlyDictionary<PlanPosture, SolvedPostureBundle> postureBundles,
        string triggerReason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draftPlan);
        ArgumentNullException.ThrowIfNull(postureBundles);

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        const string insertPlanSql = """
            INSERT INTO strategy_plans (
                id, strategy_id, status, chosen_posture, currency,
                available_cash_snapshot_minor, total_allocated_minor, remaining_goal_snapshot_minor,
                expected_gain_low_minor, expected_gain_high_minor, goal_pace_status, goal_pace_summary,
                posture_comparisons_json, revision_count, approved_by_id, approved_at_epoch,
                created_at_epoch, updated_at_epoch
            ) VALUES (
                @id, @strategy_id, @status, @chosen_posture, @currency,
                @avail_cash, @total_alloc, @rem_goal,
                @gain_low, @gain_high, @pace_status, @pace_summary,
                @postures::jsonb, @rev_count, NULL, NULL,
                @created_epoch, @updated_epoch
            );
            """;

        await using (NpgsqlCommand cmd = new(insertPlanSql, conn, tx))
        {
            cmd.Parameters.AddWithValue("id", draftPlan.PlanId.Value);
            cmd.Parameters.AddWithValue("strategy_id", draftPlan.StrategyId.Value);
            cmd.Parameters.AddWithValue("status", PlanStatus.DraftRecommendation.ToSlug());
            cmd.Parameters.AddWithValue("chosen_posture", draftPlan.ChosenPosture.ToSlug());
            cmd.Parameters.AddWithValue("currency", draftPlan.Currency.Code);
            cmd.Parameters.AddWithValue("avail_cash", draftPlan.AvailableCashSnapshot.AmountMinor);
            cmd.Parameters.AddWithValue("total_alloc", draftPlan.TotalAllocated.AmountMinor);
            cmd.Parameters.AddWithValue("rem_goal", draftPlan.RemainingGoalSnapshot.AmountMinor);
            cmd.Parameters.AddWithValue("gain_low", draftPlan.ExpectedGainLow.AmountMinor);
            cmd.Parameters.AddWithValue("gain_high", draftPlan.ExpectedGainHigh.AmountMinor);
            cmd.Parameters.AddWithValue("pace_status", draftPlan.GoalPaceStatus.ToSlug());
            cmd.Parameters.AddWithValue("pace_summary", draftPlan.GoalPaceSummary);
            cmd.Parameters.AddWithValue("postures", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(draftPlan.PostureComparisons, JsonOptions));
            cmd.Parameters.AddWithValue("rev_count", draftPlan.RevisionCount);
            cmd.Parameters.AddWithValue("created_epoch", draftPlan.CreatedAt.ToUnixTimeSeconds());
            cmd.Parameters.AddWithValue("updated_epoch", draftPlan.UpdatedAt.ToUnixTimeSeconds());
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await InsertPicksAsync(conn, tx, draftPlan.Picks, draftPlan.CreatedAt, cancellationToken).ConfigureAwait(false);

        string snapshotJson = JsonSerializer.Serialize(new RevisionSnapshotPayload(draftPlan.FilterFunnel, postureBundles), JsonOptions);
        await InsertRevisionAsync(conn, tx, draftPlan.PlanId, 0, triggerReason, snapshotJson, draftPlan.CreatedAt, cancellationToken).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return Result<StrategyPlanDto>.Success(draftPlan);
    }

    /// <inheritdoc />
    public async Task<Result<StrategyPlanDto>> ApproveDraftAsync(
        PlanId planId,
        PlanPosture chosenPosture,
        long approvedById,
        DateTimeOffset approvedAtUtc,
        long liveAvailableCashMinor,
        CancellationToken cancellationToken = default)
    {
        if (approvedById <= 0)
        {
            return Result<StrategyPlanDto>.Failure(
                DomainError.Validation("plan.approval_required", "Explicit user approval is required to activate a plan."));
        }

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        StrategyPlanDto? plan = await LoadPlanAsync(conn, tx, planId, forUpdate: true, cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            return Result<StrategyPlanDto>.Failure(
                DomainError.NotFound("plan.not_found", "The requested goal plan could not be found."));
        }

        if (plan.Status != PlanStatus.DraftRecommendation)
        {
            return Result<StrategyPlanDto>.Failure(
                DomainError.Conflict("plan.not_draft", "Only draft recommendations can be approved."));
        }

        if (plan.TotalAllocated.AmountMinor > liveAvailableCashMinor)
        {
            return Result<StrategyPlanDto>.Failure(
                DomainError.Conflict("plan.exceeds_live_cash", "Available Cash can no longer cover this plan without touching Protected Reserve."));
        }

        const string supersedeSql = """
            UPDATE strategy_plans
               SET status = 'superseded',
                   updated_at_epoch = @now_epoch
             WHERE strategy_id = @strategy_id
               AND status = 'active'
               AND id <> @plan_id;
            """;

        await using (NpgsqlCommand supCmd = new(supersedeSql, conn, tx))
        {
            supCmd.Parameters.AddWithValue("strategy_id", plan.StrategyId.Value);
            supCmd.Parameters.AddWithValue("plan_id", planId.Value);
            supCmd.Parameters.AddWithValue("now_epoch", approvedAtUtc.ToUnixTimeSeconds());
            await supCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        int nextRev = plan.RevisionCount + 1;
        const string activateSql = """
            UPDATE strategy_plans
               SET status = 'active',
                   chosen_posture = @chosen_posture,
                   available_cash_snapshot_minor = @live_cash,
                   revision_count = @rev_count,
                   approved_by_id = @approved_by_id,
                   approved_at_epoch = @now_epoch,
                   updated_at_epoch = @now_epoch
             WHERE id = @plan_id;
            """;

        await using (NpgsqlCommand actCmd = new(activateSql, conn, tx))
        {
            actCmd.Parameters.AddWithValue("chosen_posture", chosenPosture.ToSlug());
            actCmd.Parameters.AddWithValue("live_cash", liveAvailableCashMinor);
            actCmd.Parameters.AddWithValue("rev_count", nextRev);
            actCmd.Parameters.AddWithValue("approved_by_id", approvedById);
            actCmd.Parameters.AddWithValue("now_epoch", approvedAtUtc.ToUnixTimeSeconds());
            actCmd.Parameters.AddWithValue("plan_id", planId.Value);
            await actCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await InsertRevisionAsync(
            conn,
            tx,
            planId,
            nextRev,
            $"Approved under {chosenPosture.ToDisplayLabel()}",
            JsonSerializer.Serialize(new { chosenPosture = chosenPosture.ToSlug(), approvedById }, JsonOptions),
            approvedAtUtc,
            cancellationToken).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        StrategyPlanDto activated = plan with
        {
            Status = PlanStatus.Active,
            ChosenPosture = chosenPosture,
            AvailableCashSnapshot = new Money(liveAvailableCashMinor, plan.Currency),
            RevisionCount = nextRev,
            ApprovedById = approvedById,
            ApprovedAt = approvedAtUtc,
            UpdatedAt = approvedAtUtc,
        };

        return Result<StrategyPlanDto>.Success(activated);
    }

    /// <inheritdoc />
    public async Task<Result<StrategyPlanDto?>> GetActiveByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        const string sql = "SELECT id FROM strategy_plans WHERE strategy_id = @sid AND status = 'active' LIMIT 1;";
        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("sid", strategyId.Value);

        object? scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (scalar is not Guid id)
        {
            return Result<StrategyPlanDto?>.Success(null);
        }

        StrategyPlanDto? loaded = await LoadPlanAsync(conn, null, new PlanId(id), false, cancellationToken).ConfigureAwait(false);
        return Result<StrategyPlanDto?>.Success(loaded);
    }

    /// <inheritdoc />
    public async Task<Result<StrategyPlanDto?>> GetLatestDraftByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        const string sql = """
            SELECT id FROM strategy_plans
            WHERE strategy_id = @sid AND status = 'draft_recommendation'
            ORDER BY created_at_epoch DESC
            LIMIT 1;
            """;

        await using NpgsqlCommand cmd = new(sql, conn);
        cmd.Parameters.AddWithValue("sid", strategyId.Value);

        object? scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (scalar is not Guid id)
        {
            return Result<StrategyPlanDto?>.Success(null);
        }

        StrategyPlanDto? loaded = await LoadPlanAsync(conn, null, new PlanId(id), false, cancellationToken).ConfigureAwait(false);
        return Result<StrategyPlanDto?>.Success(loaded);
    }

    /// <inheritdoc />
    public async Task<Result<StrategyPlanDto>> GetByIdAsync(
        PlanId planId,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        StrategyPlanDto? loaded = await LoadPlanAsync(conn, null, planId, false, cancellationToken).ConfigureAwait(false);
        return loaded is null
            ? Result<StrategyPlanDto>.Failure(DomainError.NotFound("plan.not_found", "The requested goal plan could not be found."))
            : Result<StrategyPlanDto>.Success(loaded);
    }

    /// <inheritdoc />
    public async Task<Result<PlanPickDto>> MarkPickEnteredAsync(
        PlanPickId pickId,
        Money investedAmount,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (investedAmount.AmountMinor <= 0)
        {
            return Result<PlanPickDto>.Failure(
                DomainError.Validation("plan.invalid_amount", "Invested trade amount must be positive."));
        }

        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        const string lockSql = """
            SELECT p.plan_id, sp.status, sp.currency, p.remaining_envelope_minor, p.status
            FROM strategy_plan_picks p
            JOIN strategy_plans sp ON sp.id = p.plan_id
            WHERE p.id = @pick_id
            FOR NO KEY UPDATE OF p;
            """;

        PlanId planId;
        string planStatus;
        string currencyCode;
        long remainingMinor;
        string pickStatus;

        await using (NpgsqlCommand lockCmd = new(lockSql, conn, tx))
        {
            lockCmd.Parameters.AddWithValue("pick_id", pickId.Value);
            await using NpgsqlDataReader r = await lockCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return Result<PlanPickDto>.Failure(DomainError.NotFound("plan.pick_not_found", "The requested plan pick could not be found."));
            }

            planId = new PlanId(r.GetGuid(0));
            planStatus = r.GetString(1);
            currencyCode = r.GetString(2);
            remainingMinor = r.GetInt64(3);
            pickStatus = r.GetString(4);
        }

        if (!string.Equals(planStatus, "active", StringComparison.Ordinal))
        {
            return Result<PlanPickDto>.Failure(
                DomainError.Conflict("plan.approval_required", "You must approve and start this Goal Plan before entering trades."));
        }

        if (pickStatus is "skipped" or "settled")
        {
            return Result<PlanPickDto>.Failure(DomainError.Conflict("plan.pick_closed", "This pick is already skipped or settled."));
        }

        if (!string.Equals(investedAmount.Currency.Code, currencyCode, StringComparison.OrdinalIgnoreCase))
        {
            return Result<PlanPickDto>.Failure(DomainError.Validation("plan.currency_mismatch", "Trade currency must match plan currency."));
        }

        if (investedAmount.AmountMinor > remainingMinor)
        {
            return Result<PlanPickDto>.Failure(
                DomainError.Validation("plan.envelope_exceeded", "Trade cost exceeds this pick's remaining budget envelope."));
        }

        const string updateSql = """
            UPDATE strategy_plan_picks
               SET remaining_envelope_minor = remaining_envelope_minor - @amount,
                   status = 'entered',
                   updated_at_epoch = @now_epoch
             WHERE id = @pick_id;
            """;

        await using (NpgsqlCommand updCmd = new(updateSql, conn, tx))
        {
            updCmd.Parameters.AddWithValue("amount", investedAmount.AmountMinor);
            updCmd.Parameters.AddWithValue("now_epoch", updatedAtUtc.ToUnixTimeSeconds());
            updCmd.Parameters.AddWithValue("pick_id", pickId.Value);
            await updCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        StrategyPlanDto? reloaded = await LoadPlanAsync(conn, null, planId, false, cancellationToken).ConfigureAwait(false);
        PlanPickDto? updatedPick = reloaded?.Picks.FirstOrDefault(p => p.PickId == pickId);
        return updatedPick is null
            ? Result<PlanPickDto>.Failure(DomainError.NotFound("plan.pick_not_found", "The requested plan pick could not be found."))
            : Result<PlanPickDto>.Success(updatedPick);
    }

    /// <inheritdoc />
    public async Task<Result<StrategyPlanDto>> ReleaseSkippedPickAsync(
        PlanPickId pickId,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        const string lockSql = """
            SELECT p.plan_id, sp.status, sp.revision_count, p.remaining_envelope_minor, p.status, p.event_ticker
            FROM strategy_plan_picks p
            JOIN strategy_plans sp ON sp.id = p.plan_id
            WHERE p.id = @pick_id
            FOR NO KEY UPDATE OF p, sp;
            """;

        PlanId planId;
        string planStatus;
        int revCount;
        long remainingMinor;
        string pickStatus;
        string ticker;

        await using (NpgsqlCommand lockCmd = new(lockSql, conn, tx))
        {
            lockCmd.Parameters.AddWithValue("pick_id", pickId.Value);
            await using NpgsqlDataReader r = await lockCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return Result<StrategyPlanDto>.Failure(DomainError.NotFound("plan.pick_not_found", "The requested plan pick could not be found."));
            }

            planId = new PlanId(r.GetGuid(0));
            planStatus = r.GetString(1);
            revCount = r.GetInt32(2);
            remainingMinor = r.GetInt64(3);
            pickStatus = r.GetString(4);
            ticker = r.GetString(5);
        }

        if (!string.Equals(planStatus, "active", StringComparison.Ordinal))
        {
            return Result<StrategyPlanDto>.Failure(
                DomainError.Conflict("plan.approval_required", "Only picks on an active plan can be skipped."));
        }

        if (!string.Equals(pickStatus, "pending_playbook", StringComparison.Ordinal))
        {
            return Result<StrategyPlanDto>.Failure(
                DomainError.Conflict("plan.pick_not_pending", "Only pending picks can be skipped."));
        }

        const string skipPickSql = """
            UPDATE strategy_plan_picks
               SET remaining_envelope_minor = 0,
                   status = 'skipped',
                   updated_at_epoch = @now_epoch
             WHERE id = @pick_id;
            """;

        await using (NpgsqlCommand skipCmd = new(skipPickSql, conn, tx))
        {
            skipCmd.Parameters.AddWithValue("now_epoch", updatedAtUtc.ToUnixTimeSeconds());
            skipCmd.Parameters.AddWithValue("pick_id", pickId.Value);
            await skipCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        int nextRev = revCount + 1;
        const string updatePlanSql = """
            UPDATE strategy_plans
               SET total_allocated_minor = GREATEST(0, total_allocated_minor - @released),
                   revision_count = @rev_count,
                   updated_at_epoch = @now_epoch
             WHERE id = @plan_id;
            """;

        await using (NpgsqlCommand updPlanCmd = new(updatePlanSql, conn, tx))
        {
            updPlanCmd.Parameters.AddWithValue("released", remainingMinor);
            updPlanCmd.Parameters.AddWithValue("rev_count", nextRev);
            updPlanCmd.Parameters.AddWithValue("now_epoch", updatedAtUtc.ToUnixTimeSeconds());
            updPlanCmd.Parameters.AddWithValue("plan_id", planId.Value);
            await updPlanCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await InsertRevisionAsync(
            conn,
            tx,
            planId,
            nextRev,
            $"Skipped {ticker} and released budget",
            JsonSerializer.Serialize(new { skippedPickId = pickId.Value, releasedMinor = remainingMinor }, JsonOptions),
            updatedAtUtc,
            cancellationToken).ConfigureAwait(false);

        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        StrategyPlanDto? reloaded = await LoadPlanAsync(conn, null, planId, false, cancellationToken).ConfigureAwait(false);
        return reloaded is null
            ? Result<StrategyPlanDto>.Failure(DomainError.NotFound("plan.not_found", "The requested goal plan could not be found."))
            : Result<StrategyPlanDto>.Success(reloaded);
    }

    private static async Task InsertPicksAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        IReadOnlyList<PlanPickDto> picks,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO strategy_plan_picks (
                id, plan_id, market_event_id, normalized_event_ticker, event_ticker, event_title,
                venue, domain_category, archetype_slug, series_ticker, close_at_epoch,
                allocated_envelope_minor, remaining_envelope_minor, research_priority_rank,
                research_priority_label, selection_reason, status, created_at_epoch, updated_at_epoch
            ) VALUES (
                @id, @plan_id, @event_id, @norm_ticker, @ticker, @title,
                @venue, @domain, @archetype, @series, @close_epoch,
                @alloc_minor, @rem_minor, @rank,
                @priority_label, @reason, @status, @now_epoch, @now_epoch
            );
            """;

        long epoch = nowUtc.ToUnixTimeSeconds();
        foreach (PlanPickDto pick in picks)
        {
            await using NpgsqlCommand cmd = new(sql, conn, tx);
            cmd.Parameters.AddWithValue("id", pick.PickId.Value);
            cmd.Parameters.AddWithValue("plan_id", pick.PlanId.Value);
            cmd.Parameters.AddWithValue("event_id", pick.MarketEventId.Value);
            cmd.Parameters.AddWithValue("norm_ticker", pick.NormalizedEventTicker);
            cmd.Parameters.AddWithValue("ticker", pick.EventTicker);
            cmd.Parameters.AddWithValue("title", pick.EventTitle);
            cmd.Parameters.AddWithValue("venue", pick.Venue.ToSlug());
            cmd.Parameters.AddWithValue("domain", pick.DomainCategory.ToSlug());
            cmd.Parameters.AddWithValue("archetype", pick.ArchetypeSlug.ToSlug());
            cmd.Parameters.AddWithValue("series", pick.SeriesTicker);
            cmd.Parameters.AddWithValue("close_epoch", (object?)pick.CloseAt?.ToUnixTimeSeconds() ?? DBNull.Value);
            cmd.Parameters.AddWithValue("alloc_minor", pick.AllocatedEnvelope.AmountMinor);
            cmd.Parameters.AddWithValue("rem_minor", pick.RemainingEnvelope.AmountMinor);
            cmd.Parameters.AddWithValue("rank", pick.ResearchPriorityRank);
            cmd.Parameters.AddWithValue("priority_label", pick.ResearchPriorityLabel);
            cmd.Parameters.AddWithValue("reason", pick.SelectionReason);
            cmd.Parameters.AddWithValue("status", pick.Status.ToSlug());
            cmd.Parameters.AddWithValue("now_epoch", epoch);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task InsertRevisionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        PlanId planId,
        int revisionNumber,
        string triggerReason,
        string snapshotJson,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO strategy_plan_revisions (
                id, plan_id, revision_number, parent_revision_id, trigger_reason, snapshot_json, created_at_epoch
            ) VALUES (
                @id, @plan_id, @rev_num, NULL, @reason, @snapshot::jsonb, @created_epoch
            );
            """;

        await using NpgsqlCommand cmd = new(sql, conn, tx);
        cmd.Parameters.AddWithValue("id", Guid.CreateVersion7());
        cmd.Parameters.AddWithValue("plan_id", planId.Value);
        cmd.Parameters.AddWithValue("rev_num", revisionNumber);
        cmd.Parameters.AddWithValue("reason", triggerReason);
        cmd.Parameters.AddWithValue("snapshot", NpgsqlDbType.Jsonb, snapshotJson);
        cmd.Parameters.AddWithValue("created_epoch", createdAt.ToUnixTimeSeconds());
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<StrategyPlanDto?> LoadPlanAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        PlanId planId,
        bool forUpdate,
        CancellationToken cancellationToken)
    {
        string planSql = $"""
            SELECT
                id, strategy_id, status, chosen_posture, currency,
                available_cash_snapshot_minor, total_allocated_minor, remaining_goal_snapshot_minor,
                expected_gain_low_minor, expected_gain_high_minor, goal_pace_status, goal_pace_summary,
                posture_comparisons_json::text, revision_count, approved_by_id, approved_at_epoch,
                created_at_epoch, updated_at_epoch
            FROM strategy_plans
            WHERE id = @id
            {(forUpdate ? "FOR NO KEY UPDATE" : string.Empty)};
            """;

        StrategyPlanDto? plan = null;
        Currency currency = Currency.Usd;

        await using (NpgsqlCommand cmd = new(planSql, conn, tx))
        {
            cmd.Parameters.AddWithValue("id", planId.Value);
            await using NpgsqlDataReader r = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            currency = Currency.Parse(r.GetString(4)).Value;
            List<PostureComparisonDto> postures =
                JsonSerializer.Deserialize<List<PostureComparisonDto>>(r.GetString(12), JsonOptions) ?? [];

            plan = new StrategyPlanDto(
                new PlanId(r.GetGuid(0)),
                new StrategyId(r.GetGuid(1)),
                PlanningEnumExtensions.ParsePlanStatus(r.GetString(2)).Value,
                PlanningEnumExtensions.ParsePlanPosture(r.GetString(3)).Value,
                currency,
                new Money(r.GetInt64(5), currency),
                new Money(r.GetInt64(6), currency),
                new Money(r.GetInt64(7), currency),
                new Money(r.GetInt64(8), currency),
                new Money(r.GetInt64(9), currency),
                PlanningEnumExtensions.ParseGoalPaceStatus(r.GetString(10)).Value,
                r.GetString(11),
                postures,
                [],
                new FilterFunnelCountsDto(0, 0, 0, 0, 0, 0, 0, 0),
                r.GetInt32(13),
                r.IsDBNull(14) ? null : r.GetInt64(14),
                r.IsDBNull(15) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(15)),
                DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(16)),
                DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(17)));
        }

        const string picksSql = """
            SELECT
                id, plan_id, market_event_id, normalized_event_ticker, event_ticker, event_title,
                venue, domain_category, archetype_slug, series_ticker, close_at_epoch,
                allocated_envelope_minor, remaining_envelope_minor, research_priority_rank,
                research_priority_label, selection_reason, status
            FROM strategy_plan_picks
            WHERE plan_id = @plan_id
            ORDER BY research_priority_rank ASC;
            """;

        List<PlanPickDto> picks = [];
        await using (NpgsqlCommand picksCmd = new(picksSql, conn, tx))
        {
            picksCmd.Parameters.AddWithValue("plan_id", planId.Value);
            await using NpgsqlDataReader r = await picksCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await r.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                picks.Add(new PlanPickDto(
                    new PlanPickId(r.GetGuid(0)),
                    new PlanId(r.GetGuid(1)),
                    new MarketEventId(r.GetGuid(2)),
                    r.GetString(3),
                    r.GetString(4),
                    r.GetString(5),
                    MarketEventEnumExtensions.ParseVenueSlug(r.GetString(6)).Value,
                    DomainCategoryExtensions.ParseSlug(r.GetString(7)).Value,
                    MarketEventEnumExtensions.ParseArchetypeSlug(r.GetString(8)).Value,
                    r.GetString(9),
                    r.IsDBNull(10) ? null : DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(10)),
                    new Money(r.GetInt64(11), currency),
                    new Money(r.GetInt64(12), currency),
                    r.GetInt32(13),
                    r.GetString(14),
                    r.GetString(15),
                    PlanningEnumExtensions.ParsePickStatus(r.GetString(16)).Value));
            }
        }

        return plan with { Picks = picks };
    }

    private sealed record RevisionSnapshotPayload(
        FilterFunnelCountsDto FilterFunnel,
        IReadOnlyDictionary<PlanPosture, SolvedPostureBundle> PostureBundles);
}
