using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Planning.Contracts;

/// <summary>
/// Transparent multi-stage screening counts emitted by the pre-plan Markets Filter
/// so empty or narrow results explain exactly why events were excluded.
/// </summary>
/// <param name="TotalScanned">Total raw events inspected before filtering.</param>
/// <param name="AfterDeduplication">Unique events remaining after deduplicating by ID and normalized ticker.</param>
/// <param name="ExcludedClosedOrSettled">Events excluded because they were not actively open.</param>
/// <param name="ExcludedPastDeadline">Events excluded because their effective resolution date is past the Strategy target date.</param>
/// <param name="ExcludedOutsideCategories">Events excluded because they did not match the Strategy's selected categories.</param>
/// <param name="ExcludedUnquotedOrWideSpread">Events excluded due to missing quotes or excessively wide spreads.</param>
/// <param name="ExcludedInsufficientTopDepth">Events excluded because top-of-book depth was zero or unusable.</param>
/// <param name="EligibleCount">Events passing all screening gates and entering budget allocation.</param>
public sealed record FilterFunnelCountsDto(
    int TotalScanned,
    int AfterDeduplication,
    int ExcludedClosedOrSettled,
    int ExcludedPastDeadline,
    int ExcludedOutsideCategories,
    int ExcludedUnquotedOrWideSpread,
    int ExcludedInsufficientTopDepth,
    int EligibleCount);

/// <summary>
/// Side-by-side comparison metrics for one of the three planning postures.
/// </summary>
public sealed record PostureComparisonDto(
    PlanPosture Posture,
    bool IsRecommended,
    int PickCount,
    Money TotalAllocated,
    Money ExpectedGainLow,
    Money ExpectedGainHigh,
    Money StressDownside,
    double DiversificationScore,
    string Summary);

/// <summary>
/// Individual event shortlist pick with its exact minor-unit budget envelope and research priority.
/// Direction-neutral: assigns a maximum dollar envelope without choosing YES or NO.
/// </summary>
public sealed record PlanPickDto(
    PlanPickId PickId,
    PlanId PlanId,
    MarketEventId MarketEventId,
    string NormalizedEventTicker,
    string EventTicker,
    string EventTitle,
    MarketVenue Venue,
    DomainCategory DomainCategory,
    ArchetypeSlug ArchetypeSlug,
    string SeriesTicker,
    DateTimeOffset? CloseAt,
    Money AllocatedEnvelope,
    Money RemainingEnvelope,
    int ResearchPriorityRank,
    string ResearchPriorityLabel,
    string SelectionReason,
    PlanPickStatus Status);

/// <summary>
/// Persisted Macro Strategy Goal Plan projection containing posture comparisons,
/// honest goal-pace advisory, and per-event budget envelopes.
/// </summary>
public sealed record StrategyPlanDto(
    PlanId PlanId,
    StrategyId StrategyId,
    PlanStatus Status,
    PlanPosture ChosenPosture,
    Currency Currency,
    Money AvailableCashSnapshot,
    Money TotalAllocated,
    Money RemainingGoalSnapshot,
    Money ExpectedGainLow,
    Money ExpectedGainHigh,
    GoalPaceStatus GoalPaceStatus,
    string GoalPaceSummary,
    IReadOnlyList<PostureComparisonDto> PostureComparisons,
    IReadOnlyList<PlanPickDto> Picks,
    FilterFunnelCountsDto FilterFunnel,
    int RevisionCount,
    long? ApprovedById,
    DateTimeOffset? ApprovedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Outcome of invoking <see cref="IPlanningModule.BuildGoalPlanAsync"/>, always carrying
/// exact <see cref="FilterFunnelCountsDto"/> even when zero eligible events are found.
/// </summary>
public sealed record BuildGoalPlanResultDto(
    StrategyPlanDto? DraftPlan,
    FilterFunnelCountsDto FilterFunnel,
    string? AdvisoryMessage);

/// <summary>
/// Public cross-module port for the Macro Strategy Goal Planner bounded context.
/// </summary>
public interface IPlanningModule
{
    /// <summary>
    /// Screens scoped events through the transparent Markets Filter and solves three comparative
    /// planning postures, storing the resulting recommendation as an unapproved <see cref="PlanStatus.DraftRecommendation"/>.
    /// </summary>
    Task<Result<BuildGoalPlanResultDto>> BuildGoalPlanAsync(
        StrategyId strategyId,
        PlanPosture? preferredPosture = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Explicitly approves a <see cref="PlanStatus.DraftRecommendation"/> under <paramref name="chosenPosture"/>,
    /// transitioning it to <see cref="PlanStatus.Active"/> and superseding any prior active plan for the Strategy.
    /// </summary>
    Task<Result<StrategyPlanDto>> ApprovePlanAsync(
        PlanId planId,
        PlanPosture chosenPosture,
        long approvedById = 1,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the currently active plan for <paramref name="strategyId"/>, or <c>null</c> if none is active.
    /// </summary>
    Task<Result<StrategyPlanDto?>> GetActivePlanAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the latest unapproved draft recommendation for <paramref name="strategyId"/>, or <c>null</c> if none exists.
    /// </summary>
    Task<Result<StrategyPlanDto?>> GetLatestDraftAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a plan by its identifier.
    /// </summary>
    Task<Result<StrategyPlanDto>> GetPlanAsync(
        PlanId planId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that a trade was entered within an approved pick's envelope.
    /// Enforces the approval firewall: rejects picks belonging to unapproved draft plans
    /// and rejects amounts exceeding the pick's remaining envelope.
    /// </summary>
    Task<Result<PlanPickDto>> MarkPickEnteredAsync(
        PlanPickId pickId,
        Money investedAmount,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a pending pick on an active plan as <see cref="PlanPickStatus.Skipped"/> and releases
    /// its unused budget envelope back to the Strategy's unallocated cash.
    /// </summary>
    Task<Result<StrategyPlanDto>> ReleaseSkippedPickAsync(
        PlanPickId pickId,
        CancellationToken cancellationToken = default);
}
