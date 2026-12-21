using System.Diagnostics;
using Edgemont.Host.Models;
using Edgemont.Host.Services;
using Edgemont.Planning.Native;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// Workspace Home controller rendering the unified real-time dashboard, workspace-level navigation
/// hubs (<c>/plans</c>, <c>/events</c>, <c>/track-record</c>, <c>/ledger</c>), readiness probe,
/// and hardened plain-English error page.
/// </summary>
public sealed class HomeController : Controller
{
    private readonly IPlanningMathEngine _planningEngine;
    private readonly IWheelMathEngine _wheelEngine;
    private readonly WorkspaceDashboardAggregator _dashboardAggregator;

    /// <summary>
    /// Initializes a new instance of <see cref="HomeController"/>.
    /// </summary>
    /// <param name="planningEngine">Native planning engine facade.</param>
    /// <param name="wheelEngine">Native probability and odds engine facade.</param>
    /// <param name="dashboardAggregator">Read-only workspace dashboard aggregator.</param>
    public HomeController(
        IPlanningMathEngine planningEngine,
        IWheelMathEngine wheelEngine,
        WorkspaceDashboardAggregator dashboardAggregator)
    {
        ArgumentNullException.ThrowIfNull(planningEngine);
        ArgumentNullException.ThrowIfNull(wheelEngine);
        ArgumentNullException.ThrowIfNull(dashboardAggregator);
        _planningEngine = planningEngine;
        _wheelEngine = wheelEngine;
        _dashboardAggregator = dashboardAggregator;
    }

    /// <summary>
    /// Renders the Unified Workspace Home dashboard (or <c>_WorkspaceDashboard</c> partial for htmx 4 refresh).
    /// </summary>
    /// <param name="cancellationToken">Request cancellation token.</param>
    /// <returns>Workspace Home Razor view or partial.</returns>
    [HttpGet("/")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken = default)
    {
        WorkspaceHomeViewModel vm = await _dashboardAggregator
            .BuildDashboardAsync(cancellationToken)
            .ConfigureAwait(false);

        return IsHtmxRequest() ? PartialView("_WorkspaceDashboard", vm) : View(vm);
    }

    /// <summary>
    /// Renders the workspace-wide Active Plans overview linking directly to each Strategy's Goal Plan.
    /// </summary>
    [HttpGet("/plans")]
    public async Task<IActionResult> ActivePlans(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StrategyGoalPaceCardViewModel> cards = await _dashboardAggregator
            .LoadStrategyCardsAsync(cancellationToken)
            .ConfigureAwait(false);

        WorkspaceHubViewModel vm = new(
            PageTitle: "Active Plans",
            Subtitle: "Review approved event shortlists, pending draft recommendations, and budget envelopes across every Strategy.",
            SectionKey: "plans",
            Strategies: cards);

        return View("WorkspaceHub", vm);
    }

    /// <summary>
    /// Renders the workspace-wide Scoped Events hub linking directly to each Strategy's event browser.
    /// </summary>
    [HttpGet("/events")]
    public async Task<IActionResult> ScopedEvents(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StrategyGoalPaceCardViewModel> cards = await _dashboardAggregator
            .LoadStrategyCardsAsync(cancellationToken)
            .ConfigureAwait(false);

        WorkspaceHubViewModel vm = new(
            PageTitle: "Scoped Events",
            Subtitle: "Browse and refresh real-world prediction events filtered to each Strategy's categories and target date.",
            SectionKey: "events",
            Strategies: cards);

        return View("WorkspaceHub", vm);
    }

    /// <summary>
    /// Renders the workspace-wide Forecast Track Record hub comparing forecast skill and market accuracy.
    /// </summary>
    [HttpGet("/track-record")]
    public async Task<IActionResult> TrackRecord(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StrategyGoalPaceCardViewModel> cards = await _dashboardAggregator
            .LoadStrategyCardsAsync(cancellationToken)
            .ConfigureAwait(false);

        WorkspaceHubViewModel vm = new(
            PageTitle: "Track Record",
            Subtitle: "Measure how accurately your Guided Playbooks performed compared to market prices at entry.",
            SectionKey: "track-record",
            Strategies: cards);

        return View("WorkspaceHub", vm);
    }

    /// <summary>
    /// Renders the workspace-wide Trading Ledger hub summarizing balances and linking to each Strategy's register.
    /// </summary>
    [HttpGet("/ledger")]
    public async Task<IActionResult> Ledger(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StrategyGoalPaceCardViewModel> cards = await _dashboardAggregator
            .LoadStrategyCardsAsync(cancellationToken)
            .ConfigureAwait(false);

        WorkspaceHubViewModel vm = new(
            PageTitle: "Trading Ledger",
            Subtitle: "Inspect Available Cash, Protected Reserve, open positions, and plain-English money-in / money-out registers.",
            SectionKey: "ledger",
            Strategies: cards);

        return View("WorkspaceHub", vm);
    }

    /// <summary>
    /// Returns a lightweight plain-JSON health status verifying both native calculation engines are loaded.
    /// </summary>
    /// <returns>HTTP 200 JSON payload.</returns>
    [HttpGet("/health")]
    public IActionResult Health()
    {
        uint plannerAbi = _planningEngine.GetAbiVersion();
        (uint major, uint minor, uint patch, _) = _wheelEngine.GetAbiVersion();
        return Ok(new
        {
            status = "ready",
            engines = new
            {
                planningAbi = plannerAbi,
                forecastVersion = $"{major}.{minor}.{patch}",
            },
        });
    }

    /// <summary>
    /// Renders a hardened plain-English error page without exposing stack traces, database details,
    /// or internal implementation names.
    /// </summary>
    /// <returns>HTTP 500 plain-English error view.</returns>
    [HttpGet("/Home/Error")]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        Response.StatusCode = StatusCodes.Status500InternalServerError;
        string? requestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier;
        return View(new ErrorViewModel(
            RequestId: requestId,
            Message: "Something unexpected interrupted your request. Your saved balances and plans were not changed."));
    }

    private bool IsHtmxRequest() =>
        Request.Headers.TryGetValue("HX-Request", out Microsoft.Extensions.Primitives.StringValues val) &&
        string.Equals(val.ToString(), "true", StringComparison.OrdinalIgnoreCase);
}
