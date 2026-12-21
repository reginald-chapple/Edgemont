using System.Collections.Concurrent;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Persistence;

/// <summary>
/// Thread-safe in-memory <see cref="IMarketEventRepository"/> mirroring the PostgreSQL 19
/// <c>UNIQUE (venue, normalized_event_ticker)</c> upsert and manual-override preservation semantics.
/// </summary>
public sealed class InMemoryMarketEventRepository : IMarketEventRepository
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(MarketVenue Venue, string NormalizedTicker), MarketEventDto> _byNaturalKey = [];
    private readonly ConcurrentDictionary<MarketEventId, (MarketVenue Venue, string NormalizedTicker)> _idIndex = new();

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<MarketEventDto>>> UpsertBatchAsync(
        IReadOnlyList<MarketEventDto> events,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        cancellationToken.ThrowIfCancellationRequested();

        List<MarketEventDto> saved = new(events.Count);

        lock (_gate)
        {
            foreach (MarketEventDto incoming in events)
            {
                (MarketVenue Venue, string NormalizedEventTicker) key = (incoming.Venue, incoming.NormalizedEventTicker);

                MarketEventDto merged;
                if (_byNaturalKey.TryGetValue(key, out MarketEventDto? existing))
                {
                    merged = incoming with
                    {
                        Id = existing.Id,
                        ManualArchetypeOverride = existing.ManualArchetypeOverride,
                    };
                }
                else
                {
                    merged = incoming;
                }

                _byNaturalKey[key] = merged;
                _idIndex[merged.Id] = key;
                saved.Add(merged);
            }
        }

        return Task.FromResult(Result<IReadOnlyList<MarketEventDto>>.Success(saved));
    }

    /// <inheritdoc />
    public Task<Result<IReadOnlyList<MarketEventDto>>> ListScopedAsync(
        IReadOnlyList<DomainCategory> categories,
        MarketStatus? statusFilter,
        DateTimeOffset? maxResolutionUtc,
        string? searchQuery,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(categories);
        cancellationToken.ThrowIfCancellationRequested();

        HashSet<DomainCategory> domainSet = [.. categories];
        string? query = string.IsNullOrWhiteSpace(searchQuery) ? null : searchQuery.Trim();
        int boundedLimit = Math.Clamp(limit, 1, 200);

        List<MarketEventDto> snapshot;
        lock (_gate)
        {
            snapshot = [.. _byNaturalKey.Values];
        }

        IEnumerable<MarketEventDto> filtered = snapshot
            .Where(e => domainSet.Count == 0 || domainSet.Contains(e.EffectiveArchetype.ToDomainCategory()) || domainSet.Contains(e.MatchedDomain));

        if (statusFilter.HasValue)
        {
            filtered = filtered.Where(e => e.Status == statusFilter.Value);
        }

        if (maxResolutionUtc.HasValue)
        {
            filtered = filtered.Where(e => !e.EffectiveResolutionAt.HasValue || e.EffectiveResolutionAt.Value <= maxResolutionUtc.Value);
        }

        if (query is not null)
        {
            filtered = filtered.Where(e =>
                e.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.SubTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.EventTicker.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.SeriesTicker.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        List<MarketEventDto> ordered = filtered
            .OrderBy(e => e.EffectiveResolutionAt ?? DateTimeOffset.MaxValue)
            .ThenByDescending(e => e.MaxTopBookDepthCents)
            .Take(boundedLimit)
            .ToList();

        return Task.FromResult(Result<IReadOnlyList<MarketEventDto>>.Success(ordered));
    }

    /// <inheritdoc />
    public Task<Result<MarketEventDto>> GetByIdAsync(
        MarketEventId eventId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (_idIndex.TryGetValue(eventId, out (MarketVenue Venue, string NormalizedTicker) key) &&
                _byNaturalKey.TryGetValue(key, out MarketEventDto? ev))
            {
                return Task.FromResult(Result<MarketEventDto>.Success(ev));
            }
        }

        return Task.FromResult(Result<MarketEventDto>.Failure(
            DomainError.NotFound("market_events.not_found", "The requested market event could not be found.")));
    }

    /// <inheritdoc />
    public Task<Result<MarketEventDto>> UpdateManualOverrideAsync(
        MarketEventId eventId,
        ArchetypeSlug? overrideArchetype,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_gate)
        {
            if (!_idIndex.TryGetValue(eventId, out (MarketVenue Venue, string NormalizedTicker) key) ||
                !_byNaturalKey.TryGetValue(key, out MarketEventDto? existing))
            {
                return Task.FromResult(Result<MarketEventDto>.Failure(
                    DomainError.NotFound("market_events.not_found", "The requested market event could not be found.")));
            }

            MarketEventDto updated = existing with
            {
                ManualArchetypeOverride = overrideArchetype,
                MatchedDomain = overrideArchetype?.ToDomainCategory() ?? existing.MatchedArchetype.ToDomainCategory(),
            };

            _byNaturalKey[key] = updated;
            return Task.FromResult(Result<MarketEventDto>.Success(updated));
        }
    }
}
