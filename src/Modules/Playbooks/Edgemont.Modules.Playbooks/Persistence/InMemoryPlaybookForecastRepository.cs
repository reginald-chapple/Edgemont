using System.Collections.Concurrent;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Playbooks.Persistence;

/// <summary>
/// Thread-safe in-memory <see cref="IPlaybookForecastRepository"/> for fast unit and MVC integration tests.
/// Enforces the same <c>UNIQUE (plan_pick_id)</c> and envelope/confirmation invariants as migration <c>0006</c>.
/// </summary>
public sealed class InMemoryPlaybookForecastRepository : IPlaybookForecastRepository
{
    private readonly ConcurrentDictionary<PlanPickId, PlaybookForecastDto> _byPick = new();

    /// <inheritdoc />
    public Task<PlaybookForecastDto> UpsertAsync(PlaybookForecastDto forecast, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(forecast);
        cancellationToken.ThrowIfCancellationRequested();

        if (forecast.RecommendedTotalCost.AmountMinor > forecast.EffectiveEnvelope.AmountMinor)
        {
            throw new InvalidOperationException("Recommended total cost cannot exceed the effective budget envelope.");
        }

        if (forecast.Status == PlaybookForecastStatus.Confirmed &&
            (!forecast.ConfirmedLotId.HasValue || !forecast.ConfirmedTransactionId.HasValue))
        {
            throw new InvalidOperationException("Confirmed forecasts must link both a Ledger lot and transaction.");
        }

        PlaybookForecastDto stored = _byPick.AddOrUpdate(
            forecast.PlanPickId,
            forecast,
            (_, existing) => forecast with
            {
                ForecastId = existing.ForecastId,
                CreatedAt = existing.CreatedAt,
            });

        return Task.FromResult(stored);
    }

    /// <inheritdoc />
    public Task<PlaybookForecastDto?> GetByPickIdAsync(PlanPickId planPickId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_byPick.TryGetValue(planPickId, out PlaybookForecastDto? found) ? found : null);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PlaybookForecastDto>> ListByStrategyIdAsync(StrategyId strategyId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<PlaybookForecastDto> list = _byPick.Values
            .Where(f => f.StrategyId == strategyId)
            .OrderByDescending(f => f.UpdatedAt)
            .ToArray();
        return Task.FromResult(list);
    }
}
