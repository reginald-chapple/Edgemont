using System.Net;
using System.Text.RegularExpressions;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.Persistence;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Modules.MarketEvents.Tests;

public sealed partial class MarketEventsModuleAndWebTests
{
    private static readonly string[] ForbiddenUiTokens =
    [
        "CVaR",
        "MILP",
        "Sobol",
        "EVPI",
        "Kelly",
        "PostgreSQL",
        "RustFS",
        "SearXNG",
        "Debit",
        "Credit",
        "wheel_math",
        "gravity_planner",
    ];

    [Fact]
    public async Task SyncArchivesRawBatchesComputesMicrostructureAndPreservesManualOverride()
    {
        await using WebApplicationFactory<Program> factory = new();
        IStrategiesModule strategies = factory.Services.GetRequiredService<IStrategiesModule>();
        IMarketEventsModule marketEvents = factory.Services.GetRequiredService<IMarketEventsModule>();
        IArtifactObjectStore artifactStore = factory.Services.GetRequiredService<IArtifactObjectStore>();

        DateOnly targetDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        Result<StrategyDetailDto> created = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                "Weather & Macro Focus",
                "Testing scoped ingestion",
                [DomainCategory.Weather, DomainCategory.Macroecon],
                Currency.Usd,
                new Money(10_000, Currency.Usd),
                new Money(2_000, Currency.Usd),
                new Money(15_000, Currency.Usd),
                new Money(1_500, Currency.Usd),
                RiskPosture.Moderate,
                targetDate),
            TestContext.Current.CancellationToken);

        Assert.True(created.IsSuccess);

        // First sync
        Result<SyncForStrategyResultDto> sync1 = await marketEvents.SyncForStrategyAsync(
            created.Value.StrategyId,
            TestContext.Current.CancellationToken);

        Assert.True(sync1.IsSuccess);
        Assert.True(sync1.Value.EventsUpserted >= 2);
        Assert.NotEmpty(sync1.Value.ArchiveKeys);

        // Verify raw venue JSON batch was archived under venue-sync/{venue}/{date}/{batchId}.json
        foreach (string key in sync1.Value.ArchiveKeys)
        {
            Assert.StartsWith("venue-sync/", key, StringComparison.Ordinal);
            Assert.EndsWith(".json", key, StringComparison.Ordinal);
            Result<byte[]> archived = await artifactStore.GetBytesAsync(key, TestContext.Current.CancellationToken);
            Assert.True(archived.IsSuccess);
            Assert.NotEmpty(archived.Value);
        }

        Result<IReadOnlyList<MarketEventDto>> listed = await marketEvents.ListScopedEventsAsync(
            new ScopedEventsQuery(created.Value.StrategyId),
            TestContext.Current.CancellationToken);

        Assert.True(listed.IsSuccess);
        Assert.NotEmpty(listed.Value);
        MarketEventDto firstEvent = listed.Value[0];
        Assert.True(firstEvent.Microstructure.IsCoherent);
        Assert.True(firstEvent.Microstructure.ImpliedProbabilities.Count >= 2);

        // Apply manual forecast-style override
        Result<MarketEventDto> overridden = await marketEvents.SetManualArchetypeOverrideAsync(
            firstEvent.Id,
            ArchetypeSlug.CountsDeadline,
            TestContext.Current.CancellationToken);

        Assert.True(overridden.IsSuccess);
        Assert.Equal(ArchetypeSlug.CountsDeadline, overridden.Value.ManualArchetypeOverride);
        Assert.Equal(ArchetypeSlug.CountsDeadline, overridden.Value.EffectiveArchetype);

        // Re-sync MUST preserve manual override and original ID (idempotent deduplication)
        Result<SyncForStrategyResultDto> sync2 = await marketEvents.SyncForStrategyAsync(
            created.Value.StrategyId,
            TestContext.Current.CancellationToken);
        Assert.True(sync2.IsSuccess);

        Result<MarketEventDto> reloaded = await marketEvents.GetEventAsync(
            firstEvent.Id,
            TestContext.Current.CancellationToken);
        Assert.True(reloaded.IsSuccess);
        Assert.Equal(ArchetypeSlug.CountsDeadline, reloaded.Value.ManualArchetypeOverride);
    }

    [Fact]
    public async Task ScopedEventsMvcEndpointsEnforceCsrfRenderPlainEnglishAndSupportHtmxSync()
    {
        await using WebApplicationFactory<Program> factory = new();
        IStrategiesModule strategies = factory.Services.GetRequiredService<IStrategiesModule>();

        DateOnly targetDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        Result<StrategyDetailDto> created = await strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                "Multi-Domain <script>alert(1)</script>",
                "End-to-end UI check",
                [DomainCategory.Weather, DomainCategory.Sports, DomainCategory.Assets],
                Currency.Usd,
                new Money(20_000, Currency.Usd),
                new Money(5_000, Currency.Usd),
                new Money(30_000, Currency.Usd),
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

        string baseUrl = $"/strategies/{created.Value.StrategyId}/events";

        // 1. POST /sync without antiforgery token MUST fail with 400
        using HttpResponseMessage missingCsrf = await client.PostAsync(
            $"{baseUrl}/sync",
            new FormUrlEncodedContent([]),
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);

        // 2. GET full page -> extract antiforgery token & verify XSS escaping
        using HttpResponseMessage pageResp = await client.GetAsync(baseUrl, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, pageResp.StatusCode);
        Assert.Contains("HX-Request", pageResp.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        string pageHtml = await pageResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("<script>alert(1)</script>", pageHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", pageHtml, StringComparison.Ordinal);

        string csrfToken = ExtractAntiforgeryToken(pageHtml);
        Assert.False(string.IsNullOrWhiteSpace(csrfToken));

        // 3. POST /sync with valid CSRF token and HX-Request: true -> returns htmx partial with synced events
        using HttpRequestMessage syncReq = new(HttpMethod.Post, $"{baseUrl}/sync")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("__RequestVerificationToken", csrfToken)]),
        };
        syncReq.Headers.Add("HX-Request", "true");

        using HttpResponseMessage syncResp = await client.SendAsync(syncReq, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, syncResp.StatusCode);

        string partialHtml = await syncResp.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("id=\"scoped-events-panel\"", partialHtml, StringComparison.Ordinal);
        Assert.Contains("Synced ", partialHtml, StringComparison.Ordinal);
        Assert.Contains("NYC High Temperature", partialHtml, StringComparison.Ordinal);

        foreach (string forbidden in ForbiddenUiTokens)
        {
            Assert.DoesNotContain(forbidden, partialHtml, StringComparison.OrdinalIgnoreCase);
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
