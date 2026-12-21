using Edgemont.Host.Models;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// ASP.NET Core MVC + htmx 4 controller for the Macro Strategy Goal Planner (<c>/strategies/{strategyId}/plan</c>).
/// Renders transparent Filter Summary diagnostics, three posture comparison cards, the explicit
/// "Agree &amp; Start Plan" approval gate, and the active event checklist.
/// </summary>
[Route("strategies/{strategyId:guid}/plan")]
public sealed class PlanningController : Controller
{
    private readonly IStrategiesModule _strategies;
    private readonly IPlanningModule _planning;

    /// <summary>
    /// Initializes a new instance of <see cref="PlanningController"/>.
    /// </summary>
    public PlanningController(IStrategiesModule strategies, IPlanningModule planning)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(planning);
        _strategies = strategies;
        _planning = planning;
    }

    /// <summary>
    /// Renders the full Strategy Goal Plan page (or <c>_PlanPanel</c> partial for htmx 4 requests).
    /// </summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(Guid strategyId, CancellationToken cancellationToken = default)
    {
        StrategyPlanPageViewModel? vm = await LoadViewModelAsync(
            new StrategyId(strategyId),
            null,
            null,
            null,
            null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        return IsHtmxRequest() ? PartialView("_PlanPanel", vm) : View(vm);
    }

    /// <summary>
    /// Runs the transparent Markets Filter and native goal planner, producing an unapproved draft recommendation
    /// (or a Filter Summary Card when zero events qualify).
    /// </summary>
    [HttpPost("build")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Build(Guid strategyId, CancellationToken cancellationToken = default)
    {
        StrategyId id = new(strategyId);
        Result<BuildGoalPlanResultDto> buildRes = await _planning
            .BuildGoalPlanAsync(id, null, cancellationToken)
            .ConfigureAwait(false);

        FilterFunnelCountsDto? funnel = buildRes.IsSuccess ? buildRes.Value.FilterFunnel : null;
        string? advisory = buildRes.IsSuccess ? buildRes.Value.AdvisoryMessage : null;
        string? notice = buildRes.IsSuccess && buildRes.Value.DraftPlan is not null
            ? "Draft Goal Plan ready for your review. Compare the three options below and click Agree & Start Plan when ready."
            : null;
        string? error = buildRes.IsFailure ? buildRes.Error!.Message : null;

        StrategyPlanPageViewModel? vm = await LoadViewModelAsync(
            id,
            funnel,
            advisory,
            notice,
            error,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (buildRes.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_PlanPanel", vm) : View("Index", vm);
    }

    /// <summary>
    /// Explicit human approval gate transitioning a draft recommendation to an active Goal Plan.
    /// </summary>
    [HttpPost("{planId:guid}/approve")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Approve(
        Guid strategyId,
        Guid planId,
        [FromForm] ApproveGoalPlanFormInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        StrategyId id = new(strategyId);

        Result<PlanPosture> parsedPosture = PlanningEnumExtensions.ParsePlanPosture(input.Posture);
        if (parsedPosture.IsFailure)
        {
            StrategyPlanPageViewModel? errVm = await LoadViewModelAsync(
                id,
                null,
                null,
                null,
                parsedPosture.Error!.Message,
                cancellationToken).ConfigureAwait(false);

            if (errVm is null)
            {
                return NotFound();
            }

            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return IsHtmxRequest() ? PartialView("_PlanPanel", errVm) : View("Index", errVm);
        }

        Result<StrategyPlanDto> approveRes = await _planning
            .ApprovePlanAsync(new PlanId(planId), parsedPosture.Value, approvedById: 1, cancellationToken)
            .ConfigureAwait(false);

        StrategyPlanPageViewModel? vm = await LoadViewModelAsync(
            id,
            null,
            null,
            approveRes.IsSuccess ? $"Goal Plan approved under {parsedPosture.Value.ToDisplayLabel()}." : null,
            approveRes.IsFailure ? approveRes.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (approveRes.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_PlanPanel", vm) : View("Index", vm);
    }

    /// <summary>
    /// Marks a pending pick on the active plan as skipped and releases its unused budget envelope.
    /// </summary>
    [HttpPost("picks/{pickId:guid}/skip")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SkipPick(
        Guid strategyId,
        Guid pickId,
        CancellationToken cancellationToken = default)
    {
        StrategyId id = new(strategyId);
        Result<StrategyPlanDto> skipRes = await _planning
            .ReleaseSkippedPickAsync(new PlanPickId(pickId), cancellationToken)
            .ConfigureAwait(false);

        StrategyPlanPageViewModel? vm = await LoadViewModelAsync(
            id,
            null,
            null,
            skipRes.IsSuccess ? "Pick skipped and its budget envelope was released back to your Strategy." : null,
            skipRes.IsFailure ? skipRes.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (skipRes.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_PlanPanel", vm) : View("Index", vm);
    }

    private async Task<StrategyPlanPageViewModel?> LoadViewModelAsync(
        StrategyId strategyId,
        FilterFunnelCountsDto? filterFunnel,
        string? advisoryMessage,
        string? notice,
        string? error,
        CancellationToken cancellationToken)
    {
        Result<StrategyDetailDto> stratRes = await _strategies
            .GetStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (stratRes.IsFailure)
        {
            return null;
        }

        Result<StrategyPlanDto?> activeRes = await _planning
            .GetActivePlanAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        Result<StrategyPlanDto?> draftRes = await _planning
            .GetLatestDraftAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);

        StrategyPlanDto? active = activeRes.IsSuccess ? activeRes.Value : null;
        StrategyPlanDto? draft = draftRes.IsSuccess ? draftRes.Value : null;
        FilterFunnelCountsDto? effectiveFunnel = filterFunnel ?? draft?.FilterFunnel ?? active?.FilterFunnel;

        return new StrategyPlanPageViewModel(
            stratRes.Value,
            active,
            draft,
            effectiveFunnel,
            advisoryMessage,
            notice,
            error);
    }

    private bool IsHtmxRequest() =>
        Request.Headers.TryGetValue("HX-Request", out Microsoft.Extensions.Primitives.StringValues val) &&
        string.Equals(val.ToString(), "true", StringComparison.OrdinalIgnoreCase);
}
