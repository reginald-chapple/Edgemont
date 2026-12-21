using Edgemont.Host.Models;
using Edgemont.Modules.Strategies.Contracts;
using Edgemont.SharedKernel;
using Microsoft.AspNetCore.Mvc;

namespace Edgemont.Host.Controllers;

/// <summary>
/// ASP.NET Core MVC + htmx 4 controller for the Multi-Category Strategy Hub
/// (<c>/strategies</c>, <c>/strategies/new</c>, and <c>/strategies/{strategyId}</c>).
/// </summary>
[Route("strategies")]
public sealed class StrategiesController : Controller
{
    private readonly IStrategiesModule _strategies;
    private readonly IClock _clock;

    /// <summary>
    /// Initializes a new instance of <see cref="StrategiesController"/>.
    /// </summary>
    /// <param name="strategies">Strategies module port.</param>
    /// <param name="clock">Deterministic UTC clock.</param>
    public StrategiesController(IStrategiesModule strategies, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(strategies);
        ArgumentNullException.ThrowIfNull(clock);
        _strategies = strategies;
        _clock = clock;
    }

    /// <summary>Renders the Strategy index grid (<c>/strategies</c>).</summary>
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<StrategySummaryDto>> list = await _strategies.ListStrategiesAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<StrategySummaryDto> items = list.IsSuccess ? list.Value : [];
        return View(new StrategyIndexViewModel(items));
    }

    /// <summary>Renders the multi-category Strategy creation form (<c>/strategies/new</c>).</summary>
    [HttpGet("new")]
    public IActionResult New()
    {
        DateOnly defaultTargetDate = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime).AddDays(90);
        CreateStrategyFormInput defaults = new()
        {
            StartingBudgetCents = 10000,
            TargetReserveCents = 2500,
            FinancialGoalCents = 20000,
            MaxPerEventCents = 2500,
            RiskPosture = RiskPosture.Moderate,
            TargetDate = defaultTargetDate,
        };
        return View(new CreateStrategyPageViewModel(defaults));
    }

    /// <summary>Creates a new multi-category Strategy and provisions its paired Trading Ledger.</summary>
    [HttpPost("new")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        [FromForm] CreateStrategyFormInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        Result<IReadOnlyList<DomainCategory>> parsedCats = ParseCategorySlugs(input.Categories);
        if (parsedCats.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return View("New", new CreateStrategyPageViewModel(input, parsedCats.Error!.Message));
        }

        Result<StrategyDetailDto> created = await _strategies.CreateStrategyAsync(
            new CreateStrategyRequest(
                input.Name,
                input.DomainNotes,
                parsedCats.Value,
                Currency.Usd,
                Money.UsdCents(input.StartingBudgetCents),
                Money.UsdCents(input.TargetReserveCents),
                Money.UsdCents(input.FinancialGoalCents),
                Money.UsdCents(input.MaxPerEventCents),
                input.RiskPosture,
                input.TargetDate),
            cancellationToken).ConfigureAwait(false);

        if (created.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            return View("New", new CreateStrategyPageViewModel(input, created.Error!.Message));
        }

        return RedirectToAction(nameof(Detail), new { strategyId = created.Value.StrategyId.Value });
    }

    /// <summary>Renders the Strategy Command Center (<c>/strategies/{strategyId}</c>).</summary>
    [HttpGet("{strategyId:guid}")]
    public async Task<IActionResult> Detail(
        Guid strategyId,
        [FromQuery] string? tab,
        CancellationToken cancellationToken)
    {
        Result<StrategyDetailDto> detail = await _strategies.GetStrategyAsync(new StrategyId(strategyId), cancellationToken).ConfigureAwait(false);
        if (detail.IsFailure)
        {
            return NotFound();
        }

        string activeTab = NormalizeTab(tab);
        return View(new StrategyCommandCenterViewModel(detail.Value, activeTab));
    }

    /// <summary>
    /// Updates editable Strategy settings and posts explicit Ledger reserve transfers when <c>TargetReserve</c> changes.
    /// Returns the <c>_SettingsPanel</c> partial for htmx 4 <c>outerMorph</c> requests.
    /// </summary>
    [HttpPost("{strategyId:guid}/settings")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateSettings(
        Guid strategyId,
        [FromForm] UpdateStrategySettingsFormInput input,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        StrategyId id = new(strategyId);

        Result<StrategyDetailDto> existing = await _strategies.GetStrategyAsync(id, cancellationToken).ConfigureAwait(false);
        if (existing.IsFailure)
        {
            return NotFound();
        }

        Result<IReadOnlyList<DomainCategory>> parsedCats = ParseCategorySlugs(input.Categories);
        if (parsedCats.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            StrategyCommandCenterViewModel errVm = new(existing.Value, "settings", null, parsedCats.Error!.Message);
            return IsHtmxRequest() ? PartialView("_SettingsPanel", errVm) : View("Detail", errVm);
        }

        Currency currency = existing.Value.Currency;
        Result<StrategyDetailDto> updated = await _strategies.UpdateStrategySettingsAsync(
            new UpdateStrategySettingsRequest(
                id,
                input.Name,
                input.DomainNotes,
                parsedCats.Value,
                new Money(input.TargetReserveCents, currency),
                new Money(input.FinancialGoalCents, currency),
                new Money(input.MaxPerEventCents, currency),
                input.RiskPosture,
                input.TargetDate),
            cancellationToken).ConfigureAwait(false);

        if (updated.IsFailure)
        {
            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            StrategyCommandCenterViewModel failVm = new(existing.Value, "settings", null, updated.Error!.Message);
            return IsHtmxRequest() ? PartialView("_SettingsPanel", failVm) : View("Detail", failVm);
        }

        StrategyCommandCenterViewModel okVm = new(updated.Value, "settings", "Strategy settings updated.", null);
        return IsHtmxRequest() ? PartialView("_SettingsPanel", okVm) : View("Detail", okVm);
    }

    /// <summary>Pauses, resumes, or archives a Strategy.</summary>
    [HttpPost("{strategyId:guid}/status")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ChangeStatus(
        Guid strategyId,
        [FromForm] StrategyStatus newStatus,
        CancellationToken cancellationToken)
    {
        StrategyId id = new(strategyId);
        Result<StrategyDetailDto> updated = await _strategies.SetStatusAsync(
            new ChangeStrategyStatusRequest(id, newStatus),
            cancellationToken).ConfigureAwait(false);

        if (updated.IsFailure)
        {
            Result<StrategyDetailDto> existing = await _strategies.GetStrategyAsync(id, cancellationToken).ConfigureAwait(false);
            if (existing.IsFailure)
            {
                return NotFound();
            }

            Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
            StrategyCommandCenterViewModel failVm = new(existing.Value, "settings", null, updated.Error!.Message);
            return IsHtmxRequest() ? PartialView("_SettingsPanel", failVm) : View("Detail", failVm);
        }

        StrategyCommandCenterViewModel okVm = new(updated.Value, "settings", $"Strategy status updated to {updated.Value.Status.ToDisplayLabel()}.", null);
        return IsHtmxRequest() ? PartialView("_SettingsPanel", okVm) : View("Detail", okVm);
    }

    private static Result<IReadOnlyList<DomainCategory>> ParseCategorySlugs(List<string>? rawSlugs)
    {
        if (rawSlugs is null || rawSlugs.Count == 0)
        {
            return Result<IReadOnlyList<DomainCategory>>.Failure(
                DomainError.Validation("strategy.empty_categories", "Please select at least one category."));
        }

        List<DomainCategory> parsed = new(rawSlugs.Count);
        foreach (string slug in rawSlugs)
        {
            Result<DomainCategory> one = DomainCategoryExtensions.ParseSlug(slug);
            if (one.IsFailure)
            {
                return Result<IReadOnlyList<DomainCategory>>.Failure(one.Error!);
            }

            parsed.Add(one.Value);
        }

        return Result<IReadOnlyList<DomainCategory>>.Success(parsed);
    }

    private static string NormalizeTab(string? tab) =>
        (tab ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "events" => "events",
            "trades" => "trades",
            "ledger" => "ledger",
            "settings" => "settings",
            _ => "plan",
        };

    private bool IsHtmxRequest() =>
        Request.Headers.TryGetValue("HX-Request", out Microsoft.Extensions.Primitives.StringValues val) &&
        string.Equals(val.ToString(), "true", StringComparison.OrdinalIgnoreCase);
}
