using System.Net;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Playbooks.Domain;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Planning.Native;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Modules.Playbooks.Tests;

public sealed class PlaybooksDomainAndIntegrationTests
{
    private static readonly string[] ForbiddenUiTokens =
    [
        "CVaR",
        "MILP",
        "Sobol",
        "EVPI",
        "Kelly",
        "Baker-McHale",
        "Npgsql",
        "PostgreSQL",
        "RustFS",
        "SearXNG",
        "Debit",
        "Credit",
    ];

    public static TheoryData<ArchetypeSlug> AllArchetypes()
    {
        TheoryData<ArchetypeSlug> data = [];
        foreach (ArchetypeSlug slug in MarketEventEnumExtensions.AllArchetypes)
        {
            data.Add(slug);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllArchetypes))]
    public void All14PlaybooksProduceCoherentSimplexesPlainEnglishSpecsAndEnvelopeBoundedRecommendations(
        ArchetypeSlug archetype)
    {
        // 1. Verify plain-English specification copy hygiene
        PlaybookSpecificationDto spec = PlaybookCatalog.Get(archetype);
        Assert.NotEmpty(spec.Title);
        Assert.NotEmpty(spec.Fields);

        string combinedCopy = $"{spec.Title} {spec.PlainEnglishSummary} {spec.GuidancePrompt} " +
                              string.Join(' ', spec.Fields.Select(f => $"{f.Label} {f.HelpText}"));
        foreach (string forbidden in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(forbidden, combinedCopy, StringComparison.OrdinalIgnoreCase);
        }

        // 2. Analyze synthetic event through native libwheel_math
        NativeWheelMathEngine wheel = new();
        PlaybookCalculationEngine calc = new(wheel);
        EnvelopeOptionSizer sizer = new(wheel);

        int marketCount = archetype switch
        {
            ArchetypeSlug.SportsThreeWay or ArchetypeSlug.CountsCompetingRisks => 3,
            ArchetypeSlug.SportsField or ArchetypeSlug.ElectionsChoice or ArchetypeSlug.MacroPolicyOrdered
                or ArchetypeSlug.MacroRangeLadder or ArchetypeSlug.AssetsTerminalBrackets
                or ArchetypeSlug.WeatherEnsembleExtremes or ArchetypeSlug.CountsBrackets => 3,
            _ => 2,
        };

        MarketEventDto syntheticEvent = BuildSyntheticEvent(archetype, marketCount);
        IReadOnlyDictionary<string, double> defaults = PlaybookCatalog.NormalizeInputs(archetype, null);

        Result<(IReadOnlyList<PlaybookOptionAnalysisDto> Options, bool MarginAdjusted, double ConfidenceFactor)> analysisRes =
            calc.AnalyzeEvent(syntheticEvent, archetype, defaults, Currency.Usd);

        Assert.True(analysisRes.IsSuccess, analysisRes.Error?.Message);
        Assert.Equal(marketCount, analysisRes.Value.Options.Count);

        double probSum = analysisRes.Value.Options.Sum(o => o.ForecastProbability);
        Assert.InRange(probSum, 0.995, 1.005);

        foreach (PlaybookOptionAnalysisDto opt in analysisRes.Value.Options)
        {
            Assert.InRange(opt.ForecastProbability, 0.001, 0.999);
            Assert.InRange(opt.MarketImpliedProbability, 0.001, 0.999);
        }

        // 3. Size recommendations strictly inside a $45.00 effective envelope
        Money envelope = new(4_500, Currency.Usd);
        (_, IReadOnlyList<TradeRecommendationDto> recs, string summary) =
            sizer.SizeRecommendations(syntheticEvent, analysisRes.Value.Options, envelope, RiskPosture.Moderate, analysisRes.Value.ConfidenceFactor);

        Assert.False(string.IsNullOrWhiteSpace(summary));
        foreach (string forbidden in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(forbidden, summary, StringComparison.OrdinalIgnoreCase);
        }

        long totalRecommendedMinor = recs.Sum(r => r.TotalCost.AmountMinor);
        Assert.InRange(totalRecommendedMinor, 0L, envelope.AmountMinor);

        foreach (TradeRecommendationDto rec in recs)
        {
            Assert.True(rec.Contracts > 0);
            Assert.Equal((rec.Contracts * rec.UnitCost.AmountMinor) + rec.EstimatedFee.AmountMinor, rec.TotalCost.AmountMinor);

            // Verify ROI is computed strictly against all-in invested capital (principal + fee)
            double expectedPayoutMinor = rec.ModelProbability * rec.Contracts * 100.0;
            double expectedRoi = Math.Round(((expectedPayoutMinor - rec.TotalCost.AmountMinor) / rec.TotalCost.AmountMinor) * 100.0, 2);
            Assert.Equal(expectedRoi, rec.ExpectedRoiPercent, precision: 2);
        }
    }

    [Fact]
    public void OrderBookSlippageWalksMultipleLevelsAndStepsDownContractsToStayInsideEnvelope()
    {
        ChildMarketDto child = BuildChildMarket("KX-SLIP-1", "Option A", yesBidBps: 4800, yesAskBps: 5000, askSize: 10m);
        OrderBookSnapshotDto orderBook = new(
            Venue: MarketVenue.Kalshi,
            MarketTicker: child.MarketTicker,
            YesBids: [new(4800, 100m)],
            YesAsks:
            [
                new(5000, 10m), // 10 contracts at 50c
                new(6000, 20m), // 20 contracts at 60c
                new(7000, 30m), // 30 contracts at 70c
            ],
            NoBids: [new(4000, 50m)],
            NoAsks: [new(5200, 50m)],
            FetchedAt: DateTimeOffset.UtcNow);

        // Request 20 contracts: should walk into the 60c level -> VWAP = (10*5000 + 10*6000)/20 = 5500 bps (+500 bps slippage)
        OrderBookSlippageCheckDto slippage = EnvelopeOptionSizer.EvaluateOrderBookSlippage(
            child,
            PositionSide.Yes,
            requestedContracts: 20,
            topAskBps: 5000,
            orderBook: orderBook);

        Assert.True(slippage.UsedLiveOrderBook);
        Assert.True(slippage.ExceedsTopOfBookDepth);
        Assert.Equal(20L, slippage.FillableContracts);
        Assert.Equal((ushort)5000, slippage.TopOfBookPriceBps);
        Assert.Equal((ushort)5500, slippage.EffectiveVwapPriceBps);
        Assert.Equal(500, slippage.SlippageBps);

        // Budget of $10.00 (1000 cents): at top ask 50c + 2c fee = 52c -> 19 contracts initially,
        // but walking into 60c pushes VWAP up, so sizer MUST step down whole contracts so totalCost <= 1000 cents.
        TradeRecommendationDto? rec = EnvelopeOptionSizer.BuildWholeContractRecommendation(
            MarketVenue.Kalshi,
            child,
            "Option A",
            PositionSide.Yes,
            modelProbForSide: 0.75,
            maxBudgetMinor: 1_000,
            currency: Currency.Usd,
            orderBook: orderBook);

        Assert.NotNull(rec);
        Assert.True(rec.TotalCost.AmountMinor <= 1_000);
        Assert.True(rec.Contracts < 19);
    }

    [Fact]
    public async Task EndToEndPlaybookConfirmTradeAndSkipRebalanceMaintainEnvelopeAndLedgerInvariants()
    {
        await using WebApplicationFactory<Program> factory = new();
        using IServiceScope scope = factory.Services.CreateScope();

        IStrategiesModule strategies = scope.ServiceProvider.GetRequiredService<IStrategiesModule>();
        IMarketEventsModule marketEvents = scope.ServiceProvider.GetRequiredService<IMarketEventsModule>();
        IPlanningModule planning = scope.ServiceProvider.GetRequiredService<IPlanningModule>();
        IPlaybooksModule playbooks = scope.ServiceProvider.GetRequiredService<IPlaybooksModule>();
        ILedgerModule ledger = scope.ServiceProvider.GetRequiredService<ILedgerModule>();

        CancellationToken ct = TestContext.Current.CancellationToken;

        // 1. Create Strategy ($1,000 budget, $400 protected reserve, $150 max/event)
        Result<StrategyDetailDto> stratRes = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                Name: "Playbook Integration Strategy",
                DomainNotes: "Testing Slice 4A guided playbooks",
                Categories: [DomainCategory.Sports, DomainCategory.Macroecon, DomainCategory.Assets],
                Currency: Currency.Usd,
                StartingBudget: new Money(100_000, Currency.Usd),
                TargetReserve: new Money(40_000, Currency.Usd),
                FinancialGoal: new Money(150_000, Currency.Usd),
                MaxPerEvent: new Money(15_000, Currency.Usd),
                RiskPosture: RiskPosture.Moderate,
                TargetDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(90))),
            ct);
        Assert.True(stratRes.IsSuccess, stratRes.Error?.Message);
        StrategyId strategyId = stratRes.Value.StrategyId;

        // 2. Sync scoped events & build + approve Goal Plan
        Result<SyncForStrategyResultDto> syncRes = await marketEvents.SyncForStrategyAsync(strategyId, ct);
        Assert.True(syncRes.IsSuccess, syncRes.Error?.Message);

        Result<BuildGoalPlanResultDto> buildRes = await planning.BuildGoalPlanAsync(strategyId, PlanPosture.BalancedGoalPath, ct);
        Assert.True(buildRes.IsSuccess, buildRes.Error?.Message);
        Assert.NotNull(buildRes.Value.DraftPlan);

        Result<StrategyPlanDto> approveRes = await planning.ApprovePlanAsync(
            buildRes.Value.DraftPlan.PlanId,
            PlanPosture.BalancedGoalPath,
            approvedById: 1,
            ct);
        Assert.True(approveRes.IsSuccess, approveRes.Error?.Message);
        Assert.True(approveRes.Value.Picks.Count >= 2);

        PlanPickDto pick1 = approveRes.Value.Picks[0];
        PlanPickDto pick2 = approveRes.Value.Picks[1];

        // 3. Run Playbook for pick1
        Result<PlaybookForecastDto> forecastRes = await playbooks.RunPlaybookAsync(
            new RunPlaybookRequest(strategyId, pick1.PickId, new Dictionary<string, double>(StringComparer.Ordinal)),
            ct);
        Assert.True(forecastRes.IsSuccess, forecastRes.Error?.Message);
        PlaybookForecastDto forecast = forecastRes.Value;
        Assert.True(forecast.RecommendedTotalCost.AmountMinor <= forecast.EffectiveEnvelope.AmountMinor);

        // 4. Business-logic guardrail: attempting to confirm contracts exceeding the effective envelope MUST fail
        PlaybookOptionAnalysisDto firstOption = forecast.Options[0];
        Result<ConfirmPlaybookTradeResultDto> overEnvelopeRes = await playbooks.ConfirmTradeAsync(
            new ConfirmPlaybookTradeRequest(
                StrategyId: strategyId,
                PlanPickId: pick1.PickId,
                OverrideTicker: firstOption.MarketTicker,
                OverrideSide: PositionSide.Yes,
                OverrideContracts: 50_000),
            ct);
        Assert.True(overEnvelopeRes.IsFailure);
        Assert.Equal("playbooks.envelope_exceeded", overEnvelopeRes.Error!.Code);

        // 5. Confirm a valid whole-contract trade strictly within the pick's effective envelope
        Result<ConfirmPlaybookTradeResultDto> confirmRes = await playbooks.ConfirmTradeAsync(
            new ConfirmPlaybookTradeRequest(
                StrategyId: strategyId,
                PlanPickId: pick1.PickId,
                OverrideTicker: firstOption.MarketTicker,
                OverrideSide: PositionSide.Yes,
                OverrideContracts: 5),
            ct);
        Assert.True(confirmRes.IsSuccess, confirmRes.Error?.Message);
        Assert.Equal(PlaybookForecastStatus.Confirmed, confirmRes.Value.Forecast.Status);
        Assert.NotNull(confirmRes.Value.Forecast.ConfirmedLotId);
        Assert.NotNull(confirmRes.Value.Forecast.ConfirmedTransactionId);

        // Verify Ledger balances: Protected Reserve untouched, Available Cash decreased by exact all-in cost, PositionLot opened
        Result<StrategyBalancesDto> balRes = await ledger.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(balRes.IsSuccess);
        Assert.Equal(40_000L, balRes.Value.ProtectedReserve.AmountMinor);
        Assert.Equal(60_000L - confirmRes.Value.TotalCost.AmountMinor, balRes.Value.AvailableCash.AmountMinor);

        Result<IReadOnlyList<PositionLotDto>> lotsRes = await ledger.GetPositionLotsAsync(strategyId, ct);
        Assert.True(lotsRes.IsSuccess);
        Assert.Contains(lotsRes.Value, l => l.LotId == confirmRes.Value.LotId && l.ContractsOpened == 5);

        // Double-confirmation of the same pick MUST be rejected
        Result<ConfirmPlaybookTradeResultDto> doubleConfirm = await playbooks.ConfirmTradeAsync(
            new ConfirmPlaybookTradeRequest(strategyId, pick1.PickId, firstOption.MarketTicker, PositionSide.Yes, 1),
            ct);
        Assert.True(doubleConfirm.IsFailure);

        // 6. Skip & Rebalance on pick2
        Result<PlaybookForecastDto> skipRes = await playbooks.SkipAndRebalanceAsync(strategyId, pick2.PickId, ct);
        Assert.True(skipRes.IsSuccess, skipRes.Error?.Message);
        Assert.Equal(PlaybookForecastStatus.Skipped, skipRes.Value.Status);
        Assert.Equal(PlaybookAction.Skip, skipRes.Value.RecommendedAction);

        Result<StrategyPlanDto?> updatedPlanRes = await planning.GetActivePlanAsync(strategyId, ct);
        Assert.True(updatedPlanRes.IsSuccess && updatedPlanRes.Value is not null);
        Assert.Equal(PlanPickStatus.Entered, updatedPlanRes.Value.Picks.First(p => p.PickId == pick1.PickId).Status);
        Assert.Equal(PlanPickStatus.Skipped, updatedPlanRes.Value.Picks.First(p => p.PickId == pick2.PickId).Status);

        // 7. Verify MVC + htmx 4 Playbook workspace renders cleanly with zero forbidden jargon
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage pageRes = await client.GetAsync($"/strategies/{strategyId}/picks/{pick1.PickId}/playbook", ct);
        Assert.Equal(HttpStatusCode.OK, pageRes.StatusCode);
        Assert.Contains("HX-Request", pageRes.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        string html = await pageRes.Content.ReadAsStringAsync(ct);
        foreach (string forbidden in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(forbidden, html, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static MarketEventDto BuildSyntheticEvent(ArchetypeSlug archetype, int marketCount)
    {
        List<ChildMarketDto> children = new(marketCount);
        ushort baseAsk = (ushort)(9_600 / marketCount);
        for (int i = 0; i < marketCount; i++)
        {
            // Give option 0 a slightly attractive ask so positive edge is testable
            ushort ask = i == 0
                ? (ushort)Math.Clamp(baseAsk - 900, 1200, 8000)
                : (ushort)Math.Clamp(baseAsk + 300, 1500, 8800);
            ushort bid = (ushort)Math.Max(500, ask - 200);
            children.Add(BuildChildMarket($"SYN-{archetype.ToSlug().ToUpperInvariant()}-{i + 1}", $"Outcome {i + 1}", bid, ask, 250m));
        }

        return new MarketEventDto(
            Id: MarketEventId.New(),
            Venue: MarketVenue.Kalshi,
            EventTicker: $"SYN-{archetype.ToSlug().ToUpperInvariant()}",
            NormalizedEventTicker: $"SYN-{archetype.ToSlug().ToUpperInvariant()}",
            SeriesTicker: "SYN-SERIES",
            VenueCategory: archetype.ToDomainCategory().ToDisplayLabel(),
            Title: $"Synthetic {archetype.ToDisplayLabel()} Event",
            SubTitle: "Unit test event",
            MutuallyExclusive: true,
            Status: MarketStatus.Open,
            MatchedDomain: archetype.ToDomainCategory(),
            MatchedArchetype: archetype,
            ManualArchetypeOverride: null,
            MatchConfidence: 95,
            MatchReason: "Synthetic test fixture",
            AlternativeMatches: [],
            ChildMarkets: children,
            Microstructure: new MicrostructureSummaryDto(0.02, 200, true, marketCount, Enumerable.Repeat(1.0 / marketCount, marketCount).ToArray()),
            EarliestCloseAt: DateTimeOffset.UtcNow.AddDays(14),
            LatestCloseAt: DateTimeOffset.UtcNow.AddDays(14),
            EffectiveResolutionAt: DateTimeOffset.UtcNow.AddDays(14),
            TotalVolume24hCents: 250_000,
            TotalOpenInterestCents: 500_000,
            MaxTopBookDepthCents: 100_000,
            RawArchiveKey: null,
            SyncedAt: DateTimeOffset.UtcNow);
    }

    private static ChildMarketDto BuildChildMarket(string ticker, string label, ushort yesBidBps, ushort yesAskBps, decimal askSize)
    {
        ushort noBid = (ushort)Math.Clamp(10_000 - yesAskBps, 100, 9_900);
        ushort noAsk = (ushort)Math.Clamp(10_000 - yesBidBps, 100, 9_900);
        return new ChildMarketDto(
            MarketTicker: ticker,
            Title: label,
            YesSubTitle: label,
            NoSubTitle: $"Not {label}",
            Status: MarketStatus.Open,
            YesBidBps: yesBidBps,
            YesAskBps: yesAskBps,
            NoBidBps: noBid,
            NoAskBps: noAsk,
            LastPriceBps: yesAskBps,
            YesBidSizeFp: askSize,
            YesAskSizeFp: askSize,
            VolumeFp: 1_000m,
            Volume24hFp: 500m,
            OpenInterestFp: 2_000m,
            TopBookYesAskDepthCents: (long)(askSize * yesAskBps / 100m),
            Volume24hCents: 50_000,
            OpenInterestCents: 100_000,
            OpenTime: DateTimeOffset.UtcNow.AddDays(-5),
            CloseTime: DateTimeOffset.UtcNow.AddDays(14),
            ExpectedExpirationTime: DateTimeOffset.UtcNow.AddDays(14),
            EffectiveResolutionAt: DateTimeOffset.UtcNow.AddDays(14),
            CanCloseEarly: false,
            FeeTypeOverride: null,
            FeeMultiplierOverride: null,
            FeeWaiverExpirationTime: null,
            StrikeType: null,
            FloorStrike: null,
            CapStrike: null);
    }
}
