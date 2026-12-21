using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.SharedKernel;

namespace Edgemont.Modules.Planning.Domain;

/// <summary>
/// Direction-neutral scored candidate event that passed all <see cref="MarketsFilter"/> gates.
/// </summary>
public sealed record ScoredCandidateEvent(
    MarketEventDto Event,
    double LiquidityAndQualityScore,
    bool HasZeroSlippageDepth,
    double SpreadBps,
    string SelectionReason);

/// <summary>
/// Result of running the transparent multi-stage <see cref="MarketsFilter"/>.
/// </summary>
public sealed record MarketsFilterResult(
    IReadOnlyList<ScoredCandidateEvent> EligibleCandidates,
    FilterFunnelCountsDto FunnelCounts);

/// <summary>
/// Pure, direction-neutral pre-plan Markets Filter implementing pre-processing deduplication
/// (by both <see cref="MarketEventId"/> and normalized event ticker), multi-stage screening with
/// transparent <see cref="FilterFunnelCountsDto"/>, and zero-slippage top-of-book depth scoring.
/// </summary>
/// <remarks>
/// Pipeline:
/// <code>
///   Raw events
///     --&gt; 1. Deduplicate by MarketEventId AND NormalizedEventTicker
///     --&gt; 2. Exclude non-Open (Closed / Settled)
///     --&gt; 3. Exclude EffectiveResolutionAt &gt; TargetDeadlineUtc
///     --&gt; 4. Exclude outside Strategy Categories
///     --&gt; 5. Exclude unquoted or wide-spread (&gt; 1500 bps)
///     --&gt; 6. Exclude zero top-of-book depth
///     --&gt; 7. Score direction-neutrally (zero-slippage depth bonus + log volume + spread tightness)
/// </code>
/// </remarks>
public static class MarketsFilter
{
    private const double MaxAcceptableSpreadBps = 1_500.0;

    /// <summary>
    /// Filters and scores <paramref name="events"/> direction-neutrally for a Strategy's categories,
    /// target deadline, available cash, and per-event limit.
    /// </summary>
    public static MarketsFilterResult ScreenAndScore(
        IReadOnlyList<MarketEventDto> events,
        IReadOnlyList<DomainCategory> strategyCategories,
        DateTimeOffset targetDeadlineUtc,
        long availableCashMinor,
        long maxPerEventMinor)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(strategyCategories);

        int totalScanned = events.Count;

        // 1. Pre-processing deduplication by BOTH MarketEventId and NormalizedEventTicker.
        // When duplicates appear, keep the freshest snapshot (highest SyncedAt, then deepest top-of-book).
        HashSet<MarketEventId> seenIds = [];
        Dictionary<string, MarketEventDto> byNormalizedTicker = new(StringComparer.OrdinalIgnoreCase);

        foreach (MarketEventDto ev in events
                     .OrderByDescending(e => e.SyncedAt)
                     .ThenByDescending(e => e.MaxTopBookDepthCents))
        {
            if (!seenIds.Add(ev.Id))
            {
                continue;
            }

            string normalized = ev.NormalizedEventTicker.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(normalized))
            {
                continue;
            }

            byNormalizedTicker.TryAdd(normalized, ev);
        }

        int afterDedup = byNormalizedTicker.Count;
        HashSet<DomainCategory> allowedDomains = [.. strategyCategories];
        long requiredZeroSlippageDepthCents = Math.Max(100L, Math.Min(maxPerEventMinor, Math.Max(0L, availableCashMinor)));

        int excludedClosed = 0;
        int excludedPastDeadline = 0;
        int excludedOutsideCategories = 0;
        int excludedUnquotedOrWide = 0;
        int excludedInsufficientDepth = 0;

        List<ScoredCandidateEvent> eligible = [];

        foreach (MarketEventDto ev in byNormalizedTicker.Values)
        {
            if (ev.Status != MarketStatus.Open)
            {
                excludedClosed++;
                continue;
            }

            if (ev.EffectiveResolutionAt.HasValue && ev.EffectiveResolutionAt.Value > targetDeadlineUtc)
            {
                excludedPastDeadline++;
                continue;
            }

            DomainCategory effectiveDomain = ev.EffectiveArchetype.ToDomainCategory();
            if (allowedDomains.Count > 0 && !allowedDomains.Contains(effectiveDomain) && !allowedDomains.Contains(ev.MatchedDomain))
            {
                excludedOutsideCategories++;
                continue;
            }

            bool hasUsableQuote = ev.ChildMarkets.Any(c =>
                c.Status == MarketStatus.Open &&
                c.YesAskBps is >= 100 and <= 9_900);

            if (!hasUsableQuote || ev.Microstructure.EffectiveSpreadDragBps > MaxAcceptableSpreadBps)
            {
                excludedUnquotedOrWide++;
                continue;
            }

            if (ev.MaxTopBookDepthCents <= 0)
            {
                excludedInsufficientDepth++;
                continue;
            }

            bool zeroSlippage = ev.MaxTopBookDepthCents >= requiredZeroSlippageDepthCents;

            // Direction-neutral composite score in (0, 1]:
            // - Zero-slippage top-of-book depth coverage (45%)
            // - Log-scaled 24h volume & open interest (30%)
            // - Tightness of fee-adjusted spread & coherence (25%)
            double depthRatio = Math.Min(1.0, (double)ev.MaxTopBookDepthCents / requiredZeroSlippageDepthCents);
            double depthScore = (zeroSlippage ? 0.30 : 0.0) + (0.15 * depthRatio);

            double volLog = Math.Log10(1.0 + (ev.TotalVolume24hCents / 100.0));
            double oiLog = Math.Log10(1.0 + (ev.TotalOpenInterestCents / 100.0));
            double activityScore = 0.30 * Math.Min(1.0, (0.6 * volLog + 0.4 * oiLog) / 5.0);

            double spreadFactor = Math.Clamp(1.0 - (ev.Microstructure.EffectiveSpreadDragBps / MaxAcceptableSpreadBps), 0.0, 1.0);
            double bookScore = 0.20 * spreadFactor + (ev.Microstructure.IsCoherent ? 0.05 : 0.0);

            double totalScore = Math.Clamp(depthScore + activityScore + bookScore, 0.01, 1.0);

            string reason = zeroSlippage
                ? $"Strong top-of-book depth ({new Money(ev.MaxTopBookDepthCents, Currency.Usd).FormatPlain()}) covers your per-event limit with clean pricing."
                : $"Active {effectiveDomain.ToDisplayLabel()} event with {new Money(ev.TotalVolume24hCents, Currency.Usd).FormatPlain()} 24h volume and tight quotes.";

            eligible.Add(new ScoredCandidateEvent(
                ev,
                Math.Round(totalScore, 4),
                zeroSlippage,
                ev.Microstructure.EffectiveSpreadDragBps,
                reason));
        }

        List<ScoredCandidateEvent> ordered = eligible
            .OrderByDescending(c => c.HasZeroSlippageDepth)
            .ThenByDescending(c => c.LiquidityAndQualityScore)
            .ThenBy(c => c.Event.EffectiveResolutionAt ?? DateTimeOffset.MaxValue)
            .ToList();

        FilterFunnelCountsDto funnel = new(
            totalScanned,
            afterDedup,
            excludedClosed,
            excludedPastDeadline,
            excludedOutsideCategories,
            excludedUnquotedOrWide,
            excludedInsufficientDepth,
            ordered.Count);

        return new MarketsFilterResult(ordered, funnel);
    }
}
