using System.Collections.Concurrent;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Settlements.Persistence;

/// <summary>
/// Thread-safe in-memory <see cref="ISettlementRepository"/> for fast unit, concurrency, and HTTP integration tests.
/// Enforces <c>UNIQUE (lot_id, settlement_event_key)</c> and <c>UNIQUE (forecast_id)</c> identically to migration <c>0008</c>.
/// </summary>
public sealed class InMemorySettlementRepository : ISettlementRepository
{
    private readonly ConcurrentDictionary<(LotId LotId, string Key), SettlementEventDto> _settlements = new();
    private readonly ConcurrentDictionary<ForecastId, ForecastAccuracyScoreDto> _scores = new();

    /// <inheritdoc />
    public Task<SettlementEventDto> UpsertStagedSettlementAsync(
        SettlementEventDto settlement,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settlement);
        cancellationToken.ThrowIfCancellationRequested();

        SettlementEventDto stored = _settlements.GetOrAdd((settlement.LotId, settlement.SettlementEventKey), settlement);
        return Task.FromResult(stored);
    }

    /// <inheritdoc />
    public Task<SettlementEventDto?> GetByLotIdAsync(LotId lotId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        SettlementEventDto? found = _settlements.Values
            .Where(s => s.LotId == lotId)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefault();
        return Task.FromResult(found);
    }

    /// <inheritdoc />
    public Task<SettlementEventDto?> GetByLotAndKeyAsync(
        LotId lotId,
        string settlementEventKey,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(
            _settlements.TryGetValue((lotId, settlementEventKey), out SettlementEventDto? found) ? found : null);
    }

    /// <inheritdoc />
    public Task<SettlementEventDto> MarkConfirmedAsync(
        Guid settlementEventId,
        DateTimeOffset confirmedAt,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (KeyValuePair<(LotId LotId, string Key), SettlementEventDto> kv in _settlements)
        {
            if (kv.Value.SettlementEventId == settlementEventId)
            {
                SettlementEventDto updated = kv.Value with
                {
                    Status = SettlementStatus.Confirmed,
                    ConfirmedAt = kv.Value.ConfirmedAt ?? confirmedAt,
                };
                _settlements[kv.Key] = updated;
                return Task.FromResult(updated);
            }
        }

        throw new InvalidOperationException($"Settlement event {settlementEventId} not found.");
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SettlementEventDto>> ListSettlementsByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<SettlementEventDto> list = _settlements.Values
            .Where(s => s.StrategyId == strategyId)
            .OrderByDescending(s => s.CreatedAt)
            .ToArray();
        return Task.FromResult(list);
    }

    /// <inheritdoc />
    public Task<ForecastAccuracyScoreDto> UpsertAccuracyScoreAsync(
        ForecastAccuracyScoreDto score,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(score);
        cancellationToken.ThrowIfCancellationRequested();

        ForecastAccuracyScoreDto stored = _scores.AddOrUpdate(
            score.ForecastId,
            score,
            (_, existing) => score with { ScoreId = existing.ScoreId });
        return Task.FromResult(stored);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ForecastAccuracyScoreDto>> ListAccuracyScoresByStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<ForecastAccuracyScoreDto> list = _scores.Values
            .Where(s => s.StrategyId == strategyId)
            .OrderByDescending(s => s.ScoredAt)
            .ToArray();
        return Task.FromResult(list);
    }
}
