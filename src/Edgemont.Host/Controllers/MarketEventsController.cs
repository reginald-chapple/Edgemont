using Edgemont.Host.Models;
using Edgemont.Modules.MarketEvents.Contracts;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// ASP.NET Core MVC + htmx 4 controller for Strategy-scoped Market Events discovery,
/// one-click venue synchronization, and manual forecast-style overrides (<c>/strategies/{strategyId}/events</c>).
/// </summary>
[Route("strategies/{strategyId:guid}/events")]
public sealed class MarketEventsController : Controller
{
    private readonly IStrategiesModule _strategies;
    private readonly IMarketEventsModule _marketEvents;

    /// <summary>
    /// Initializes a new instance of <see cref="MarketEventsController"/>.
    /// </summary>
    public MarketEventsController(IStrategiesModule strategies, IMarketEventsModule marketEvents)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(marketEvents);
        _strategies = strategies;
        _marketEvents = marketEvents;
    }

    /// <summary>
    /// Renders the full Strategy-scoped events browser (or the <c>_EventsPanel</c> partial for htmx 4 requests).
    /// </summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(
        Guid strategyId,
        [FromQuery] string? q = null,
        [FromQuery] bool includePastDeadline = false,
        CancellationToken cancellationToken = default)
    {
        StrategyId id = new(strategyId);
        ScopedEventsPageViewModel? vm = await LoadViewModelAsync(
            id,
            q,
            includePastDeadline,
            null,
            null,
            [],
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        return IsHtmxRequest() ? PartialView("_EventsPanel", vm) : View(vm);
    }

    /// <summary>
    /// Triggers a Strategy-scoped venue synchronization and returns the refreshed <c>_EventsPanel</c>.
    /// </summary>
    [HttpPost("sync")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Sync(
        Guid strategyId,
        CancellationToken cancellationToken = default)
    {
        StrategyId id = new(strategyId);
        Result<SyncForStrategyResultDto> syncResult = await _marketEvents
            .SyncForStrategyAsync(id, cancellationToken)
            .ConfigureAwait(false);

        string? notice = syncResult.IsSuccess
            ? $"Synced {syncResult.Value.EventsUpserted} market events ({syncResult.Value.EventsFilteredOut} excluded by contract and deadline rules)."
            : null;
        string? error = syncResult.IsFailure ? syncResult.Error!.Message : null;
        IReadOnlyList<string> warnings = syncResult.IsSuccess ? syncResult.Value.Warnings : [];

        ScopedEventsPageViewModel? vm = await LoadViewModelAsync(
            id,
            null,
            false,
            notice,
            error,
            warnings,
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (syncResult.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_EventsPanel", vm) : View("Index", vm);
    }

    /// <summary>
    /// Updates or resets the manual forecast-style override for a single event.
    /// </summary>
    [HttpPost("{eventId:guid}/archetype")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateArchetype(
        Guid strategyId,
        Guid eventId,
        [FromForm] UpdateEventArchetypeFormInput input,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        ArchetypeSlug? parsedOverride = null;
        if (!string.IsNullOrWhiteSpace(input.ArchetypeSlug))
        {
            Result<ArchetypeSlug> parsed = MarketEventEnumExtensions.ParseArchetypeSlug(input.ArchetypeSlug);
            if (parsed.IsFailure)
            {
                ScopedEventsPageViewModel? errVm = await LoadViewModelAsync(
                    new StrategyId(strategyId),
                    null,
                    false,
                    null,
                    parsed.Error!.Message,
                    [],
                    cancellationToken).ConfigureAwait(false);

                if (errVm is null)
                {
                    return NotFound();
                }

                Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
                return IsHtmxRequest() ? PartialView("_EventsPanel", errVm) : View("Index", errVm);
            }

            parsedOverride = parsed.Value;
        }

        Result<MarketEventDto> updateResult = await _marketEvents
            .SetManualArchetypeOverrideAsync(new MarketEventId(eventId), parsedOverride, cancellationToken)
            .ConfigureAwait(false);

        ScopedEventsPageViewModel? vm = await LoadViewModelAsync(
            new StrategyId(strategyId),
            null,
            false,
            updateResult.IsSuccess ? "Forecast style updated." : null,
            updateResult.IsFailure ? updateResult.Error!.Message : null,
            [],
            cancellationToken).ConfigureAwait(false);

        if (vm is null)
        {
            return NotFound();
        }

        if (updateResult.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        }

        return IsHtmxRequest() ? PartialView("_EventsPanel", vm) : View("Index", vm);
    }

    private async Task<ScopedEventsPageViewModel?> LoadViewModelAsync(
        StrategyId strategyId,
        string? searchQuery,
        bool includePastDeadline,
        string? notice,
        string? error,
        IReadOnlyList<string> warnings,
        CancellationToken cancellationToken)
    {
        Result<StrategyDetailDto> strategyResult = await _strategies
            .GetStrategyAsync(strategyId, cancellationToken)
            .ConfigureAwait(false);
        if (strategyResult.IsFailure)
        {
            return null;
        }

        Result<IReadOnlyList<MarketEventDto>> eventsResult = await _marketEvents
            .ListScopedEventsAsync(
                new ScopedEventsQuery(strategyId, searchQuery, MarketStatus.Open, includePastDeadline, 100),
                cancellationToken)
            .ConfigureAwait(false);

        return new ScopedEventsPageViewModel(
            strategyResult.Value,
            eventsResult.IsSuccess ? eventsResult.Value : [],
            searchQuery,
            includePastDeadline,
            notice,
            error ?? (eventsResult.IsFailure ? eventsResult.Error!.Message : null),
            warnings);
    }

    private bool IsHtmxRequest() =>
        Request.Headers.TryGetValue("HX-Request", out Microsoft.Extensions.Primitives.StringValues val) &&
        string.Equals(val.ToString(), "true", StringComparison.OrdinalIgnoreCase);
}
