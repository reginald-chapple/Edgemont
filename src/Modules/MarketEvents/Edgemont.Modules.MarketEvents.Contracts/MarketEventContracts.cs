using Edgemont.SharedKernel;

namespace Edgemont.Modules.MarketEvents.Contracts;

/// <summary>
/// Runner-up forecasting archetype candidate produced by the deterministic classifier.
/// </summary>
/// <param name="Archetype">Candidate forecasting archetype.</param>
/// <param name="Confidence">Classifier confidence score in <c>0..100</c>.</param>
/// <param name="Reason">Plain-English explanation of why this style could apply.</param>
public sealed record AlternativeArchetypeMatchDto(
    ArchetypeSlug Archetype,
    int Confidence,
    string Reason);

/// <summary>
/// Individual binary contract belonging to a synced <see cref="MarketEventDto"/>,
/// preserving basis-point quote precision (<c>0..10000</c>), top-of-book depth, liquidity metrics,
/// effective expiration timing, and exchange fee overrides.
/// </summary>
/// <param name="MarketTicker">Venue-specific contract ticker or token ID.</param>
/// <param name="Title">Contract display title.</param>
/// <param name="YesSubTitle">Label describing the YES outcome.</param>
/// <param name="NoSubTitle">Label describing the NO outcome.</param>
/// <param name="Status">Strictly mapped contract trading status.</param>
/// <param name="YesBidBps">Best YES bid in basis points (<c>0..10000</c>, where <c>5600</c> = <c>$0.5600</c>).</param>
/// <param name="YesAskBps">Best YES ask in basis points (<c>0..10000</c>).</param>
/// <param name="NoBidBps">Best NO bid in basis points (<c>0..10000</c>).</param>
/// <param name="NoAskBps">Best NO ask in basis points (<c>0..10000</c>).</param>
/// <param name="LastPriceBps">Last traded price in basis points (<c>0..10000</c>).</param>
/// <param name="YesBidSizeFp">Top-of-book YES bid size in contracts.</param>
/// <param name="YesAskSizeFp">Top-of-book YES ask size in contracts.</param>
/// <param name="VolumeFp">Cumulative traded volume in contracts.</param>
/// <param name="Volume24hFp">24-hour traded volume in contracts.</param>
/// <param name="OpenInterestFp">Open interest in contracts.</param>
/// <param name="TopBookYesAskDepthCents">Executable top-of-book YES ask notional depth in exact minor units (cents).</param>
/// <param name="Volume24hCents">Estimated 24-hour notional volume in exact minor units (cents).</param>
/// <param name="OpenInterestCents">Estimated open interest notional in exact minor units (cents).</param>
/// <param name="OpenTime">Contract trading open timestamp, if provided.</param>
/// <param name="CloseTime">Venue close timestamp (may include dispute buffer).</param>
/// <param name="ExpectedExpirationTime">Expected resolution/expiration timestamp when provided by the venue.</param>
/// <param name="EffectiveResolutionAt">Effective resolution deadline preferring <paramref name="ExpectedExpirationTime"/> over dispute-buffered <paramref name="CloseTime"/>.</param>
/// <param name="CanCloseEarly">Whether the contract may resolve ahead of its scheduled close.</param>
/// <param name="FeeTypeOverride">Optional venue fee schedule override identifier.</param>
/// <param name="FeeMultiplierOverride">Optional venue fee multiplier override.</param>
/// <param name="FeeWaiverExpirationTime">Optional fee waiver expiration timestamp.</param>
/// <param name="StrikeType">Optional mathematical strike comparator (e.g., <c>greater</c>, <c>between</c>).</param>
/// <param name="FloorStrike">Optional numeric lower strike bound.</param>
/// <param name="CapStrike">Optional numeric upper strike bound.</param>
public sealed record ChildMarketDto(
    string MarketTicker,
    string Title,
    string YesSubTitle,
    string NoSubTitle,
    MarketStatus Status,
    ushort YesBidBps,
    ushort YesAskBps,
    ushort NoBidBps,
    ushort NoAskBps,
    ushort LastPriceBps,
    decimal YesBidSizeFp,
    decimal YesAskSizeFp,
    decimal VolumeFp,
    decimal Volume24hFp,
    decimal OpenInterestFp,
    long TopBookYesAskDepthCents,
    long Volume24hCents,
    long OpenInterestCents,
    DateTimeOffset? OpenTime,
    DateTimeOffset? CloseTime,
    DateTimeOffset? ExpectedExpirationTime,
    DateTimeOffset? EffectiveResolutionAt,
    bool CanCloseEarly,
    string? FeeTypeOverride,
    decimal? FeeMultiplierOverride,
    DateTimeOffset? FeeWaiverExpirationTime,
    string? StrikeType,
    decimal? FloorStrike,
    decimal? CapStrike);

/// <summary>
/// Pre-plan market pricing quality summary computed via the native probability &amp; odds engine.
/// </summary>
/// <param name="Overround">Raw book overround (<c>sum(implied) - 1</c>).</param>
/// <param name="EffectiveSpreadDragBps">Average fee-adjusted bid-ask spread across active outcomes in basis points.</param>
/// <param name="IsCoherent">Whether the event's quotes form a clean, coherent probability book.</param>
/// <param name="ActiveOutcomeCount">Number of open, quoted outcomes included in the calculation.</param>
/// <param name="ImpliedProbabilities">Simplex-normalized implied probabilities across active outcomes.</param>
public sealed record MicrostructureSummaryDto(
    double Overround,
    double EffectiveSpreadDragBps,
    bool IsCoherent,
    int ActiveOutcomeCount,
    IReadOnlyList<double> ImpliedProbabilities);

/// <summary>
/// Persisted, classified prediction-market event projection exposed across module boundaries.
/// </summary>
public sealed record MarketEventDto(
    MarketEventId Id,
    MarketVenue Venue,
    string EventTicker,
    string NormalizedEventTicker,
    string SeriesTicker,
    string VenueCategory,
    string Title,
    string SubTitle,
    bool MutuallyExclusive,
    MarketStatus Status,
    DomainCategory MatchedDomain,
    ArchetypeSlug MatchedArchetype,
    ArchetypeSlug? ManualArchetypeOverride,
    int MatchConfidence,
    string MatchReason,
    IReadOnlyList<AlternativeArchetypeMatchDto> AlternativeMatches,
    IReadOnlyList<ChildMarketDto> ChildMarkets,
    MicrostructureSummaryDto Microstructure,
    DateTimeOffset? EarliestCloseAt,
    DateTimeOffset? LatestCloseAt,
    DateTimeOffset? EffectiveResolutionAt,
    long TotalVolume24hCents,
    long TotalOpenInterestCents,
    long MaxTopBookDepthCents,
    string? RawArchiveKey,
    DateTimeOffset SyncedAt)
{
    /// <summary>
    /// Returns the effective forecasting archetype, honoring <see cref="ManualArchetypeOverride"/> when set.
    /// </summary>
    public ArchetypeSlug EffectiveArchetype => ManualArchetypeOverride ?? MatchedArchetype;
}

/// <summary>
/// Single price level in a venue order book.
/// </summary>
/// <param name="PriceBps">Limit price in basis points (<c>0..10000</c>).</param>
/// <param name="SizeContracts">Available contract quantity at this level.</param>
public sealed record OrderBookLevelDto(ushort PriceBps, decimal SizeContracts);

/// <summary>
/// On-demand full order-book snapshot for slippage and execution depth verification.
/// </summary>
public sealed record OrderBookSnapshotDto(
    MarketVenue Venue,
    string MarketTicker,
    IReadOnlyList<OrderBookLevelDto> YesBids,
    IReadOnlyList<OrderBookLevelDto> YesAsks,
    IReadOnlyList<OrderBookLevelDto> NoBids,
    IReadOnlyList<OrderBookLevelDto> NoAsks,
    DateTimeOffset FetchedAt);

/// <summary>
/// Query parameters for listing market events scoped to a Strategy's categories and target deadline.
/// </summary>
/// <param name="StrategyId">Owning Strategy identifier.</param>
/// <param name="SearchQuery">Optional plain-English search query across title, subtitle, and tickers.</param>
/// <param name="StatusFilter">Optional status filter (defaults to <see cref="MarketStatus.Open"/>).</param>
/// <param name="IncludePastDeadline">When <c>true</c>, includes events resolving after the Strategy's target date.</param>
/// <param name="Limit">Maximum number of events to return (clamped to <c>1..200</c>).</param>
public sealed record ScopedEventsQuery(
    StrategyId StrategyId,
    string? SearchQuery = null,
    MarketStatus? StatusFilter = MarketStatus.Open,
    bool IncludePastDeadline = false,
    int Limit = 100);

/// <summary>
/// Summary of a Strategy-scoped venue synchronization run.
/// </summary>
/// <param name="StrategyId">Strategy for which events were synced.</param>
/// <param name="EventsFetched">Total raw events received across venues.</param>
/// <param name="EventsUpserted">Unique events classified and saved after deduplication.</param>
/// <param name="EventsFilteredOut">Raw events excluded due to contract hygiene or deadline rules.</param>
/// <param name="ArchiveKeys">Private storage keys for archived raw venue JSON batches.</param>
/// <param name="Warnings">Non-fatal plain-English warnings (for example, if one venue was temporarily unreachable).</param>
/// <param name="SyncedAt">UTC timestamp when synchronization completed.</param>
public sealed record SyncForStrategyResultDto(
    StrategyId StrategyId,
    int EventsFetched,
    int EventsUpserted,
    int EventsFilteredOut,
    IReadOnlyList<string> ArchiveKeys,
    IReadOnlyList<string> Warnings,
    DateTimeOffset SyncedAt);

/// <summary>
/// Public cross-module port for the Scoped Market Event Ingestion, Venue Sync &amp; Archetype Matching bounded context.
/// </summary>
public interface IMarketEventsModule
{
    /// <summary>
    /// Synchronizes open events from configured venues scoped to the Strategy's selected categories and target date,
    /// archives raw JSON batches, classifies archetypes, computes microstructure summaries, and upserts deduplicated records.
    /// </summary>
    Task<Result<SyncForStrategyResultDto>> SyncForStrategyAsync(
        StrategyId strategyId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists persisted market events scoped to a Strategy's categories and target deadline.
    /// </summary>
    Task<Result<IReadOnlyList<MarketEventDto>>> ListScopedEventsAsync(
        ScopedEventsQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a single persisted market event by its identifier.
    /// </summary>
    Task<Result<MarketEventDto>> GetEventAsync(
        MarketEventId eventId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets or clears a user's manual forecast-style override for a market event.
    /// Manual overrides are preserved across subsequent venue syncs.
    /// </summary>
    Task<Result<MarketEventDto>> SetManualArchetypeOverrideAsync(
        MarketEventId eventId,
        ArchetypeSlug? overrideArchetype,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fetches an on-demand order-book snapshot for a specific venue contract.
    /// </summary>
    Task<Result<OrderBookSnapshotDto>> FetchOrderBookAsync(
        MarketVenue venue,
        string marketTicker,
        CancellationToken cancellationToken = default);
}
