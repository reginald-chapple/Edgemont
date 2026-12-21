using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Strategies.Contracts;

namespace Edgemont.Host.Models;

/// <summary>
/// View model for the Macro Strategy Goal Plan workspace (<c>/strategies/{strategyId}/plan</c>)
/// and its htmx 4 partial <c>_PlanPanel</c>.
/// </summary>
public sealed record StrategyPlanPageViewModel(
    StrategyDetailDto Strategy,
    StrategyPlanDto? ActivePlan,
    StrategyPlanDto? DraftPlan,
    FilterFunnelCountsDto? FilterFunnel,
    string? AdvisoryMessage,
    string? Notice,
    string? Error);

/// <summary>
/// Strictly typed form input for approving a draft Goal Plan under a selected posture.
/// </summary>
public sealed class ApproveGoalPlanFormInput
{
    /// <summary>Canonical posture slug (<c>cautious_reserve_first</c>, <c>balanced_goal_path</c>, <c>active_pace</c>).</summary>
    public string Posture { get; set; } = "balanced_goal_path";
}
