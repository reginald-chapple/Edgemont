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

namespace Edgemont.Architecture.Tests;

/// <summary>
/// Full end-to-end closed-loop journey verification across all 7 bounded contexts, both native C++23 engines,
/// and the Unified Workspace Home MVC + htmx 4 dashboard.
/// </summary>
public sealed class ClosedLoopEndToEndJourneyTests
{
    [Fact]
    public async Task ClosedLoopStrategyPlanPlaybookEarlySaleDeadlineSettlementBalancesToZeroAndUpdatesWorkspaceHome()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> factory = new();
        using HttpClient client = factory.CreateClient();

        using IServiceScope scope = factory.Services.CreateScope();
        IStrategiesModule strategies = scope.ServiceProvider.GetRequiredService<IStrategiesModule>();
        ILedgerModule ledger = scope.ServiceProvider.GetRequiredService<ILedgerModule>();
        IMarketEventsModule marketEvents = scope.ServiceProvider.GetRequiredService<IMarketEventsModule>();
        IPlanningModule planning = scope.ServiceProvider.GetRequiredService<IPlanningModule>();
        IPlaybooksModule playbooks = scope.ServiceProvider.GetRequiredService<IPlaybooksModule>();
        ISettlementsModule settlements = scope.ServiceProvider.GetRequiredService<ISettlementsModule>();
        IClock clock = scope.ServiceProvider.GetRequiredService<IClock>();

        // 1. Create Multi-Category Strategy ($1,000 starting capital, $250 Protected Reserve, $1,050 goal)
        DateOnly targetDate = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddDays(60);
        Result<StrategyDetailDto> createRes = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                Name: "Closed-Loop Sports & Macro",
                DomainNotes: "Full lifecycle verification",
                Categories: [DomainCategory.Sports, DomainCategory.Macroecon],
                Currency: Currency.Usd,
                StartingBudget: Money.UsdDollars(1000),
                TargetReserve: Money.UsdDollars(250),
                FinancialGoal: Money.UsdDollars(1050),
                MaxPerEvent: Money.UsdDollars(100),
                RiskPosture: RiskPosture.Moderate,
                TargetDate: targetDate),
            ct);
        Assert.True(createRes.IsSuccess, createRes.Error?.Message);
        StrategyId strategyId = createRes.Value.StrategyId;

        // 2. Verify Seeded Ledger & Protected Reserve
        Result<StrategyBalancesDto> initialBalances = await ledger.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(initialBalances.IsSuccess, initialBalances.Error?.Message);
        Assert.Equal(Money.UsdDollars(750), initialBalances.Value.AvailableCash);
        Assert.Equal(Money.UsdDollars(250), initialBalances.Value.ProtectedReserve);
        Assert.Equal(Money.UsdDollars(0), initialBalances.Value.LockedInTrades);
        Assert.Equal(Money.UsdDollars(1000), initialBalances.Value.TotalEquity);

        // 3. Sync Scoped Events
        Result<SyncForStrategyResultDto> syncRes = await marketEvents.SyncForStrategyAsync(strategyId, ct);
        Assert.True(syncRes.IsSuccess, syncRes.Error?.Message);
        Assert.True(syncRes.Value.EventsUpserted > 0);

        // 4. Generate & Approve Goal Plan
        Result<BuildGoalPlanResultDto> buildRes = await planning.BuildGoalPlanAsync(
            strategyId,
            PlanPosture.BalancedGoalPath,
            ct);
        Assert.True(buildRes.IsSuccess, buildRes.Error?.Message);
        Assert.NotNull(buildRes.Value.DraftPlan);
        Assert.Equal(PlanStatus.DraftRecommendation, buildRes.Value.DraftPlan.Status);
        Assert.NotEmpty(buildRes.Value.DraftPlan.Picks);

        // Approval firewall: unapproved draft pick must be rejected before approval.
        PlanPickDto draftPick = buildRes.Value.DraftPlan.Picks[0];
        Result<PlanPickDto> blockedEntry = await planning.MarkPickEnteredAsync(draftPick.PickId, Money.UsdDollars(10), ct);
        Assert.True(blockedEntry.IsFailure);

        Result<StrategyPlanDto> approveRes = await planning.ApprovePlanAsync(
            buildRes.Value.DraftPlan.PlanId,
            PlanPosture.BalancedGoalPath,
            approvedById: 1,
            ct);
        Assert.True(approveRes.IsSuccess, approveRes.Error?.Message);
        Assert.Equal(PlanStatus.Active, approveRes.Value.Status);

        PlanPickDto activePick = approveRes.Value.Picks[0];

        // Verify Workspace Home surfaces the active Strategy & prioritized Playbook pick in Next Action Queue.
        using (HttpResponseMessage homeBeforeTrade = await client.GetAsync("/", ct))
        {
            Assert.Equal(HttpStatusCode.OK, homeBeforeTrade.StatusCode);
            string html = await homeBeforeTrade.Content.ReadAsStringAsync(ct);
            Assert.Contains("Closed-Loop Sports &amp; Macro", html, StringComparison.Ordinal);
            Assert.Contains("Open Playbook", html, StringComparison.Ordinal);
        }

        // 5. Run Playbook Inside Pick Envelope
        PlaybookSpecificationDto spec = playbooks.GetSpecification(activePick.ArchetypeSlug);
        Dictionary<string, double> inputs = spec.Fields.ToDictionary(f => f.Key, f => f.DefaultValue);
        Result<PlaybookForecastDto> forecastRes = await playbooks.RunPlaybookAsync(
            new RunPlaybookRequest(strategyId, activePick.PickId, inputs, FetchOrderBookForSlippage: true),
            ct);
        Assert.True(forecastRes.IsSuccess, forecastRes.Error?.Message);
        Assert.NotEmpty(forecastRes.Value.Options);

        // Choose a contract ticker & side from the Playbook options and confirm 4 contracts strictly inside envelope.
        PlaybookOptionAnalysisDto chosenOption = forecastRes.Value.Options[0];
        PositionSide chosenSide = chosenOption.ForecastProbability >= chosenOption.MarketImpliedProbability
            ? PositionSide.Yes
            : PositionSide.No;
        int contractsToOpen = Math.Max(2, Math.Min(4, (int)(activePick.RemainingEnvelope.AmountMinor / 100L)));

        // 6. Confirm Trade Opening Lot
        Result<ConfirmPlaybookTradeResultDto> confirmRes = await playbooks.ConfirmTradeAsync(
            new ConfirmPlaybookTradeRequest(
                StrategyId: strategyId,
                PlanPickId: activePick.PickId,
                OverrideTicker: chosenOption.MarketTicker,
                OverrideSide: chosenSide,
                OverrideContracts: contractsToOpen),
            ct);
        Assert.True(confirmRes.IsSuccess, confirmRes.Error?.Message);
        Assert.True(confirmRes.Value.TotalCost <= activePick.AllocatedEnvelope);
        LotId lotId = confirmRes.Value.LotId;

        Result<StrategyBalancesDto> afterOpenBalances = await ledger.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(afterOpenBalances.IsSuccess);
        Assert.Equal(Money.UsdDollars(250), afterOpenBalances.Value.ProtectedReserve);
        Assert.True(afterOpenBalances.Value.LockedInTrades.AmountMinor > 0);
        Assert.Equal(
            initialBalances.Value.AvailableCash.AmountMinor - confirmRes.Value.TotalCost.AmountMinor,
            afterOpenBalances.Value.AvailableCash.AmountMinor);

        // 7. Record Partial Early Sale (sell 1 contract at $0.75 with $0.02 fee)
        Result<RecordEarlySaleResultDto> earlySaleRes = await settlements.RecordEarlySaleAsync(
            new RecordEarlySaleRequest(
                StrategyId: strategyId,
                LotId: lotId,
                ContractsSold: 1,
                SalePricePerContract: Money.UsdCents(75),
                Fee: Money.UsdCents(2)),
            ct);
        Assert.True(earlySaleRes.IsSuccess, earlySaleRes.Error?.Message);
        Assert.Equal(contractsToOpen - 1, earlySaleRes.Value.UpdatedLot.ContractsRemaining);
        Assert.Equal(LotStatus.Open, earlySaleRes.Value.UpdatedLot.Status);

        // 8. Stage & Confirm Deadline Settlement for Remaining Contracts (winning outcome)
        Result<SettlementEventDto> stageRes = await settlements.StageDeadlineSettlementAsync(
            new StageDeadlineSettlementRequest(
                StrategyId: strategyId,
                LotId: lotId,
                ResolvedOutcome: chosenSide,
                SettlementFee: Money.UsdCents(0)),
            ct);
        Assert.True(stageRes.IsSuccess, stageRes.Error?.Message);
        Assert.Equal(SettlementStatus.Staged, stageRes.Value.Status);

        Result<ConfirmDeadlineSettlementResultDto> settleRes = await settlements.ConfirmDeadlineSettlementAsync(
            strategyId,
            lotId,
            ct);
        Assert.True(settleRes.IsSuccess, settleRes.Error?.Message);
        Assert.Equal(LotStatus.Closed, settleRes.Value.ClosedLot.Status);
        Assert.Equal(0, settleRes.Value.ClosedLot.ContractsRemaining);
        Assert.Equal(Money.UsdDollars(0), settleRes.Value.UpdatedBalances.LockedInTrades);
        Assert.Equal(Money.UsdDollars(250), settleRes.Value.UpdatedBalances.ProtectedReserve);
        Assert.NotNull(settleRes.Value.AccuracyScore);
        Assert.InRange(settleRes.Value.AccuracyScore.AccuracyScore, 0.0, 100.0);

        // 9. Verify Exact Ledger Cent Conservation & Trial Balance == 0
        StrategyBalancesDto finalBalances = settleRes.Value.UpdatedBalances;
        Assert.Equal(
            finalBalances.AvailableCash.AmountMinor + finalBalances.ProtectedReserve.AmountMinor + finalBalances.LockedInTrades.AmountMinor,
            finalBalances.TotalEquity.AmountMinor);
        Assert.Equal(
            finalBalances.TotalGains.AmountMinor - finalBalances.TotalLosses.AmountMinor - finalBalances.TotalFees.AmountMinor,
            finalBalances.NetRealizedPnL.AmountMinor);
        Assert.Equal(
            Money.UsdDollars(1000).AmountMinor + finalBalances.NetRealizedPnL.AmountMinor,
            finalBalances.TotalEquity.AmountMinor);

        // Verify double-entry accounting identity across all root accounts: Assets - Equity - Income + Expense == 0
        Result<IReadOnlyList<AccountTreeNodeDto>> treeRes = await ledger.GetAccountTreeAsync(strategyId, ct);
        Assert.True(treeRes.IsSuccess);
        long trialBalance = 0;
        foreach (AccountTreeNodeDto root in treeRes.Value.Where(a => a.ParentId is null))
        {
            trialBalance += root.Kind switch
            {
                AccountKind.Asset => root.RolledUpBalance.AmountMinor,
                AccountKind.Expense => root.RolledUpBalance.AmountMinor,
                AccountKind.Equity => -root.RolledUpBalance.AmountMinor,
                AccountKind.Income => -root.RolledUpBalance.AmountMinor,
                _ => 0,
            };
        }

        Assert.Equal(0L, trialBalance);

        // 10. Verify Goal Progress & Unified Workspace Home (Full + htmx 4 Partial Refresh)
        Result<StrategyDetailDto> refreshedStrategy = await strategies.GetStrategyAsync(strategyId, ct);
        Assert.True(refreshedStrategy.IsSuccess);
        Assert.Equal(finalBalances.TotalEquity, refreshedStrategy.Value.GoalProgress.CurrentEquity);

        using HttpRequestMessage hxHomeReq = new(HttpMethod.Get, "/");
        hxHomeReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage hxHomeRes = await client.SendAsync(hxHomeReq, ct);
        Assert.Equal(HttpStatusCode.OK, hxHomeRes.StatusCode);
        string partialHtml = await hxHomeRes.Content.ReadAsStringAsync(ct);
        Assert.Contains("id=\"workspace-dashboard\"", partialHtml, StringComparison.Ordinal);
        Assert.Contains("Skill vs. Dollar Results", partialHtml, StringComparison.Ordinal);
        Assert.Contains("1 scored", partialHtml, StringComparison.Ordinal);
    }
}
