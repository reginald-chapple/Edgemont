using System.Net;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Modules.Settlements.Tests;

public sealed class SettlementsAndTrackRecordTests
{
    private static readonly string[] ForbiddenUiTokens =
    [
        "CVaR",
        "MILP",
        "Sobol",
        "EVPI",
        "Kelly",
        "Npgsql",
        "PostgreSQL",
        "RustFS",
        "SearXNG",
        "Debit",
        "Credit",
    ];

    [Fact]
    public async Task MultiStepLotPermutationOpenPartialSalesAndDeadlineSettlementConservesExactCentsAndScoresTrackRecord()
    {
        await using WebApplicationFactory<Program> factory = new();
        using IServiceScope scope = factory.Services.CreateScope();

        IStrategiesModule strategies = scope.ServiceProvider.GetRequiredService<IStrategiesModule>();
        IMarketEventsModule marketEvents = scope.ServiceProvider.GetRequiredService<IMarketEventsModule>();
        IPlanningModule planning = scope.ServiceProvider.GetRequiredService<IPlanningModule>();
        IPlaybooksModule playbooks = scope.ServiceProvider.GetRequiredService<IPlaybooksModule>();
        ILedgerModule ledger = scope.ServiceProvider.GetRequiredService<ILedgerModule>();
        ISettlementsModule settlements = scope.ServiceProvider.GetRequiredService<ISettlementsModule>();

        CancellationToken ct = TestContext.Current.CancellationToken;

        // Create Strategy with $1,000 starting budget, $400 reserve, $1,004 goal so winning settlement triggers Goal Reached!
        Result<StrategyDetailDto> stratRes = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                Name: "Closed-Loop Settlement Strategy",
                DomainNotes: "Testing Slice 4C lot accounting and Goal Reached",
                Categories: [DomainCategory.Sports, DomainCategory.Macroecon, DomainCategory.Assets],
                Currency: Currency.Usd,
                StartingBudget: new Money(100_000, Currency.Usd),
                TargetReserve: new Money(40_000, Currency.Usd),
                FinancialGoal: new Money(100_400, Currency.Usd),
                MaxPerEvent: new Money(15_000, Currency.Usd),
                RiskPosture: RiskPosture.Moderate,
                TargetDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(60))),
            ct);
        Assert.True(stratRes.IsSuccess, stratRes.Error?.Message);
        StrategyId strategyId = stratRes.Value.StrategyId;

        Assert.True((await marketEvents.SyncForStrategyAsync(strategyId, ct)).IsSuccess);
        Result<BuildGoalPlanResultDto> buildRes = await planning.BuildGoalPlanAsync(strategyId, PlanPosture.BalancedGoalPath, ct);
        Assert.True(buildRes.IsSuccess && buildRes.Value.DraftPlan is not null);
        Result<StrategyPlanDto> approveRes = await planning.ApprovePlanAsync(
            buildRes.Value.DraftPlan.PlanId,
            PlanPosture.BalancedGoalPath,
            approvedById: 1,
            ct);
        Assert.True(approveRes.IsSuccess);
        PlanPickDto pick = approveRes.Value.Picks[0];

        // 1. Run Playbook & open 10 YES contracts
        Result<PlaybookForecastDto> fcRes = await playbooks.RunPlaybookAsync(
            new RunPlaybookRequest(strategyId, pick.PickId, new Dictionary<string, double>(StringComparer.Ordinal)),
            ct);
        Assert.True(fcRes.IsSuccess);
        PlaybookOptionAnalysisDto opt = fcRes.Value.Options[0];

        Result<ConfirmPlaybookTradeResultDto> openRes = await playbooks.ConfirmTradeAsync(
            new ConfirmPlaybookTradeRequest(strategyId, pick.PickId, opt.MarketTicker, PositionSide.Yes, 10),
            ct);
        Assert.True(openRes.IsSuccess, openRes.Error?.Message);
        LotId lotId = openRes.Value.LotId;

        // 2. Partial early sale #1: sell 3 contracts at $0.85 with $0.05 fee
        Result<RecordEarlySaleResultDto> sale1 = await settlements.RecordEarlySaleAsync(
            new RecordEarlySaleRequest(
                strategyId,
                lotId,
                ContractsSold: 3,
                SalePricePerContract: new Money(85, Currency.Usd),
                Fee: new Money(5, Currency.Usd)),
            ct);
        Assert.True(sale1.IsSuccess, sale1.Error?.Message);
        Assert.Equal(7L, sale1.Value.UpdatedLot.ContractsRemaining);

        // 3. Partial early sale #2: sell 2 contracts at $0.88 with $0.04 fee
        Result<RecordEarlySaleResultDto> sale2 = await settlements.RecordEarlySaleAsync(
            new RecordEarlySaleRequest(
                strategyId,
                lotId,
                ContractsSold: 2,
                SalePricePerContract: new Money(88, Currency.Usd),
                Fee: new Money(4, Currency.Usd)),
            ct);
        Assert.True(sale2.IsSuccess, sale2.Error?.Message);
        Assert.Equal(5L, sale2.Value.UpdatedLot.ContractsRemaining);

        // 4. Stage & Confirm deadline settlement on remaining 5 contracts resolving YES ($1.00/contract)
        Result<SettlementEventDto> staged = await settlements.StageDeadlineSettlementAsync(
            new StageDeadlineSettlementRequest(strategyId, lotId, PositionSide.Yes, Money.Zero(Currency.Usd)),
            ct);
        Assert.True(staged.IsSuccess, staged.Error?.Message);
        Assert.Equal(SettlementStatus.Staged, staged.Value.Status);

        Result<ConfirmDeadlineSettlementResultDto> confirmed = await settlements.ConfirmDeadlineSettlementAsync(
            strategyId,
            lotId,
            ct);
        Assert.True(confirmed.IsSuccess, confirmed.Error?.Message);
        Assert.Equal(LotStatus.Closed, confirmed.Value.ClosedLot.Status);
        Assert.Equal(0L, confirmed.Value.ClosedLot.ContractsRemaining);
        Assert.Equal(0L, confirmed.Value.ClosedLot.RemainingCostBasis.AmountMinor);
        Assert.NotNull(confirmed.Value.AccuracyScore);
        Assert.InRange(confirmed.Value.AccuracyScore.AccuracyScore, 0.0, 100.0);

        // 5. Verify exact accounting conservation:
        //    TotalEquity == StartingBudget + NetRealizedPnL
        //    LockedInTrades == 0, ProtectedReserve == 40_000
        StrategyBalancesDto finalBal = confirmed.Value.UpdatedBalances;
        Assert.Equal(0L, finalBal.LockedInTrades.AmountMinor);
        Assert.Equal(40_000L, finalBal.ProtectedReserve.AmountMinor);
        Assert.Equal(
            100_000L + finalBal.NetRealizedPnL.AmountMinor,
            finalBal.TotalEquity.AmountMinor);
        Assert.Equal(
            finalBal.TotalGains.AmountMinor - finalBal.TotalLosses.AmountMinor - finalBal.TotalFees.AmountMinor,
            finalBal.NetRealizedPnL.AmountMinor);

        // 6. Verify closed-loop Goal Reached transition if equity >= goal
        if (finalBal.TotalEquity.AmountMinor >= 100_400L)
        {
            Assert.True(confirmed.Value.StrategyGoalReached);
            Result<StrategyDetailDto> stratAfter = await strategies.GetStrategyAsync(strategyId, ct);
            Assert.Equal(StrategyStatus.GoalReached, stratAfter.Value.Status);
        }

        // 7. Verify Track Record summary and plain-English MVC pages
        Result<TrackRecordSummaryDto> trRes = await settlements.GetTrackRecordAsync(strategyId, ct);
        Assert.True(trRes.IsSuccess);
        Assert.Equal(1, trRes.Value.TotalScoredForecasts);

        using HttpClient client = factory.CreateClient();
        foreach (string path in new[] { $"/strategies/{strategyId}/trades", $"/strategies/{strategyId}/track-record" })
        {
            using HttpResponseMessage resp = await client.GetAsync(path, ct);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            string html = await resp.Content.ReadAsStringAsync(ct);
            foreach (string forbidden in ForbiddenUiTokens)
            {
                Assert.DoesNotContain(forbidden, html, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task ConcurrentStageAndConfirmSettlementRacesNeverDoubleCreditCash()
    {
        await using WebApplicationFactory<Program> factory = new();
        using IServiceScope scope = factory.Services.CreateScope();

        IStrategiesModule strategies = scope.ServiceProvider.GetRequiredService<IStrategiesModule>();
        ILedgerModule ledger = scope.ServiceProvider.GetRequiredService<ILedgerModule>();
        ISettlementsModule settlements = scope.ServiceProvider.GetRequiredService<ISettlementsModule>();

        CancellationToken ct = TestContext.Current.CancellationToken;

        Result<StrategyDetailDto> stratRes = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                Name: "Concurrency Race Strategy",
                DomainNotes: "Testing concurrent settlement idempotency",
                Categories: [DomainCategory.Sports],
                Currency: Currency.Usd,
                StartingBudget: new Money(50_000, Currency.Usd),
                TargetReserve: new Money(10_000, Currency.Usd),
                FinancialGoal: new Money(80_000, Currency.Usd),
                MaxPerEvent: new Money(10_000, Currency.Usd),
                RiskPosture: RiskPosture.Moderate,
                TargetDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30))),
            ct);
        StrategyId strategyId = stratRes.Value.StrategyId;

        // Open 10 YES contracts at 40c each ($4.00 principal, $0.00 fee)
        Result<PositionLotDto> lotRes = await ledger.RecordTradeOpenAsync(
            new RecordTradeOpenRequest(
                StrategyId: strategyId,
                MarketEventId: MarketEventId.New(),
                OptionTicker: "KX-RACE-1",
                Side: PositionSide.Yes,
                Contracts: 10,
                UnitCost: new Money(40, Currency.Usd),
                Fee: Money.Zero(Currency.Usd),
                Description: "Race test trade"),
            ct);
        Assert.True(lotRes.IsSuccess);
        LotId lotId = lotRes.Value.LotId;

        // Fire 12 concurrent StageDeadlineSettlementAsync calls with the same key
        Task<Result<SettlementEventDto>>[] stageTasks = Enumerable.Range(0, 12)
            .Select(_ => settlements.StageDeadlineSettlementAsync(
                new StageDeadlineSettlementRequest(strategyId, lotId, PositionSide.Yes, Money.Zero(Currency.Usd), "race-key-1"),
                ct))
            .ToArray();
        Result<SettlementEventDto>[] stageResults = await Task.WhenAll(stageTasks);

        Assert.All(stageResults, r => Assert.True(r.IsSuccess, r.Error?.Message));
        Guid canonicalSettlementId = stageResults[0].Value.SettlementEventId;
        Assert.All(stageResults, r => Assert.Equal(canonicalSettlementId, r.Value.SettlementEventId));

        // Fire 12 concurrent ConfirmDeadlineSettlementAsync calls
        Task<Result<ConfirmDeadlineSettlementResultDto>>[] confirmTasks = Enumerable.Range(0, 12)
            .Select(_ => settlements.ConfirmDeadlineSettlementAsync(strategyId, lotId, ct))
            .ToArray();
        Result<ConfirmDeadlineSettlementResultDto>[] confirmResults = await Task.WhenAll(confirmTasks);

        Assert.All(confirmResults, r => Assert.True(r.IsSuccess, r.Error?.Message));

        // Exact cent check: started with $500 ($400 cash, $100 reserve), spent $4, won $10 -> net +$6 -> AvailableCash MUST be exactly $406.00 (40_600 cents)
        Result<StrategyBalancesDto> finalBal = await ledger.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(finalBal.IsSuccess);
        Assert.Equal(40_600L, finalBal.Value.AvailableCash.AmountMinor);
        Assert.Equal(10_000L, finalBal.Value.ProtectedReserve.AmountMinor);
        Assert.Equal(0L, finalBal.Value.LockedInTrades.AmountMinor);
        Assert.Equal(50_600L, finalBal.Value.TotalEquity.AmountMinor);
    }
}
