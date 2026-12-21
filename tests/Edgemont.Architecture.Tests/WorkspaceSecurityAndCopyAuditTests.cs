using System.Net;
using System.Text.RegularExpressions;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Edgemont.Architecture.Tests;

/// <summary>
/// Full-stack security header, anti-clickjacking, CORS, error-redaction, and plain-English copy-hygiene
/// audit sweeping every MVC route and htmx 4 partial in <c>Edgemont.Host</c>.
/// </summary>
public sealed partial class WorkspaceSecurityAndCopyAuditTests
{
    private static readonly string[] ForbiddenVisibleTokens =
    [
        "CVaR",
        "MILP",
        "Sobol",
        "RQMC",
        "EVPI",
        "Kelly",
        "Baker-McHale",
        "L-BFGS-B",
        "PostgreSQL",
        "Npgsql",
        "RustFS",
        "SearXNG",
        "wheel_math",
        "gravity_planner",
        "htmx",
        "Debit",
        "Credit",
    ];

    [GeneratedRegex(@"<(head|script|style)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HeadScriptStyleRegex();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex HtmlTagRegex();

    [Fact]
    public async Task AllWorkspaceRoutesAndPartialsEnforceSecurityHeadersAndPlainEnglishCopy()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> factory = new();

        // Seed a realistic Strategy + synced events + approved Plan + Playbook forecast so every route renders live content.
        StrategyId strategyId;
        PlanPickId pickId;
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            IStrategiesModule strategies = scope.ServiceProvider.GetRequiredService<IStrategiesModule>();
            IMarketEventsModule marketEvents = scope.ServiceProvider.GetRequiredService<IMarketEventsModule>();
            IPlanningModule planning = scope.ServiceProvider.GetRequiredService<IPlanningModule>();
            IPlaybooksModule playbooks = scope.ServiceProvider.GetRequiredService<IPlaybooksModule>();
            IClock clock = scope.ServiceProvider.GetRequiredService<IClock>();

            DateOnly targetDate = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddDays(60);
            Result<StrategyDetailDto> created = await strategies.CreateStrategyAsync(
                new CreateStrategyRequest(
                    Name: "Audit Workspace Strategy",
                    DomainNotes: "Multi-category workspace audit",
                    Categories: [DomainCategory.Sports, DomainCategory.Macroecon],
                    Currency: Currency.Usd,
                    StartingBudget: Money.UsdDollars(1000),
                    TargetReserve: Money.UsdDollars(250),
                    FinancialGoal: Money.UsdDollars(1200),
                    MaxPerEvent: Money.UsdDollars(100),
                    RiskPosture: RiskPosture.Moderate,
                    TargetDate: targetDate),
                ct);
            Assert.True(created.IsSuccess, created.Error?.Message);
            strategyId = created.Value.StrategyId;

            Result<SyncForStrategyResultDto> synced = await marketEvents.SyncForStrategyAsync(strategyId, ct);
            Assert.True(synced.IsSuccess, synced.Error?.Message);

            Result<BuildGoalPlanResultDto> built = await planning.BuildGoalPlanAsync(strategyId, PlanPosture.BalancedGoalPath, ct);
            Assert.True(built.IsSuccess, built.Error?.Message);
            Assert.NotNull(built.Value.DraftPlan);

            Result<StrategyPlanDto> approved = await planning.ApprovePlanAsync(
                built.Value.DraftPlan.PlanId,
                PlanPosture.BalancedGoalPath,
                approvedById: 1,
                ct);
            Assert.True(approved.IsSuccess, approved.Error?.Message);
            pickId = approved.Value.Picks[0].PickId;

            PlaybookSpecificationDto spec = playbooks.GetSpecification(approved.Value.Picks[0].ArchetypeSlug);
            Dictionary<string, double> defaults = spec.Fields.ToDictionary(f => f.Key, f => f.DefaultValue);
            Result<PlaybookForecastDto> forecast = await playbooks.RunPlaybookAsync(
                new RunPlaybookRequest(strategyId, pickId, defaults, FetchOrderBookForSlippage: false),
                ct);
            Assert.True(forecast.IsSuccess, forecast.Error?.Message);
        }

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });

        (string Path, bool AlsoTestHtmxPartial, HttpStatusCode ExpectedStatus)[] routes =
        [
            ("/", true, HttpStatusCode.OK),
            ("/plans", false, HttpStatusCode.OK),
            ("/events", false, HttpStatusCode.OK),
            ("/track-record", false, HttpStatusCode.OK),
            ("/ledger", false, HttpStatusCode.OK),
            ("/strategies", false, HttpStatusCode.OK),
            ("/strategies/new", false, HttpStatusCode.OK),
            ($"/strategies/{strategyId}", false, HttpStatusCode.OK),
            ($"/strategies/{strategyId}/plan", true, HttpStatusCode.OK),
            ($"/strategies/{strategyId}/events", true, HttpStatusCode.OK),
            ($"/strategies/{strategyId}/trades", true, HttpStatusCode.OK),
            ($"/strategies/{strategyId}/track-record", false, HttpStatusCode.OK),
            ($"/strategies/{strategyId}/ledger", true, HttpStatusCode.OK),
            ($"/strategies/{strategyId}/picks/{pickId}/playbook", false, HttpStatusCode.OK),
            ("/Home/Error", false, HttpStatusCode.InternalServerError),
        ];

        foreach ((string path, bool alsoTestHtmxPartial, HttpStatusCode expectedStatus) in routes)
        {
            await AssertRouteHardeningAndCopyAsync(client, path, isHtmx: false, expectedStatus, ct);

            if (alsoTestHtmxPartial)
            {
                await AssertRouteHardeningAndCopyAsync(client, path, isHtmx: true, expectedStatus, ct);
            }
        }

        // Verify /health JSON endpoint also carries hardened headers and no wildcard CORS or server fingerprinting.
        using HttpResponseMessage health = await client.GetAsync("/health", ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        AssertSecurityHeaders(health, "/health");
    }

    [Fact]
    public async Task WorkspaceHomeRendersAllSixLiveNavigationLinks()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using WebApplicationFactory<Program> factory = new();
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await client.GetAsync("/", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string html = await response.Content.ReadAsStringAsync(ct);

        Assert.Contains("href=\"/\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/strategies\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/plans\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/events\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/track-record\"", html, StringComparison.Ordinal);
        Assert.Contains("href=\"/ledger\"", html, StringComparison.Ordinal);
    }

    private static async Task AssertRouteHardeningAndCopyAsync(
        HttpClient client,
        string path,
        bool isHtmx,
        HttpStatusCode expectedStatus,
        CancellationToken ct)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        if (isHtmx)
        {
            request.Headers.Add("HX-Request", "true");
        }

        using HttpResponseMessage response = await client.SendAsync(request, ct);
        Assert.Equal(expectedStatus, response.StatusCode);
        AssertSecurityHeaders(response, $"{path} (hx={isHtmx})");

        string html = await response.Content.ReadAsStringAsync(ct);
        if (isHtmx)
        {
            Assert.DoesNotContain("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);
        }

        string visibleText = ExtractVisibleText(html);
        foreach (string token in ForbiddenVisibleTokens)
        {
            bool found = Regex.IsMatch(
                visibleText,
                $@"\b{Regex.Escape(token)}\b",
                RegexOptions.IgnoreCase);
            Assert.False(found, $"Forbidden UI jargon token '{token}' found in visible copy at {path} (hx={isHtmx}).");
        }

        if (expectedStatus == HttpStatusCode.InternalServerError)
        {
            Assert.DoesNotContain("StackTrace", visibleText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("at Edgemont.", visibleText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Exception", visibleText, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response, string label)
    {
        Assert.True(response.Headers.TryGetValues("X-Frame-Options", out IEnumerable<string>? xfo), $"Missing X-Frame-Options on {label}");
        Assert.Contains("DENY", xfo, StringComparer.OrdinalIgnoreCase);

        Assert.True(response.Headers.TryGetValues("X-Content-Type-Options", out IEnumerable<string>? xcto), $"Missing X-Content-Type-Options on {label}");
        Assert.Contains("nosniff", xcto, StringComparer.OrdinalIgnoreCase);

        Assert.True(response.Headers.TryGetValues("Referrer-Policy", out IEnumerable<string>? rp), $"Missing Referrer-Policy on {label}");
        Assert.Contains("strict-origin-when-cross-origin", rp, StringComparer.OrdinalIgnoreCase);

        Assert.True(response.Headers.Contains("Permissions-Policy"), $"Missing Permissions-Policy on {label}");

        Assert.True(response.Headers.TryGetValues("Cross-Origin-Opener-Policy", out IEnumerable<string>? coop), $"Missing COOP on {label}");
        Assert.Contains("same-origin", coop, StringComparer.OrdinalIgnoreCase);

        Assert.True(response.Headers.TryGetValues("Cross-Origin-Resource-Policy", out IEnumerable<string>? corp), $"Missing CORP on {label}");
        Assert.Contains("same-origin", corp, StringComparer.OrdinalIgnoreCase);

        Assert.True(response.Headers.TryGetValues("Content-Security-Policy", out IEnumerable<string>? cspValues), $"Missing CSP on {label}");
        string csp = string.Join("; ", cspValues);
        Assert.Contains("default-src 'self'", csp, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-inline", csp, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unsafe-eval", csp, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("HX-Request", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        Assert.True(response.Headers.CacheControl?.NoStore == true, $"Expected Cache-Control: no-store on {label}");
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"), $"Unexpected wildcard/CORS header on {label}");
        Assert.False(response.Headers.Contains("X-Powered-By"), $"Unexpected X-Powered-By header on {label}");
        Assert.False(response.Headers.Contains("Server"), $"Unexpected Server fingerprinting header on {label}");
    }

    private static string ExtractVisibleText(string html)
    {
        string noHeadOrScripts = HeadScriptStyleRegex().Replace(html, " ");
        string noComments = HtmlCommentRegex().Replace(noHeadOrScripts, " ");
        string stripped = HtmlTagRegex().Replace(noComments, " ");
        return WebUtility.HtmlDecode(stripped);
    }
}
