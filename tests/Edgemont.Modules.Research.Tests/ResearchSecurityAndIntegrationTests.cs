using System.Net;
using System.Text;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Research.Contracts;
using Edgemont.Modules.Research.Domain;
using Edgemont.Modules.Research.Gateways;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Modules.Research.Tests;

public sealed class ResearchSecurityAndIntegrationTests
{
    private static readonly string[] ForbiddenUiTokens =
    [
        "SearXNG",
        "RustFS",
        "Npgsql",
        "PostgreSQL",
        "CVaR",
        "MILP",
        "Sobol",
        "EVPI",
        "Kelly",
    ];

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JAVASCRIPT:alert(document.cookie)")]
    [InlineData("data:text/html,<script>alert(1)</script>")]
    [InlineData("file:///etc/passwd")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("ftp://internal.local/file")]
    [InlineData("https://example.com/bad\r\nheader")]
    [InlineData("")]
    public void MaliciousCitationUrlsAreStrictlyRejected(string maliciousUrl)
    {
        Assert.Null(ResearchSanitizer.SanitizeCitationUrl(maliciousUrl));
    }

    [Theory]
    [InlineData("https://www.bls.gov/cpi/", "https://www.bls.gov/cpi/")]
    [InlineData("http://example.org/report?id=42", "http://example.org/report?id=42")]
    public void SafeHttpAndHttpsCitationUrlsArePreserved(string url, string expected)
    {
        Assert.Equal(expected, ResearchSanitizer.SanitizeCitationUrl(url));
    }

    [Theory]
    [InlineData("../../../etc/passwd", "passwd")]
    [InlineData("..\\..\\windows\\system32\\notes.csv", "notes.csv")]
    [InlineData("<script>alert(1)</script>report.txt", "scriptreport.txt")]
    [InlineData("....//....//data.json", "data.json")]
    public void PathTraversalAndXssFilenamesAreSanitizedToSafeLeafNames(string rawName, string expectedLeaf)
    {
        string sanitized = ResearchSanitizer.SanitizeDisplayFilename(rawName);
        Assert.Equal(expectedLeaf, sanitized);
        Assert.DoesNotContain("..", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("/", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", sanitized, StringComparison.Ordinal);
        Assert.DoesNotContain("<", sanitized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchGatewayStripsMaliciousLinksAndFallsBackGracefullyOnTimeoutOrOffline()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;

        // 1. Mixed safe + malicious JSON payload
        const string payload = """
            {
              "results": [
                { "title": "Safe CPI Release", "url": "https://www.bls.gov/cpi/", "content": "Headline CPI printed 2.7%." },
                { "title": "Evil JS Link", "url": "javascript:alert(1)", "content": "Should be stripped" },
                { "title": "Evil Data Link", "url": "data:text/html,<script>alert(1)</script>", "content": "Should be stripped" },
                { "title": "Evil File Link", "url": "file:///etc/passwd", "content": "Should be stripped" }
              ]
            }
            """;

        using HttpClient okClient = new(new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        }));
        SearxngSearchGateway okGateway = new(okClient, "http://127.0.0.1:8080/");
        SearchGatewayResult okRes = await okGateway.SearchAsync("CPI release", 5, ct);

        Assert.False(okRes.UsedOfflineFallback);
        Assert.Single(okRes.Citations);
        Assert.Equal("https://www.bls.gov/cpi/", okRes.Citations[0].Url);

        // 2. Timeout / network failure falls back gracefully with plain-English message
        using HttpClient timeoutClient = new(new StubHttpMessageHandler(_ => throw new TaskCanceledException("Simulated timeout")));
        SearxngSearchGateway timeoutGateway = new(timeoutClient, "http://127.0.0.1:8080/");
        SearchGatewayResult fallbackRes = await timeoutGateway.SearchAsync("CPI release", 5, ct);

        Assert.True(fallbackRes.UsedOfflineFallback);
        Assert.Empty(fallbackRes.Citations);
        foreach (string forbidden in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(forbidden, fallbackRes.SummaryText, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task EndToEndResearchLookupAutofillUploadRoundTripAndSecurityGuardrails()
    {
        await using WebApplicationFactory<Program> factory = new();
        using IServiceScope scope = factory.Services.CreateScope();

        IStrategiesModule strategies = scope.ServiceProvider.GetRequiredService<IStrategiesModule>();
        IMarketEventsModule marketEvents = scope.ServiceProvider.GetRequiredService<IMarketEventsModule>();
        IPlanningModule planning = scope.ServiceProvider.GetRequiredService<IPlanningModule>();
        IResearchModule research = scope.ServiceProvider.GetRequiredService<IResearchModule>();

        CancellationToken ct = TestContext.Current.CancellationToken;

        // 1. Setup Strategy -> Sync Events -> Build & Approve Plan
        Result<StrategyDetailDto> stratRes = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                Name: "Research Integration Strategy",
                DomainNotes: "Testing Slice 4B research assistants",
                Categories: [DomainCategory.Sports, DomainCategory.Macroecon, DomainCategory.Assets],
                Currency: Currency.Usd,
                StartingBudget: new Money(100_000, Currency.Usd),
                TargetReserve: new Money(30_000, Currency.Usd),
                FinancialGoal: new Money(150_000, Currency.Usd),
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

        // 2. Grounded web lookup twice on same scopeKey -> atomic upsert preserves single brief
        Result<ResearchBriefDto> brief1 = await research.LookUpCurrentDataAsync(
            new SearchResearchRequest(strategyId, pick.MarketEventId, "overview", "Latest consensus numbers"),
            ct);
        Assert.True(brief1.IsSuccess);

        Result<ResearchBriefDto> brief2 = await research.LookUpCurrentDataAsync(
            new SearchResearchRequest(strategyId, pick.MarketEventId, "overview", "Updated consensus numbers"),
            ct);
        Assert.True(brief2.IsSuccess);
        Assert.Equal(brief1.Value.BriefId, brief2.Value.BriefId);

        Result<IReadOnlyList<ResearchBriefDto>> listedBriefs = await research.ListBriefsForEventAsync(pick.MarketEventId, ct);
        Assert.True(listedBriefs.IsSuccess);
        Assert.Single(listedBriefs.Value);

        // 3. Auto-fill latest numbers
        Result<AutoFillResultDto> fillRes = await research.AutoFillLatestNumbersAsync(strategyId, pick.MarketEventId, ct);
        Assert.True(fillRes.IsSuccess);
        Assert.NotEmpty(fillRes.Value.SuggestedInputs);

        // 4. Reject unsafe HTML/SVG uploads (XSS upload defense)
        byte[] htmlPayload = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
        Result<ResearchAttachmentDto> rejectedHtml = await research.ImportNotesOrFileAsync(
            new ImportNotesOrFileRequest(
                strategyId,
                pick.MarketEventId,
                pick.PickId,
                "payload.html",
                "text/html",
                htmlPayload,
                null),
            ct);
        Assert.True(rejectedHtml.IsFailure);
        Assert.Equal("research.unsupported_file_type", rejectedHtml.Error!.Code);

        // 5. Path-traversal CSV filename -> stored under UUID key + exact object-store byte round-trip + field extraction
        byte[] csvPayload = Encoding.UTF8.GetBytes("key,value\nconfidence_level,82\n");
        Result<ResearchAttachmentDto> importRes = await research.ImportNotesOrFileAsync(
            new ImportNotesOrFileRequest(
                strategyId,
                pick.MarketEventId,
                pick.PickId,
                "../../../etc/team_notes.csv",
                "text/csv",
                csvPayload,
                null),
            ct);
        Assert.True(importRes.IsSuccess, importRes.Error?.Message);
        Assert.Equal("team_notes.csv", importRes.Value.OriginalFilename);
        Assert.StartsWith($"research-imports/{strategyId}/{pick.PickId}/", importRes.Value.ObjectKey, StringComparison.Ordinal);
        Assert.EndsWith(".csv", importRes.Value.ObjectKey, StringComparison.Ordinal);
        Assert.DoesNotContain("..", importRes.Value.ObjectKey, StringComparison.Ordinal);
        Assert.Equal(82.0, importRes.Value.ParsedValues["confidence_level"]);

        Result<byte[]> roundTrip = await research.ReadArchivedAttachmentAsync(importRes.Value.AttachmentId, ct);
        Assert.True(roundTrip.IsSuccess);
        Assert.Equal(csvPayload, roundTrip.Value);

        // 6. Verify htmx 4 research assistant panel renders cleanly with hx-ignore and zero forbidden tokens
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage panelRes = await client.GetAsync($"/strategies/{strategyId}/picks/{pick.PickId}/research", ct);
        Assert.Equal(HttpStatusCode.OK, panelRes.StatusCode);

        string html = await panelRes.Content.ReadAsStringAsync(ct);
        Assert.Contains("hx-ignore", html, StringComparison.Ordinal);
        Assert.Contains("team_notes.csv", html, StringComparison.Ordinal);
        foreach (string forbidden in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(forbidden, html, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
