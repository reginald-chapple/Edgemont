using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Modules.Strategies.Domain;
using Edgemont.SharedKernel;
using Npgsql;

namespace Edgemont.Modules.Strategies.Persistence;

/// <summary>
/// PostgreSQL 19 transactional <see cref="IStrategyRepository"/> mapped to <c>0003_strategies.sql</c>
/// (<c>strategies</c> and <c>strategy_categories</c>).
/// Inserts and updates both tables inside a single transaction so the deferred non-empty category
/// constraint trigger (<c>strategies_non_empty_categories_deferred_check</c>) validates cleanly at <c>COMMIT</c>.
/// </summary>
public sealed class PostgresStrategyRepository : IStrategyRepository
{
    internal const string SelectStrategyWithCategoriesSql = """
        SELECT s.id,
               s.name,
               s.domain_notes,
               s.currency,
               s.starting_budget_minor,
               s.target_reserve_minor,
               s.financial_goal_minor,
               s.max_per_event_minor,
               s.risk_posture,
               s.target_date,
               s.status,
               s.created_at,
               s.updated_at,
               ARRAY_AGG(sc.category::TEXT ORDER BY sc.category) AS categories
          FROM strategies s
          JOIN strategy_categories sc ON sc.strategy_id = s.id
         WHERE s.id = @id
         GROUP BY s.id;
        """;

    internal const string ListStrategiesWithCategoriesSql = """
        SELECT s.id,
               s.name,
               s.domain_notes,
               s.currency,
               s.starting_budget_minor,
               s.target_reserve_minor,
               s.financial_goal_minor,
               s.max_per_event_minor,
               s.risk_posture,
               s.target_date,
               s.status,
               s.created_at,
               s.updated_at,
               ARRAY_AGG(sc.category::TEXT ORDER BY sc.category) AS categories
          FROM strategies s
          JOIN strategy_categories sc ON sc.strategy_id = s.id
         GROUP BY s.id
         ORDER BY s.status ASC, s.target_date ASC, s.created_at DESC;
        """;

    internal const string LockStrategySql = """
        SELECT id
          FROM strategies
         WHERE id = @id
           FOR NO KEY UPDATE;
        """;

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Initializes a new instance of <see cref="PostgresStrategyRepository"/>.</summary>
    /// <param name="dataSource">Pooled Npgsql data source.</param>
    public PostgresStrategyRepository(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task<Result> InsertAsync(Strategy strategy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(strategy);

        try
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (NpgsqlCommand cmd = new("""
                INSERT INTO strategies
                    (id, name, domain_notes, currency, starting_budget_minor, target_reserve_minor,
                     financial_goal_minor, max_per_event_minor, risk_posture, target_date, status, created_at, updated_at)
                VALUES
                    (@id, @name, @domain_notes, @currency, @starting_budget_minor, @target_reserve_minor,
                     @financial_goal_minor, @max_per_event_minor, @risk_posture, @target_date, @status, @created_at, @updated_at);
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("id", strategy.Id.Value);
                cmd.Parameters.AddWithValue("name", strategy.Name);
                cmd.Parameters.AddWithValue("domain_notes", strategy.DomainNotes);
                cmd.Parameters.AddWithValue("currency", strategy.Currency.Code);
                cmd.Parameters.AddWithValue("starting_budget_minor", strategy.StartingBudget.AmountMinor);
                cmd.Parameters.AddWithValue("target_reserve_minor", strategy.TargetReserve.AmountMinor);
                cmd.Parameters.AddWithValue("financial_goal_minor", strategy.FinancialGoal.AmountMinor);
                cmd.Parameters.AddWithValue("max_per_event_minor", strategy.MaxPerEvent.AmountMinor);
                cmd.Parameters.AddWithValue("risk_posture", ToSql(strategy.RiskPosture));
                cmd.Parameters.AddWithValue("target_date", strategy.TargetDate);
                cmd.Parameters.AddWithValue("status", ToSql(strategy.Status));
                cmd.Parameters.AddWithValue("created_at", strategy.CreatedAt);
                cmd.Parameters.AddWithValue("updated_at", strategy.UpdatedAt);
                await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await InsertCategoriesAsync(conn, tx, strategy.Id, strategy.Categories, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            return Result.Failure(DomainError.Conflict("strategy.already_exists", "A strategy with this identifier already exists."));
        }
        catch (PostgresException ex) when (ex.SqlState == "23514")
        {
            return Result.Failure(DomainError.Validation("strategy.constraint_violation", "Strategy values violated a guardrail constraint."));
        }
    }

    /// <inheritdoc />
    public async Task<Result<Strategy>> GetByIdAsync(StrategyId strategyId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(SelectStrategyWithCategoriesSql, conn);
        cmd.Parameters.AddWithValue("id", strategyId.Value);

        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<Strategy>.Failure(DomainError.NotFound("strategy.not_found", "Strategy was not found."));
        }

        return Result<Strategy>.Success(ReadStrategy(reader));
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<Strategy>>> ListAllAsync(CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new(ListStrategiesWithCategoriesSql, conn);

        List<Strategy> items = [];
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadStrategy(reader));
        }

        return Result<IReadOnlyList<Strategy>>.Success(items);
    }

    /// <inheritdoc />
    public async Task<Result> UpdateAsync(Strategy strategy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(strategy);

        try
        {
            await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using NpgsqlTransaction tx = await conn.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (NpgsqlCommand lockCmd = new(LockStrategySql, conn, tx))
            {
                lockCmd.Parameters.AddWithValue("id", strategy.Id.Value);
                object? locked = await lockCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (locked is null)
                {
                    return Result.Failure(DomainError.NotFound("strategy.not_found", "Strategy was not found."));
                }
            }

            await using (NpgsqlCommand updateCmd = new("""
                UPDATE strategies
                   SET name = @name,
                       domain_notes = @domain_notes,
                       target_reserve_minor = @target_reserve_minor,
                       financial_goal_minor = @financial_goal_minor,
                       max_per_event_minor = @max_per_event_minor,
                       risk_posture = @risk_posture,
                       target_date = @target_date,
                       status = @status,
                       updated_at = @updated_at
                 WHERE id = @id;
                """, conn, tx))
            {
                updateCmd.Parameters.AddWithValue("id", strategy.Id.Value);
                updateCmd.Parameters.AddWithValue("name", strategy.Name);
                updateCmd.Parameters.AddWithValue("domain_notes", strategy.DomainNotes);
                updateCmd.Parameters.AddWithValue("target_reserve_minor", strategy.TargetReserve.AmountMinor);
                updateCmd.Parameters.AddWithValue("financial_goal_minor", strategy.FinancialGoal.AmountMinor);
                updateCmd.Parameters.AddWithValue("max_per_event_minor", strategy.MaxPerEvent.AmountMinor);
                updateCmd.Parameters.AddWithValue("risk_posture", ToSql(strategy.RiskPosture));
                updateCmd.Parameters.AddWithValue("target_date", strategy.TargetDate);
                updateCmd.Parameters.AddWithValue("status", ToSql(strategy.Status));
                updateCmd.Parameters.AddWithValue("updated_at", strategy.UpdatedAt);
                await updateCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (NpgsqlCommand clearCatsCmd = new("DELETE FROM strategy_categories WHERE strategy_id = @strategy_id;", conn, tx))
            {
                clearCatsCmd.Parameters.AddWithValue("strategy_id", strategy.Id.Value);
                await clearCatsCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await InsertCategoriesAsync(conn, tx, strategy.Id, strategy.Categories, cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (PostgresException ex) when (ex.SqlState == "23514")
        {
            return Result.Failure(DomainError.Validation("strategy.constraint_violation", "Strategy update violated a guardrail constraint."));
        }
    }

    /// <inheritdoc />
    public async Task<Result> DeleteAsync(StrategyId strategyId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection conn = await _dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using NpgsqlCommand cmd = new("DELETE FROM strategies WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("id", strategyId.Value);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    private static async Task InsertCategoriesAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        StrategyId strategyId,
        IReadOnlyList<DomainCategory> categories,
        CancellationToken ct)
    {
        foreach (DomainCategory category in categories)
        {
            await using NpgsqlCommand cmd = new("""
                INSERT INTO strategy_categories (strategy_id, category)
                VALUES (@strategy_id, @category::domain_category_slug);
                """, conn, tx);
            cmd.Parameters.AddWithValue("strategy_id", strategyId.Value);
            cmd.Parameters.AddWithValue("category", category.ToSlug());
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static Strategy ReadStrategy(NpgsqlDataReader reader)
    {
        StrategyId id = new(reader.GetGuid(0));
        string name = reader.GetString(1);
        string notes = reader.GetString(2);
        Currency currency = Currency.Parse(reader.GetString(3)).Value;
        Money startingBudget = new(reader.GetInt64(4), currency);
        Money targetReserve = new(reader.GetInt64(5), currency);
        Money financialGoal = new(reader.GetInt64(6), currency);
        Money maxPerEvent = new(reader.GetInt64(7), currency);
        RiskPosture posture = ParseRiskPosture(reader.GetString(8));
        DateOnly targetDate = reader.GetFieldValue<DateOnly>(9);
        StrategyStatus status = ParseStrategyStatus(reader.GetString(10));
        DateTimeOffset createdAt = reader.GetFieldValue<DateTimeOffset>(11);
        DateTimeOffset updatedAt = reader.GetFieldValue<DateTimeOffset>(12);
        string[] rawSlugs = reader.GetFieldValue<string[]>(13);
        DomainCategory[] categories = rawSlugs.Select(s => DomainCategoryExtensions.ParseSlug(s).Value).ToArray();

        return Strategy.Rehydrate(
            id,
            name,
            notes,
            categories,
            currency,
            startingBudget,
            targetReserve,
            financialGoal,
            maxPerEvent,
            posture,
            targetDate,
            status,
            createdAt,
            updatedAt);
    }

    internal static string ToSql(RiskPosture posture) => posture switch
    {
        RiskPosture.Conservative => "conservative",
        RiskPosture.Moderate => "moderate",
        RiskPosture.Aggressive => "aggressive",
        _ => throw new ArgumentOutOfRangeException(nameof(posture), posture, "Unsupported risk posture."),
    };

    internal static RiskPosture ParseRiskPosture(string value) => value switch
    {
        "conservative" => RiskPosture.Conservative,
        "moderate" => RiskPosture.Moderate,
        "aggressive" => RiskPosture.Aggressive,
        _ => throw new InvalidOperationException($"Unknown SQL risk_posture '{value}'."),
    };

    internal static string ToSql(StrategyStatus status) => status switch
    {
        StrategyStatus.Active => "active",
        StrategyStatus.Paused => "paused",
        StrategyStatus.GoalReached => "goal_reached",
        StrategyStatus.Archived => "archived",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unsupported strategy status."),
    };

    internal static StrategyStatus ParseStrategyStatus(string value) => value switch
    {
        "active" => StrategyStatus.Active,
        "paused" => StrategyStatus.Paused,
        "goal_reached" => StrategyStatus.GoalReached,
        "archived" => StrategyStatus.Archived,
        _ => throw new InvalidOperationException($"Unknown SQL status '{value}'."),
    };
}
