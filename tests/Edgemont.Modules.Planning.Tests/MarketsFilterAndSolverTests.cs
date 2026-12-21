using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Planning.Domain;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;
using Xunit;

namespace Edgemont.Modules.Planning.Tests;

public sealed class MarketsFilterAndSolverTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MarketsFilterDeduplicatesByIdAndTickerCountsAllFunnelStagesAndPrefersZeroSlippageDepth()
    {
        DateTimeOffset deadline = FixedNow.AddDays(10);
        MarketEventId sharedId = MarketEventId.New();

        MarketEventDto deepWeather = MakeEvent(sharedId, "KXHIGH-1", "KXHIGH", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Open, FixedNow.AddDays(3), 5500, 12_000, 50_000, 200.0);
        MarketEventDto duplicateById = deepWeather with { EventTicker = "KXHIGH-DUPID", NormalizedEventTicker = "KXHIGH-DUPID" };
        MarketEventDto duplicateByTicker = MakeEvent(MarketEventId.New(), "kxhigh-1", "KXHIGH", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Open, FixedNow.AddDays(3), 5500, 1000, 1000, 200.0);
        MarketEventDto thinWeather = MakeEvent(MarketEventId.New(), "KXHIGH-THIN", "KXHIGH2", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Open, FixedNow.AddDays(4), 5500, 400, 5_000, 200.0);
        MarketEventDto closedEvent = MakeEvent(MarketEventId.New(), "KXCLOSED", "KXHIGH", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Closed, FixedNow.AddDays(2), 5500, 5_000, 10_000, 200.0);
        MarketEventDto pastDeadline = MakeEvent(MarketEventId.New(), "KXLATE", "KXHIGH", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Open, FixedNow.AddDays(20), 5500, 5_000, 10_000, 200.0);
        MarketEventDto wrongCategory = MakeEvent(MarketEventId.New(), "KXSPORTS", "KXNBA", DomainCategory.Sports, ArchetypeSlug.SportsH2h, MarketStatus.Open, FixedNow.AddDays(2), 5500, 5_000, 10_000, 200.0);
        MarketEventDto wideSpread = MakeEvent(MarketEventId.New(), "KXWIDE", "KXHIGH", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Open, FixedNow.AddDays(2), 5500, 5_000, 10_000, 2_500.0);
        MarketEventDto zeroDepth = MakeEvent(MarketEventId.New(), "KXZERO", "KXHIGH", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Open, FixedNow.AddDays(2), 5500, 0, 10_000, 200.0);

        MarketsFilterResult res = MarketsFilter.ScreenAndScore(
            [deepWeather, duplicateById, duplicateByTicker, thinWeather, closedEvent, pastDeadline, wrongCategory, wideSpread, zeroDepth],
            [DomainCategory.Weather],
            deadline,
            availableCashMinor: 5_000,
            maxPerEventMinor: 2_000);

        Assert.Equal(9, res.FunnelCounts.TotalScanned);
        Assert.Equal(7, res.FunnelCounts.AfterDeduplication);
        Assert.Equal(1, res.FunnelCounts.ExcludedClosedOrSettled);
        Assert.Equal(1, res.FunnelCounts.ExcludedPastDeadline);
        Assert.Equal(1, res.FunnelCounts.ExcludedOutsideCategories);
        Assert.Equal(1, res.FunnelCounts.ExcludedUnquotedOrWideSpread);
        Assert.Equal(1, res.FunnelCounts.ExcludedInsufficientTopDepth);
        Assert.Equal(2, res.FunnelCounts.EligibleCount);

        // Zero-slippage depth ($120 >= min($20, $50)) MUST rank ahead of thin book ($4 < $20)
        Assert.Equal("KXHIGH-1", res.EligibleCandidates[0].Event.NormalizedEventTicker);
        Assert.True(res.EligibleCandidates[0].HasZeroSlippageDepth);
        Assert.Equal("KXHIGH-THIN", res.EligibleCandidates[1].Event.NormalizedEventTicker);
        Assert.False(res.EligibleCandidates[1].HasZeroSlippageDepth);
    }

    [Fact]
    public void SolverBridgeEnforcesBudgetPerEventAndDiversificationInvariantsAcrossAllThreePostures()
    {
        NativePlanningMathEngine nativeEngine = new();
        GoalPlanSolverBridge bridge = new(nativeEngine);

        List<MarketEventDto> events =
        [
            MakeEvent(MarketEventId.New(), "KXW-1", "SERIES_W", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Open, FixedNow.AddDays(3), 5200, 8_000, 40_000, 150.0),
            MakeEvent(MarketEventId.New(), "KXW-2", "SERIES_W", DomainCategory.Weather, ArchetypeSlug.WeatherEnsembleExtremes, MarketStatus.Open, FixedNow.AddDays(4), 4800, 7_500, 35_000, 180.0),
            MakeEvent(MarketEventId.New(), "KXM-1", "SERIES_M", DomainCategory.Macroecon, ArchetypeSlug.MacroPolicyOrdered, MarketStatus.Open, FixedNow.AddDays(6), 4100, 12_000, 80_000, 120.0),
            MakeEvent(MarketEventId.New(), "KXS-1", "SERIES_S", DomainCategory.Sports, ArchetypeSlug.SportsH2h, MarketStatus.Open, FixedNow.AddDays(2), 5900, 9_500, 60_000, 140.0),
        ];

        Money availableCash = new(6_000, Currency.Usd); // $60.00 available (Protected Reserve is excluded before solver)
        Money maxPerEvent = new(2_000, Currency.Usd);   // $20.00 per event cap
        Money remainingGoal = new(10_000, Currency.Usd);

        MarketsFilterResult screened = MarketsFilter.ScreenAndScore(
            events,
            [DomainCategory.Weather, DomainCategory.Macroecon, DomainCategory.Sports],
            FixedNow.AddDays(15),
            availableCash.AmountMinor,
            maxPerEvent.AmountMinor);

        Result<GoalPlanSolveOutput> solveRes = bridge.SolveAllPostures(
            PlanId.New(),
            screened.EligibleCandidates,
            availableCash,
            maxPerEvent,
            remainingGoal,
            RiskPosture.Moderate);

        Assert.True(solveRes.IsSuccess);
        Assert.Equal(3, solveRes.Value.Postures.Count);
        Assert.Single(solveRes.Value.Postures.Values, b => b.Comparison.IsRecommended);

        foreach ((PlanPosture posture, SolvedPostureBundle bundle) in solveRes.Value.Postures)
        {
            Assert.NotEmpty(bundle.Picks);
            long sumMinor = bundle.Picks.Sum(p => p.AllocatedEnvelope.AmountMinor);
            Assert.Equal(bundle.TotalAllocated.AmountMinor, sumMinor);
            Assert.True(sumMinor <= availableCash.AmountMinor, $"{posture} exceeded available cash.");
            Assert.All(bundle.Picks, p => Assert.InRange(p.AllocatedEnvelope.AmountMinor, 100L, maxPerEvent.AmountMinor));

            // No duplicate IDs or tickers
            Assert.Equal(bundle.Picks.Count, bundle.Picks.Select(p => p.MarketEventId).Distinct().Count());
            Assert.Equal(bundle.Picks.Count, bundle.Picks.Select(p => p.NormalizedEventTicker).Distinct().Count());
        }
    }

    private static MarketEventDto MakeEvent(
        MarketEventId id,
        string ticker,
        string series,
        DomainCategory domain,
        ArchetypeSlug archetype,
        MarketStatus status,
        DateTimeOffset exp,
        ushort askBps,
        long topDepthCents,
        long vol24hCents,
        double spreadBps)
    {
        ChildMarketDto child = new(
            $"{ticker}-YES",
            $"Title {ticker}",
            "Yes",
            "No",
            status,
            (ushort)Math.Max(100, askBps - 200),
            askBps,
            (ushort)(10_000 - askBps),
            (ushort)(10_200 - askBps),
            askBps,
            100m,
            100m,
            1000m,
            500m,
            1000m,
            topDepthCents,
            vol24hCents,
            vol24hCents * 2,
            FixedNow.AddDays(-5),
            exp.AddDays(1),
            exp,
            exp,
            true,
            null,
            null,
            null,
            null,
            null,
            null);

        return new MarketEventDto(
            id,
            MarketVenue.Kalshi,
            ticker,
            ticker.Trim().ToUpperInvariant(),
            series,
            domain.ToDisplayLabel(),
            $"Event {ticker}",
            string.Empty,
            false,
            status,
            domain,
            archetype,
            null,
            90,
            "Test fixture",
            [],
            [child],
            new MicrostructureSummaryDto(0.02, spreadBps, true, 2, [0.5, 0.5]),
            exp.AddDays(1),
            exp.AddDays(1),
            exp,
            vol24hCents,
            vol24hCents * 2,
            topDepthCents,
            null,
            FixedNow);
    }
}
