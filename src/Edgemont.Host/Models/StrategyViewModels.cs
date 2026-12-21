using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Host.Models;

/// <summary>View model for the <c>/strategies</c> index grid.</summary>
public sealed record StrategyIndexViewModel(
    IReadOnlyList<StrategySummaryDto> Strategies);

/// <summary>View model for the <c>/strategies/new</c> multi-category creation form.</summary>
public sealed record CreateStrategyPageViewModel(
    CreateStrategyFormInput Form,
    string? ErrorMessage = null);

/// <summary>View model for the Strategy Command Center (<c>/strategies/{strategyId}</c>) and its Settings tab.</summary>
public sealed record StrategyCommandCenterViewModel(
    StrategyDetailDto Strategy,
    string ActiveTab = "plan",
    string? NoticeMessage = null,
    string? ErrorMessage = null);

/// <summary>
/// Strictly typed form DTO for creating a new multi-category Strategy.
/// Excludes derived balances and lifecycle status to prevent mass-assignment tampering.
/// </summary>
public sealed class CreateStrategyFormInput
{
    /// <summary>Plain-English Strategy name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional strategy thesis or notes.</summary>
    public string DomainNotes { get; set; } = string.Empty;

    /// <summary>Selected category slugs (1–6).</summary>
    public List<string> Categories { get; set; } = [];

    /// <summary>Starting capital in whole cents (minor units).</summary>
    public long StartingBudgetCents { get; set; }

    /// <summary>Protected reserve floor in whole cents (minor units).</summary>
    public long TargetReserveCents { get; set; }

    /// <summary>Financial goal target in whole cents (minor units).</summary>
    public long FinancialGoalCents { get; set; }

    /// <summary>Per-event maximum cap in whole cents (minimum 100 = $1.00).</summary>
    public long MaxPerEventCents { get; set; }

    /// <summary>Selected risk posture.</summary>
    public RiskPosture RiskPosture { get; set; } = RiskPosture.Moderate;

    /// <summary>Target deadline date.</summary>
    public DateOnly TargetDate { get; set; }
}

/// <summary>
/// Strictly typed form DTO for editing Strategy settings.
/// Intentionally omits immutable baseline fields (<c>StartingBudget</c>, <c>Currency</c>, <c>Status</c>)
/// and derived Ledger balances to prevent mass-assignment attacks.
/// </summary>
public sealed class UpdateStrategySettingsFormInput
{
    /// <summary>Updated plain-English Strategy name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Updated strategy thesis or notes.</summary>
    public string DomainNotes { get; set; } = string.Empty;

    /// <summary>Updated category slugs (1–6).</summary>
    public List<string> Categories { get; set; } = [];

    /// <summary>Updated protected reserve floor in whole cents.</summary>
    public long TargetReserveCents { get; set; }

    /// <summary>Updated financial goal target in whole cents.</summary>
    public long FinancialGoalCents { get; set; }

    /// <summary>Updated per-event maximum cap in whole cents (minimum 100 = $1.00).</summary>
    public long MaxPerEventCents { get; set; }

    /// <summary>Updated risk posture.</summary>
    public RiskPosture RiskPosture { get; set; } = RiskPosture.Moderate;

    /// <summary>Updated target deadline date.</summary>
    public DateOnly TargetDate { get; set; }
}
