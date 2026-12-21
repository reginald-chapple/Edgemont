using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Modules.Strategies.Contracts;

namespace Edgemont.Host.Models;

/// <summary>
/// View model for the Active Trades, Early Sales, and Deadline Settlements workspace.
/// </summary>
public sealed record ActiveTradesPageViewModel(
    StrategyDetailDto Strategy,
    IReadOnlyList<PositionLotDto> Lots,
    IReadOnlyList<SettlementEventDto> Settlements,
    string? Notice,
    string? Error);

/// <summary>
/// View model for the Strategy Forecast Track Record page.
/// </summary>
public sealed record TrackRecordPageViewModel(
    StrategyDetailDto Strategy,
    TrackRecordSummaryDto TrackRecord);

/// <summary>
/// Strictly typed form input for recording a partial or full early sale.
/// </summary>
public sealed class EarlySaleFormInput
{
    /// <summary>Whole number of contracts sold.</summary>
    public long ContractsSold { get; set; }

    /// <summary>Sale price per contract in dollars (e.g., <c>0.72</c>).</summary>
    public decimal SalePriceDollars { get; set; }

    /// <summary>Execution fee in dollars (e.g., <c>0.05</c>).</summary>
    public decimal FeeDollars { get; set; }
}

/// <summary>
/// Strictly typed form input for staging a deadline settlement with the resolved outcome.
/// </summary>
public sealed class StageSettlementFormInput
{
    /// <summary>Resolved market outcome (<c>yes</c> or <c>no</c>).</summary>
    public string ResolvedOutcome { get; set; } = "yes";

    /// <summary>Optional settlement fee in dollars.</summary>
    public decimal FeeDollars { get; set; }
}
