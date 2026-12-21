using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Planning.Domain;
using Edgemont.Modules.Planning.Persistence;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Planning.Application;

/// <summary>
/// Application service implementing <see cref="IPlanningModule"/>.
/// Screens scoped events through <see cref="MarketsFilter"/>, offloads native mathematical optimization
/// (<see cref="GoalPlanSolverBridge"/>) onto <c>Task.Run</c> so ASP.NET Core I/O threads never stall,
/// enforces the draft-to-active human approval firewall, and never allocates from Protected Reserve.
/// </summary>
public sealed class PlanningModuleService : IPlanningModule
{
    private readonly IStrategiesModule _strategies;
    private readonly ILedgerModule _ledger;
    private readonly IMarketEventsModule _marketEvents;
    private readonly GoalPlanSolverBridge _solverBridge;
    private readonly IPlanRepository _repository;
    private readonly IClock _clock;

    /// <summary>
    /// Initializes a new instance of <see cref="PlanningModuleService"/>.
    /// </summary>
    public PlanningModuleService(
        IStrategiesModule strategies,
        ILedgerModule ledger,
        IMarketEventsModule marketEvents,
        GoalPlanSolverBridge solverBridge,
        IPlanRepository repository,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(marketEvents);
        ArgumentNullException.ThrowIfNull(solverBridge);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(clock);

        _strategies = strategies;
        _ledger = ledger;
        _marketEvents = marketEvents;
        _solverBridge = solverBridge;
        _repository = repository;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<Result<BuildGoalPlanResultDto>> BuildGoalPlanAsync(
        StrategyId strategyId,
        PlanPosture? preferredPosture = null,
        CancellationToken cancellationToken = default)
    {
        Result<StrategyDetailDto> stratRes = await _strategies
            .GetStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (stratRes.IsFailure)
        {
            return Result<BuildGoalPlanResultDto>.Failure(stratRes.Error!);
        }

        StrategyDetailDto strategy = stratRes.Value;
        if (strategy.Status == StrategyStatus.Archived)
        {
            return Result<BuildGoalPlanResultDto>.Failure(
                DomainError.Conflict("planning.strategy_archived", "Archived strategies cannot build new plans."));
        }

        Result<StrategyBalancesDto> balRes = await _ledger
            .GetStrategyBalancesAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (balRes.IsFailure)
        {
            return Result<BuildGoalPlanResultDto>.Failure(balRes.Error!);
        }

        StrategyBalancesDto balances = balRes.Value;

        // Fetch all events (including non-open and past-deadline) so MarketsFilter produces exact transparent funnel counts.
        Result<IReadOnlyList<MarketEventDto>> eventsRes = await _marketEvents
            .ListScopedEventsAsync(
                new ScopedEventsQuery(strategyId, null, null, IncludePastDeadline: true, Limit: 200),
                cancellationToken)
            .ConfigureAwait(false);
        if (eventsRes.IsFailure)
        {
            return Result<BuildGoalPlanResultDto>.Failure(eventsRes.Error!);
        }

        DateTimeOffset deadlineUtc = new(
            strategy.TargetDate.Year,
            strategy.TargetDate.Month,
            strategy.TargetDate.Day,
            23,
            59,
            59,
            TimeSpan.Zero);

        MarketsFilterResult screened = MarketsFilter.ScreenAndScore(
            eventsRes.Value,
            strategy.Categories,
            deadlineUtc,
            balances.AvailableCash.AmountMinor,
            strategy.MaxPerEvent.AmountMinor);

        if (balances.AvailableCash.AmountMinor < 100L)
        {
            return Result<BuildGoalPlanResultDto>.Success(new BuildGoalPlanResultDto(
                null,
                screened.FunnelCounts,
                "No free cash is currently available above your Protected Reserve. Deposit funds or adjust your reserve before building a plan."));
        }

        if (screened.EligibleCandidates.Count == 0)
        {
            string msg = screened.FunnelCounts.TotalScanned == 0
                ? "No synced market events match your strategy yet. Sync events first or broaden your categories and target date."
                : $"None of the {screened.FunnelCounts.AfterDeduplication} scanned events passed all liquidity, quote, and deadline checks. Review the Filter Summary below to refresh events or adjust your settings.";

            return Result<BuildGoalPlanResultDto>.Success(new BuildGoalPlanResultDto(
                null,
                screened.FunnelCounts,
                msg));
        }

        PlanId planId = PlanId.New();

        // Offload CPU-bound native optimization onto the thread pool so ASP.NET Core I/O threads never stall.
        Result<GoalPlanSolveOutput> solveRes = await Task.Run(
            () => _solverBridge.SolveAllPostures(
                planId,
                screened.EligibleCandidates,
                balances.AvailableCash,
                strategy.MaxPerEvent,
                strategy.GoalProgress.RemainingToGoal,
                strategy.RiskPosture),
            cancellationToken).ConfigureAwait(false);

        if (solveRes.IsFailure)
        {
            return Result<BuildGoalPlanResultDto>.Failure(solveRes.Error!);
        }

        GoalPlanSolveOutput solved = solveRes.Value;
        PlanPosture initialPosture = preferredPosture ?? solved.RecommendedPosture;
        SolvedPostureBundle chosen = solved.Postures[initialPosture];
        DateTimeOffset nowUtc = _clock.UtcNow;

        StrategyPlanDto draft = new(
            planId,
            strategyId,
            PlanStatus.DraftRecommendation,
            initialPosture,
            balances.Currency,
            balances.AvailableCash,
            chosen.TotalAllocated,
            strategy.GoalProgress.RemainingToGoal,
            chosen.Comparison.ExpectedGainLow,
            chosen.Comparison.ExpectedGainHigh,
            chosen.GoalPaceStatus,
            chosen.GoalPaceSummary,
            PlanningEnumExtensions.AllPostures.Select(p => solved.Postures[p].Comparison).ToList(),
            chosen.Picks,
            screened.FunnelCounts,
            1,
            null,
            null,
            nowUtc,
            nowUtc);

        Result<StrategyPlanDto> saved = await _repository
            .SaveDraftAsync(draft, solved.Postures, "Generated draft recommendation", cancellationToken)
            .ConfigureAwait(false);

        if (saved.IsFailure)
        {
            return Result<BuildGoalPlanResultDto>.Failure(saved.Error!);
        }

        return Result<BuildGoalPlanResultDto>.Success(new BuildGoalPlanResultDto(
            saved.Value,
            screened.FunnelCounts,
            null));
    }

    /// <inheritdoc />
    public async Task<Result<StrategyPlanDto>> ApprovePlanAsync(
        PlanId planId,
        PlanPosture chosenPosture,
        long approvedById = 1,
        CancellationToken cancellationToken = default)
    {
        if (approvedById <= 0)
        {
            return Result<StrategyPlanDto>.Failure(
                DomainError.Validation("plan.approval_required", "Explicit user approval is required to start a Goal Plan."));
        }

        Result<StrategyPlanDto> existingRes = await _repository
            .GetByIdAsync(planId, cancellationToken)
            .ConfigureAwait(false);
        if (existingRes.IsFailure)
        {
            return existingRes;
        }

        Result<StrategyBalancesDto> liveBalRes = await _ledger
            .GetStrategyBalancesAsync(existingRes.Value.StrategyId, cancellationToken)
            .ConfigureAwait(false);
        if (liveBalRes.IsFailure)
        {
            return Result<StrategyPlanDto>.Failure(liveBalRes.Error!);
        }

        return await _repository
            .ApproveDraftAsync(
                planId,
                chosenPosture,
                approvedById,
                _clock.UtcNow,
                liveBalRes.Value.AvailableCash.AmountMinor,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto?>> GetActivePlanAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default) =>
        _repository.GetActiveByStrategyAsync(strategyId, cancellationToken);

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto?>> GetLatestDraftAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default) =>
        _repository.GetLatestDraftByStrategyAsync(strategyId, cancellationToken);

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto>> GetPlanAsync(
        PlanId planId,
        CancellationToken cancellationToken = default) =>
        _repository.GetByIdAsync(planId, cancellationToken);

    /// <inheritdoc />
    public Task<Result<PlanPickDto>> MarkPickEnteredAsync(
        PlanPickId pickId,
        Money investedAmount,
        CancellationToken cancellationToken = default) =>
        _repository.MarkPickEnteredAsync(pickId, investedAmount, _clock.UtcNow, cancellationToken);

    /// <inheritdoc />
    public Task<Result<StrategyPlanDto>> ReleaseSkippedPickAsync(
        PlanPickId pickId,
        CancellationToken cancellationToken = default) =>
        _repository.ReleaseSkippedPickAsync(pickId, _clock.UtcNow, cancellationToken);
}
