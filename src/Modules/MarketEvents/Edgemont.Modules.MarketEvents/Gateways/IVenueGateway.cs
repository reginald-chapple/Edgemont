using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Gateways;

/// <summary>
/// Parameters scoping a venue synchronization request to a Strategy's categories and target deadline.
/// </summary>
/// <param name="Categories">Selected Strategy domain categories.</param>
/// <param name="TargetDeadlineUtc">Inclusive UTC upper bound for event resolution.</param>
/// <param name="MaxPages">Bounded maximum pagination depth per venue/tag.</param>
public sealed record VenueSyncRequest(
    IReadOnlyList<DomainCategory> Categories,
    DateTimeOffset TargetDeadlineUtc,
    int MaxPages = 5);

/// <summary>
/// Normalized raw event record returned by an <see cref="IVenueGateway"/> prior to archetype classification
/// and microstructure analysis.
/// </summary>
public sealed record RawVenueEvent(
    MarketVenue Venue,
    string EventTicker,
    string SeriesTicker,
    string VenueCategory,
    string Title,
    string SubTitle,
    bool MutuallyExclusive,
    MarketStatus Status,
    IReadOnlyList<ChildMarketDto> ChildMarkets,
    DateTimeOffset? EarliestCloseAt,
    DateTimeOffset? LatestCloseAt,
    DateTimeOffset? EffectiveResolutionAt,
    long TotalVolume24hCents,
    long TotalOpenInterestCents,
    long MaxTopBookDepthCents);

/// <summary>
/// Batch returned by an <see cref="IVenueGateway"/> containing cleaned events, filtered-out count,
/// and raw JSON payloads to archive in private storage.
/// </summary>
public sealed record VenueSyncBatch(
    MarketVenue Venue,
    IReadOnlyList<RawVenueEvent> Events,
    int FilteredOutCount,
    IReadOnlyList<byte[]> RawJsonPages);

/// <summary>
/// Outbound port for fetching scoped prediction-market events and on-demand order books from a single venue.
/// </summary>
public interface IVenueGateway
{
    /// <summary>Venue served by this gateway.</summary>
    MarketVenue Venue { get; }

    /// <summary>Fetches open events scoped to <paramref name="request"/>.</summary>
    Task<Result<VenueSyncBatch>> FetchScopedEventsAsync(
        VenueSyncRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Fetches an on-demand order book for <paramref name="marketTicker"/>.</summary>
    Task<Result<OrderBookSnapshotDto>> FetchOrderBookAsync(
        string marketTicker,
        CancellationToken cancellationToken = default);
}
