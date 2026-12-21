using System.Globalization;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.MarketEvents.Domain;
using Edgemont.Modules.MarketEvents.Gateways;
using Edgemont.Modules.MarketEvents.Persistence;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Persistence;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Application;

/// <summary>
/// Application service implementing <see cref="IMarketEventsModule"/>.
/// Coordinates Strategy-scoped venue synchronization, raw JSON batch archival to <see cref="IArtifactObjectStore"/>,
/// deterministic 14-archetype classification, native microstructure scoring, deduplication, and persistence.
/// </summary>
public sealed class MarketEventsModuleService : IMarketEventsModule
{
    private readonly IStrategiesModule _strategies;
    private readonly IMarketEventRepository _repository;
    private readonly IReadOnlyList<IVenueGateway> _gateways;
    private readonly MicrostructureAnalyzer _microstructureAnalyzer;
    private readonly IArtifactObjectStore _artifactStore;
    private readonly IClock _clock;

    /// <summary>
    /// Initializes a new instance of <see cref="MarketEventsModuleService"/>.
    /// </summary>
    public MarketEventsModuleService(
        IStrategiesModule strategies,
        IMarketEventRepository repository,
        IEnumerable<IVenueGateway> gateways,
        MicrostructureAnalyzer microstructureAnalyzer,
        IArtifactObjectStore artifactStore,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(gateways);
        ArgumentNullException.ThrowIfNull(microstructureAnalyzer);
        ArgumentNullException.ThrowIfNull(artifactStore);
        ArgumentNullException.ThrowIfNull(clock);

        _strategies = strategies;
        _repository = repository;
        _gateways = gateways.ToList();
        _microstructureAnalyzer = microstructureAnalyzer;
        _artifactStore = artifactStore;
        _clock = clock;
    }

    /// <inheritdoc />
    public async Task<Result<SyncForStrategyResultDto>> SyncForStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default)
    {
        Result<StrategyDetailDto> strategyResult = await _strategies
            .GetStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (strategyResult.IsFailure)
        {
            return Result<SyncForStrategyResultDto>.Failure(strategyResult.Error!);
        }

        StrategyDetailDto strategy = strategyResult.Value;
        DateTimeOffset nowUtc = _clock.UtcNow;
        DateTimeOffset deadlineUtc = EndOfDayUtc(strategy.TargetDate);
        VenueSyncRequest syncRequest = new(strategy.Categories, deadlineUtc);

        Dictionary<(MarketVenue Venue, string NormalizedTicker), MarketEventDto> dedupedEvents = [];
        List<string> archiveKeys = [];
        List<string> warnings = [];
        int totalFetched = 0;
        int totalFilteredOut = 0;

        foreach (IVenueGateway gateway in _gateways)
        {
            Result<VenueSyncBatch> batchResult = await gateway
                .FetchScopedEventsAsync(syncRequest, cancellationToken)
                .ConfigureAwait(false);

            if (batchResult.IsFailure)
            {
                warnings.Add($"{gateway.Venue.ToDisplayLabel()}: {batchResult.Error!.Message}");
                continue;
            }

            VenueSyncBatch batch = batchResult.Value;
            totalFetched += batch.Events.Count;
            totalFilteredOut += batch.FilteredOutCount;

            string? lastArchiveKey = null;
            string dateSegment = nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            for (int i = 0; i < batch.RawJsonPages.Count; i++)
            {
                string batchId = Guid.CreateVersion7().ToString("N");
                string objectKey = $"venue-sync/{gateway.Venue.ToSlug()}/{dateSegment}/{batchId}.json";
                Result putResult = await _artifactStore
                    .PutBytesAsync(objectKey, "application/json", batch.RawJsonPages[i], cancellationToken)
                    .ConfigureAwait(false);

                if (putResult.IsSuccess)
                {
                    archiveKeys.Add(objectKey);
                    lastArchiveKey = objectKey;
                }
                else
                {
                    warnings.Add($"Could not archive raw {gateway.Venue.ToDisplayLabel()} batch snapshot.");
                }
            }

            foreach (RawVenueEvent raw in batch.Events)
            {
                string normalizedTicker = raw.EventTicker.Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(normalizedTicker))
                {
                    totalFilteredOut++;
                    continue;
                }

                ClassificationResult classification = ArchetypeClassifier.Classify(new ClassificationInput(
                    raw.VenueCategory,
                    raw.SeriesTicker,
                    raw.EventTicker,
                    raw.Title,
                    raw.SubTitle,
                    raw.MutuallyExclusive,
                    raw.ChildMarkets));

                MicrostructureSummaryDto microstructure = _microstructureAnalyzer.Analyze(
                    raw.Venue,
                    raw.MutuallyExclusive,
                    raw.ChildMarkets,
                    nowUtc);

                MarketEventDto dto = new(
                    MarketEventId.New(),
                    raw.Venue,
                    raw.EventTicker.Trim(),
                    normalizedTicker,
                    raw.SeriesTicker.Trim(),
                    raw.VenueCategory.Trim(),
                    raw.Title.Trim(),
                    raw.SubTitle.Trim(),
                    raw.MutuallyExclusive,
                    raw.Status,
                    classification.Domain,
                    classification.Archetype,
                    null,
                    classification.Confidence,
                    classification.Reason,
                    classification.Alternatives,
                    raw.ChildMarkets,
                    microstructure,
                    raw.EarliestCloseAt,
                    raw.LatestCloseAt,
                    raw.EffectiveResolutionAt,
                    raw.TotalVolume24hCents,
                    raw.TotalOpenInterestCents,
                    raw.MaxTopBookDepthCents,
                    lastArchiveKey,
                    nowUtc);

                dedupedEvents[(raw.Venue, normalizedTicker)] = dto;
            }
        }

        List<MarketEventDto> toPersist = dedupedEvents.Values.ToList();
        if (toPersist.Count > 0)
        {
            Result<IReadOnlyList<MarketEventDto>> persistResult = await _repository
                .UpsertBatchAsync(toPersist, cancellationToken)
                .ConfigureAwait(false);
            if (persistResult.IsFailure)
            {
                return Result<SyncForStrategyResultDto>.Failure(persistResult.Error!);
            }
        }

        return Result<SyncForStrategyResultDto>.Success(new SyncForStrategyResultDto(
            strategyId,
            totalFetched,
            toPersist.Count,
            totalFilteredOut,
            archiveKeys,
            warnings,
            nowUtc));
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyList<MarketEventDto>>> ListScopedEventsAsync(
        ScopedEventsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        Result<StrategyDetailDto> strategyResult = await _strategies
            .GetStrategyAsync(query.StrategyId, cancellationToken)
            .ConfigureAwait(false);
        if (strategyResult.IsFailure)
        {
            return Result<IReadOnlyList<MarketEventDto>>.Failure(strategyResult.Error!);
        }

        StrategyDetailDto strategy = strategyResult.Value;
        DateTimeOffset? maxResolution = query.IncludePastDeadline
            ? null
            : EndOfDayUtc(strategy.TargetDate);

        return await _repository
            .ListScopedAsync(
                strategy.Categories,
                query.StatusFilter,
                maxResolution,
                query.SearchQuery,
                query.Limit,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<Result<MarketEventDto>> GetEventAsync(
        MarketEventId eventId,
        CancellationToken cancellationToken = default) =>
        _repository.GetByIdAsync(eventId, cancellationToken);

    /// <inheritdoc />
    public Task<Result<MarketEventDto>> SetManualArchetypeOverrideAsync(
        MarketEventId eventId,
        ArchetypeSlug? overrideArchetype,
        CancellationToken cancellationToken = default) =>
        _repository.UpdateManualOverrideAsync(eventId, overrideArchetype, cancellationToken);

    /// <inheritdoc />
    public Task<Result<OrderBookSnapshotDto>> FetchOrderBookAsync(
        MarketVenue venue,
        string marketTicker,
        CancellationToken cancellationToken = default)
    {
        IVenueGateway? gateway = _gateways.FirstOrDefault(g => g.Venue == venue);
        if (gateway is null)
        {
            return Task.FromResult(Result<OrderBookSnapshotDto>.Failure(
                DomainError.NotFound("market_events.venue_unavailable", "Selected market venue is not configured.")));
        }

        return gateway.FetchOrderBookAsync(marketTicker, cancellationToken);
    }

    private static DateTimeOffset EndOfDayUtc(DateOnly date) =>
        new(date.Year, date.Month, date.Day, 23, 59, 59, TimeSpan.Zero);
}
