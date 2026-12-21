using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Host.Models;

/// <summary>
/// Categorizes prioritized next actions surfaced on the Unified Workspace Home dashboard.
/// </summary>
public enum NextActionKind
{
    /// <summary>A staged deadline settlement is awaiting explicit user confirmation.</summary>
    ConfirmSettlement = 0,

    /// <summary>A draft Goal Plan recommendation is ready for review and approval.</summary>
    ApproveDraftPlan = 1,

    /// <summary>A prioritized pick inside an approved Goal Plan is ready for its Guided Playbook.</summary>
    RunPlaybookPick = 2,

    /// <summary>An open trade position can be monitored, sold early, or staged for settlement.</summary>
    MonitorOpenTrade = 3,

    /// <summary>An active Strategy does not yet have a Goal Plan.</summary>
    BuildGoalPlan = 4,
}

/// <summary>
/// Single prioritized item in the Workspace Home Next Action Queue.
/// </summary>
/// <param name="Kind">Action category.</param>
/// <param name="PriorityOrder">Lower values sort first.</param>
/// <param name="StrategyId">Owning Strategy identifier.</param>
/// <param name="StrategyName">Owning Strategy display name.</param>
/// <param name="Title">Plain-English headline describing the action.</param>
/// <param name="Detail">Supporting context such as envelope amount, contract count, or deadline.</param>
/// <param name="ActionLabel">Button label for the primary navigation link.</param>
/// <param name="ActionUrl">Relative URL to the target workspace page.</param>
/// <param name="BadgeText">Short plain-English urgency badge label.</param>
/// <param name="BadgeTone">Bootstrap contextual badge tone (<c>danger</c>, <c>warning</c>, <c>primary</c>, <c>info</c>, <c>secondary</c>).</param>
public sealed record NextActionItemViewModel(
    NextActionKind Kind,
    int PriorityOrder,
    StrategyId StrategyId,
    string StrategyName,
    string Title,
    string Detail,
    string ActionLabel,
    string ActionUrl,
    string BadgeText,
    string BadgeTone);

/// <summary>
/// Per-Strategy Goal Pace summary card combining live Ledger balances, Goal Plan state,
/// open trades, and calibrated Track Record metrics.
/// </summary>
public sealed record StrategyGoalPaceCardViewModel(
    StrategySummaryDto Strategy,
    StrategyPlanDto? ActivePlan,
    StrategyPlanDto? DraftPlan,
    int OpenLotCount,
    int PendingSettlementCount,
    int PendingPickCount,
    TrackRecordSummaryDto TrackRecord);

/// <summary>
/// Side-by-side comparison of Playbook forecast skill versus verified Ledger realized dollar results
/// for a single Strategy.
/// </summary>
public sealed record SkillVsResultsRowViewModel(
    StrategyId StrategyId,
    string StrategyName,
    int ScoredForecasts,
    double? AverageAccuracyScore,
    double? AverageMarketAccuracyScore,
    int BeatMarketCount,
    Money TotalGains,
    Money TotalLosses,
    Money TotalFees,
    Money NetRealizedPnL);

/// <summary>
/// Complete view model for the Unified Workspace Home dashboard (<c>/</c> and <c>_WorkspaceDashboard</c>).
/// </summary>
public sealed record WorkspaceHomeViewModel(
    Money TotalAvailableCash,
    Money TotalProtectedReserve,
    Money TotalLockedInTrades,
    Money TotalNetRealizedPnL,
    int ActiveStrategyCount,
    int GoalReachedCount,
    int TotalScoredForecasts,
    double? WorkspaceAverageAccuracyScore,
    double? WorkspaceAverageMarketScore,
    int WorkspaceBeatMarketCount,
    IReadOnlyList<StrategyGoalPaceCardViewModel> Strategies,
    IReadOnlyList<NextActionItemViewModel> NextActions,
    IReadOnlyList<SkillVsResultsRowViewModel> SkillVsResults,
    DateTimeOffset RefreshedAtUtc);

/// <summary>
/// View model for workspace-level sidebar hub pages (<c>/plans</c>, <c>/events</c>, <c>/track-record</c>, <c>/ledger</c>)
/// providing unified navigation across all Strategies.
/// </summary>
public sealed record WorkspaceHubViewModel(
    string PageTitle,
    string Subtitle,
    string SectionKey,
    IReadOnlyList<StrategyGoalPaceCardViewModel> Strategies);

/// <summary>
/// Safe, plain-English error page view model exposing only a correlation identifier (zero stack traces or internal details).
/// </summary>
/// <param name="RequestId">Opaque trace identifier for local troubleshooting.</param>
/// <param name="Message">Plain-English reassurance message.</param>
public sealed record ErrorViewModel(
    string? RequestId,
    string Message);
