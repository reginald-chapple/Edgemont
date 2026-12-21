using System.Net;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Research.Contracts;
using Edgemont.Modules.Settlements.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Persistence;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace Edgemont.Architecture.Tests;

/// <summary>
/// Full live PostgreSQL 19 integration test suite exercising automatic startup SQL migrations,
/// all 7 PostgreSQL repositories, both native C++23 engines, and every MVC/htmx 4 Host route.
/// </summary>
public sealed class PostgresEndToEndIntegrationTests
{
    private const string ConnectionEnvVar = "EDGEMONT_TEST_POSTGRES_CONNECTION";

    [Fact]
    public async Task LivePostgresStartupAutoMigrationFullClosedLoopJourneyAndAllHostRoutesSucceed()
    {
        string? connectionString = Environment.GetEnvironmentVariable(ConnectionEnvVar);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.Skip($"Set {ConnectionEnvVar} to run live PostgreSQL 19 integration tests.");
        }

        CancellationToken ct = TestContext.Current.CancellationToken;

        // 1. Boot ASP.NET Core Host against PostgreSQL 19 (auto-applies all 9 embedded SQL migrations on startup).
        await using WebApplicationFactory<Program> factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("ConnectionStrings:Edgemont", connectionString);
                builder.UseSetting("MarketEvents:EnableLiveVenues", "false");
            });

        using HttpClient client = factory.CreateClient();
        using IServiceScope scope = factory.Services.CreateScope();

        // Verify PostgreSQL NpgsqlDataSource is active and migrations are recorded + idempotent.
        NpgsqlDataSource? dataSource = scope.ServiceProvider.GetService<NpgsqlDataSource>();
        Assert.NotNull(dataSource);
        SqlMigrationRunner runner = new(dataSource);
        Assert.Equal(0, await runner.MigrateAsync(ct));

        IStrategiesModule strategies = scope.ServiceProvider.GetRequiredService<IStrategiesModule>();
        ILedgerModule ledger = scope.ServiceProvider.GetRequiredService<ILedgerModule>();
        IMarketEventsModule marketEvents = scope.ServiceProvider.GetRequiredService<IMarketEventsModule>();
        IPlanningModule planning = scope.ServiceProvider.GetRequiredService<IPlanningModule>();
        IPlaybooksModule playbooks = scope.ServiceProvider.GetRequiredService<IPlaybooksModule>();
        IResearchModule research = scope.ServiceProvider.GetRequiredService<IResearchModule>();
        ISettlementsModule settlements = scope.ServiceProvider.GetRequiredService<ISettlementsModule>();
        IClock clock = scope.ServiceProvider.GetRequiredService<IClock>();

        // 2. Create, update, pause, and resume a Strategy in PostgreSQL.
        DateOnly targetDate = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddDays(60);
        Result<StrategyDetailDto> createRes = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                Name: $"PG19 Full Test {Guid.NewGuid():N}",
                DomainNotes: "Live PostgreSQL 19 end-to-end verification",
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

        Result<StrategyDetailDto> updateRes = await strategies.UpdateStrategySettingsAsync(
            new UpdateStrategySettingsRequest(
                StrategyId: strategyId,
                Name: createRes.Value.Name,
                DomainNotes: "Updated notes in PostgreSQL",
                Categories: [DomainCategory.Sports, DomainCategory.Macroecon, DomainCategory.Assets],
                TargetReserve: Money.UsdDollars(250),
                FinancialGoal: Money.UsdDollars(1050),
                MaxPerEvent: Money.UsdDollars(100),
                RiskPosture: RiskPosture.Moderate,
                TargetDate: targetDate),
            ct);
        Assert.True(updateRes.IsSuccess, updateRes.Error?.Message);
        Assert.Equal(3, updateRes.Value.Categories.Count);

        Result<StrategyDetailDto> pauseRes = await strategies.SetStatusAsync(
            new ChangeStrategyStatusRequest(strategyId, StrategyStatus.Paused),
            ct);
        Assert.True(pauseRes.IsSuccess, pauseRes.Error?.Message);
        Assert.Equal(StrategyStatus.Paused, pauseRes.Value.Status);

        Result<StrategyDetailDto> resumeRes = await strategies.SetStatusAsync(
            new ChangeStrategyStatusRequest(strategyId, StrategyStatus.Active),
            ct);
        Assert.True(resumeRes.IsSuccess, resumeRes.Error?.Message);
        Assert.Equal(StrategyStatus.Active, resumeRes.Value.Status);

        // 3. Verify Seeded Ledger, Register Rows, Sub-Account Creation, and Capital Transfer in PostgreSQL.
        Result<StrategyBalancesDto> initialBalances = await ledger.GetStrategyBalancesAsync(strategyId, ct);
        Assert.True(initialBalances.IsSuccess, initialBalances.Error?.Message);
        Assert.Equal(Money.UsdDollars(750), initialBalances.Value.AvailableCash);
        Assert.Equal(Money.UsdDollars(250), initialBalances.Value.ProtectedReserve);
        Assert.Equal(Money.UsdDollars(0), initialBalances.Value.LockedInTrades);
        Assert.Equal(Money.UsdDollars(1000), initialBalances.Value.TotalEquity);

        Result<IReadOnlyList<LedgerRegisterRowDto>> registerRes = await ledger.GetRegisterRowsAsync(strategyId, 50, ct);
        Assert.True(registerRes.IsSuccess, registerRes.Error?.Message);
        Assert.NotEmpty(registerRes.Value);

        Result<IReadOnlyList<AccountTreeNodeDto>> initialTree = await ledger.GetAccountTreeAsync(strategyId, ct);
        Assert.True(initialTree.IsSuccess, initialTree.Error?.Message);
        AccountTreeNodeDto availableCashAcct = initialTree.Value.First(a => a.SystemRole == SystemAccountRole.AvailableCash);

        Result<AccountTreeNodeDto> subAcctRes = await ledger.CreateSubAccountAsync(
            new CreateSubAccountRequest(strategyId, availableCashAcct.AccountId, "1199", "Brokerage Sweep", "Sub-account test"),
            ct);
        Assert.True(subAcctRes.IsSuccess, subAcctRes.Error?.Message);

        Result<TransactionId> depositRes = await ledger.RecordCapitalTransferAsync(
            new CapitalTransferRequest(strategyId, CapitalTransferKind.DepositToAvailableCash, Money.UsdDollars(50), "Top-up test"),
            ct);
        Assert.True(depositRes.IsSuccess, depositRes.Error?.Message);

        Result<TransactionId> withdrawRes = await ledger.RecordCapitalTransferAsync(
            new CapitalTransferRequest(strategyId, CapitalTransferKind.WithdrawFromAvailableCash, Money.UsdDollars(50), "Withdraw test"),
            ct);
        Assert.True(withdrawRes.IsSuccess, withdrawRes.Error?.Message);

        Result<string> exportRes = await ledger.ExportStatementArchiveAsync(strategyId, ct);
        Assert.True(exportRes.IsSuccess, exportRes.Error?.Message);

        // 4. Sync Scoped Market Events + test filtered/FTS queries + manual archetype override & clear.
        Result<SyncForStrategyResultDto> syncRes = await marketEvents.SyncForStrategyAsync(strategyId, ct);
        Assert.True(syncRes.IsSuccess, syncRes.Error?.Message);
        Assert.True(syncRes.Value.EventsUpserted > 0);

        Result<IReadOnlyList<MarketEventDto>> filteredEvents = await marketEvents.ListScopedEventsAsync(
            new ScopedEventsQuery(strategyId, SearchQuery: "win OR rate OR CPI", StatusFilter: MarketStatus.Open, IncludePastDeadline: true, Limit: 25),
            ct);
        Assert.True(filteredEvents.IsSuccess, filteredEvents.Error?.Message);

        Result<IReadOnlyList<MarketEventDto>> allStatusEvents = await marketEvents.ListScopedEventsAsync(
            new ScopedEventsQuery(strategyId, SearchQuery: null, StatusFilter: null, IncludePastDeadline: true, Limit: 25),
            ct);
        Assert.True(allStatusEvents.IsSuccess, allStatusEvents.Error?.Message);
        Assert.NotEmpty(allStatusEvents.Value);

        MarketEventDto sampleEvent = allStatusEvents.Value[0];
        Result<MarketEventDto> setOverrideRes = await marketEvents.SetManualArchetypeOverrideAsync(
            sampleEvent.Id,
            sampleEvent.MatchedArchetype,
            ct);
        Assert.True(setOverrideRes.IsSuccess, setOverrideRes.Error?.Message);

        Result<MarketEventDto> clearOverrideRes = await marketEvents.SetManualArchetypeOverrideAsync(
            sampleEvent.Id,
            null,
            ct);
        Assert.True(clearOverrideRes.IsSuccess, clearOverrideRes.Error?.Message);
        Assert.Null(clearOverrideRes.Value.ManualArchetypeOverride);

        // 5. Generate & Approve Goal Plan in PostgreSQL.
        Result<BuildGoalPlanResultDto> buildRes = await planning.BuildGoalPlanAsync(
            strategyId,
            PlanPosture.BalancedGoalPath,
            ct);
        Assert.True(buildRes.IsSuccess, buildRes.Error?.Message);
        Assert.NotNull(buildRes.Value.DraftPlan);
        Assert.Equal(PlanStatus.DraftRecommendation, buildRes.Value.DraftPlan.Status);
        Assert.NotEmpty(buildRes.Value.DraftPlan.Picks);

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

        // 6. Exercise Research Module against PostgreSQL (insert + conflict-update upsert + attachments).
        Result<ResearchBriefDto> lookupRes1 = await research.LookUpCurrentDataAsync(
            new SearchResearchRequest(strategyId, activePick.MarketEventId, "overview", null),
            ct);
        Assert.True(lookupRes1.IsSuccess, lookupRes1.Error?.Message);

        Result<ResearchBriefDto> lookupRes2 = await research.LookUpCurrentDataAsync(
            new SearchResearchRequest(strategyId, activePick.MarketEventId, "overview", "refined query"),
            ct);
        Assert.True(lookupRes2.IsSuccess, lookupRes2.Error?.Message);

        Result<IReadOnlyList<ResearchBriefDto>> briefsRes = await research.ListBriefsForEventAsync(activePick.MarketEventId, ct);
        Assert.True(briefsRes.IsSuccess, briefsRes.Error?.Message);
        Assert.NotEmpty(briefsRes.Value);

        Result<AutoFillResultDto> autoFillRes = await research.AutoFillLatestNumbersAsync(strategyId, activePick.MarketEventId, ct);
        Assert.True(autoFillRes.IsSuccess, autoFillRes.Error?.Message);

        Result<ResearchAttachmentDto> importRes = await research.ImportNotesOrFileAsync(
            new ImportNotesOrFileRequest(
                StrategyId: strategyId,
                MarketEventId: activePick.MarketEventId,
                PlanPickId: activePick.PickId,
                FileName: "notes.txt",
                ContentType: "text/plain",
                FileBytes: ReadOnlyMemory<byte>.Empty,
                PastedNotes: "home_rating: 1620\naway_rating: 1540"),
            ct);
        Assert.True(importRes.IsSuccess, importRes.Error?.Message);

        Result<IReadOnlyList<ResearchAttachmentDto>> attachmentsRes = await research.ListAttachmentsForPickAsync(activePick.PickId, ct);
        Assert.True(attachmentsRes.IsSuccess, attachmentsRes.Error?.Message);
        Assert.NotEmpty(attachmentsRes.Value);

        Result<byte[]> archivedBytes = await research.ReadArchivedAttachmentAsync(importRes.Value.AttachmentId, ct);
        Assert.True(archivedBytes.IsSuccess, archivedBytes.Error?.Message);
        Assert.NotEmpty(archivedBytes.Value);

        // 7. Run Playbook, read back forecast queries, confirm trade, and test SkipAndRebalance if >= 2 picks.
        PlaybookSpecificationDto spec = playbooks.GetSpecification(activePick.ArchetypeSlug);
        Dictionary<string, double> inputs = spec.Fields.ToDictionary(f => f.Key, f => f.DefaultValue);
        Result<PlaybookForecastDto> forecastRes = await playbooks.RunPlaybookAsync(
            new RunPlaybookRequest(strategyId, activePick.PickId, inputs, FetchOrderBookForSlippage: true),
            ct);
        Assert.True(forecastRes.IsSuccess, forecastRes.Error?.Message);
        Assert.NotEmpty(forecastRes.Value.Options);

        Result<PlaybookForecastDto?> byPickRes = await playbooks.GetForecastForPickAsync(activePick.PickId, ct);
        Assert.True(byPickRes.IsSuccess, byPickRes.Error?.Message);
        Assert.NotNull(byPickRes.Value);

        Result<IReadOnlyList<PlaybookForecastDto>> allForecastsRes = await playbooks.ListForecastsForStrategyAsync(strategyId, ct);
        Assert.True(allForecastsRes.IsSuccess, allForecastsRes.Error?.Message);
        Assert.NotEmpty(allForecastsRes.Value);

        PlaybookOptionAnalysisDto chosenOption = forecastRes.Value.Options[0];
        PositionSide chosenSide = chosenOption.ForecastProbability >= chosenOption.MarketImpliedProbability
            ? PositionSide.Yes
            : PositionSide.No;
        int contractsToOpen = Math.Max(2, Math.Min(4, (int)(activePick.RemainingEnvelope.AmountMinor / 100L)));

        Result<ConfirmPlaybookTradeResultDto> confirmRes = await playbooks.ConfirmTradeAsync(
            new ConfirmPlaybookTradeRequest(
                StrategyId: strategyId,
                PlanPickId: activePick.PickId,
                OverrideTicker: chosenOption.MarketTicker,
                OverrideSide: chosenSide,
                OverrideContracts: contractsToOpen),
            ct);
        Assert.True(confirmRes.IsSuccess, confirmRes.Error?.Message);
        LotId lotId = confirmRes.Value.LotId;

        if (approveRes.Value.Picks.Count >= 2)
        {
            PlanPickDto secondPick = approveRes.Value.Picks[1];
            PlaybookSpecificationDto secondSpec = playbooks.GetSpecification(secondPick.ArchetypeSlug);
            Dictionary<string, double> secondInputs = secondSpec.Fields.ToDictionary(f => f.Key, f => f.DefaultValue);
            Result<PlaybookForecastDto> secondForecast = await playbooks.RunPlaybookAsync(
                new RunPlaybookRequest(strategyId, secondPick.PickId, secondInputs, FetchOrderBookForSlippage: false),
                ct);
            Assert.True(secondForecast.IsSuccess, secondForecast.Error?.Message);

            Result<PlaybookForecastDto> skipRes = await playbooks.SkipAndRebalanceAsync(strategyId, secondPick.PickId, ct);
            Assert.True(skipRes.IsSuccess, skipRes.Error?.Message);
        }

        // 8. Partial Early Sale + Stage & Confirm Deadline Settlement in PostgreSQL.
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

        Result<SettlementEventDto> stageRes = await settlements.StageDeadlineSettlementAsync(
            new StageDeadlineSettlementRequest(
                StrategyId: strategyId,
                LotId: lotId,
                ResolvedOutcome: chosenSide,
                SettlementFee: Money.UsdCents(0)),
            ct);
        Assert.True(stageRes.IsSuccess, stageRes.Error?.Message);

        Result<ConfirmDeadlineSettlementResultDto> settleRes = await settlements.ConfirmDeadlineSettlementAsync(
            strategyId,
            lotId,
            ct);
        Assert.True(settleRes.IsSuccess, settleRes.Error?.Message);
        Assert.Equal(LotStatus.Closed, settleRes.Value.ClosedLot.Status);
        Assert.Equal(Money.UsdDollars(0), settleRes.Value.UpdatedBalances.LockedInTrades);
        Assert.Equal(Money.UsdDollars(250), settleRes.Value.UpdatedBalances.ProtectedReserve);

        Result<IReadOnlyList<SettlementEventDto>> settlementList = await settlements.ListSettlementsForStrategyAsync(strategyId, ct);
        Assert.True(settlementList.IsSuccess, settlementList.Error?.Message);
        Assert.Single(settlementList.Value);

        Result<TrackRecordSummaryDto> trackRecord = await settlements.GetTrackRecordAsync(strategyId, ct);
        Assert.True(trackRecord.IsSuccess, trackRecord.Error?.Message);
        Assert.Equal(1, trackRecord.Value.TotalScoredForecasts);

        // 9. Verify Double-Entry Trial Balance == 0 via PostgreSQL Recursive CTE Rollup.
        Result<IReadOnlyList<AccountTreeNodeDto>> treeRes = await ledger.GetAccountTreeAsync(strategyId, ct);
        Assert.True(treeRes.IsSuccess, treeRes.Error?.Message);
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

        // 10. Sweep every Host GET route (full + htmx partial) backed by live PostgreSQL 19.
        string[] routes =
        [
            "/",
            "/health",
            "/plans",
            "/events",
            "/track-record",
            "/ledger",
            "/strategies",
            "/strategies/new",
            $"/strategies/{strategyId}",
            $"/strategies/{strategyId}/plan",
            $"/strategies/{strategyId}/events",
            $"/strategies/{strategyId}/ledger",
            $"/strategies/{strategyId}/trades",
            $"/strategies/{strategyId}/track-record",
            $"/strategies/{strategyId}/picks/{activePick.PickId}/playbook",
            $"/strategies/{strategyId}/picks/{activePick.PickId}/research",
        ];

        foreach (string route in routes)
        {
            using HttpResponseMessage response = await client.GetAsync(route, ct);
            Assert.True(
                response.StatusCode == HttpStatusCode.OK,
                $"GET {route} returned {(int)response.StatusCode} ({response.StatusCode}).");
        }

        using HttpRequestMessage hxHomeReq = new(HttpMethod.Get, "/");
        hxHomeReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage hxHomeRes = await client.SendAsync(hxHomeReq, ct);
        Assert.Equal(HttpStatusCode.OK, hxHomeRes.StatusCode);
    }
}
