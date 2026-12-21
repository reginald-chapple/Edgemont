using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Persistence;

/// <summary>
/// Persistence port for <see cref="MarketEventDto"/> records backed by PostgreSQL 19 (<c>market_events</c>)
/// or an in-memory store for deterministic tests.
/// </summary>
public interface IMarketEventRepository
{
    /// <summary>
    /// Atomically upserts a batch of classified events keyed by <c>(Venue, NormalizedEventTicker)</c>,
    /// preserving any existing <c>ManualArchetypeOverride</c> and original <see cref="MarketEventId"/> on conflict.
    /// </summary>
    Task<Result<IReadOnlyList<MarketEventDto>>> UpsertBatchAsync(
        IReadOnlyList<MarketEventDto> events,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists persisted market events matching the supplied domain categories, optional status,
    /// optional resolution deadline, and optional plain-English search query.
    /// </summary>
    Task<Result<IReadOnlyList<MarketEventDto>>> ListScopedAsync(
        IReadOnlyList<DomainCategory> categories,
        MarketStatus? statusFilter,
        DateTimeOffset? maxResolutionUtc,
        string? searchQuery,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a single market event by its identifier.
    /// </summary>
    Task<Result<MarketEventDto>> GetByIdAsync(
        MarketEventId eventId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates or clears the user's manual forecast-style override for <paramref name="eventId"/>.
    /// </summary>
    Task<Result<MarketEventDto>> UpdateManualOverrideAsync(
        MarketEventId eventId,
        ArchetypeSlug? overrideArchetype,
        CancellationToken cancellationToken = default);
}
