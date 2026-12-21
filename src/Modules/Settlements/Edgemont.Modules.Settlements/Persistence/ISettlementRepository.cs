using Edgemont.Modules.Settlements.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Settlements.Persistence;

/// <summary>
/// Persistence abstraction for <c>settlement_events</c> and <c>forecast_accuracy_scores</c>
/// mapped to migration <c>0008_settlement_events.sql</c>.
/// </summary>
public interface ISettlementRepository
{
    /// <summary>
    /// Idempotently inserts a staged settlement event keyed by <c>(lot_id, settlement_event_key)</c>.
    /// Returns the existing record if already present.
    /// </summary>
    Task<SettlementEventDto> UpsertStagedSettlementAsync(SettlementEventDto settlement, CancellationToken cancellationToken = default);

    /// <summary>Retrieves the latest settlement event for <paramref name="lotId"/>, or <c>null</c> if none exists.</summary>
    Task<SettlementEventDto?> GetByLotIdAsync(LotId lotId, CancellationToken cancellationToken = default);

    /// <summary>Retrieves a settlement event by <c>(lot_id, settlement_event_key)</c>.</summary>
    Task<SettlementEventDto?> GetByLotAndKeyAsync(LotId lotId, string settlementEventKey, CancellationToken cancellationToken = default);

    /// <summary>Marks a staged settlement event as <see cref="SettlementStatus.Confirmed"/>.</summary>
    Task<SettlementEventDto> MarkConfirmedAsync(Guid settlementEventId, DateTimeOffset confirmedAt, CancellationToken cancellationToken = default);

    /// <summary>Lists all settlement events for <paramref name="strategyId"/> ordered by most recently created.</summary>
    Task<IReadOnlyList<SettlementEventDto>> ListSettlementsByStrategyAsync(StrategyId strategyId, CancellationToken cancellationToken = default);

    /// <summary>Idempotently upserts a forecast accuracy score keyed by <c>forecast_id</c>.</summary>
    Task<ForecastAccuracyScoreDto> UpsertAccuracyScoreAsync(ForecastAccuracyScoreDto score, CancellationToken cancellationToken = default);

    /// <summary>Lists all forecast accuracy scores for <paramref name="strategyId"/> ordered by most recently scored.</summary>
    Task<IReadOnlyList<ForecastAccuracyScoreDto>> ListAccuracyScoresByStrategyAsync(StrategyId strategyId, CancellationToken cancellationToken = default);
}
