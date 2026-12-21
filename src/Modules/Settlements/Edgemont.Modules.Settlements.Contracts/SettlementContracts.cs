using Edgemont.Modules.Ledger.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Settlements.Contracts;

/// <summary>
/// Persisted idempotent event-deadline settlement record mapped to <c>settlement_events</c>.
/// </summary>
public sealed record SettlementEventDto(
    Guid SettlementEventId,
    StrategyId StrategyId,
    LotId LotId,
    MarketEventId MarketEventId,
    string SettlementEventKey,
    TransactionId LedgerTransactionId,
    PositionSide ResolvedOutcome,
    Money PayoutPerContract,
    Money SettlementFee,
    SettlementStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ConfirmedAt);

/// <summary>
/// Calibrated Playbook forecast accuracy score (<c>0..100</c>) mapped to <c>forecast_accuracy_scores</c>.
/// </summary>
public sealed record ForecastAccuracyScoreDto(
    Guid ScoreId,
    StrategyId StrategyId,
    ForecastId ForecastId,
    MarketEventId MarketEventId,
    double AccuracyScore,
    double? MarketAccuracyScore,
    int SettledOptionCount,
    int CorrectCalls,
    bool? BeatMarket,
    string VerdictLabel,
    string SettledSummary,
    DateTimeOffset ScoredAt);

/// <summary>
/// Aggregated Strategy Track Record comparing Playbook forecast skill against entry market prices.
/// </summary>
public sealed record TrackRecordSummaryDto(
    StrategyId StrategyId,
    int TotalScoredForecasts,
    double AverageAccuracyScore,
    double? AverageMarketAccuracyScore,
    int BeatMarketCount,
    IReadOnlyList<ForecastAccuracyScoreDto> Scores);

/// <summary>
/// Request to record a confirmed partial or full early sale against an open position lot.
/// </summary>
public sealed record RecordEarlySaleRequest(
    StrategyId StrategyId,
    LotId LotId,
    long ContractsSold,
    Money SalePricePerContract,
    Money Fee,
    string? Description = null);

/// <summary>
/// Outcome of recording a confirmed early sale, including updated balances and closed-loop goal status.
/// </summary>
public sealed record RecordEarlySaleResultDto(
    PositionLotDto UpdatedLot,
    StrategyBalancesDto UpdatedBalances,
    bool StrategyGoalReached);

/// <summary>
/// Request to idempotently stage an event-deadline settlement for an open position lot.
/// </summary>
public sealed record StageDeadlineSettlementRequest(
    StrategyId StrategyId,
    LotId LotId,
    PositionSide ResolvedOutcome,
    Money? SettlementFee = null,
    string? SettlementEventKey = null);

/// <summary>
/// Outcome of confirming a staged deadline settlement, including Track Record scoring and closed-loop goal status.
/// </summary>
public sealed record ConfirmDeadlineSettlementResultDto(
    SettlementEventDto Settlement,
    PositionLotDto ClosedLot,
    StrategyBalancesDto UpdatedBalances,
    ForecastAccuracyScoreDto? AccuracyScore,
    bool StrategyGoalReached);

/// <summary>
/// Public cross-module port for Early Sales, Event-Deadline Settlements, Track Record &amp; Closed-Loop Goal Updates.
/// </summary>
public interface ISettlementsModule
{
    /// <summary>
    /// Records a partial or full early sale retiring exact proportional cost basis in the Trading Ledger
    /// and automatically transitions the Strategy to Goal Reached if verified equity meets its financial goal.
    /// </summary>
    Task<Result<RecordEarlySaleResultDto>> RecordEarlySaleAsync(
        RecordEarlySaleRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Idempotently stages a pending event-deadline settlement for an open lot keyed by
    /// <c>(lot_id, settlement_event_key)</c>. Repeated or concurrent calls never double-stage.
    /// </summary>
    Task<Result<SettlementEventDto>> StageDeadlineSettlementAsync(
        StageDeadlineSettlementRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Idempotently confirms a staged deadline settlement, closes the position lot, scores the
    /// associated Playbook forecast accuracy (<c>0..100</c>), and transitions the Strategy to
    /// Goal Reached when verified Ledger equity meets its financial goal.
    /// </summary>
    Task<Result<ConfirmDeadlineSettlementResultDto>> ConfirmDeadlineSettlementAsync(
        StrategyId strategyId,
        LotId lotId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists all staged and confirmed settlement records for <paramref name="strategyId"/>.</summary>
    Task<Result<IReadOnlyList<SettlementEventDto>>> ListSettlementsForStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>Returns the Strategy's calibrated forecast Track Record summary and scored history.</summary>
    Task<Result<TrackRecordSummaryDto>> GetTrackRecordAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);
}
