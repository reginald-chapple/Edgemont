using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Host.Models;

/// <summary>
/// View model for the interactive htmx 4 Guided Event Playbook workspace
/// (<c>/strategies/{strategyId}/picks/{pickId}/playbook</c>).
/// </summary>
public sealed record PlaybookWorkspaceViewModel(
    StrategyDetailDto Strategy,
    StrategyPlanDto ActivePlan,
    PlanPickDto Pick,
    MarketEventDto MarketEvent,
    PlaybookSpecificationDto Specification,
    PlaybookForecastDto? Forecast,
    Money EffectiveEnvelope,
    string? Notice,
    string? Error)
{
    /// <summary>Returns the current numeric value for a Playbook form field.</summary>
    public double GetFieldValue(PlaybookFieldSpecDto field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return Forecast is not null && Forecast.Inputs.TryGetValue(field.Key, out double value)
            ? value
            : field.DefaultValue;
    }

    /// <summary>Returns the percentage (0–100) of the effective envelope used by the current recommendation.</summary>
    public int EnvelopeUsagePercent
    {
        get
        {
            if (Forecast is null || EffectiveEnvelope.AmountMinor <= 0)
            {
                return 0;
            }

            long used = Forecast.RecommendedTotalCost.AmountMinor;
            return (int)Math.Clamp(Math.Round((double)used * 100.0 / EffectiveEnvelope.AmountMinor), 0, 100);
        }
    }
}

/// <summary>
/// Strictly typed form input for confirming a Playbook trade without allowing mass-assignment of balances or prices.
/// </summary>
public sealed class ConfirmPlaybookTradeFormInput
{
    /// <summary>Optional contract ticker override.</summary>
    public string? Ticker { get; set; }

    /// <summary>Optional side override (<c>yes</c> or <c>no</c>).</summary>
    public string? Side { get; set; }

    /// <summary>Optional whole-contract quantity override.</summary>
    public int? Contracts { get; set; }
}
