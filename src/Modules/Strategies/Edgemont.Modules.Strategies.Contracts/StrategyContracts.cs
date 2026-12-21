using Edgemont.Modules.Ledger.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Strategies.Contracts;

/// <summary>
/// Plain-English risk posture controlling how aggressively a Strategy paces toward its financial goal.
/// </summary>
public enum RiskPosture
{
    /// <summary>Cautious Reserve-First posture favoring higher safety buffers.</summary>
    Conservative = 0,

    /// <summary>Balanced Goal Path posture balancing steady progress and protection.</summary>
    Moderate = 1,

    /// <summary>Active Pace posture deploying more free cash toward high-conviction events.</summary>
    Aggressive = 2,
}

/// <summary>
/// Lifecycle status of a Strategy.
/// </summary>
public enum StrategyStatus
{
    /// <summary>Strategy is actively tracking events, plans, and trades.</summary>
    Active = 0,

    /// <summary>Strategy is temporarily paused from opening new trades.</summary>
    Paused = 1,

    /// <summary>Verified Ledger equity has reached or exceeded the Strategy's financial goal.</summary>
    GoalReached = 2,

    /// <summary>Strategy is archived and read-only.</summary>
    Archived = 3,
}

/// <summary>
/// Plain-English display helpers for <see cref="RiskPosture"/> and <see cref="StrategyStatus"/>.
/// </summary>
public static class StrategyEnumExtensions
{
    /// <summary>Returns the plain-English UI label for a <see cref="RiskPosture"/>.</summary>
    public static string ToDisplayLabel(this RiskPosture posture) => posture switch
    {
        RiskPosture.Conservative => "Cautious Reserve-First",
        RiskPosture.Moderate => "Balanced Goal Path",
        RiskPosture.Aggressive => "Active Pace",
        _ => throw new ArgumentOutOfRangeException(nameof(posture), posture, "Unknown risk posture."),
    };

    /// <summary>Returns the plain-English UI label for a <see cref="StrategyStatus"/>.</summary>
    public static string ToDisplayLabel(this StrategyStatus status) => status switch
    {
        StrategyStatus.Active => "Active",
        StrategyStatus.Paused => "Paused",
        StrategyStatus.GoalReached => "Goal Reached",
        StrategyStatus.Archived => "Archived",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown strategy status."),
    };
}

/// <summary>
/// Live progress snapshot comparing a Strategy's verified Ledger equity against its target financial goal.
/// </summary>
/// <param name="CurrentEquity">Current total equity from the Strategy's Trading Ledger.</param>
/// <param name="FinancialGoal">Target financial goal amount.</param>
/// <param name="RemainingToGoal">Exact minor-unit gap remaining (zero once goal is reached).</param>
/// <param name="ProgressPercent">Percentage of the journey from Starting Budget to Financial Goal (0–100).</param>
/// <param name="IsGoalReached">Whether verified equity has met or exceeded <paramref name="FinancialGoal"/>.</param>
/// <param name="DaysRemaining">Calendar days remaining until the target deadline (can be negative if past due).</param>
public sealed record GoalProgressDto(
    Money CurrentEquity,
    Money FinancialGoal,
    Money RemainingToGoal,
    int ProgressPercent,
    bool IsGoalReached,
    int DaysRemaining);

/// <summary>
/// Summary projection of a Strategy for the <c>/strategies</c> index grid and cross-module readers.
/// </summary>
public sealed record StrategySummaryDto(
    StrategyId StrategyId,
    string Name,
    IReadOnlyList<DomainCategory> Categories,
    Currency Currency,
    Money StartingBudget,
    Money TargetReserve,
    Money FinancialGoal,
    Money MaxPerEvent,
    RiskPosture RiskPosture,
    DateOnly TargetDate,
    StrategyStatus Status,
    StrategyBalancesDto Balances,
    GoalProgressDto GoalProgress,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Detailed projection of a Strategy for the Strategy Command Center and downstream planning/playbook modules.
/// </summary>
public sealed record StrategyDetailDto(
    StrategyId StrategyId,
    string Name,
    string DomainNotes,
    IReadOnlyList<DomainCategory> Categories,
    Currency Currency,
    Money StartingBudget,
    Money TargetReserve,
    Money FinancialGoal,
    Money MaxPerEvent,
    RiskPosture RiskPosture,
    DateOnly TargetDate,
    StrategyStatus Status,
    StrategyBalancesDto Balances,
    GoalProgressDto GoalProgress,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Request to create a new multi-category Strategy and automatically provision its paired Trading Ledger book.
/// </summary>
public sealed record CreateStrategyRequest(
    string Name,
    string DomainNotes,
    IReadOnlyList<DomainCategory> Categories,
    Currency Currency,
    Money StartingBudget,
    Money TargetReserve,
    Money FinancialGoal,
    Money MaxPerEvent,
    RiskPosture RiskPosture,
    DateOnly TargetDate);

/// <summary>
/// Request to update editable settings on an existing Strategy.
/// <c>StartingBudget</c>, <c>Currency</c>, and <c>Status</c> are intentionally excluded to enforce immutability
/// and prevent mass-assignment tampering.
/// </summary>
public sealed record UpdateStrategySettingsRequest(
    StrategyId StrategyId,
    string Name,
    string DomainNotes,
    IReadOnlyList<DomainCategory> Categories,
    Money TargetReserve,
    Money FinancialGoal,
    Money MaxPerEvent,
    RiskPosture RiskPosture,
    DateOnly TargetDate);

/// <summary>
/// Request to explicitly transition a Strategy's lifecycle status (Pause, Resume, or Archive).
/// </summary>
public sealed record ChangeStrategyStatusRequest(
    StrategyId StrategyId,
    StrategyStatus NewStatus);

/// <summary>
/// Public cross-module port for the Multi-Category Strategy Hub bounded context.
/// </summary>
public interface IStrategiesModule
{
    /// <summary>Creates a new multi-category Strategy and provisions its paired double-entry Trading Ledger.</summary>
    Task<Result<StrategyDetailDto>> CreateStrategyAsync(CreateStrategyRequest request, CancellationToken cancellationToken = default);

    /// <summary>Lists all Strategies with live Trading Ledger balances and goal progress.</summary>
    Task<Result<IReadOnlyList<StrategySummaryDto>>> ListStrategiesAsync(CancellationToken cancellationToken = default);

    /// <summary>Retrieves full details, live Ledger balances, and goal progress for a single Strategy.</summary>
    Task<Result<StrategyDetailDto>> GetStrategyAsync(StrategyId strategyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates editable Strategy settings and posts an explicit Ledger reserve transfer whenever
    /// <c>TargetReserve</c> increases or decreases.
    /// </summary>
    Task<Result<StrategyDetailDto>> UpdateStrategySettingsAsync(UpdateStrategySettingsRequest request, CancellationToken cancellationToken = default);

    /// <summary>Transitions a Strategy to <see cref="StrategyStatus.GoalReached"/> when verified Ledger equity meets its goal.</summary>
    Task<Result<StrategyDetailDto>> MarkGoalReachedAsync(StrategyId strategyId, CancellationToken cancellationToken = default);

    /// <summary>Transitions a Strategy between <see cref="StrategyStatus.Active"/>, <see cref="StrategyStatus.Paused"/>, and <see cref="StrategyStatus.Archived"/>.</summary>
    Task<Result<StrategyDetailDto>> SetStatusAsync(ChangeStrategyStatusRequest request, CancellationToken cancellationToken = default);
}
