using System.Net;
using System.Text.RegularExpressions;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Modules.Planning.Tests;

public sealed partial class PlanningModuleAndWebTests
{
    private static readonly string[] ForbiddenUiTokens =
    [
        "CVaR",
        "MILP",
        "Sobol",
        "RQMC",
        "EVPI",
        "Kelly",
        "Baker-McHale",
        "PostgreSQL",
        "RustFS",
        "SearXNG",
        "Debit",
        "Credit",
        "wheel_math",
        "gravity_planner",
    ];

    [Fact]
    public async Task ApprovalFirewallBlocksDraftExecutionAndEnforcesEnvelopeAndSuperseding()
    {
        await using WebApplicationFactory<Program> factory = new();
        IStrategiesModule strategies = factory.Services.GetRequiredService<IStrategiesModule>();
        IMarketEventsModule marketEvents = factory.Services.GetRequiredService<IMarketEventsModule>();
        IPlanningModule planning = factory.Services.GetRequiredService<IPlanningModule>();

        DateOnly targetDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        Result<StrategyDetailDto> created = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                "Multi-Category Plan Test",
                "Testing approval firewall",
                [DomainCategory.Weather, DomainCategory.Macroecon, DomainCategory.Sports],
                Currency.Usd,
                new Money(10_000, Currency.Usd), // $100 starting
                new Money(3_000, Currency.Usd),  // $30 protected reserve -> $70 available
                new Money(15_000, Currency.Usd),
                new Money(2_500, Currency.Usd),  // $25 max per event
                RiskPosture.Moderate,
                targetDate),
            TestContext.Current.CancellationToken);
        Assert.True(created.IsSuccess);

        Result<SyncForStrategyResultDto> synced = await marketEvents.SyncForStrategyAsync(
            created.Value.StrategyId,
            TestContext.Current.CancellationToken);
        Assert.True(synced.IsSuccess);

        // 1. Build plan -> MUST start as DraftRecommendation (never Active)
        Result<BuildGoalPlanResultDto> built1 = await planning.BuildGoalPlanAsync(
            created.Value.StrategyId,
            null,
            TestContext.Current.CancellationToken);
        Assert.True(built1.IsSuccess);
        Assert.NotNull(built1.Value.DraftPlan);
        StrategyPlanDto draft1 = built1.Value.DraftPlan!;
        Assert.Equal(PlanStatus.DraftRecommendation, draft1.Status);
        Assert.True(draft1.TotalAllocated.AmountMinor <= 7_000); // Protected Reserve untouched!
        Assert.NotEmpty(draft1.Picks);

        // 2. Approval firewall: unapproved draft pick CANNOT be entered or skipped
        PlanPickDto draftPick = draft1.Picks[0];
        Result<PlanPickDto> blockedEnter = await planning.MarkPickEnteredAsync(
            draftPick.PickId,
            new Money(100, Currency.Usd),
            TestContext.Current.CancellationToken);
        Assert.True(blockedEnter.IsFailure);
        Assert.Equal("plan.approval_required", blockedEnter.Error!.Code);

        Result<StrategyPlanDto> blockedSkip = await planning.ReleaseSkippedPickAsync(
            draftPick.PickId,
            TestContext.Current.CancellationToken);
        Assert.True(blockedSkip.IsFailure);

        // 3. Approval with invalid approvedById <= 0 MUST fail
        Result<StrategyPlanDto> badApproval = await planning.ApprovePlanAsync(
            draft1.PlanId,
            PlanPosture.BalancedGoalPath,
            approvedById: 0,
            TestContext.Current.CancellationToken);
        Assert.True(badApproval.IsFailure);

        // 4. Explicit approval activates the plan
        Result<StrategyPlanDto> active1 = await planning.ApprovePlanAsync(
            draft1.PlanId,
            PlanPosture.BalancedGoalPath,
            approvedById: 1,
            TestContext.Current.CancellationToken);
        Assert.True(active1.IsSuccess);
        Assert.Equal(PlanStatus.Active, active1.Value.Status);
        Assert.Equal(1L, active1.Value.ApprovedById);

        // 5. Envelope cap enforced on active pick
        PlanPickDto activePick = active1.Value.Picks[0];
        Result<PlanPickDto> overEnvelope = await planning.MarkPickEnteredAsync(
            activePick.PickId,
            new Money(activePick.RemainingEnvelope.AmountMinor + 100, Currency.Usd),
            TestContext.Current.CancellationToken);
        Assert.True(overEnvelope.IsFailure);
        Assert.Equal("plan.envelope_exceeded", overEnvelope.Error!.Code);

        Result<PlanPickDto> validEnter = await planning.MarkPickEnteredAsync(
            activePick.PickId,
            new Money(500, Currency.Usd),
            TestContext.Current.CancellationToken);
        Assert.True(validEnter.IsSuccess);
        Assert.Equal(PlanPickStatus.Entered, validEnter.Value.Status);
        Assert.Equal(activePick.AllocatedEnvelope.AmountMinor - 500, validEnter.Value.RemainingEnvelope.AmountMinor);

        // 6. Approving a second draft supersedes the first active plan
        Result<BuildGoalPlanResultDto> built2 = await planning.BuildGoalPlanAsync(
            created.Value.StrategyId,
            null,
            TestContext.Current.CancellationToken);
        Assert.True(built2.IsSuccess);
        Result<StrategyPlanDto> active2 = await planning.ApprovePlanAsync(
            built2.Value.DraftPlan!.PlanId,
            PlanPosture.CautiousReserveFirst,
            approvedById: 1,
            TestContext.Current.CancellationToken);
        Assert.True(active2.IsSuccess);

        Result<StrategyPlanDto> oldPlanReloaded = await planning.GetPlanAsync(
            active1.Value.PlanId,
            TestContext.Current.CancellationToken);
        Assert.True(oldPlanReloaded.IsSuccess);
        Assert.Equal(PlanStatus.Superseded, oldPlanReloaded.Value.Status);
    }

    [Fact]
    public async Task GoalPlanMvcEndpointsRenderFilterSummaryCardOnEmptyStateAndPlainEnglishPostureCards()
    {
        await using WebApplicationFactory<Program> factory = new();
        IStrategiesModule strategies = factory.Services.GetRequiredService<IStrategiesModule>();
        IMarketEventsModule marketEvents = factory.Services.GetRequiredService<IMarketEventsModule>();

        DateOnly targetDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        Result<StrategyDetailDto> created = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                "Weather & Sports Plan",
                "UI integration check",
                [DomainCategory.Weather, DomainCategory.Sports],
                Currency.Usd,
                new Money(10_000, Currency.Usd),
                new Money(2_000, Currency.Usd),
                new Money(15_000, Currency.Usd),
                new Money(2_500, Currency.Usd),
                RiskPosture.Moderate,
                targetDate),
            TestContext.Current.CancellationToken);
        Assert.True(created.IsSuccess);

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });

        string baseUrl = $"/strategies/{created.Value.StrategyId}/plan";

        // 1. CSRF check: POST /build without token -> 400
        using HttpResponseMessage missingCsrf = await client.PostAsync(
            $"{baseUrl}/build",
            new FormUrlEncodedContent([]),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);

        // 2. GET page & extract antiforgery token
        using HttpResponseMessage getResp = await client.GetAsync(baseUrl, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, getResp.StatusCode);
        Assert.Contains("HX-Request", getResp.Headers.Vary, StringComparer.OrdinalIgnoreCase);
        string csrf = ExtractAntiforgeryToken(await getResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(string.IsNullOrWhiteSpace(csrf));

        // 3. Build before syncing -> renders Filter Summary Card with Refresh Events + Edit Settings links
        using HttpRequestMessage emptyBuildReq = new(HttpMethod.Post, $"{baseUrl}/build")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("__RequestVerificationToken", csrf)]),
        };
        emptyBuildReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage emptyBuildResp = await client.SendAsync(emptyBuildReq, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, emptyBuildResp.StatusCode);
        string emptyHtml = await emptyBuildResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("id=\"filter-summary-card\"", emptyHtml, StringComparison.Ordinal);
        Assert.Contains("Refresh Events", emptyHtml, StringComparison.Ordinal);
        Assert.Contains("Edit Strategy Categories", emptyHtml, StringComparison.Ordinal);

        // 4. Sync events, then build -> renders 3 posture cards & explicit "Agree & Start Plan" button
        Result<SyncForStrategyResultDto> synced = await marketEvents.SyncForStrategyAsync(
            created.Value.StrategyId,
            TestContext.Current.CancellationToken);
        Assert.True(synced.IsSuccess);

        using HttpRequestMessage buildReq = new(HttpMethod.Post, $"{baseUrl}/build")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("__RequestVerificationToken", csrf)]),
        };
        buildReq.Headers.Add("HX-Request", "true");
        using HttpResponseMessage buildResp = await client.SendAsync(buildReq, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, buildResp.StatusCode);
        string draftHtml = await buildResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("Cautious Reserve-First", draftHtml, StringComparison.Ordinal);
        Assert.Contains("Balanced Goal Path", draftHtml, StringComparison.Ordinal);
        Assert.Contains("Active Pace", draftHtml, StringComparison.Ordinal);
        Assert.Contains("Agree &amp; Start Plan", draftHtml, StringComparison.Ordinal);

        foreach (string forbidden in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(forbidden, draftHtml, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string ExtractAntiforgeryToken(string html)
    {
        Match m = AntiforgeryRegex().Match(html);
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex AntiforgeryRegex();
}
