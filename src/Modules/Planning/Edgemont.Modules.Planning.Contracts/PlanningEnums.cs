using Edgemont.SharedKernel;

namespace Edgemont.Modules.Planning.Contracts;

/// <summary>
/// Lifecycle status of a Macro Strategy Goal Plan matching migration <c>0005_strategy_plans.sql</c>.
/// Every solver output begins as <see cref="DraftRecommendation"/> and transitions to <see cref="Active"/>
/// only after explicit user agreement.
/// </summary>
public enum PlanStatus
{
    /// <summary>Unapproved solver recommendation awaiting explicit user agreement.</summary>
    DraftRecommendation = 0,

    /// <summary>User-approved active checklist (at most one active plan per Strategy).</summary>
    Active = 1,

    /// <summary>Superseded by a newer approved plan.</summary>
    Superseded = 2,

    /// <summary>All picked events have been settled or skipped.</summary>
    Completed = 3,
}

/// <summary>
/// Comparative capital-deployment posture evaluated by the Macro Strategy Goal Planner.
/// </summary>
public enum PlanPosture
{
    /// <summary>Cautious Reserve-First posture favoring higher cash cushions and lower downside.</summary>
    CautiousReserveFirst = 0,

    /// <summary>Balanced Goal Path posture balancing steady progress and diversification.</summary>
    BalancedGoalPath = 1,

    /// <summary>Active Pace posture deploying more available cash toward top-ranked events.</summary>
    ActivePace = 2,
}

/// <summary>
/// Honest goal-feasibility assessment comparing projected plan gains against the Strategy's remaining goal gap.
/// </summary>
public enum GoalPaceStatus
{
    /// <summary>Projected plan gains can plausibly close the remaining goal gap within the window.</summary>
    OnTrack = 0,

    /// <summary>Plan is a disciplined first step; additional cycles or capital will likely be needed.</summary>
    StepOneAdvisory = 1,

    /// <summary>No deployable cash is currently available above Protected Reserve.</summary>
    NoDeployableCash = 2,
}

/// <summary>
/// Execution status of an individual picked event inside a Strategy Goal Plan.
/// </summary>
public enum PlanPickStatus
{
    /// <summary>Awaiting Guided Playbook analysis and trade confirmation.</summary>
    PendingPlaybook = 0,

    /// <summary>User confirmed a trade within the pick's budget envelope.</summary>
    Entered = 1,

    /// <summary>User skipped this event and released its unused envelope back to the Strategy.</summary>
    Skipped = 2,

    /// <summary>Associated event settled at deadline.</summary>
    Settled = 3,
}

/// <summary>
/// Canonical database slug conversions and plain-English UI labels for Planning enums.
/// </summary>
public static class PlanningEnumExtensions
{
    /// <summary>All three comparative planning postures in display order.</summary>
    public static readonly IReadOnlyList<PlanPosture> AllPostures =
    [
        PlanPosture.CautiousReserveFirst,
        PlanPosture.BalancedGoalPath,
        PlanPosture.ActivePace,
    ];

    /// <summary>Returns the canonical database slug for <paramref name="status"/>.</summary>
    public static string ToSlug(this PlanStatus status) => status switch
    {
        PlanStatus.DraftRecommendation => "draft_recommendation",
        PlanStatus.Active => "active",
        PlanStatus.Superseded => "superseded",
        PlanStatus.Completed => "completed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown plan status."),
    };

    /// <summary>Returns the plain-English UI label for <paramref name="status"/>.</summary>
    public static string ToDisplayLabel(this PlanStatus status) => status switch
    {
        PlanStatus.DraftRecommendation => "Draft Recommendation",
        PlanStatus.Active => "Active Plan",
        PlanStatus.Superseded => "Superseded",
        PlanStatus.Completed => "Completed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown plan status."),
    };

    /// <summary>Parses a canonical database slug into a <see cref="PlanStatus"/>.</summary>
    public static Result<PlanStatus> ParsePlanStatus(string? slug) =>
        slug?.Trim().ToLowerInvariant() switch
        {
            "draft_recommendation" => Result<PlanStatus>.Success(PlanStatus.DraftRecommendation),
            "active" => Result<PlanStatus>.Success(PlanStatus.Active),
            "superseded" => Result<PlanStatus>.Success(PlanStatus.Superseded),
            "completed" => Result<PlanStatus>.Success(PlanStatus.Completed),
            _ => Result<PlanStatus>.Failure(DomainError.Validation("plan.status_unknown", "Unrecognized plan status.")),
        };

    /// <summary>Returns the canonical database slug for <paramref name="posture"/>.</summary>
    public static string ToSlug(this PlanPosture posture) => posture switch
    {
        PlanPosture.CautiousReserveFirst => "cautious_reserve_first",
        PlanPosture.BalancedGoalPath => "balanced_goal_path",
        PlanPosture.ActivePace => "active_pace",
        _ => throw new ArgumentOutOfRangeException(nameof(posture), posture, "Unknown plan posture."),
    };

    /// <summary>Returns the plain-English UI label for <paramref name="posture"/>.</summary>
    public static string ToDisplayLabel(this PlanPosture posture) => posture switch
    {
        PlanPosture.CautiousReserveFirst => "Cautious Reserve-First",
        PlanPosture.BalancedGoalPath => "Balanced Goal Path",
        PlanPosture.ActivePace => "Active Pace",
        _ => throw new ArgumentOutOfRangeException(nameof(posture), posture, "Unknown plan posture."),
    };

    /// <summary>Parses a canonical database slug into a <see cref="PlanPosture"/>.</summary>
    public static Result<PlanPosture> ParsePlanPosture(string? slug) =>
        slug?.Trim().ToLowerInvariant() switch
        {
            "cautious_reserve_first" => Result<PlanPosture>.Success(PlanPosture.CautiousReserveFirst),
            "balanced_goal_path" => Result<PlanPosture>.Success(PlanPosture.BalancedGoalPath),
            "active_pace" => Result<PlanPosture>.Success(PlanPosture.ActivePace),
            _ => Result<PlanPosture>.Failure(DomainError.Validation("plan.posture_unknown", "Unrecognized plan posture.")),
        };

    /// <summary>Returns the canonical database slug for <paramref name="pace"/>.</summary>
    public static string ToSlug(this GoalPaceStatus pace) => pace switch
    {
        GoalPaceStatus.OnTrack => "on_track",
        GoalPaceStatus.StepOneAdvisory => "step_one_advisory",
        GoalPaceStatus.NoDeployableCash => "no_deployable_cash",
        _ => throw new ArgumentOutOfRangeException(nameof(pace), pace, "Unknown goal pace status."),
    };

    /// <summary>Returns the plain-English UI label for <paramref name="pace"/>.</summary>
    public static string ToDisplayLabel(this GoalPaceStatus pace) => pace switch
    {
        GoalPaceStatus.OnTrack => "On Track",
        GoalPaceStatus.StepOneAdvisory => "Step-One Advisory",
        GoalPaceStatus.NoDeployableCash => "No Deployable Cash",
        _ => throw new ArgumentOutOfRangeException(nameof(pace), pace, "Unknown goal pace status."),
    };

    /// <summary>Parses a canonical database slug into a <see cref="GoalPaceStatus"/>.</summary>
    public static Result<GoalPaceStatus> ParseGoalPaceStatus(string? slug) =>
        slug?.Trim().ToLowerInvariant() switch
        {
            "on_track" => Result<GoalPaceStatus>.Success(GoalPaceStatus.OnTrack),
            "step_one_advisory" => Result<GoalPaceStatus>.Success(GoalPaceStatus.StepOneAdvisory),
            "no_deployable_cash" => Result<GoalPaceStatus>.Success(GoalPaceStatus.NoDeployableCash),
            _ => Result<GoalPaceStatus>.Failure(DomainError.Validation("plan.pace_unknown", "Unrecognized goal pace status.")),
        };

    /// <summary>Returns the canonical database slug for <paramref name="status"/>.</summary>
    public static string ToSlug(this PlanPickStatus status) => status switch
    {
        PlanPickStatus.PendingPlaybook => "pending_playbook",
        PlanPickStatus.Entered => "entered",
        PlanPickStatus.Skipped => "skipped",
        PlanPickStatus.Settled => "settled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown pick status."),
    };

    /// <summary>Returns the plain-English UI label for <paramref name="status"/>.</summary>
    public static string ToDisplayLabel(this PlanPickStatus status) => status switch
    {
        PlanPickStatus.PendingPlaybook => "Ready for Playbook",
        PlanPickStatus.Entered => "Trade Entered",
        PlanPickStatus.Skipped => "Skipped",
        PlanPickStatus.Settled => "Settled",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown pick status."),
    };

    /// <summary>Parses a canonical database slug into a <see cref="PlanPickStatus"/>.</summary>
    public static Result<PlanPickStatus> ParsePickStatus(string? slug) =>
        slug?.Trim().ToLowerInvariant() switch
        {
            "pending_playbook" => Result<PlanPickStatus>.Success(PlanPickStatus.PendingPlaybook),
            "entered" => Result<PlanPickStatus>.Success(PlanPickStatus.Entered),
            "skipped" => Result<PlanPickStatus>.Success(PlanPickStatus.Skipped),
            "settled" => Result<PlanPickStatus>.Success(PlanPickStatus.Settled),
            _ => Result<PlanPickStatus>.Failure(DomainError.Validation("plan.pick_status_unknown", "Unrecognized pick status.")),
        };
}
