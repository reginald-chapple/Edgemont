using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Planning.Domain;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Planning.Persistence;

/// <summary>
/// Persistence port for Macro Strategy Goal Plans, append-only plan revisions, and per-event pick envelopes
/// matching migration <c>0005_strategy_plans.sql</c>.
/// </summary>
public interface IPlanRepository
{
    /// <summary>
    /// Persists a newly solved unapproved <see cref="PlanStatus.DraftRecommendation"/> along with
    /// its initial append-only revision snapshot and all three comparative posture pick sets.
    /// </summary>
    Task<Result<StrategyPlanDto>> SaveDraftAsync(
        StrategyPlanDto draftPlan,
        IReadOnlyDictionary<PlanPosture, SolvedPostureBundle> postureBundles,
        string triggerReason,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically transitions a <see cref="PlanStatus.DraftRecommendation"/> to <see cref="PlanStatus.Active"/>
    /// under <paramref name="chosenPosture"/>, superseding any existing active plan for the same Strategy
    /// and appending an immutable revision record.
    /// </summary>
    Task<Result<StrategyPlanDto>> ApproveDraftAsync(
        PlanId planId,
        PlanPosture chosenPosture,
        long approvedById,
        DateTimeOffset approvedAtUtc,
        long liveAvailableCashMinor,
        CancellationToken cancellationToken = default);

    /// <summary>Retrieves the currently active plan for <paramref name="strategyId"/>, if any.</summary>
    Task<Result<StrategyPlanDto?>> GetActiveByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>Retrieves the most recent unapproved draft plan for <paramref name="strategyId"/>, if any.</summary>
    Task<Result<StrategyPlanDto?>> GetLatestDraftByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>Retrieves a plan by its identifier.</summary>
    Task<Result<StrategyPlanDto>> GetByIdAsync(
        PlanId planId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a pick on an <see cref="PlanStatus.Active"/> plan as <see cref="PlanPickStatus.Entered"/>
    /// and deducts <paramref name="investedAmount"/> from its remaining envelope.
    /// Rejects picks on unapproved draft plans (approval firewall).
    /// </summary>
    Task<Result<PlanPickDto>> MarkPickEnteredAsync(
        PlanPickId pickId,
        Money investedAmount,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a pending pick on an <see cref="PlanStatus.Active"/> plan as <see cref="PlanPickStatus.Skipped"/>,
    /// releases its remaining envelope, and appends an immutable revision record.
    /// </summary>
    Task<Result<StrategyPlanDto>> ReleaseSkippedPickAsync(
        PlanPickId pickId,
        DateTimeOffset updatedAtUtc,
        CancellationToken cancellationToken = default);
}
