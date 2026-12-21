using System.Net;
using System.Text.RegularExpressions;
using Edgemont.Modules.Ledger.Application;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.Strategies.Application;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Modules.Strategies.Domain;
using Edgemont.Modules.Strategies.Persistence;
using Edgemont.Persistence;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Modules.Strategies.Tests;

public sealed partial class StrategiesModuleTests
{
    private static readonly string[] ForbiddenUiTokens =
    [
        "Debit",
        "Credit",
        "PostgreSQL",
        "Npgsql",
        "RustFS",
        "SearXNG",
        "CVaR",
        "MILP",
        "Sobol",
        "EVPI",
        "Kelly",
    ];

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AntiforgeryTokenRegex();

    private static string ExtractAntiforgeryToken(string html)
    {
        Match match = AntiforgeryTokenRegex().Match(html);
        Assert.True(match.Success, "Expected antiforgery hidden input in rendered HTML.");
        return match.Groups[1].Value;
    }

    [Fact]
    public void StrategyDomainEnforcesGuardrailBoundsAndDeduplicatesCategories()
    {
        DateTimeOffset now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        DateOnly future = new(2027, 3, 20);

        // Reserve >= starting budget rejected
        Result<Strategy> badReserve = Strategy.Create(
            new CreateStrategyRequest("Bad Reserve", "", [DomainCategory.Sports], Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(100), Money.UsdDollars(200), Money.UsdDollars(20), RiskPosture.Moderate, future),
            now);
        Assert.True(badReserve.IsFailure);
        Assert.Equal("strategy.reserve_exceeds_budget", badReserve.Error!.Code);

        // Goal <= starting budget rejected
        Result<Strategy> badGoal = Strategy.Create(
            new CreateStrategyRequest("Bad Goal", "", [DomainCategory.Sports], Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(20), Money.UsdDollars(100), Money.UsdDollars(20), RiskPosture.Moderate, future),
            now);
        Assert.True(badGoal.IsFailure);
        Assert.Equal("strategy.invalid_goal", badGoal.Error!.Code);

        // MaxPerEvent < $1.00 rejected
        Result<Strategy> badMax = Strategy.Create(
            new CreateStrategyRequest("Bad Max", "", [DomainCategory.Sports], Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(20), Money.UsdDollars(200), Money.UsdCents(99), RiskPosture.Moderate, future),
            now);
        Assert.True(badMax.IsFailure);
        Assert.Equal("strategy.invalid_max_per_event", badMax.Error!.Code);

        // Empty categories rejected
        Result<Strategy> emptyCats = Strategy.Create(
            new CreateStrategyRequest("No Cats", "", [], Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(20), Money.UsdDollars(200), Money.UsdDollars(20), RiskPosture.Moderate, future),
            now);
        Assert.True(emptyCats.IsFailure);
        Assert.Equal("strategy.empty_categories", emptyCats.Error!.Code);

        // Past target date rejected
        Result<Strategy> pastDate = Strategy.Create(
            new CreateStrategyRequest("Past", "", [DomainCategory.Weather], Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(20), Money.UsdDollars(200), Money.UsdDollars(20), RiskPosture.Moderate, new DateOnly(2026, 12, 19)),
            now);
        Assert.True(pastDate.IsFailure);
        Assert.Equal("strategy.past_target_date", pastDate.Error!.Code);

        // Valid creation deduplicates and orders categories canonically
        Result<Strategy> valid = Strategy.Create(
            new CreateStrategyRequest("Macro + Sports", "Core thesis", [DomainCategory.Weather, DomainCategory.Sports, DomainCategory.Weather], Currency.Usd, Money.UsdDollars(100), Money.UsdDollars(25), Money.UsdDollars(200), Money.UsdDollars(25), RiskPosture.Conservative, future),
            now);
        Assert.True(valid.IsSuccess);
        Assert.Equal([DomainCategory.Sports, DomainCategory.Weather], valid.Value.Categories);
    }

    [Fact]
    public async Task CreateStrategyProvisionsLedgerAndReserveEditsTransferExplicitly()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FixedClock clock = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        using LedgerModuleService ledger = new(new InMemoryArtifactObjectStore(), clock);
        InMemoryStrategyRepository repo = new();
        StrategiesModuleService strategies = new(repo, ledger, clock);

        // 1. Create Strategy ($100 starting, $25 reserve, $200 goal) -> Ledger provisioned with $75 cash & $25 reserve.
        Result<StrategyDetailDto> created = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                "Q1 Macro",
                "Focus on CPI and rate decisions",
                [DomainCategory.Macroecon, DomainCategory.Assets],
                Currency.Usd,
                Money.UsdDollars(100),
                Money.UsdDollars(25),
                Money.UsdDollars(200),
                Money.UsdDollars(25),
                RiskPosture.Moderate,
                new DateOnly(2027, 3, 20)),
            ct);
        Assert.True(created.IsSuccess);
        Assert.Equal(7500L, created.Value.Balances.AvailableCash.AmountMinor);
        Assert.Equal(2500L, created.Value.Balances.ProtectedReserve.AmountMinor);
        Assert.Equal(10000L, created.Value.GoalProgress.RemainingToGoal.AmountMinor);
        Assert.Equal(0, created.Value.GoalProgress.ProgressPercent);

        // 2. Increase TargetReserve from $25 to $45 -> transfers $20 from Available Cash ($55) to Protected Reserve ($45).
        Result<StrategyDetailDto> raised = await strategies.UpdateStrategySettingsAsync(
            new UpdateStrategySettingsRequest(
                created.Value.StrategyId,
                "Q1 Macro Updated",
                "Updated notes",
                [DomainCategory.Macroecon, DomainCategory.Assets, DomainCategory.Elections],
                Money.UsdDollars(45),
                Money.UsdDollars(200),
                Money.UsdDollars(30),
                RiskPosture.Conservative,
                new DateOnly(2027, 4, 1)),
            ct);
        Assert.True(raised.IsSuccess);
        Assert.Equal(5500L, raised.Value.Balances.AvailableCash.AmountMinor);
        Assert.Equal(4500L, raised.Value.Balances.ProtectedReserve.AmountMinor);
        Assert.Equal(4500L, raised.Value.TargetReserve.AmountMinor);

        // 3. Attempting to raise TargetReserve to $120 (needs $75 from $55 Available Cash) must fail and keep reserve at $45!
        Result<StrategyDetailDto> overReserve = await strategies.UpdateStrategySettingsAsync(
            new UpdateStrategySettingsRequest(
                created.Value.StrategyId,
                "Q1 Macro Updated",
                "Updated notes",
                [DomainCategory.Macroecon],
                Money.UsdDollars(120),
                Money.UsdDollars(200),
                Money.UsdDollars(30),
                RiskPosture.Conservative,
                new DateOnly(2027, 4, 1)),
            ct);
        Assert.True(overReserve.IsFailure);
        Assert.Equal("ledger.insufficient_cash", overReserve.Error!.Code);

        Result<StrategyDetailDto> afterFailed = await strategies.GetStrategyAsync(created.Value.StrategyId, ct);
        Assert.True(afterFailed.IsSuccess);
        Assert.Equal(4500L, afterFailed.Value.TargetReserve.AmountMinor);
        Assert.Equal(4500L, afterFailed.Value.Balances.ProtectedReserve.AmountMinor);

        // 4. Lower TargetReserve from $45 to $15 -> releases $30 back into Available Cash ($85).
        Result<StrategyDetailDto> lowered = await strategies.UpdateStrategySettingsAsync(
            new UpdateStrategySettingsRequest(
                created.Value.StrategyId,
                "Q1 Macro Updated",
                "Updated notes",
                [DomainCategory.Macroecon],
                Money.UsdDollars(15),
                Money.UsdDollars(200),
                Money.UsdDollars(30),
                RiskPosture.Aggressive,
                new DateOnly(2027, 4, 1)),
            ct);
        Assert.True(lowered.IsSuccess);
        Assert.Equal(8500L, lowered.Value.Balances.AvailableCash.AmountMinor);
        Assert.Equal(1500L, lowered.Value.Balances.ProtectedReserve.AmountMinor);

        // 5. MarkGoalReached fails before equity meets $200, then succeeds after depositing $100.
        Result<StrategyDetailDto> prematureGoal = await strategies.MarkGoalReachedAsync(created.Value.StrategyId, ct);
        Assert.True(prematureGoal.IsFailure);
        Assert.Equal("strategy.goal_not_met", prematureGoal.Error!.Code);

        Assert.True((await ledger.RecordCapitalTransferAsync(
            new CapitalTransferRequest(created.Value.StrategyId, CapitalTransferKind.DepositToAvailableCash, Money.UsdDollars(100), "Capital boost"),
            ct)).IsSuccess);

        Result<StrategyDetailDto> reached = await strategies.MarkGoalReachedAsync(created.Value.StrategyId, ct);
        Assert.True(reached.IsSuccess);
        Assert.Equal(StrategyStatus.GoalReached, reached.Value.Status);
        Assert.Equal(100, reached.Value.GoalProgress.ProgressPercent);
        Assert.True(reached.Value.GoalProgress.IsGoalReached);
    }

    [Fact]
    public void PostgresStrategyRepositoryEnforcesParameterizedLockAndCategoryAggregationSql()
    {
        Assert.Contains("FOR NO KEY UPDATE", PostgresStrategyRepository.LockStrategySql, StringComparison.Ordinal);
        Assert.Contains("ARRAY_AGG", PostgresStrategyRepository.SelectStrategyWithCategoriesSql, StringComparison.Ordinal);
        Assert.Contains("ARRAY_AGG", PostgresStrategyRepository.ListStrategiesWithCategoriesSql, StringComparison.Ordinal);

        foreach (RiskPosture posture in Enum.GetValues<RiskPosture>())
        {
            Assert.Equal(posture, PostgresStrategyRepository.ParseRiskPosture(PostgresStrategyRepository.ToSql(posture)));
        }

        foreach (StrategyStatus status in Enum.GetValues<StrategyStatus>())
        {
            Assert.Equal(status, PostgresStrategyRepository.ParseStrategyStatus(PostgresStrategyRepository.ToSql(status)));
        }
    }

    [Fact]
    public async Task StrategiesMvcEnforcesCsrfMassAssignmentXssEscapingAndLiveLedgerProvisioning()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> factory = new();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        // 1. GET /strategies/new renders plain English and supplies antiforgery token.
        using HttpResponseMessage newPageResp = await client.GetAsync("/strategies/new", ct);
        Assert.Equal(HttpStatusCode.OK, newPageResp.StatusCode);
        string newPageHtml = await newPageResp.Content.ReadAsStringAsync(ct);
        foreach (string token in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(token, newPageHtml, StringComparison.OrdinalIgnoreCase);
        }

        string csrfToken = ExtractAntiforgeryToken(newPageHtml);

        // 2. POST without CSRF token is rejected with 400 BadRequest.
        using FormUrlEncodedContent noCsrfForm = new([
            new("Name", "Forged"),
            new("Categories", "sports"),
            new("StartingBudgetCents", "10000"),
            new("TargetReserveCents", "2500"),
            new("FinancialGoalCents", "20000"),
            new("MaxPerEventCents", "2500"),
            new("RiskPosture", "1"),
            new("TargetDate", "2027-06-01"),
        ]);
        using HttpResponseMessage noCsrfResp = await client.PostAsync("/strategies/new", noCsrfForm, ct);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrfResp.StatusCode);

        // 3. Invalid business-logic POST (reserve >= budget) returns 422 UnprocessableEntity.
        using FormUrlEncodedContent badBudgetForm = new([
            new("__RequestVerificationToken", csrfToken),
            new("Name", "Bad Budget"),
            new("Categories", "sports"),
            new("StartingBudgetCents", "10000"),
            new("TargetReserveCents", "10000"),
            new("FinancialGoalCents", "20000"),
            new("MaxPerEventCents", "2500"),
            new("RiskPosture", "1"),
            new("TargetDate", "2027-06-01"),
        ]);
        using HttpResponseMessage badBudgetResp = await client.PostAsync("/strategies/new", badBudgetForm, ct);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badBudgetResp.StatusCode);

        // 4. Valid POST with XSS payload + mass-assignment tampering fields (Status=GoalReached, AvailableCash=9999999).
        using FormUrlEncodedContent createForm = new([
            new("__RequestVerificationToken", csrfToken),
            new("Name", "<script>alert(1)</script> Alpha"),
            new("DomainNotes", "<img src=x onerror=alert(2)>"),
            new("Categories", "sports"),
            new("Categories", "macroecon"),
            new("StartingBudgetCents", "10000"),
            new("TargetReserveCents", "2500"),
            new("FinancialGoalCents", "20000"),
            new("MaxPerEventCents", "2500"),
            new("RiskPosture", "1"),
            new("TargetDate", "2027-06-01"),
            new("Status", "2"),
            new("AvailableCash", "9999999"),
        ]);
        using HttpResponseMessage createResp = await client.PostAsync("/strategies/new", createForm, ct);
        Assert.Equal(HttpStatusCode.Redirect, createResp.StatusCode);
        Assert.NotNull(createResp.Headers.Location);

        // 5. Follow redirect to Strategy Command Center: verify XSS escaping, plain English, and untouched Status/Balances.
        string detailPath = createResp.Headers.Location!.ToString();
        using HttpResponseMessage detailResp = await client.GetAsync(detailPath, ct);
        Assert.Equal(HttpStatusCode.OK, detailResp.StatusCode);
        string detailHtml = await detailResp.Content.ReadAsStringAsync(ct);
        Assert.DoesNotContain("<script>alert(1)</script>", detailHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", detailHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=x onerror=alert(2)>", detailHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$75.00", detailHtml, StringComparison.Ordinal);
        Assert.Contains("$25.00", detailHtml, StringComparison.Ordinal);
        Assert.Contains("Active", detailHtml, StringComparison.Ordinal);
        foreach (string token in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(token, detailHtml, StringComparison.OrdinalIgnoreCase);
        }

        // 6. Verify paired live Ledger page is provisioned and accessible!
        using HttpResponseMessage ledgerResp = await client.GetAsync($"{detailPath}/ledger", ct);
        Assert.Equal(HttpStatusCode.OK, ledgerResp.StatusCode);
        string ledgerHtml = await ledgerResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("$75.00", ledgerHtml, StringComparison.Ordinal);
        Assert.Contains("$25.00", ledgerHtml, StringComparison.Ordinal);

        // 7. htmx settings POST with tampered StartingBudgetCents & Status ignores immutable fields and updates reserve cleanly.
        using HttpResponseMessage settingsTabResp = await client.GetAsync($"{detailPath}?tab=settings", ct);
        Assert.Equal(HttpStatusCode.OK, settingsTabResp.StatusCode);
        string settingsToken = ExtractAntiforgeryToken(await settingsTabResp.Content.ReadAsStringAsync(ct));

        using HttpRequestMessage updateReq = new(HttpMethod.Post, $"{detailPath}/settings")
        {
            Content = new FormUrlEncodedContent([
                new("__RequestVerificationToken", settingsToken),
                new("Name", "Clean Strategy Name"),
                new("DomainNotes", "Updated thesis"),
                new("Categories", "macroecon"),
                new("TargetReserveCents", "3500"),
                new("FinancialGoalCents", "25000"),
                new("MaxPerEventCents", "3000"),
                new("RiskPosture", "0"),
                new("TargetDate", "2027-07-01"),
                new("StartingBudgetCents", "99999999"),
                new("Status", "2"),
            ]),
        };
        updateReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage updateResp = await client.SendAsync(updateReq, ct);
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        string updateHtml = await updateResp.Content.ReadAsStringAsync(ct);
        Assert.Contains("Strategy settings updated.", updateHtml, StringComparison.Ordinal);

        // Confirm StartingBudget ($100) and Status (Active) were NOT tampered, while Protected Reserve is now $35.00.
        IStrategiesModule strategies = factory.Services.GetRequiredService<IStrategiesModule>();
        Guid strategyGuid = Guid.Parse(detailPath.Split('/').Last());
        Result<StrategyDetailDto> persisted = await strategies.GetStrategyAsync(new StrategyId(strategyGuid), ct);
        Assert.True(persisted.IsSuccess);
        Assert.Equal(10000L, persisted.Value.StartingBudget.AmountMinor);
        Assert.Equal(StrategyStatus.Active, persisted.Value.Status);
        Assert.Equal(3500L, persisted.Value.TargetReserve.AmountMinor);
        Assert.Equal(3500L, persisted.Value.Balances.ProtectedReserve.AmountMinor);
        Assert.Equal(6500L, persisted.Value.Balances.AvailableCash.AmountMinor);
    }
}
