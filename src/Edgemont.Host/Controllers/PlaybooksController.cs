using System.Globalization;
using Edgemont.Host.Models;
using Edgemont.Modules.Ledger.Contracts;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Planning.Contracts;
using Edgemont.Modules.Playbooks.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// ASP.NET Core MVC + htmx 4 controller for the Guided Event Playbook workspace
/// (<c>/strategies/{strategyId}/picks/{pickId}/playbook</c>).
/// Supports live <c>innerMorph</c> recalculation, envelope-bounded trade confirmation,
/// and Skip &amp; Rebalance back to the active Goal Plan.
/// </summary>
[Route("strategies/{strategyId:guid}/picks/{pickId:guid}/playbook")]
public sealed class PlaybooksController : Controller
{
    private readonly IStrategiesModule _strategies;
    private readonly IPlanningModule _planning;
    private readonly IMarketEventsModule _marketEvents;
    private readonly IPlaybooksModule _playbooks;

    /// <summary>Initializes a new instance of <see cref="PlaybooksController"/>.</summary>
    public PlaybooksController(
        IStrategiesModule strategies,
        IPlanningModule planning,
        IMarketEventsModule marketEvents,
        IPlaybooksModule playbooks)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(planning);
        ArgumentNullException.ThrowIfNull(marketEvents);
        ArgumentNullException.ThrowIfNull(playbooks);

        _strategies = strategies;
        _planning = planning;
        _marketEvents = marketEvents;
        _playbooks = playbooks;
    }

    /// <summary>
    /// Renders the Guided Event Playbook workspace for an approved Plan pick.
    /// Automatically computes an initial draft forecast using default inputs on first visit.
    /// </summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(Guid strategyId, Guid pickId, CancellationToken cancellationToken = default)
    {
        StrategyId sId = new(strategyId);
        PlanPickId pId = new(pickId);

        Result<PlaybookForecastDto?> existingRes = await _playbooks
            .GetForecastForPickAsync(pId, cancellationToken)
            .ConfigureAwait(false);

        if (existingRes.IsSuccess && existingRes.Value is null)
        {
            await _playbooks
                .RunPlaybookAsync(
                    new RunPlaybookRequest(sId, pId, new Dictionary<string, double>(StringComparer.Ordinal)),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        PlaybookWorkspaceViewModel? vm = await LoadViewModelAsync(sId, pId, null, null, cancellationToken).ConfigureAwait(false);
        if (vm is null)
        {
            return NotFound();
        }

        return IsHtmxRequest() ? PartialView("_PlaybookWorkspace", vm) : View(vm);
    }

    /// <summary>
    /// Recalculates probabilities, fee-adjusted option sizing, and order-book slippage diagnostics
    /// from the user's plain-English inputs, returning <c>_PlaybookResults</c> for htmx 4 <c>innerMorph</c>.
    /// </summary>
    [HttpPost("calculate")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Calculate(
        Guid strategyId,
        Guid pickId,
        CancellationToken cancellationToken = default)
    {
        StrategyId sId = new(strategyId);
        PlanPickId pId = new(pickId);

        Dictionary<string, double> parsedInputs = new(StringComparer.Ordinal);
        if (Request.HasFormContentType)
        {
            IFormCollection form = await Request.ReadFormAsync(cancellationToken).ConfigureAwait(false);
            foreach (KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues> kv in form)
            {
                if (!kv.Key.StartsWith("input_", StringComparison.Ordinal))
                {
                    continue;
                }

                string fieldKey = kv.Key["input_".Length..];
                if (double.TryParse(kv.Value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double val) &&
                    double.IsFinite(val))
                {
                    parsedInputs[fieldKey] = val;
                }
            }
        }

        Result<PlaybookForecastDto> runRes = await _playbooks
            .RunPlaybookAsync(new RunPlaybookRequest(sId, pId, parsedInputs), cancellationToken)
            .ConfigureAwait(false);

        PlaybookWorkspaceViewModel? vm = await LoadViewModelAsync(
            sId,
            pId,
            notice: runRes.IsSuccess ? "Forecast and order sizing updated." : null,
            error: runRes.IsFailure ? runRes.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (runRes.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_PlaybookResults", vm) : View("Index", vm);
    }

    /// <summary>
    /// Confirms the whole-contract trade strictly within the pick's effective budget envelope,
    /// opening a Trading Ledger position lot and marking the Plan pick entered.
    /// </summary>
    [HttpPost("confirm")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(
        Guid strategyId,
        Guid pickId,
        [FromForm] ConfirmPlaybookTradeFormInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        StrategyId sId = new(strategyId);
        PlanPickId pId = new(pickId);

        PositionSide? parsedSide = input.Side?.Trim().ToLowerInvariant() switch
        {
            "yes" => PositionSide.Yes,
            "no" => PositionSide.No,
            _ => null,
        };

        Result<ConfirmPlaybookTradeResultDto> confirmRes = await _playbooks
            .ConfirmTradeAsync(
                new ConfirmPlaybookTradeRequest(
                    StrategyId: sId,
                    PlanPickId: pId,
                    OverrideTicker: input.Ticker,
                    OverrideSide: parsedSide,
                    OverrideContracts: input.Contracts),
                cancellationToken)
            .ConfigureAwait(false);

        PlaybookWorkspaceViewModel? vm = await LoadViewModelAsync(
            sId,
            pId,
            notice: confirmRes.IsSuccess
                ? $"Trade confirmed! Opened position for {confirmRes.Value.TotalCost.FormatPlain()} (all-in including fees)."
                : null,
            error: confirmRes.IsFailure ? confirmRes.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (confirmRes.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_PlaybookWorkspace", vm) : View("Index", vm);
    }

    /// <summary>
    /// Marks the pick as skipped and releases its unused budget envelope back to the Strategy's active Goal Plan.
    /// </summary>
    [HttpPost("skip")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Skip(Guid strategyId, Guid pickId, CancellationToken cancellationToken = default)
    {
        StrategyId sId = new(strategyId);
        PlanPickId pId = new(pickId);

        Result<PlaybookForecastDto> skipRes = await _playbooks
            .SkipAndRebalanceAsync(sId, pId, cancellationToken)
            .ConfigureAwait(false);

        PlaybookWorkspaceViewModel? vm = await LoadViewModelAsync(
            sId,
            pId,
            notice: skipRes.IsSuccess ? "Event skipped and its budget envelope was released back to your Goal Plan." : null,
            error: skipRes.IsFailure ? skipRes.Error!.Message : null,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (skipRes.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_PlaybookWorkspace", vm) : View("Index", vm);
    }

    private async Task<PlaybookWorkspaceViewModel?> LoadViewModelAsync(
        StrategyId strategyId,
        PlanPickId pickId,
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

        Result<StrategyPlanDto?> activePlanRes = await _planning
            .GetActivePlanAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (activePlanRes.IsFailure || activePlanRes.Value is null)
        {
            return null;
        }

        PlanPickDto? pick = activePlanRes.Value.Picks.FirstOrDefault(p => p.PickId == pickId);
        if (pick is null)
        {
            return null;
        }

        Result<MarketEventDto> eventRes = await _marketEvents
            .GetEventAsync(pick.MarketEventId, cancellationToken)
            .ConfigureAwait(false);
        if (eventRes.IsFailure)
        {
            return null;
        }

        Result<PlaybookForecastDto?> forecastRes = await _playbooks
            .GetForecastForPickAsync(pickId, cancellationToken)
            .ConfigureAwait(false);

        PlaybookSpecificationDto spec = _playbooks.GetSpecification(eventRes.Value.EffectiveArchetype);
        long capMinor = Math.Min(
            pick.RemainingEnvelope.AmountMinor,
            Math.Min(stratRes.Value.Balances.AvailableCash.AmountMinor, stratRes.Value.MaxPerEvent.AmountMinor));
        Money effectiveEnvelope = new(Math.Max(0L, capMinor), stratRes.Value.Currency);

        return new PlaybookWorkspaceViewModel(
            Strategy: stratRes.Value,
            ActivePlan: activePlanRes.Value,
            Pick: pick,
            MarketEvent: eventRes.Value,
            Specification: spec,
            Forecast: forecastRes.IsSuccess ? forecastRes.Value : null,
            EffectiveEnvelope: effectiveEnvelope,
            Notice: notice,
            Error: error);
    }

    private bool IsHtmxRequest() =>
        Request.Headers.TryGetValue("HX-Request", out Microsoft.Extensions.Primitives.StringValues val) &&
        string.Equals(val.ToString(), "true", StringComparison.OrdinalIgnoreCase);
}
