using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Playbooks.Persistence;

/// <summary>
/// Persistence abstraction for Guided Playbook forecasts mapped to <c>playbook_forecasts</c>.
/// </summary>
public interface IPlaybookForecastRepository
{
    /// <summary>Atomically inserts or updates the single forecast record for <see cref="PlaybookForecastDto.PlanPickId"/>.</summary>
    Task<PlaybookForecastDto> UpsertAsync(PlaybookForecastDto forecast, CancellationToken cancellationToken = default);

    /// <summary>Retrieves the saved forecast for <paramref name="planPickId"/>, or <c>null</c> if none exists.</summary>
    Task<PlaybookForecastDto?> GetByPickIdAsync(PlanPickId planPickId, CancellationToken cancellationToken = default);

    /// <summary>Lists all saved forecasts for <paramref name="strategyId"/> ordered by <c>updated_at_epoch DESC</c>.</summary>
    Task<IReadOnlyList<PlaybookForecastDto>> ListByStrategyIdAsync(StrategyId strategyId, CancellationToken cancellationToken = default);
}
