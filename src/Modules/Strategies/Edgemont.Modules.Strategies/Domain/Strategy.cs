using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Strategies.Domain;

/// <summary>
/// Central multi-category Strategy Aggregate Root.
/// Enforces every guardrail mirrored in <c>0003_strategies.sql</c>:
/// <list type="bullet">
///   <item>1 to 6 deduplicated <see cref="DomainCategory"/> selections.</item>
///   <item>Immutable <see cref="Currency"/>, <see cref="StartingBudget"/>, and <see cref="CreatedAt"/> baseline.</item>
///   <item><c>StartingBudget &gt; TargetReserve &gt;= 0</c> on creation.</item>
///   <item><c>FinancialGoal &gt; StartingBudget</c> and <c>FinancialGoal &gt; TargetReserve</c>.</item>
///   <item><c>MaxPerEvent &gt;= 100</c> minor units ($1.00) and <c>MaxPerEvent &lt;= FinancialGoal</c>.</item>
/// </list>
/// </summary>
public sealed class Strategy : AggregateRoot<StrategyId>
{
    /// <summary>Minimum allowed per-event budget in minor units ($1.00).</summary>
    public const long MinMaxPerEventMinor = 100L;

    private Strategy(
        StrategyId id,
        string name,
        string domainNotes,
        IReadOnlyList<DomainCategory> categories,
        Currency currency,
        Money startingBudget,
        Money targetReserve,
        Money financialGoal,
        Money maxPerEvent,
        RiskPosture riskPosture,
        DateOnly targetDate,
        StrategyStatus status,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt)
        : base(id)
    {
        Name = name;
        DomainNotes = domainNotes;
        Categories = categories;
        Currency = currency;
        StartingBudget = startingBudget;
        TargetReserve = targetReserve;
        FinancialGoal = financialGoal;
        MaxPerEvent = maxPerEvent;
        RiskPosture = riskPosture;
        TargetDate = targetDate;
        Status = status;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
    }

    /// <summary>Plain-English Strategy name (1–100 chars).</summary>
    public string Name { get; private set; }

    /// <summary>Optional strategy thesis or domain notes (0–1200 chars).</summary>
    public string DomainNotes { get; private set; }

    /// <summary>Deduplicated, canonically ordered domain categories (1–6).</summary>
    public IReadOnlyList<DomainCategory> Categories { get; private set; }

    /// <summary>Immutable ISO-4217 currency matching the Strategy's Trading Ledger.</summary>
    public Currency Currency { get; }

    /// <summary>Immutable starting capital baseline.</summary>
    public Money StartingBudget { get; }

    /// <summary>Protected reserve floor untouched by planning or trade entries.</summary>
    public Money TargetReserve { get; private set; }

    /// <summary>Target total equity goal.</summary>
    public Money FinancialGoal { get; private set; }

    /// <summary>Maximum dollar cap per individual market event.</summary>
    public Money MaxPerEvent { get; private set; }

    /// <summary>Risk posture governing plan aggressiveness.</summary>
    public RiskPosture RiskPosture { get; private set; }

    /// <summary>Target deadline date for reaching the financial goal.</summary>
    public DateOnly TargetDate { get; private set; }

    /// <summary>Current Strategy lifecycle status.</summary>
    public StrategyStatus Status { get; private set; }

    /// <summary>Immutable UTC creation timestamp.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>UTC timestamp of the latest update.</summary>
    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Validates and creates a new active <see cref="Strategy"/>.</summary>
    public static Result<Strategy> Create(
        CreateStrategyRequest request,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(request);

        Result<(string Name, string Notes, DomainCategory[] Categories)> common = ValidateCommonFields(
            request.Name,
            request.DomainNotes,
            request.Categories,
            request.Currency,
            request.StartingBudget,
            request.TargetReserve,
            request.FinancialGoal,
            request.MaxPerEvent,
            request.RiskPosture,
            request.TargetDate,
            DateOnly.FromDateTime(nowUtc.UtcDateTime),
            isCreate: true);

        if (common.IsFailure)
        {
            return Result<Strategy>.Failure(common.Error!);
        }

        return Result<Strategy>.Success(new Strategy(
            StrategyId.New(),
            common.Value.Name,
            common.Value.Notes,
            common.Value.Categories,
            request.Currency,
            request.StartingBudget,
            request.TargetReserve,
            request.FinancialGoal,
            request.MaxPerEvent,
            request.RiskPosture,
            request.TargetDate,
            StrategyStatus.Active,
            nowUtc,
            nowUtc));
    }

    /// <summary>Rehydrates a persisted <see cref="Strategy"/> row without regenerating its ID.</summary>
    public static Strategy Rehydrate(
        StrategyId id,
        string name,
        string domainNotes,
        IReadOnlyList<DomainCategory> categories,
        Currency currency,
        Money startingBudget,
        Money targetReserve,
        Money financialGoal,
        Money maxPerEvent,
        RiskPosture riskPosture,
        DateOnly targetDate,
        StrategyStatus status,
        DateTimeOffset createdAt,
        DateTimeOffset updatedAt) =>
        new(
            id,
            name,
            domainNotes,
            categories.Distinct().OrderBy(c => (int)c).ToArray(),
            currency,
            startingBudget,
            targetReserve,
            financialGoal,
            maxPerEvent,
            riskPosture,
            targetDate,
            status,
            createdAt,
            updatedAt);

    /// <summary>
    /// Validates and returns a new updated copy of this <see cref="Strategy"/> without mutating the current instance
    /// until the caller's Ledger reserve transfer and persistence succeed.
    /// </summary>
    public Result<Strategy> WithUpdatedSettings(
        UpdateStrategySettingsRequest request,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Status == StrategyStatus.Archived)
        {
            return Result<Strategy>.Failure(
                DomainError.Conflict("strategy.archived", "Archived strategies are read-only and cannot be edited."));
        }

        Result<(string Name, string Notes, DomainCategory[] Categories)> common = ValidateCommonFields(
            request.Name,
            request.DomainNotes,
            request.Categories,
            Currency,
            StartingBudget,
            request.TargetReserve,
            request.FinancialGoal,
            request.MaxPerEvent,
            request.RiskPosture,
            request.TargetDate,
            DateOnly.FromDateTime(nowUtc.UtcDateTime),
            isCreate: false);

        if (common.IsFailure)
        {
            return Result<Strategy>.Failure(common.Error!);
        }

        return Result<Strategy>.Success(new Strategy(
            Id,
            common.Value.Name,
            common.Value.Notes,
            common.Value.Categories,
            Currency,
            StartingBudget,
            request.TargetReserve,
            request.FinancialGoal,
            request.MaxPerEvent,
            request.RiskPosture,
            request.TargetDate,
            Status,
            CreatedAt,
            nowUtc));
    }

    /// <summary>Returns a copy of this <see cref="Strategy"/> with an updated lifecycle status.</summary>
    public Result<Strategy> WithStatus(StrategyStatus newStatus, DateTimeOffset nowUtc)
    {
        if (!Enum.IsDefined(newStatus))
        {
            return Result<Strategy>.Failure(
                DomainError.Validation("strategy.invalid_status", "Unsupported strategy status."));
        }

        if (Status == StrategyStatus.Archived && newStatus != StrategyStatus.Archived)
        {
            return Result<Strategy>.Failure(
                DomainError.Conflict("strategy.archived", "Archived strategies cannot be reopened."));
        }

        if (newStatus == StrategyStatus.GoalReached)
        {
            return Result<Strategy>.Failure(
                DomainError.Validation("strategy.goal_status_protected", "Goal Reached status is set automatically when your verified balance meets your goal."));
        }

        return Result<Strategy>.Success(new Strategy(
            Id,
            Name,
            DomainNotes,
            Categories,
            Currency,
            StartingBudget,
            TargetReserve,
            FinancialGoal,
            MaxPerEvent,
            RiskPosture,
            TargetDate,
            newStatus,
            CreatedAt,
            nowUtc));
    }

    /// <summary>Marks this Strategy as <see cref="StrategyStatus.GoalReached"/> after verifying Ledger equity.</summary>
    public Result<Strategy> WithGoalReached(StrategyBalancesDto balances, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(balances);

        if (balances.TotalEquity.Currency != Currency || balances.TotalEquity.AmountMinor < FinancialGoal.AmountMinor)
        {
            return Result<Strategy>.Failure(
                DomainError.Conflict("strategy.goal_not_met", "Verified strategy equity has not reached the financial goal yet."));
        }

        return Result<Strategy>.Success(new Strategy(
            Id,
            Name,
            DomainNotes,
            Categories,
            Currency,
            StartingBudget,
            TargetReserve,
            FinancialGoal,
            MaxPerEvent,
            RiskPosture,
            TargetDate,
            StrategyStatus.GoalReached,
            CreatedAt,
            nowUtc));
    }

    /// <summary>
    /// Computes the exact minor-unit goal gap and progress percentage from live <see cref="StrategyBalancesDto"/>.
    /// </summary>
    public GoalProgressDto ComputeGoalProgress(StrategyBalancesDto balances, DateOnly todayUtc)
    {
        ArgumentNullException.ThrowIfNull(balances);

        long currentMinor = balances.TotalEquity.AmountMinor;
        long goalMinor = FinancialGoal.AmountMinor;
        long startMinor = StartingBudget.AmountMinor;

        long remainingMinor = Math.Max(0L, checked(goalMinor - currentMinor));
        bool isReached = currentMinor >= goalMinor;

        long targetGainMinor = checked(goalMinor - startMinor);
        long achievedGainMinor = checked(currentMinor - startMinor);
        int progressPct = targetGainMinor <= 0
            ? (isReached ? 100 : 0)
            : (int)Int128.Clamp((Int128)achievedGainMinor * 100 / targetGainMinor, 0, 100);

        int daysRemaining = TargetDate.DayNumber - todayUtc.DayNumber;

        return new GoalProgressDto(
            balances.TotalEquity,
            FinancialGoal,
            new Money(remainingMinor, Currency),
            progressPct,
            isReached,
            daysRemaining);
    }

    /// <summary>Projects this Strategy + live Ledger balances into a <see cref="StrategySummaryDto"/>.</summary>
    public StrategySummaryDto ToSummaryDto(StrategyBalancesDto balances, DateOnly todayUtc) => new(
        Id,
        Name,
        Categories,
        Currency,
        StartingBudget,
        TargetReserve,
        FinancialGoal,
        MaxPerEvent,
        RiskPosture,
        TargetDate,
        Status,
        balances,
        ComputeGoalProgress(balances, todayUtc),
        CreatedAt,
        UpdatedAt);

    /// <summary>Projects this Strategy + live Ledger balances into a <see cref="StrategyDetailDto"/>.</summary>
    public StrategyDetailDto ToDetailDto(StrategyBalancesDto balances, DateOnly todayUtc) => new(
        Id,
        Name,
        DomainNotes,
        Categories,
        Currency,
        StartingBudget,
        TargetReserve,
        FinancialGoal,
        MaxPerEvent,
        RiskPosture,
        TargetDate,
        Status,
        balances,
        ComputeGoalProgress(balances, todayUtc),
        CreatedAt,
        UpdatedAt);

    private static Result<(string Name, string Notes, DomainCategory[] Categories)> ValidateCommonFields(
        string name,
        string domainNotes,
        IReadOnlyList<DomainCategory> categories,
        Currency currency,
        Money startingBudget,
        Money targetReserve,
        Money financialGoal,
        Money maxPerEvent,
        RiskPosture riskPosture,
        DateOnly targetDate,
        DateOnly todayUtc,
        bool isCreate)
    {
        string cleanName = (name ?? string.Empty).Trim();
        if (cleanName.Length is < 1 or > 100)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.invalid_name", "Strategy name must be between 1 and 100 characters."));
        }

        string cleanNotes = (domainNotes ?? string.Empty).Trim();
        if (cleanNotes.Length > 1200)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.invalid_notes", "Notes must be 1,200 characters or fewer."));
        }

        if (categories is null || categories.Count == 0)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.empty_categories", "Please select at least one category."));
        }

        DomainCategory[] distinctCategories = categories.Distinct().OrderBy(c => (int)c).ToArray();
        if (distinctCategories.Length is < 1 or > 6 || distinctCategories.Any(c => !Enum.IsDefined(c)))
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.invalid_categories", "Please select between 1 and 6 valid categories."));
        }

        if (startingBudget.Currency != currency ||
            targetReserve.Currency != currency ||
            financialGoal.Currency != currency ||
            maxPerEvent.Currency != currency)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.currency_mismatch", "All strategy amounts must use the same currency."));
        }

        if (startingBudget.AmountMinor <= 0)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.invalid_starting_budget", "Starting capital must be greater than zero."));
        }

        if (targetReserve.AmountMinor < 0)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.invalid_reserve", "Protected reserve cannot be negative."));
        }

        if (isCreate && targetReserve.AmountMinor >= startingBudget.AmountMinor)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.reserve_exceeds_budget", "Protected reserve must be less than your starting capital so you have cash available to trade."));
        }

        if (financialGoal.AmountMinor <= startingBudget.AmountMinor ||
            financialGoal.AmountMinor <= targetReserve.AmountMinor)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.invalid_goal", "Financial goal must be greater than both your starting capital and your protected reserve."));
        }

        if (maxPerEvent.AmountMinor < MinMaxPerEventMinor || maxPerEvent.AmountMinor > financialGoal.AmountMinor)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.invalid_max_per_event", "Per-event maximum must be at least $1.00 and no more than your financial goal."));
        }

        if (!Enum.IsDefined(riskPosture))
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.invalid_posture", "Please choose a valid risk posture."));
        }

        if (isCreate && targetDate < todayUtc)
        {
            return Result<(string, string, DomainCategory[])>.Failure(
                DomainError.Validation("strategy.past_target_date", "Target date cannot be in the past."));
        }

        return Result<(string, string, DomainCategory[])>.Success((cleanName, cleanNotes, distinctCategories));
    }
}
